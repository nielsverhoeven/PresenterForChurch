// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;

namespace Pfc.Sync.Cli;

/// <summary>
/// Prints progress as it is reported (on the caller's thread, so lines never come after the report): every hundredth item and
/// the total of each stage.
/// </summary>
internal sealed class ProgressPrinter(TextWriter output) : IProgress<SyncProgress>
{
    private const int Every = 100;
    private SyncProgress? _last;

    public void Report(SyncProgress value)
    {
        if (_last is { } last && last.Stage != value.Stage)
        {
            Finish();
        }

        _last = value;
        if (value.ItemsDone % Every == 0)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{value.Stage}: {value.ItemsDone} items..."));
        }
    }

    /// <summary>Prints the total of the stage that is open.</summary>
    public void Finish()
    {
        if (_last is { } last)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{last.Stage}: {last.ItemsDone} items done"));
            _last = null;
        }
    }
}
