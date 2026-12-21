// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Diagnostics.CodeAnalysis;

namespace Pfc.Contracts;

/// <summary>
/// Content of the pairing QR code: <c>pfc://pair?host=H&amp;port=P&amp;spki=BASE64URL&amp;code=123456[&amp;name=N]</c>.
/// The SPKI hash comes from the QR, so no proof is needed when scanning; the code is still sent to <c>complete</c>.
/// </summary>
public sealed record PairingQr(string Host, int Port, string SpkiHash, string Code, string? Name = null)
{
    public const string Scheme = "pfc";
    public const string Authority = "pair";

    /// <summary>Formats the URI; the SPKI hash is written as unpadded base64url.</summary>
    public string Format()
    {
        PairingProof.TryDecode(SpkiHash, out byte[] hash);
        string spki = PairingProof.ToBase64Url(hash);
        string host = Host.Contains(':', StringComparison.Ordinal) && !Host.StartsWith('[') ? "[" + Host + "]" : Host;
        string uri = string.Create(CultureInfo.InvariantCulture,
            $"{Scheme}://{Authority}?host={Uri.EscapeDataString(host)}&port={Port}&spki={spki}&code={Code}");
        return Name is null ? uri : uri + "&name=" + Uri.EscapeDataString(Name);
    }

    /// <summary>Parses and validates a pairing URI.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out PairingQr? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text)
            || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out Uri? uri)
            || !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, Authority, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Dictionary<string, string> q = ParseQuery(uri.Query);
        if (!q.TryGetValue("host", out string? host) || string.IsNullOrWhiteSpace(host)
            || !q.TryGetValue("port", out string? portText)
            || !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < 1 or > 65535
            || !q.TryGetValue("spki", out string? spki)
            || !PairingProof.TryDecode(spki, out byte[] hash) || hash.Length != PairingProof.SpkiHashLength
            || !q.TryGetValue("code", out string? code) || !PairingProof.IsValidCode(code))
        {
            return false;
        }

        host = host.Trim().Trim('[', ']');
        if (host.Length == 0 || host.Length > 255 || Uri.CheckHostName(host) == UriHostNameType.Unknown
            || host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '\\' or '@' or '?' or '#'))
        {
            return false;
        }

        q.TryGetValue("name", out string? name);
        result = new PairingQr(host, port, Convert.ToBase64String(hash), code, name);
        return true;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            result[pair[..eq]] = Uri.UnescapeDataString(pair[(eq + 1)..]);
        }

        return result;
    }
}
