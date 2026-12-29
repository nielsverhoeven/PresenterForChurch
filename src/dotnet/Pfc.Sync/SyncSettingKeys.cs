// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Sync;

/// <summary>Keys of the sync entries in the library settings.</summary>
public static class SyncSettingKeys
{
#pragma warning disable CS1591 // the names say it
    public const string ServerUrl = "sync.server_url";
    public const string ServerId = "sync.server_id";
    public const string ServerName = "sync.server_name";
    public const string DeviceId = "sync.device_id";
    public const string Token = "sync.token";
    public const string Cursor = "sync.cursor";
    public const string CanWrite = "sync.can_write";
    public const string OnStart = "sync.on_start";
    public const string Push = "sync.push";
    public const string LastResult = "sync.last_result";
    public const string LastAt = "sync.last_at";

    /// <summary>The preferred language of the church, as the server gave it at the last sync.</summary>
    public const string Language = "sync.language";
    public const string AppVersion = "sync.app_version";
    public const string ObsoleteFiles = "sync.obsolete_files";
#pragma warning restore CS1591
}
