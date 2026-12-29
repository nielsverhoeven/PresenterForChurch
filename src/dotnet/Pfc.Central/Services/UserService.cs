// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pfc.Central.Auth;
using Pfc.Central.Contracts;
using Pfc.Central.Editing;
using Pfc.Central.Persistence;

namespace Pfc.Central.Services;

/// <summary>An account without its secrets. <see cref="Stamp"/> changes when the password changes.</summary>
public sealed record UserInfo(
    Guid Id, string Email, string DisplayName, UserRoles Roles, bool Disabled, DateTimeOffset CreatedAt,
    DateTimeOffset? LastSignInAt, DateTimeOffset? LockedUntil, string Stamp, bool HasPassword, bool IsExternal,
    bool? EmailVerified = null, string? PhotoVersion = null, string? Language = null);

/// <summary>Outcome of a sign-in.</summary>
public enum SignInStatus
{
    Success,

    /// <summary>Unknown address, wrong password or disabled account.</summary>
    Failed,

    /// <summary>
    /// Sooner than the delay after repeated failures: the password was not looked at. The same for unknown addresses, so
    /// saying so tells nothing about which addresses exist.
    /// </summary>
    Throttled,
}

/// <summary>Result of a sign-in; <see cref="User"/> only on success.</summary>
public sealed record SignInOutcome(SignInStatus Status, UserInfo? User = null);

/// <summary>Outcome of changing the own password.</summary>
public enum PasswordChange
{
    Changed,
    WrongPassword,
    Throttled,
}

/// <summary>Accounts of people: passwords, the delay after failures, the first admin and the rule that one enabled admin always remains.</summary>
public sealed partial class UserService(
    IDbContextFactory<CentralDbContext> contexts, WriteGate gate, AuditLog audit, TimeProvider time,
    IOptions<CentralOptions> options, ILogger<UserService> logger)
{
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = 256;

    /// <summary>Width and height of a profile photo; the browser makes it this size (<c>wwwroot/js/photo.js</c>).</summary>
    public const int PhotoSize = 256;

    /// <summary>Leaves room for the rest of the form under <see cref="Web.SecurityMiddleware.MaxFormBytes"/>.</summary>
    public const int MaxPhotoBytes = 48 * 1024;
    /// <summary>Failures in a row after which further attempts for the address are spaced out.</summary>
    public const int MaxFailures = 5;

    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);

    private const string Kind = "user";
    private const string NoiseKey = "sign_in_noise";
    private const int MaxUnknownAddresses = 10_000;

    // The same counting for addresses without a password account, so that they behave like the others. Written under the gate.
    private readonly ConcurrentDictionary<string, (int Failures, DateTimeOffset NotBefore)> _unknown = new(StringComparer.Ordinal);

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
            throw CentralException.Refused(ErrorCodes.BadRequest, "Errors.AccountExists");
        }

        db.Users.Add(user);
        audit.Append(db, actor, "created", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
        return Info(user);
    }

    /// <summary>Sets the language the person chose for the pages; null to follow the preferred language of the church.</summary>
    public async Task SetLanguageAsync(Guid id, string? language, CancellationToken cancellationToken = default)
    {
        string? code = language is null ? null : LanguageService.Check(language);
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User user = await FindAsync(db, id, cancellationToken);
        user.Language = code;
        await db.SaveChangesAsync(cancellationToken);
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
    /// Sets a new password, ends the delay after failures and ends the other sessions of the account. Not for an account that only signs in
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
            throw CentralException.Refused(ErrorCodes.BadRequest, "Errors.NoPassword");
        }

        user.PasswordHash = Hasher.HashPassword(user, password);
        user.FailedCount = 0;
        user.LockedUntil = null;
        audit.Append(db, actor, "password set", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Changes the password of the signed-in person after checking the current one. Wrong attempts count towards the delay.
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
            return PasswordChange.Throttled;
        }

        if (user.PasswordHash.Length == 0 || Hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
        {
            CountFailure(db, user, now);
            await db.SaveChangesAsync(cancellationToken);
            return PasswordChange.WrongPassword;
        }

        user.PasswordHash = Hasher.HashPassword(user, newPassword);
        user.FailedCount = 0;
        user.LockedUntil = null;
        audit.Append(db, user.Email, "password changed", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
        return PasswordChange.Changed;
    }

    /// <summary>The profile photo of an account (a JPEG) with its version, or null.</summary>
    public async Task<(byte[] Content, string Version)?> GetPhotoAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        var found = await db.UserPhotos.AsNoTracking().Where(p => p.UserId == id)
            .Join(db.Users, p => p.UserId, u => u.Id, (p, u) => new { p.Content, u.PhotoVersion }).FirstOrDefaultAsync(cancellationToken);
        return found?.PhotoVersion is null ? null : (found.Content, found.PhotoVersion);
    }

    /// <summary>
    /// Sets the profile photo of the signed-in person. Throws <see cref="CentralException"/> unless it is a JPEG of
    /// <see cref="PhotoSize"/> by <see cref="PhotoSize"/> and at most <see cref="MaxPhotoBytes"/>.
    /// </summary>
    public async Task SetOwnPhotoAsync(Guid id, byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var stream = new MemoryStream(content, writable: false);
        if (content.Length > MaxPhotoBytes || !content.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])
            || await ImageHeader.ReadSizeAsync(stream, cancellationToken) != (PhotoSize, PhotoSize))
        {
            throw new CentralException(ErrorCodes.BadRequest, "This is not a usable photo.");
        }

        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User user = await FindAsync(db, id, cancellationToken);
        user.PhotoVersion = Convert.ToHexStringLower(SHA256.HashData(content))[..16];
        if (await db.UserPhotos.FindAsync([id], cancellationToken) is { } photo)
        {
            photo.Content = content;
        }
        else
        {
            db.UserPhotos.Add(new UserPhoto { UserId = id, Content = content });
        }

        audit.Append(db, user.Email, "photo set", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Removes the profile photo of the signed-in person, when there is one.</summary>
    public async Task RemoveOwnPhotoAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User user = await FindAsync(db, id, cancellationToken);
        if (await db.UserPhotos.FindAsync([id], cancellationToken) is not { } photo)
        {
            return;
        }

        user.PhotoVersion = null;
        db.UserPhotos.Remove(photo);
        audit.Append(db, user.Email, "photo removed", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Checks address and password. After <see cref="MaxFailures"/> failures in a row an address is looked at only once per 1, 2,
    /// 4, ... seconds (at most <see cref="MaxDelay"/>); attempts in between are refused unseen and do not extend the wait.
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

        bool hasPassword = found is { PasswordHash.Length: > 0 };
        DateTimeOffset? notBefore = hasPassword ? found!.LockedUntil
            : _unknown.TryGetValue(address, out (int Failures, DateTimeOffset NotBefore) seen) ? seen.NotBefore : null;
        bool throttled = notBefore > time.GetUtcNow();

        // Hashing is slow on purpose and happens outside the write lock. Exactly one hash is checked in every case, the dummy one
        // for unknown addresses and refused attempts, so that the time taken does not tell them apart.
        PasswordVerificationResult result = Hasher.VerifyHashedPassword(
            found ?? new User(), hasPassword && !throttled ? found!.PasswordHash : DummyHash, password);
        if (throttled)
        {
            return new SignInOutcome(SignInStatus.Throttled);
        }

        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User? user = hasPassword ? await db.Users.FirstOrDefaultAsync(u => u.Id == found!.Id, cancellationToken) : null;
        DateTimeOffset now = time.GetUtcNow();
        if (user is null)
        {
            return await CountUnknownAsync(db, address, now, cancellationToken);
        }

        if (user.LockedUntil > now)
        {
            return new SignInOutcome(SignInStatus.Throttled);
        }

        // A password set between the check and here makes the check worthless.
        if (result == PasswordVerificationResult.Failed || user.PasswordHash != found!.PasswordHash)
        {
            CountFailure(db, user, now);
            await db.SaveChangesAsync(cancellationToken);
            return new SignInOutcome(SignInStatus.Failed);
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
    /// only its hash. With <c>Bootstrap:Recover</c> the Bootstrap account is made an enabled admin with that password even when there are others.
    /// </summary>
    public async Task BootstrapAsync(CancellationToken cancellationToken = default)
    {
        BootstrapOptions bootstrap = options.Value.Bootstrap;
        bool given = !string.IsNullOrWhiteSpace(bootstrap.AdminEmail) && !string.IsNullOrEmpty(bootstrap.AdminPassword);
        if (bootstrap.Recover)
        {
            if (!given)
            {
                throw new InvalidOperationException("Central:Bootstrap:Recover needs AdminEmail and AdminPassword.");
            }

            await BootstrapAdminAsync(bootstrap.AdminEmail!, bootstrap.AdminPassword!, recover: true, cancellationToken);
            LogRecovered(logger);
            return;
        }

        if (await HasAdminAsync(cancellationToken))
        {
            return;
        }

        if (given)
        {
            await BootstrapAdminAsync(bootstrap.AdminEmail!, bootstrap.AdminPassword!, recover: false, cancellationToken);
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
            throw CentralException.Refused(ErrorCodes.BadRequest, "Errors.AccountExists");
        }

        db.Users.Add(user);
        db.State.Remove(state);
        audit.Append(db, user.Email, "completed setup", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
        return Info(user);
    }

    // A bootstrap address that the identity provider brought in before there was an administrator is promoted.
    private async Task BootstrapAdminAsync(string email, string password, bool recover, CancellationToken cancellationToken)
    {
        User admin;
        try
        {
            admin = NewUser(email, "Administrator", password, UserRoles.Admin);
        }
        catch (CentralException ex)
        {
            throw new InvalidOperationException("Central:Bootstrap is not usable. " + ex.Message, ex);
        }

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
            existing.FailedCount = 0;
            existing.LockedUntil = null;
            existing.PasswordHash = Hasher.HashPassword(existing, password);
        }

        if (await db.State.FindAsync([DatabaseInitializer.SetupCodeKey], cancellationToken) is { } setupCode)
        {
            db.State.Remove(setupCode);
        }

        audit.Append(db, "server", recover ? "recovered" : "created", Kind, admin.Email);
        await db.SaveChangesAsync(cancellationToken);
    }

    private void CountFailure(CentralDbContext db, User user, DateTimeOffset now)
    {
        user.FailedCount = Math.Min(user.FailedCount + 1, 1000);
        if (user.FailedCount >= MaxFailures)
        {
            user.LockedUntil = now + DelayAfter(user.FailedCount);
        }

        if (user.FailedCount == MaxFailures)
        {
            audit.Append(db, user.Email, "sign-in slowed down", Kind, user.Email);
        }
    }

    // What CountFailure does for an account, without one: the same count and delay, and a write of the same order.
    private async Task<SignInOutcome> CountUnknownAsync(CentralDbContext db, string address, DateTimeOffset now, CancellationToken cancellationToken)
    {
        _unknown.TryGetValue(address, out (int Failures, DateTimeOffset NotBefore) seen);
        if (seen.NotBefore > now)
        {
            return new SignInOutcome(SignInStatus.Throttled);
        }

        if (_unknown.Count >= MaxUnknownAddresses)
        {
            _unknown.Clear();
        }

        if (address.Length <= 254)
        {
            int failures = Math.Min(seen.Failures + 1, 1000);
            _unknown[address] = (failures, failures >= MaxFailures ? now + DelayAfter(failures) : default);
        }

        string noise = Guid.NewGuid().ToString();
        if (await db.State.FindAsync([NoiseKey], cancellationToken) is { } row)
        {
            row.Value = noise;
        }
        else
        {
            db.State.Add(new ServerState { Key = NoiseKey, Value = noise });
        }

        await db.SaveChangesAsync(cancellationToken);
        return new SignInOutcome(SignInStatus.Failed);
    }

    private static TimeSpan DelayAfter(int failures)
    {
        var delay = TimeSpan.FromSeconds(1 << Math.Min(failures - MaxFailures, 5));
        return delay < MaxDelay ? delay : MaxDelay;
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
        return trimmed.Length is 0 or > 100 ? throw CentralException.Refused(ErrorCodes.BadRequest, "Errors.Name") : trimmed;
    }

    private static void CheckPassword(string? password)
    {
        if (password is null || password.Length < MinPasswordLength || password.Length > MaxPasswordLength)
        {
            throw CentralException.Refused(ErrorCodes.BadRequest, "Errors.PasswordLength", MinPasswordLength, MaxPasswordLength);
        }
    }

    private static void CheckRoles(UserRoles roles)
    {
        if ((roles & ~RolePermissions.AllRoles) != 0)
        {
            throw CentralException.Refused(ErrorCodes.BadRequest, "Errors.UnknownRole");
        }
    }

    private static async Task<User> FindAsync(CentralDbContext db, Guid id, CancellationToken cancellationToken) =>
        await db.Users.FirstOrDefaultAsync(u => u.Id == id, cancellationToken)
        ?? throw CentralException.Refused(ErrorCodes.NotFound, "Errors.NoAccount");

    // With an identity provider one administrator must keep a password: the way back in when the provider fails.
    private async Task KeepAnAdminAsync(CentralDbContext db, User user, CancellationToken cancellationToken)
    {
        if (user.Disabled || !user.Roles.HasFlag(UserRoles.Admin))
        {
            return;
        }

        IQueryable<User> others = db.Users.Where(u => u.Id != user.Id && (u.Roles & UserRoles.Admin) != 0 && !u.Disabled);
        if (!await others.AnyAsync(cancellationToken))
        {
            throw CentralException.Refused(ErrorCodes.BadRequest, "Errors.LastAdmin");
        }

        if (options.Value.Oidc.Enabled && user.PasswordHash.Length > 0 && !await others.AnyAsync(u => u.PasswordHash != "", cancellationToken))
        {
            throw CentralException.Refused(ErrorCodes.BadRequest, "Errors.LastAdminWithPassword");
        }
    }

    internal static UserInfo Info(User u) =>
        new(u.Id, u.Email, u.DisplayName, u.Roles, u.Disabled, u.CreatedAt, u.LastSignInAt, u.LockedUntil, Secrets.Sha256(u.PasswordHash)[..16],
            u.PasswordHash.Length > 0, u.ExternalIssuer is not null, u.EmailVerified, u.PhotoVersion, u.Language);

    private User NewUser(string email, string displayName, string password, UserRoles roles)
    {
        string address = NormalizeAddress(email) ?? throw CentralException.Refused(ErrorCodes.BadRequest, "Errors.Email");
        CheckPassword(password);
        CheckRoles(roles);
        var user = new User { Id = Guid.NewGuid(), Email = address, DisplayName = CheckName(displayName), Roles = roles, CreatedAt = time.GetUtcNow() };
        user.PasswordHash = Hasher.HashPassword(user, password);
        return user;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "There is no account yet. Open /setup in a browser and enter this one-time setup code: {Code}")]
    private static partial void LogSetupCode(ILogger logger, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Central:Bootstrap:Recover is on: the bootstrap account is an enabled administrator with the configured password. Remove the setting now.")]
    private static partial void LogRecovered(ILogger logger);
}
