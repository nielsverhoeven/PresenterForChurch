// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pfc.Central.Auth;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;

namespace Pfc.Central.Services;

/// <summary>An account without its secrets. <see cref="Stamp"/> changes when the password changes.</summary>
public sealed record UserInfo(
    Guid Id, string Email, string DisplayName, UserRoles Roles, bool Disabled, DateTimeOffset CreatedAt,
    DateTimeOffset? LastSignInAt, DateTimeOffset? LockedUntil, string Stamp, bool HasPassword, bool IsExternal);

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

/// <summary>Outcome of changing the own password.</summary>
public enum PasswordChange
{
    Changed,
    WrongPassword,
    LockedOut,
}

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

    /// <summary>True once there is an enabled administrator; until then the setup code creates one.</summary>
    public async Task<bool> HasAdminAsync(CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Users.AnyAsync(u => (u.Roles & UserRoles.Admin) != 0 && !u.Disabled, cancellationToken);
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
    public async Task<UserInfo> CreateAsync(string email, string displayName, string password, UserRoles roles, string actor, CancellationToken cancellationToken = default)
    {
        User user = NewUser(email, displayName, password, roles);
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

    /// <summary>Changes name, roles and whether the account is disabled. The last enabled admin cannot be disabled or demoted.</summary>
    public async Task<UserInfo> UpdateAsync(Guid id, string displayName, UserRoles roles, bool disabled, string actor, CancellationToken cancellationToken = default)
    {
        string name = CheckName(displayName);
        CheckRoles(roles);
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User user = await FindAsync(db, id, cancellationToken);
        if (disabled || !roles.HasFlag(UserRoles.Admin))
        {
            await KeepAnAdminAsync(db, user, cancellationToken);
        }

        user.DisplayName = name;
        user.Roles = roles;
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

    /// <summary>
    /// Sets a new password, ends the lock-out and ends the other sessions of the account. Not for an account that only signs in
    /// through the identity provider.
    /// </summary>
    public async Task SetPasswordAsync(Guid id, string password, string actor, CancellationToken cancellationToken = default)
    {
        CheckPassword(password);
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User user = await FindAsync(db, id, cancellationToken);
        if (user is { ExternalIssuer: not null, PasswordHash.Length: 0 })
        {
            throw new CentralException(ErrorCodes.BadRequest, "This account signs in through the identity provider and has no password.");
        }

        user.PasswordHash = Hasher.HashPassword(user, password);
        user.FailedCount = 0;
        user.LockedUntil = null;
        audit.Append(db, actor, "password set", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Changes the password of the signed-in person after checking the current one. Wrong attempts count towards the lock-out.
    /// Throws <see cref="CentralException"/> when the new password is not allowed.
    /// </summary>
    public async Task<PasswordChange> ChangeOwnPasswordAsync(Guid id, string currentPassword, string newPassword, CancellationToken cancellationToken = default)
    {
        CheckPassword(newPassword);
        currentPassword = currentPassword is null || currentPassword.Length > MaxPasswordLength ? string.Empty : currentPassword;
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User user = await FindAsync(db, id, cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        if (user.LockedUntil > now)
        {
            return PasswordChange.LockedOut;
        }

        if (user.PasswordHash.Length == 0 || Hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
        {
            bool locked = CountFailure(db, user, now);
            await db.SaveChangesAsync(cancellationToken);
            return locked ? PasswordChange.LockedOut : PasswordChange.WrongPassword;
        }

        user.PasswordHash = Hasher.HashPassword(user, newPassword);
        user.FailedCount = 0;
        audit.Append(db, user.Email, "password changed", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
        return PasswordChange.Changed;
    }

    /// <summary>
    /// Checks address and password. <see cref="MaxFailures"/> failures lock the account for <see cref="LockoutDuration"/>.
    /// With <paramref name="adminOnly"/> only an administrator succeeds (password sign-in as the way back in).
    /// </summary>
    public async Task<SignInOutcome> VerifySignInAsync(string email, string password, bool adminOnly = false, CancellationToken cancellationToken = default)
    {
        string address = Normalize(email);
        password = password is null || password.Length > MaxPasswordLength ? string.Empty : password;
        User? found;
        await using (CentralDbContext read = await contexts.CreateDbContextAsync(cancellationToken))
        {
            found = await read.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == address, cancellationToken);
        }

        // Hashing is slow on purpose and happens outside the write lock.
        bool hasPassword = found is { PasswordHash.Length: > 0 };
        PasswordVerificationResult result = Hasher.VerifyHashedPassword(found ?? new User(), hasPassword ? found!.PasswordHash : DummyHash, password);
        if (found is null || !hasPassword)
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
            bool locked = CountFailure(db, user, now);
            await db.SaveChangesAsync(cancellationToken);
            return new SignInOutcome(locked ? SignInStatus.LockedOut : SignInStatus.Failed);
        }

        if (user.Disabled || (adminOnly && !user.Roles.HasFlag(UserRoles.Admin)))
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
    /// At start: without an administrator, creates the admin from the Bootstrap options, or writes a one-time setup code to the log and keeps
    /// only its hash.
    /// </summary>
    public async Task BootstrapAsync(CancellationToken cancellationToken = default)
    {
        if (await HasAdminAsync(cancellationToken))
        {
            return;
        }

        BootstrapOptions bootstrap = options.Value.Bootstrap;
        if (!string.IsNullOrWhiteSpace(bootstrap.AdminEmail) && !string.IsNullOrEmpty(bootstrap.AdminPassword))
        {
            try
            {
                await BootstrapAdminAsync(bootstrap.AdminEmail, bootstrap.AdminPassword, cancellationToken);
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
    /// Creates the first admin with the setup code of the log. Null when the code is wrong or there is an administrator already; throws
    /// <see cref="CentralException"/> when the account data is not allowed (the code stays valid).
    /// </summary>
    public async Task<UserInfo?> CompleteSetupAsync(string code, string email, string displayName, string password, CancellationToken cancellationToken = default)
    {
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        ServerState? state = await db.State.FindAsync([DatabaseInitializer.SetupCodeKey], cancellationToken);
        if (state is null || await db.Users.AnyAsync(u => (u.Roles & UserRoles.Admin) != 0 && !u.Disabled, cancellationToken)
            || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(state.Value), Encoding.ASCII.GetBytes(Secrets.Sha256(Secrets.NormalizeCode(code)))))
        {
            return null;
        }

        User user = NewUser(email, displayName, password, UserRoles.Admin);
        if (await db.Users.AnyAsync(u => u.Email == user.Email, cancellationToken))
        {
            throw new CentralException(ErrorCodes.BadRequest, "There is already an account with this e-mail address.");
        }

        db.Users.Add(user);
        db.State.Remove(state);
        audit.Append(db, user.Email, "completed setup", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
        return Info(user);
    }

    // A bootstrap address that the identity provider brought in before there was an administrator is promoted.
    private async Task BootstrapAdminAsync(string email, string password, CancellationToken cancellationToken)
    {
        User admin = NewUser(email, "Administrator", password, UserRoles.Admin);
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User? existing = await db.Users.FirstOrDefaultAsync(u => u.Email == admin.Email, cancellationToken);
        if (existing is null)
        {
            db.Users.Add(admin);
        }
        else
        {
            existing.Roles |= UserRoles.Admin;
            existing.Disabled = false;
            existing.PasswordHash = Hasher.HashPassword(existing, password);
        }

        audit.Append(db, "server", "created", Kind, admin.Email);
        await db.SaveChangesAsync(cancellationToken);
    }

    private bool CountFailure(CentralDbContext db, User user, DateTimeOffset now)
    {
        user.FailedCount++;
        if (user.FailedCount < MaxFailures)
        {
            return false;
        }

        user.FailedCount = 0;
        user.LockedUntil = now + LockoutDuration;
        audit.Append(db, user.Email, "locked out", Kind, user.Email);
        return true;
    }

    /// <summary>The lower-case address, or null when it is not one.</summary>
    internal static string? NormalizeAddress(string? email)
    {
        string address = Normalize(email);
        int at = address.IndexOf('@', StringComparison.Ordinal);
        return at < 1 || at == address.Length - 1 || address.Length > 254 || address.Any(char.IsWhiteSpace) ? null : address;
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

    private static void CheckRoles(UserRoles roles)
    {
        if ((roles & ~RolePermissions.AllRoles) != 0)
        {
            throw new CentralException(ErrorCodes.BadRequest, "Unknown role.");
        }
    }

    private static async Task<User> FindAsync(CentralDbContext db, Guid id, CancellationToken cancellationToken) =>
        await db.Users.FirstOrDefaultAsync(u => u.Id == id, cancellationToken)
        ?? throw new CentralException(ErrorCodes.NotFound, "There is no such account.");

    private static async Task KeepAnAdminAsync(CentralDbContext db, User user, CancellationToken cancellationToken)
    {
        if (!user.Disabled && user.Roles.HasFlag(UserRoles.Admin)
            && !await db.Users.AnyAsync(u => u.Id != user.Id && (u.Roles & UserRoles.Admin) != 0 && !u.Disabled, cancellationToken))
        {
            throw new CentralException(ErrorCodes.BadRequest, "This is the last enabled administrator; make another one first.");
        }
    }

    internal static UserInfo Info(User u) =>
        new(u.Id, u.Email, u.DisplayName, u.Roles, u.Disabled, u.CreatedAt, u.LastSignInAt, u.LockedUntil, Secrets.Sha256(u.PasswordHash)[..16],
            u.PasswordHash.Length > 0, u.ExternalIssuer is not null);

    private User NewUser(string email, string displayName, string password, UserRoles roles)
    {
        string address = NormalizeAddress(email) ?? throw new CentralException(ErrorCodes.BadRequest, "Give a valid e-mail address.");
        CheckPassword(password);
        CheckRoles(roles);
        var user = new User { Id = Guid.NewGuid(), Email = address, DisplayName = CheckName(displayName), Roles = roles, CreatedAt = time.GetUtcNow() };
        user.PasswordHash = Hasher.HashPassword(user, password);
        return user;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "There is no account yet. Open /setup in a browser and enter this one-time setup code: {Code}")]
    private static partial void LogSetupCode(ILogger logger, string code);
}
