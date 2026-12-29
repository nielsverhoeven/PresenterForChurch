// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Central.Persistence;

/// <summary>The roles of an account; an account has any combination. What each may do: <c>Auth/RolePermissions</c>.</summary>
[Flags]
public enum UserRoles
{
    /// <summary>No access yet.</summary>
    None = 0,

    /// <summary>Reads the library and the services.</summary>
    Viewer = 1,

    /// <summary>Changes songs, themes, Bibles and media.</summary>
    LibraryEditor = 2,

    /// <summary>Creates and changes services.</summary>
    ServicePlanner = 4,

    /// <summary>Everything, including accounts, devices and the audit trail.</summary>
    Admin = 8,
}

/// <summary>A managed item: its current state, or its tombstone.</summary>
public sealed class LibraryItem
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string SearchText { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;
    public string? BlobHash { get; set; }
    public long Revision { get; set; }
    public bool Deleted { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
}

/// <summary>A stored file.</summary>
public sealed class BlobRecord
{
    public string Hash { get; set; } = string.Empty;
    public long Size { get; set; }
    public string ContentType { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>An account of a person.</summary>
public sealed class User
{
    public Guid Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>Empty for an account that only signs in through the identity provider.</summary>
    public string PasswordHash { get; set; } = string.Empty;

    public UserRoles Roles { get; set; }

    /// <summary>Issuer of the identity provider this account is linked to; null for a local account.</summary>
    public string? ExternalIssuer { get; set; }

    /// <summary>The <c>sub</c> claim at <see cref="ExternalIssuer"/>.</summary>
    public string? ExternalSubject { get; set; }

    /// <summary>Whether the identity provider vouched for <see cref="Email"/>; null for an account it never signed in to.</summary>
    public bool? EmailVerified { get; set; }

    /// <summary>The language this person chose; null to follow the preferred language of the church.</summary>
    public string? Language { get; set; }

    /// <summary>Changes with every new profile photo; null without one. The picture itself is in <see cref="UserPhoto"/>.</summary>
    public string? PhotoVersion { get; set; }

    public bool Disabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastSignInAt { get; set; }
    public int FailedCount { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
}

/// <summary>The profile photo of an account, apart from <see cref="User"/> because accounts are read at every request.</summary>
public sealed class UserPhoto
{
    public Guid UserId { get; set; }

    /// <summary>A small square JPEG.</summary>
    public byte[] Content { get; set; } = [];
}

/// <summary>An enrolled application.</summary>
public sealed class Device
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public bool CanWrite { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? AppVersion { get; set; }
}

/// <summary>A single-use enrolment code (hash only).</summary>
public sealed class EnrolmentCode
{
    public Guid Id { get; set; }
    public string CodeHash { get; set; } = string.Empty;
    public bool CanWrite { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>A key with which a program uses the library API for a person (hash only). It never allows more than the person's roles.</summary>
public sealed class ApiKey
{
    public string Id { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string KeyHash { get; set; } = string.Empty;

    /// <summary>The first characters, to tell keys apart in the list.</summary>
    public string Start { get; set; } = string.Empty;

    public bool CanWrite { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
}

/// <summary>Who did what, when. Never content.</summary>
public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public string Actor { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? Kind { get; set; }
    public string? ItemName { get; set; }
}

/// <summary>A key and value of the server itself: server id, revision counter, schema version.</summary>
public sealed class ServerState
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}
