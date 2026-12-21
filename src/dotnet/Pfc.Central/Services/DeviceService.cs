// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;

namespace Pfc.Central.Services;

/// <summary>An enrolled application, without its token.</summary>
public sealed record DeviceInfo(
    string Id, string Name, bool CanWrite, DateTimeOffset CreatedAt, DateTimeOffset? LastSeenAt, DateTimeOffset? RevokedAt, string? AppVersion);

/// <summary>A fresh enrolment code. The code is given only here.</summary>
public sealed record NewEnrolmentCode(string Code, DateTimeOffset ExpiresAt, bool CanWrite);

/// <summary>A new device. The token is given only here.</summary>
public sealed record EnrolledDevice(string DeviceId, string Token, bool CanWrite);

/// <summary>Enrolment codes and device tokens. Only hashes are stored.</summary>
public sealed class DeviceService(IDbContextFactory<CentralDbContext> contexts, WriteGate gate, AuditLog audit, TimeProvider time)
{
    private const string Kind = "device";
    private static readonly TimeSpan SeenResolution = TimeSpan.FromMinutes(1);

    /// <summary>A single-use code, valid for <see cref="SyncProtocol.EnrolmentCodeLifetime"/>.</summary>
    public async Task<NewEnrolmentCode> CreateEnrolmentCodeAsync(bool canWrite, string actor, CancellationToken cancellationToken = default)
    {
        string code = Secrets.NewCode();
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset expires = now + SyncProtocol.EnrolmentCodeLifetime;
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        await db.EnrolmentCodes.Where(c => c.ExpiresAt < now).ExecuteDeleteAsync(cancellationToken);
        db.EnrolmentCodes.Add(new EnrolmentCode
        {
            Id = Guid.NewGuid(),
            CodeHash = Secrets.Sha256(Secrets.NormalizeCode(code)),
            CanWrite = canWrite,
            CreatedBy = actor,
            ExpiresAt = expires,
        });
        audit.Append(db, actor, "created enrolment code", Kind);
        await db.SaveChangesAsync(cancellationToken);
        return new NewEnrolmentCode(code, expires, canWrite);
    }

    /// <summary>Exchanges a code for a device and its token; null when the code is unknown, used or expired.</summary>
    public async Task<EnrolledDevice?> EnrolAsync(string code, string deviceName, string? appVersion, CancellationToken cancellationToken = default)
    {
        string name = CheckName(deviceName);
        string hash = Secrets.Sha256(Secrets.NormalizeCode(code));
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        EnrolmentCode? enrolment = await db.EnrolmentCodes.FirstOrDefaultAsync(c => c.CodeHash == hash, cancellationToken);
        if (enrolment is null || enrolment.UsedAt is not null || enrolment.ExpiresAt <= now)
        {
            return null;
        }

        string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var device = new Device
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            TokenHash = Secrets.Sha256(token),
            CanWrite = enrolment.CanWrite,
            CreatedAt = now,
            AppVersion = appVersion is { Length: > 50 } ? appVersion[..50] : appVersion,
        };
        enrolment.UsedAt = now;
        db.Devices.Add(device);
        audit.Append(db, "device:" + name, "enrolled", Kind, name);
        await db.SaveChangesAsync(cancellationToken);
        return new EnrolledDevice(device.Id, token, device.CanWrite);
    }

    /// <summary>The device of a token; null when unknown or revoked. Records when it was last seen, at most once a minute.</summary>
    public async Task<DeviceInfo?> AuthenticateAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 200)
        {
            return null;
        }

        string hash = Secrets.Sha256(token);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        Device? device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.TokenHash == hash, cancellationToken);
        if (device is null || device.RevokedAt is not null)
        {
            return null;
        }

        DateTimeOffset now = time.GetUtcNow();
        if (device.LastSeenAt is null || now - device.LastSeenAt >= SeenResolution)
        {
            using IDisposable held = await gate.EnterAsync(cancellationToken);
            await db.Devices.Where(d => d.Id == device.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, now), cancellationToken);
            device.LastSeenAt = now;
        }

        return Info(device);
    }

    /// <summary>All devices, revoked ones included, by name.</summary>
    public async Task<IReadOnlyList<DeviceInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        List<Device> devices = await db.Devices.AsNoTracking().OrderBy(d => d.Name).ToListAsync(cancellationToken);
        return [.. devices.Select(Info)];
    }

    public Task RenameAsync(string id, string name, string actor, CancellationToken cancellationToken = default)
    {
        string checkedName = CheckName(name);
        return ChangeAsync(id, actor, "renamed", d => d.Name = checkedName, cancellationToken);
    }

    /// <summary>Ends the access of a device for good.</summary>
    public Task RevokeAsync(string id, string actor, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, actor, "revoked", d => d.RevokedAt ??= time.GetUtcNow(), cancellationToken);

    private static string CheckName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length is 0 or > 100 ? throw new CentralException(ErrorCodes.BadRequest, "Give a device name of at most 100 characters.") : trimmed;
    }

    private static DeviceInfo Info(Device d) => new(d.Id, d.Name, d.CanWrite, d.CreatedAt, d.LastSeenAt, d.RevokedAt, d.AppVersion);

    private async Task ChangeAsync(string id, string actor, string action, Action<Device> change, CancellationToken cancellationToken)
    {
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        Device device = await db.Devices.FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
            ?? throw new CentralException(ErrorCodes.NotFound, "There is no such device.");
        change(device);
        audit.Append(db, actor, action, Kind, device.Name);
        await db.SaveChangesAsync(cancellationToken);
    }
}
