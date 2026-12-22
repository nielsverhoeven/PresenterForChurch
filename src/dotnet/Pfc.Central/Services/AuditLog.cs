// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.EntityFrameworkCore;
using Pfc.Central.Persistence;

namespace Pfc.Central.Services;

/// <summary>One line of the audit trail.</summary>
public sealed record AuditRecord(long Id, DateTimeOffset At, string Actor, string Action, string? Kind, string? ItemName);

/// <summary>The audit trail: actor, action and item name. Never content, tokens, codes or passwords.</summary>
public sealed class AuditLog(IDbContextFactory<CentralDbContext> contexts, WriteGate gate, TimeProvider time)
{
    /// <summary>Adds a line.</summary>
    public async Task AddAsync(string actor, string action, string? kind = null, string? itemName = null, CancellationToken cancellationToken = default)
    {
        using IDisposable held = await gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        Append(db, actor, action, kind, itemName);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Newest first. <paramref name="page"/> starts at 0.</summary>
    public async Task<PagedList<AuditRecord>> ListAsync(int page = 0, int pageSize = 50, CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        int total = await db.Audit.CountAsync(cancellationToken);
        List<AuditRecord> rows = await db.Audit.AsNoTracking()
            .OrderByDescending(a => a.At).ThenByDescending(a => a.Id)
            .Skip(Math.Max(0, page) * Math.Max(1, pageSize)).Take(Math.Max(1, pageSize))
            .Select(a => new AuditRecord(a.Id, a.At, a.Actor, a.Action, a.Kind, a.ItemName))
            .ToListAsync(cancellationToken);
        return new PagedList<AuditRecord>(rows, total);
    }

    /// <summary>Adds a line to a unit of work of the caller, who holds the write gate and saves.</summary>
    internal void Append(CentralDbContext db, string actor, string action, string? kind = null, string? itemName = null) =>
        db.Audit.Add(new AuditEntry { At = time.GetUtcNow(), Actor = actor, Action = action, Kind = kind, ItemName = itemName });
}
