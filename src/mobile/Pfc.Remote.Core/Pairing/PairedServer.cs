// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>The result of pairing: everything needed to connect again. Contains a secret, so it is kept in the secure store only.</summary>
/// <param name="Name">Display name of the PfC instance.</param>
/// <param name="Host">Host or address.</param>
/// <param name="Port">TCP port.</param>
/// <param name="SpkiHash">Pinned SPKI hash (base64).</param>
/// <param name="Token">Bearer token of this device.</param>
/// <param name="DeviceId">Id of this device at the server.</param>
/// <param name="Role">Role granted by the operator (<see cref="Roles"/>).</param>
public sealed record PairedServer(string Name, string Host, int Port, string SpkiHash, string Token, string DeviceId, string Role)
{
    /// <summary>The WSS endpoint.</summary>
    [JsonIgnore]
    public Uri WebSocketUri => new UriBuilder("wss", Host, Port, ApiPaths.WebSocket).Uri;

    /// <summary>Base address of the HTTPS API.</summary>
    [JsonIgnore]
    public Uri BaseUri => new UriBuilder("https", Host, Port).Uri;

    /// <summary>Address as shown to the user.</summary>
    [JsonIgnore]
    public string Address => string.Create(CultureInfo.InvariantCulture, $"{Host}:{Port}");

    /// <summary>JSON for the secure store.</summary>
    public string Serialize() => JsonSerializer.Serialize(this, RemoteJsonContext.Default.PairedServer);

    /// <summary>Parses the stored JSON; false when it is missing or damaged.</summary>
    public static bool TryDeserialize(string? json, out PairedServer? server)
    {
        server = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            server = JsonSerializer.Deserialize(json, RemoteJsonContext.Default.PairedServer);
        }
        catch (JsonException)
        {
            return false;
        }

        return server is { Host.Length: > 0, Token.Length: > 0, SpkiHash.Length: > 0 } && server.Port is > 0 and <= 65535;
    }

    // The token must never reach a log through ToString().
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(CultureInfo.InvariantCulture, $"Name = {Name}, Address = {Address}, Role = {Role}");
        return true;
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PairedServer))]
internal sealed partial class RemoteJsonContext : JsonSerializerContext;

/// <summary>Parses the address field ("host", "host:port", "[::1]:port", with an optional scheme).</summary>
public static class ServerAddress
{
    /// <summary>Port used when the user types only a host.</summary>
    public const int DefaultPort = 47800;

    /// <summary>Parses <paramref name="text"/>; false when it is not a usable host (and port).</summary>
    public static bool TryParse(string? text, out string host, out int port)
    {
        host = string.Empty;
        port = DefaultPort;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string s = text.Trim();
        foreach (string scheme in (ReadOnlySpan<string>)["https://", "wss://", "pfc://"])
        {
            if (s.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                s = s[scheme.Length..];
                break;
            }
        }

        int slash = s.IndexOf('/', StringComparison.Ordinal);
        if (slash >= 0)
        {
            s = s[..slash];
        }

        if (s.Length == 0 || s.Any(char.IsWhiteSpace))
        {
            return false;
        }

        string portText = string.Empty;
        if (s.StartsWith('['))
        {
            int close = s.IndexOf(']', StringComparison.Ordinal);
            if (close < 0)
            {
                return false;
            }

            host = s[1..close];
            string rest = s[(close + 1)..];
            if (rest.Length > 0)
            {
                if (rest[0] != ':')
                {
                    return false;
                }

                portText = rest[1..];
            }
        }
        else if (s.Count(c => c == ':') == 1)
        {
            int colon = s.IndexOf(':', StringComparison.Ordinal);
            host = s[..colon];
            portText = s[(colon + 1)..];
        }
        else
        {
            host = s; // a name, an IPv4 address, or a bare IPv6 address
        }

        if (host.Length == 0 || host.Length > 255 || Uri.CheckHostName(host) == UriHostNameType.Unknown
            || host.Any(c => c is '/' or '\\' or '@' or '?' or '#' or '[' or ']' || char.IsControl(c)))
        {
            return false;
        }

        if (portText.Length > 0
            && (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535))
        {
            return false;
        }

        if (portText.Length == 0)
        {
            port = DefaultPort;
        }

        return true;
    }
}
