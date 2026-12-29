// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>
/// The preferred language of the church, and which language a visitor sees: the own choice on the account, else the preferred
/// language. Before signing in the choice made in this browser takes the place of the account.
/// </summary>
public sealed class LanguageService(IDbContextFactory<CentralDbContext> contexts, WriteGate gate, AuditLog audit, UserService users)
{
    /// <summary>The cookie with the choice made in this browser; only used by the pages before signing in.</summary>
    public const string CookieName = "pfc_language";

    private volatile string? _preferred;

    /// <summary>The preferred language of the church (English until an administrator chooses one).</summary>
    public async Task<string> GetPreferredAsync(CancellationToken cancellationToken = default)
    {
        if (_preferred is { } known)
        {
            return known;
        }

        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        string? stored = (await db.State.AsNoTracking().FirstOrDefaultAsync(s => s.Key == DatabaseInitializer.LanguageKey, cancellationToken))?.Value;
        string preferred = UiLanguages.Normalize(stored);

        // Not over a choice that was stored in the meantime.
        return Interlocked.CompareExchange(ref _preferred, preferred, null) ?? preferred;
    }

    /// <summary>Sets the preferred language. Throws <see cref="CentralException"/> for a language that does not exist here.</summary>
    public async Task SetPreferredAsync(string language, string actor, CancellationToken cancellationToken = default)
    {
        string code = Check(language);
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        ServerState? state = await db.State.FindAsync([DatabaseInitializer.LanguageKey], cancellationToken);
        if (state?.Value == code)
        {
            return;
        }

        if (state is null)
        {
            db.State.Add(new ServerState { Key = DatabaseInitializer.LanguageKey, Value = code });
        }
        else
        {
            state.Value = code;
        }

        audit.Append(db, actor, "updated", "settings", code);
        await db.SaveChangesAsync(cancellationToken);
        _preferred = code;
    }

    /// <summary>The language for this request.</summary>
    public async Task<string> ForAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? own = context.User.Identity?.IsAuthenticated == true
            ? Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out Guid id)
                ? (await users.GetAsync(id, context.RequestAborted))?.Language
                : null
            : context.Request.Cookies[CookieName];
        return IsKnown(own) ? own! : await GetPreferredAsync(context.RequestAborted);
    }

    public static bool IsKnown(string? language) => UiLanguages.All.Any(l => l.Code == language);

    /// <summary>The code itself; throws for anything that is not a language of the interface.</summary>
    internal static string Check(string? language) =>
        IsKnown(language) ? language! : throw CentralException.Refused(ErrorCodes.BadRequest, "Errors.Language");
}
