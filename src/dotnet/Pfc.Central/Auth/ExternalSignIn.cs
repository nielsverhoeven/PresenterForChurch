// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Pfc.Central.Persistence;
using Pfc.Central.Services;

namespace Pfc.Central.Auth;

/// <summary>What became of a sign-in that the identity provider accepted.</summary>
public enum ExternalSignInStatus
{
    Success,

    /// <summary>No issuer or <c>sub</c> claim.</summary>
    NoSubject,

    /// <summary>A new person without a usable <c>email</c> claim.</summary>
    NoEmail,

    /// <summary>The provider says the address is not verified.</summary>
    EmailNotVerified,

    Disabled,

    /// <summary>The address belongs to an account that may not be linked to this person.</summary>
    Conflict,
}

/// <summary>Result of <see cref="ExternalSignIn.ResolveAsync"/>; <see cref="User"/> only on success.</summary>
public sealed record ExternalSignInResult(ExternalSignInStatus Status, UserInfo? User = null);

/// <summary>Turns the claims of the identity provider into an account and its roles.</summary>
public sealed partial class ExternalSignIn(
    IDbContextFactory<CentralDbContext> contexts, WriteGate gate, AuditLog audit, TimeProvider time, ILogger<ExternalSignIn> logger)
{
    private const string Kind = "user";

    /// <summary>
    /// Finds the account by issuer and <c>sub</c>, else links the one with the same verified address, else creates one; applies
    /// the roles. The claims and the issuer must come from a validated token.
    /// </summary>
    public async Task<ExternalSignInResult> ResolveAsync(
        IEnumerable<Claim> claims, string issuer, OidcOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentNullException.ThrowIfNull(options);
        List<Claim> all = [.. claims];
        string? First(string type) => all.FirstOrDefault(c => c.Type == type && !string.IsNullOrWhiteSpace(c.Value))?.Value;

        string? subject = First("sub");
        if (string.IsNullOrEmpty(issuer) || subject is null)
        {
            return new ExternalSignInResult(ExternalSignInStatus.NoSubject);
        }

        // Both the ID token and the user information may carry the claim: one "false" is enough.
        List<string> verifiedClaims = [.. all.Where(c => c.Type == "email_verified").Select(c => c.Value)];
        bool refused = verifiedClaims.Any(v => string.Equals(v, "false", StringComparison.OrdinalIgnoreCase));
        bool verified = !refused && verifiedClaims.Any(v => string.Equals(v, "true", StringComparison.OrdinalIgnoreCase));
        if (refused && options.RequireVerifiedEmail)
        {
            return new ExternalSignInResult(ExternalSignInStatus.EmailNotVerified);
        }

        UserRoles mapped = MapRoles(all.Where(c => c.Type == options.RoleClaim).Select(c => c.Value), options);
        UserRoles granted = mapped != UserRoles.None ? mapped : Defaults(options);
        string? address = UserService.NormalizeAddress(First("email"));

        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        User? user = await db.Users.FirstOrDefaultAsync(u => u.ExternalIssuer == issuer && u.ExternalSubject == subject, cancellationToken);
        bool created = false;
        if (user is null)
        {
            if (address is null)
            {
                return new ExternalSignInResult(ExternalSignInStatus.NoEmail);
            }

            user = await db.Users.FirstOrDefaultAsync(u => u.Email == address, cancellationToken);
            if (user is not null)
            {
                // Another subject of the same provider is another person; another issuer means the provider was replaced.
                if (user.ExternalIssuer == issuer || (!verified && options.RequireVerifiedEmail))
                {
                    LogNotLinked(logger, user.Id);
                    return new ExternalSignInResult(ExternalSignInStatus.Conflict);
                }

                if (user.Disabled)
                {
                    return new ExternalSignInResult(ExternalSignInStatus.Disabled);
                }

                user.ExternalIssuer = issuer;
                user.ExternalSubject = subject;
                user.EmailVerified = verified;
                audit.Append(db, user.Email, "linked to the identity provider", Kind, user.Email);
            }
            else
            {
                created = true;
                user = new User
                {
                    Id = Guid.NewGuid(),
                    Email = address,
                    DisplayName = Name(First("name") ?? First("preferred_username"), address),
                    Roles = granted,
                    ExternalIssuer = issuer,
                    ExternalSubject = subject,
                    EmailVerified = verified,
                    CreatedAt = time.GetUtcNow(),
                };
                db.Users.Add(user);
                audit.Append(db, user.Email, "created by sign-in", Kind, user.Email);
            }
        }

        if (user.Disabled)
        {
            return new ExternalSignInResult(ExternalSignInStatus.Disabled);
        }

        // A later sign-in may bring the verification; an account from before the column gets its value here.
        user.EmailVerified = (verified && user.Email == address) || (user.EmailVerified ?? false);

        if (!created && options.SyncsRoles && user.Roles != granted)
        {
            // The last administrator keeps the role; with an identity provider so does the last one with a password.
            bool needsPassword = options.Enabled && user.PasswordHash.Length > 0;
            if (user.Roles.HasFlag(UserRoles.Admin) && !granted.HasFlag(UserRoles.Admin)
                && !await db.Users.AnyAsync(
                    u => u.Id != user.Id && (u.Roles & UserRoles.Admin) != 0 && !u.Disabled && (!needsPassword || u.PasswordHash != ""),
                    cancellationToken))
            {
                granted |= UserRoles.Admin;
                LogKeptLastAdmin(logger, user.Id);
                audit.Append(db, user.Email, "warning: kept the last administrator role", Kind, user.Email);
            }

            if (user.Roles != granted)
            {
                user.Roles = granted;
                audit.Append(db, user.Email, "roles set by the identity provider", Kind, user.Email);
            }
        }

        // With an administrator there is nothing left for the setup code to do.
        if (user.Roles.HasFlag(UserRoles.Admin)
            && await db.State.FindAsync([DatabaseInitializer.SetupCodeKey], cancellationToken) is { } setupCode)
        {
            db.State.Remove(setupCode);
        }

        user.LastSignInAt = time.GetUtcNow();
        audit.Append(db, user.Email, "signed in", Kind, user.Email);
        await db.SaveChangesAsync(cancellationToken);
        return new ExternalSignInResult(ExternalSignInStatus.Success, UserService.Info(user));
    }

    /// <summary>The roles the claim values give according to <see cref="OidcOptions.RoleMap"/>.</summary>
    public static UserRoles MapRoles(IEnumerable<string> values, OidcOptions options)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(options);
        UserRoles roles = UserRoles.None;
        foreach (string value in values)
        {
            if (options.RoleMap.TryGetValue(value, out string? names) && RolePermissions.TryParse(names, out UserRoles mapped))
            {
                roles |= mapped;
            }
        }

        return roles;
    }

    private static UserRoles Defaults(OidcOptions options) => options.DefaultRoles.Aggregate(
        UserRoles.None, (roles, name) => RolePermissions.TryParse(name, out UserRoles parsed) ? roles | parsed : roles);

    private static string Name(string? claimed, string address)
    {
        string name = new string([.. (claimed ?? string.Empty).Where(c => !char.IsControl(c))]).Trim();
        name = name.Length == 0 ? address : name;
        return name.Length > 100 ? name[..100] : name;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in through the identity provider was not linked to account {Id}: the address is not verified or belongs to another subject.")]
    private static partial void LogNotLinked(ILogger logger, Guid id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The identity provider gives account {Id} no administrator role, but it is the last one: the role is kept.")]
    private static partial void LogKeptLastAdmin(ILogger logger, Guid id);
}
