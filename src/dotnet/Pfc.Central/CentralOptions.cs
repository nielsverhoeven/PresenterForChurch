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

    /// <summary>Sign-in through an identity provider (OpenID Connect).</summary>
    public OidcOptions Oidc { get; set; } = new();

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

    /// <summary>Locked out: make the account above an enabled admin with that password at every start. Remove after use.</summary>
    public bool Recover { get; set; }
}

/// <summary>The <c>Central:Oidc</c> section: sign-in of people through any OpenID Connect provider.</summary>
public sealed class OidcOptions
{
    /// <summary>Name of the configuration section.</summary>
    public const string Section = CentralOptions.Section + ":Oidc";

    public bool Enabled { get; set; }

    /// <summary>Text of the button on the sign-in page.</summary>
    public string DisplayName { get; set; } = "Single sign-on";

    /// <summary>Issuer address; its <c>/.well-known/openid-configuration</c> is read.</summary>
    public string Authority { get; set; } = string.Empty;

    public string ClientId { get; set; } = string.Empty;

    /// <summary>From configuration or environment only; empty for a public client.</summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Separated by spaces.</summary>
    public string Scopes { get; set; } = "openid profile email";

    public string CallbackPath { get; set; } = "/signin-oidc";

    public string SignedOutCallbackPath { get; set; } = "/signout-callback-oidc";

    /// <summary>Claim that carries groups or app roles.</summary>
    public string RoleClaim { get; set; } = "groups";

    /// <summary>Claim value to role name (or names separated by commas). Values match without regard to case.</summary>
    public Dictionary<string, string> RoleMap { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Roles of a person for whom <see cref="RoleMap"/> gives none.</summary>
    public IList<string> DefaultRoles { get; } = [];

    /// <summary>Replace the roles at every sign-in. Not set means yes when <see cref="RoleMap"/> has entries.</summary>
    public bool? SyncRolesOnSignIn { get; set; }

    /// <summary>False hides the password form (see <see cref="BreakGlassLocalAdmin"/>).</summary>
    public bool AllowLocalSignIn { get; set; } = true;

    /// <summary>With <see cref="AllowLocalSignIn"/> false, administrators can still use a password at <c>/login?local=1</c>.</summary>
    public bool BreakGlassLocalAdmin { get; set; } = true;

    /// <summary>Refuse a sign-in when the provider says the e-mail address is not verified, and link accounts only by a verified one.</summary>
    public bool RequireVerifiedEmail { get; set; } = true;

    /// <summary>Roles follow the provider. Without a <see cref="RoleMap"/> they are managed on the Users page.</summary>
    public bool SyncsRoles => RoleMap.Count > 0 && (SyncRolesOnSignIn ?? true);

    /// <summary>Password sign-in is shown to everyone.</summary>
    public bool LocalSignInOpen => !Enabled || AllowLocalSignIn;
}
