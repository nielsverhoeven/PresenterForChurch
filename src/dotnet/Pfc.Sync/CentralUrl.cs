// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics.CodeAnalysis;

namespace Pfc.Sync;

/// <summary>The rules for a server address: HTTPS, or plain HTTP to this computer only.</summary>
public static class CentralUrl
{
    /// <summary>
    /// Checks and normalises an address typed by a person. Without a scheme <c>https://</c> is assumed; the result has exactly one
    /// trailing slash, so that relative paths can be appended.
    /// </summary>
    public static bool TryNormalize(string? text, [NotNullWhen(true)] out Uri? url)
    {
        url = null;
        string t = text?.Trim() ?? string.Empty;
        if (t.Length == 0)
        {
            return false;
        }

        if (!t.Contains("://", StringComparison.Ordinal))
        {
            t = "https://" + t;
        }

        if (!Uri.TryCreate(t, UriKind.Absolute, out Uri? u) || u.Host.Length == 0 || u.UserInfo.Length > 0 || u.Query.Length > 0 || u.Fragment.Length > 0)
        {
            return false;
        }

        if (u.Scheme != Uri.UriSchemeHttps && !(u.Scheme == Uri.UriSchemeHttp && u.IsLoopback))
        {
            return false;
        }

        url = new Uri(u.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");
        return true;
    }
}
