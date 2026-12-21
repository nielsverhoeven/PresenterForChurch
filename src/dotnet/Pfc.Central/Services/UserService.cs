// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;

namespace Pfc.Central.Services;

/// <summary>An account without its secrets. <see cref="Stamp"/> changes when the password changes.</summary>
public sealed record UserInfo(
    Guid Id, string Email, string DisplayName, UserRole Role, bool Disabled, DateTimeOffset CreatedAt,
    DateTimeOffset? LastSignInAt, DateTimeOffset? LockedUntil, string Stamp);

/// <summary>Outcome of a sign-in.</summary>
public enum SignInStatus
{
    Success,

    /// <summary>Unknown address, wrong password or disabled account.</summary>
    Failed,

    /// <summary>Too many failures; try later. Show people the same text as for <see cref="Failed"/> or a neutral one.</summary>
    LockedOut,
}

/// <summary>Result of a sign-in; <see cref="User"/> only on success.</summary>
public sealed record SignInOutcome(SignInStatus Status, UserInfo? User = null);

/// <summary>Accounts of people: passwords, lock-out, the first admin and the rule that one enabled admin always remains.</summary>
public sealed partial class UserService(
    IDbContextFactory<CentralDbContext> contexts, WriteGate gate, AuditLog audit, TimeProvider time,
    IOptions<CentralOptions> options, ILogger<UserService> logger)
{
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = 256;
    public const int MaxFailures = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private const string Kind = "user";

    private static readonly PasswordHasher<User> Hasher = new();

    // Verified for unknown addresses, so that they take as long as known ones.
    private static readonly string DummyHash = Hasher.HashPassword(new User(), Guid.NewGuid().ToString());

    public async Task<bool> HasUsersAsync(CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Users.AnyAsync(cancellationToken);
    }

    /// <summary>All accounts, by e-mail address.</summary>
    public async Task<IReadOnlyList<UserInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        List<User> users = await db.Users.AsNoTracking().OrderBy(u => u.Email).ToListAsync(cancellationToken);
        return [.. users.Select(Info)];
    }

    public async Task<UserInfo?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User? user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
        return user is null ? null : Info(user);
    }

    /// <summary>Creates an account. Throws <see cref="CentralException"/> for a bad address, a short password or a taken address.</summary>
    public async Task<UserInfo> CreateAsync(string email, string displayName, string password, UserRole role, string actor, CancellationToken cancellationToken = default)
    {
        User user = NewUser(email, displayName, password, role);
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        if (await db.Users.AnyAsync(u => u.Email == user.Email, cancellationToken))
        {
            throw new CentralException(ErrorCodes.BadRequest, "There is already an account with this e-mail address.");
        }

        db.Users.Add(user);
        audit.Append(db, actor, "created", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
        return Info(user);
    }

    /// <summary>Changes name, role and whether the account is disabled. The last enabled admin cannot be disabled or demoted.</summary>
    public async Task<UserInfo> UpdateAsync(Guid id, string displayName, UserRole role, bool disabled, string actor, CancellationToken cancellationToken = default)
    {
        string name = CheckName(displayName);
        CheckRole(role);
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User user = await FindAsync(db, id, cancellationToken);
        if (disabled || role != UserRole.Admin)
        {
            await KeepAnAdminAsync(db, user, cancellationToken);
        }

        user.DisplayName = name;
        user.Role = role;
        user.Disabled = disabled;
        audit.Append(db, actor, disabled ? "disabled" : "updated", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
        return Info(user);
    }

    /// <summary>Removes an account. The last enabled admin cannot be removed.</summary>
    public async Task DeleteAsync(Guid id, string actor, CancellationToken cancellationToken = default)
    {
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User user = await FindAsync(db, id, cancellationToken);
        await KeepAnAdminAsync(db, user, cancellationToken);
        db.Users.Remove(user);
        audit.Append(db, actor, "deleted", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Sets a new password, ends the lock-out and ends the other sessions of the account.</summary>
    public async Task SetPasswordAsync(Guid id, string password, string actor, CancellationToken cancellationToken = default)
    {
        CheckPassword(password);
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User user = await FindAsync(db, id, cancellationToken);
        user.PasswordHash = Hasher.HashPassword(user, password);
        user.FailedCount = 0;
        user.LockedUntil = null;
        audit.Append(db, actor, "password set", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Checks address and password. <see cref="MaxFailures"/> failures lock the account for <see cref="LockoutDuration"/>.</summary>
    public async Task<SignInOutcome> VerifySignInAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        string address = Normalize(email);
        password = password is null || password.Length > MaxPasswordLength ? string.Empty : password;
        User? found;
        await using (CentralDbContext read = await contexts.CreateDbContextAsync(cancellationToken))
        {
            found = await read.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == address, cancellationToken);
        }

        // Hashing is slow on purpose and happens outside the write lock.
        PasswordVerificationResult result = Hasher.VerifyHashedPassword(found ?? new User(), found?.PasswordHash ?? DummyHash, password);
        if (found is null)
        {
            return new SignInOutcome(SignInStatus.Failed);
        }

        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User? user = await db.Users.FirstOrDefaultAsync(u => u.Id == found.Id, cancellationToken);
        if (user is null)
        {
            return new SignInOutcome(SignInStatus.Failed);
        }

        DateTimeOffset now = time.GetUtcNow();
        if (user.LockedUntil > now)
        {
            return new SignInOutcome(SignInStatus.LockedOut);
        }

        // A password set between the check and here makes the check worthless.
        if (result == PasswordVerificationResult.Failed || user.PasswordHash != found.PasswordHash)
        {
            user.FailedCount++;
            bool locked = user.FailedCount >= MaxFailures;
            if (locked)
            {
                user.FailedCount = 0;
                user.LockedUntil = now + LockoutDuration;
                audit.Append(db, user.Email, "locked out", Kind, user.Email);
            }

            await db.SaveChangesAsync(cancellationToken);
            return new SignInOutcome(locked ? SignInStatus.LockedOut : SignInStatus.Failed);
        }

        if (user.Disabled)
        {
            return new SignInOutcome(SignInStatus.Failed);
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = Hasher.HashPassword(user, password);
        }

        user.FailedCount = 0;
        user.LockedUntil = null;
        user.LastSignInAt = now;
        audit.Append(db, user.Email, "signed in", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
        return new SignInOutcome(SignInStatus.Success, Info(user));
    }

    /// <summary>
    /// At start: without users, creates the admin from the Bootstrap options, or writes a one-time setup code to the log and keeps
    /// only its hash.
    /// </summary>
    public async Task BootstrapAsync(CancellationToken cancellationToken = default)
    {
        if (await HasUsersAsync(cancellationToken))
        {
            return;
        }

        BootstrapOptions bootstrap = options.Value.Bootstrap;
        if (!string.IsNullOrWhiteSpace(bootstrap.AdminEmail) && !string.IsNullOrEmpty(bootstrap.AdminPassword))
        {
            try
            {
                await CreateAsync(bootstrap.AdminEmail, "Administrator", bootstrap.AdminPassword, UserRole.Admin, "server", cancellationToken);
            }
            catch (CentralException ex)
            {
                throw new InvalidOperationException("Central:Bootstrap is not usable. " + ex.Message, ex);
            }

            return;
        }

        string code = Secrets.NewCode();
        using (await gate.EnterAsync(cancellationToken))
        {
            await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
            string hash = Secrets.Sha256(Secrets.NormalizeCode(code));
            ServerState? state = await db.State.FindAsync([DatabaseInitializer.SetupCodeKey], cancellationToken);
            if (state is null)
            {
                db.State.Add(new ServerState { Key = DatabaseInitializer.SetupCodeKey, Value = hash });
            }
            else
            {
                state.Value = hash;
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        LogSetupCode(logger, code);
    }

    /// <summary>
    /// Creates the first admin with the setup code of the log. Null when the code is wrong or there is an account already; throws
    /// <see cref="CentralException"/> when the account data is not allowed (the code stays valid).
    /// </summary>
    public async Task<UserInfo?> CompleteSetupAsync(string code, string email, string displayName, string password, CancellationToken cancellationToken = default)
    {
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        ServerState? state = await db.State.FindAsync([DatabaseInitializer.SetupCodeKey], cancellationToken);
        if (state is null || await db.Users.AnyAsync(cancellationToken)
            || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(state.Value), Encoding.ASCII.GetBytes(Secrets.Sha256(Secrets.NormalizeCode(code)))))
        {
            return null;
        }

        User user = NewUser(email, displayName, password, UserRole.Admin);
        db.Users.Add(user);
        db.State.Remove(state);
        audit.Append(db, user.Email, "completed setup", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
        return Info(user);
    }

    private static string Normalize(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    private static string CheckName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length is 0 or > 100 ? throw new CentralException(ErrorCodes.BadRequest, "Give a name of at most 100 characters.") : trimmed;
    }

    private static void CheckPassword(string? password)
    {
        if (password is null || password.Length < MinPasswordLength || password.Length > MaxPasswordLength)
        {
            throw new CentralException(ErrorCodes.BadRequest, $"A password has at least {MinPasswordLength} and at most {MaxPasswordLength} characters.");
        }
    }

    private static void CheckRole(UserRole role)
    {
        if (!Enum.IsDefined(role))
        {
            throw new CentralException(ErrorCodes.BadRequest, "Unknown role.");
        }
    }

    private static async Task<User> FindAsync(CentralDbContext db, Guid id, CancellationToken cancellationToken) =>
        await db.Users.FirstOrDefaultAsync(u => u.Id == id, cancellationToken)
        ?? throw new CentralException(ErrorCodes.NotFound, "There is no such account.");

    private static async Task KeepAnAdminAsync(CentralDbContext db, User user, CancellationToken cancellationToken)
    {
        if (user is { Role: UserRole.Admin, Disabled: false }
            && !await db.Users.AnyAsync(u => u.Id != user.Id && u.Role == UserRole.Admin && !u.Disabled, cancellationToken))
        {
            throw new CentralException(ErrorCodes.BadRequest, "This is the last enabled administrator; make another one first.");
        }
    }

    private static UserInfo Info(User u) =>
        new(u.Id, u.Email, u.DisplayName, u.Role, u.Disabled, u.CreatedAt, u.LastSignInAt, u.LockedUntil, Secrets.Sha256(u.PasswordHash)[..16]);

    private User NewUser(string email, string displayName, string password, UserRole role)
    {
        string address = Normalize(email);
        int at = address.IndexOf('@', StringComparison.Ordinal);
        if (at < 1 || at == address.Length - 1 || address.Length > 254 || address.Any(char.IsWhiteSpace))
        {
            throw new CentralException(ErrorCodes.BadRequest, "Give a valid e-mail address.");
        }

        CheckPassword(password);
        CheckRole(role);
        var user = new User { Id = Guid.NewGuid(), Email = address, DisplayName = CheckName(displayName), Role = role, CreatedAt = time.GetUtcNow() };
        user.PasswordHash = Hasher.HashPassword(user, password);
        return user;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "There is no account yet. Open /setup in a browser and enter this one-time setup code: {Code}")]
    private static partial void LogSetupCode(ILogger logger, string code);
}
