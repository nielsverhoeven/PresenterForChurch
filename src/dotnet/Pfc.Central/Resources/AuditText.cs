// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Services;

namespace Pfc.Central.Resources;

/// <summary>A line of the audit trail for people. The trail itself stores fixed English words, whoever wrote it.</summary>
public static class AuditText
{
    /// <summary>"created song" in the language of the reader. A word without a translation is shown as it is stored.</summary>
    public static string What(AuditRecord row, UiText text)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(text);
        string action = Known(text, "Admin.Action." + row.Action.Replace(' ', '_').Replace(':', '_'), row.Action);
        return row.Kind is null ? action : text["Admin.ActionOnKind", action, Known(text, "Admin.Kind." + row.Kind, row.Kind)];
    }

    private static string Known(UiText text, string key, string stored) => text[key] is var found && found != key ? found : stored;
}
