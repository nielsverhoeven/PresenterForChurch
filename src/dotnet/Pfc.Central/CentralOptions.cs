// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Central;

/// <summary>The <c>Central</c> configuration section (design/08-central-server.md, Configuration).</summary>
public sealed class CentralOptions
{
    /// <summary>Name of the configuration section.</summary>
    public const string Section = "Central";

    /// <summary>Shown in the UI and to the application.</summary>
    public string ServerName { get; set; } = "Presenter for Church Central";

    /// <summary>Folder of the SQLite database, the blobs and the cookie keys.</summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>Database settings.</summary>
    public DatabaseOptions Database { get; set; } = new();

    /// <summary>First admin account.</summary>
    public BootstrapOptions Bootstrap { get; set; } = new();

    /// <summary>Largest file in megabytes.</summary>
    public int MaxBlobMegabytes { get; set; } = 200;

    /// <summary>Behind a reverse proxy or on Azure.</summary>
    public bool TrustForwardedHeaders { get; set; }

    /// <summary>Only for a trusted test network.</summary>
    public bool AllowInsecureHttp { get; set; }

    /// <summary><see cref="MaxBlobMegabytes"/> in bytes.</summary>
    public long MaxBlobBytes => MaxBlobMegabytes * 1024L * 1024L;
}

/// <summary>Database settings.</summary>
public sealed class DatabaseOptions
{
    /// <summary><c>sqlite</c> or <c>postgres</c>.</summary>
    public string Provider { get; set; } = "sqlite";

    /// <summary>Required for <c>postgres</c>; for <c>sqlite</c> it overrides the file in the data directory.</summary>
    public string? ConnectionString { get; set; }
}

/// <summary>First admin account.</summary>
public sealed class BootstrapOptions
{
    /// <summary>E-mail address.</summary>
    public string? AdminEmail { get; set; }

    /// <summary>Password (at least 12 characters).</summary>
    public string? AdminPassword { get; set; }
}
