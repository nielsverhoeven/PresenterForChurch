// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Pfc.Central.Contracts;

namespace Pfc.Central.Mcp;

/// <summary>A setting is missing or wrong; the message says which and what to do.</summary>
internal sealed class SettingsException(string message) : Exception(message);

/// <summary>The settings, from environment variables (docs/mcp-server.md).</summary>
/// <param name="CentralUrl">Address of the PfC Central server.</param>
/// <param name="ApiKey">API key this server works with; null = every client sends its own (HTTP only).</param>
/// <param name="ReadOnly">Offers only the tools that read.</param>
/// <param name="OAuth">Sign-in of the clients with an identity provider (HTTP only).</param>
internal sealed record McpSettings(Uri CentralUrl, string? ApiKey, bool ReadOnly, McpOAuth? OAuth)
{
    public const string UrlVariable = "PFC_CENTRAL_URL";
    public const string KeyVariable = "PFC_CENTRAL_API_KEY";
    public const string AllowHttpVariable = "PFC_CENTRAL_ALLOW_HTTP";
    public const string ReadOnlyVariable = "PFC_MCP_READ_ONLY";
    public const string AuthorityVariable = "PFC_MCP_OAUTH_AUTHORITY";
    public const string AudienceVariable = "PFC_MCP_OAUTH_AUDIENCE";
    public const string PublicUrlVariable = "PFC_MCP_PUBLIC_URL";

    /// <summary>Reads and checks the settings; <paramref name="http"/> = started with <c>--http</c>.</summary>
    public static McpSettings Read(IConfiguration configuration, bool http)
    {
        string Text(string name) => configuration[name]?.Trim() ?? string.Empty;
        bool Flag(string name) => Text(name).ToUpperInvariant() switch
        {
            "" or "0" or "FALSE" or "NO" => false,
            "1" or "TRUE" or "YES" => true,
            _ => throw new SettingsException($"{name} is true or false."),
        };

        Uri central = Address(UrlVariable, Text(UrlVariable), "the address of your PfC Central server, for example https://library.example.org", Flag(AllowHttpVariable));
        string? key = Text(KeyVariable) is { Length: > 0 } k ? k : null;
        if (key is not null && !key.StartsWith(LibraryApi.KeyPrefix, StringComparison.Ordinal))
        {
            throw new SettingsException($"{KeyVariable} is not an API key: a key starts with {LibraryApi.KeyPrefix}. Make one in PfC Central under API keys.");
        }

        McpOAuth? oauth = null;
        if (Text(AuthorityVariable).Length > 0 || Text(AudienceVariable).Length > 0)
        {
            if (Text(AuthorityVariable).Length == 0 || Text(AudienceVariable).Length == 0 || Text(PublicUrlVariable).Length == 0)
            {
                throw new SettingsException($"Signing in with an identity provider needs {AuthorityVariable}, {AudienceVariable} and {PublicUrlVariable} together.");
            }

            oauth = new McpOAuth(
                Address(AuthorityVariable, Text(AuthorityVariable), "the issuer address of the identity provider", allowHttp: false),
                Text(AuthorityVariable),
                Text(AudienceVariable),
                Address(PublicUrlVariable, Text(PublicUrlVariable), "the address clients use for this server, for example https://mcp.example.org/mcp", allowHttp: false));
        }

        if (!http && key is null)
        {
            throw new SettingsException($"Set {KeyVariable} to an API key. Make one in PfC Central under API keys.");
        }

        if (!http && oauth is not null)
        {
            throw new SettingsException($"{AuthorityVariable} only works with --http.");
        }

        // Without this check everybody who can reach the port could use the key.
        if (http && key is not null && oauth is null)
        {
            throw new SettingsException(
                $"With --http every client sends its own API key, so leave {KeyVariable} out. A key of the server itself needs a sign-in in front of it: set {AuthorityVariable}, {AudienceVariable} and {PublicUrlVariable}.");
        }

        if (http && oauth is not null && key is null)
        {
            throw new SettingsException($"With {AuthorityVariable} the clients do not send an API key, so set {KeyVariable} to the key this server works with.");
        }

        return new McpSettings(central, key, Flag(ReadOnlyVariable), oauth);
    }

    private static Uri Address(string name, string value, string what, bool allowHttp)
    {
        if (value.Length == 0)
        {
            throw new SettingsException($"Set {name} to {what}.");
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? address) || address.Scheme is not ("https" or "http")
            || address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0)
        {
            throw new SettingsException($"{name} is not a web address. It is {what}.");
        }

        bool local = address.IsLoopback || (IPAddress.TryParse(address.Host, out IPAddress? ip) && IPAddress.IsLoopback(ip));
        if (address.Scheme == "http" && !local && !allowHttp)
        {
            throw new SettingsException(name == UrlVariable
                ? $"{name} starts with http://, which sends the API key unprotected. Use https://, or set {AllowHttpVariable}=true for a private network such as the one between two containers."
                : $"{name} has to start with https://.");
        }

        return address;
    }
}

/// <summary>Sign-in with an identity provider.</summary>
/// <param name="Authority">Issuer.</param>
/// <param name="Issuer">The issuer exactly as it was written; an end slash counts.</param>
/// <param name="Audience">The audience a token must have.</param>
/// <param name="PublicUrl">Address of the MCP endpoint for clients.</param>
internal sealed record McpOAuth(Uri Authority, string Issuer, string Audience, Uri PublicUrl);
