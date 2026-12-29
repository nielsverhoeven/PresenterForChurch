// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;

namespace Pfc.Central.Services;

/// <summary>An API key without the key itself.</summary>
public sealed record ApiKeyInfo(
    string Id, Guid UserId, string Email, string Name, string Start, bool CanWrite, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt, DateTimeOffset? LastUsedAt);

/// <summary>A new key. <see cref="Key"/> is given only here.</summary>
public sealed record NewApiKey(string Key, ApiKeyInfo Info);

/// <summary>Who a key speaks for, with the roles that person has now.</summary>
public sealed record ApiKeyOwner(ApiKeyInfo Key, UserInfo User);

/// <summary>
/// Personal keys for the library API. A key never allows more than its owner may do at that moment: roles are read at every call,
/// and a disabled or removed account closes its keys. Only hashes are stored.
/// </summary>
public sealed class ApiKeyService(IDbContextFactory<CentralDbContext> contexts, WriteGate gate, AuditLog audit, TimeProvider time)
{
    /// <summary>Most keys of one person.</summary>
    public const int MaxPerUser = 20;

    /// <summary>The longest time a key with an end date can be valid.</summary>
    public const int MaxDays = 366;

    private const string Kind = "api key";
    private const int ShownCharacters = 8;
    private static readonly TimeSpan UsedResolution = TimeSpan.FromMinutes(1);

    /// <summary>Makes a key for a person. <paramref name="days"/> null means that it does not end by itself.</summary>
    public async Task<NewApiKey> CreateAsync(Guid userId, string name, bool canWrite, int? days, CancellationToken cancellationToken = default)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > 100 || trimmed.Any(char.IsControl))
        {
            throw new CentralException(ErrorCodes.BadRequest, "Give the key a name of at most 100 characters.");
        }

        if (days is < 1 or > MaxDays)
        {
            throw new CentralException(ErrorCodes.BadRequest, $"A key is valid for 1 to {MaxDays} days, or without an end.");
        }

        string key = LibraryApi.KeyPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId && !u.Disabled, cancellationToken)
            ?? throw new CentralException(ErrorCodes.NotFound, "There is no such account.");
        if (await db.ApiKeys.CountAsync(k => k.UserId == userId, cancellationToken) >= MaxPerUser)
        {
            throw new CentralException(ErrorCodes.BadRequest, $"You have {MaxPerUser} keys. Remove one that is not used any more first.");
        }

        DateTimeOffset now = time.GetUtcNow();
        var row = new ApiKey
        {
            Id = Guid.NewGuid().ToString("N"),
            UserId = userId,
            Name = trimmed,
            KeyHash = Secrets.Sha256(key),
            Start = key[..ShownCharacters],
            CanWrite = canWrite,
            CreatedAt = now,
            ExpiresAt = days is { } d ? now.AddDays(d) : null,
        };
        db.ApiKeys.Add(row);
        audit.Append(db, user.Email, "created", Kind, trimmed);
        await db.SaveChangesAsync(cancellationToken);
        return new NewApiKey(key, Info(row, user.Email));
    }

    /// <summary>The keys of one person, or of everybody when <paramref name="userId"/> is null; by address and name.</summary>
    public async Task<IReadOnlyList<ApiKeyInfo>> ListAsync(Guid? userId, CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        var rows = await db.ApiKeys.AsNoTracking().Where(k => userId == null || k.UserId == userId)
            .Join(db.Users, k => k.UserId, u => u.Id, (key, user) => new { key, user.Email })
            .OrderBy(r => r.Email).ThenBy(r => r.key.Name).ToListAsync(cancellationToken);
        return [.. rows.Select(r => Info(r.key, r.Email))];
    }

    /// <summary>Removes a key; it stops working at once. With <paramref name="onlyOf"/> only a key of that person.</summary>
    public async Task RevokeAsync(string id, Guid? onlyOf, string actor, CancellationToken cancellationToken = default)
    {
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        ApiKey key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id && (onlyOf == null || k.UserId == onlyOf), cancellationToken)
            ?? throw new CentralException(ErrorCodes.NotFound, "There is no such key.");
        db.ApiKeys.Remove(key);
        audit.Append(db, actor, "revoked", Kind, key.Name);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The owner of a key; null when it is unknown or ended, or the account is disabled. Records its use at most once a minute.</summary>
    public async Task<ApiKeyOwner?> AuthenticateAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 200 || !key.StartsWith(LibraryApi.KeyPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        string hash = Secrets.Sha256(key);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        var found = await db.ApiKeys.AsNoTracking().Where(k => k.KeyHash == hash)
            .Join(db.Users, k => k.UserId, u => u.Id, (row, user) => new { row, user }).FirstOrDefaultAsync(cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        if (found is null || found.user.Disabled || found.row.ExpiresAt <= now)
        {
            return null;
        }

        if (found.row.LastUsedAt is null || now - found.row.LastUsedAt >= UsedResolution)
        {
            using IDisposable held = await gate.EnterAsync(cancellationToken);
            await db.ApiKeys.Where(k => k.Id == found.row.Id).ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, now), cancellationToken);
        }

        return new ApiKeyOwner(Info(found.row, found.user.Email), UserService.Info(found.user));
    }

    private static ApiKeyInfo Info(ApiKey k, string email) => new(k.Id, k.UserId, email, k.Name, k.Start, k.CanWrite, k.CreatedAt, k.ExpiresAt, k.LastUsedAt);
}
