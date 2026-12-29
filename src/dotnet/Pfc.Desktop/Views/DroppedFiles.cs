// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace Pfc.Desktop.Views;

/// <summary>Files that are dragged in from outside the application (Explorer, Finder, a mail program).</summary>
internal static class DroppedFiles
{
    /// <summary>True when the drag holds files. Sets the cursor: a copy when it does, otherwise not allowed.</summary>
    public static bool Accept(DragEventArgs e)
    {
        bool files = e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = files ? e.DragEffects & DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        return files;
    }

    /// <summary>
    /// The paths of the dropped files, by name: the order in which a file manager hands over a selection depends on the file
    /// that was grabbed. A file without a path on this computer is given by its name, so that it is reported as unusable.
    /// </summary>
    public static IReadOnlyList<string> Paths(DragEventArgs e) =>
        [.. (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath() ?? f.Name).OrderBy(Path.GetFileName, NaturalOrder!)];

    /// <summary>Names with numbers in the order people expect: 2 before 10.</summary>
    private static StringComparer NaturalOrder { get; } =
        StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CompareOptions.NumericOrdering | System.Globalization.CompareOptions.IgnoreCase);
}
