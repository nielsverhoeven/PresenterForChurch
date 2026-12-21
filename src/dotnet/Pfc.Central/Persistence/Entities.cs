// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Central.Persistence;

/// <summary>What a person may do. Higher values include the lower ones.</summary>
public enum UserRole
{
    /// <summary>Reads.</summary>
    Viewer,

    /// <summary>Also changes songs, themes, Bibles, media and services.</summary>
    Editor,

    /// <summary>Also manages users and devices.</summary>
    Admin,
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
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public bool Disabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastSignInAt { get; set; }
    public int FailedCount { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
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
