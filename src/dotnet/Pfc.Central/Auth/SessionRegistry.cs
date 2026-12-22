// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Security.Claims;

namespace Pfc.Central.Auth;

/// <summary>
/// Whether a sign-in is over: past its absolute end, or signed out. An open Blazor circuit holds its principal without any
/// request, so the cookie alone ends nothing there.
/// </summary>
public sealed class SessionRegistry(TimeProvider time)
{
    // In memory, which is enough for the one instance this server runs as; an entry lives until the session would end anyway.
    // After a restart it is empty: the circuits are gone then and the browser has deleted the cookie at sign-out.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _revoked = new(StringComparer.Ordinal);

    /// <summary>Ends this sign-in everywhere: every tab that shares the cookie.</summary>
    public void Revoke(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        DateTimeOffset now = time.GetUtcNow();
        foreach (KeyValuePair<string, DateTimeOffset> old in _revoked.Where(r => r.Value <= now))
        {
            _revoked.TryRemove(old);
        }

        if (principal.FindFirstValue(CentralClaims.SessionId) is { } id && Until(principal) is { } until && until > now)
        {
            _revoked[id] = until;
        }
    }

    /// <summary>True for a signed-out or expired sign-in, and for one without these claims.</summary>
    public bool IsOver(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.FindFirstValue(CentralClaims.SessionId) is not { } id || _revoked.ContainsKey(id)
            || Until(principal) is not { } until || time.GetUtcNow() >= until;
    }

    private static DateTimeOffset? Until(ClaimsPrincipal principal) =>
        long.TryParse(principal.FindFirstValue(CentralClaims.ValidUntil), out long seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
}
