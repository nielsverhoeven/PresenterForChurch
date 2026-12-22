// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;

namespace Pfc.Domain;

/// <summary>
/// How many lyric lines each output shows at a time. Per output: null = the number of the theme, 0 = the whole section,
/// otherwise the largest number of lines. The song itself is stored whole, section by section; this only divides it.
/// </summary>
/// <param name="Audience">The audience screen and its NDI source.</param>
/// <param name="Stream">The stream output.</param>
/// <param name="Stage">The stage output.</param>
public sealed record SongLines(int? Audience = null, int? Stream = null, int? Stage = null)
{
    /// <summary>The largest number that can be chosen.</summary>
    public const int Largest = 12;

    /// <summary>Every output follows the theme.</summary>
    public static SongLines FollowTheme { get; } = new();

    /// <summary>Reads a stored value: a number from 0 to <see cref="Largest"/>; anything else means "as the theme".</summary>
    public static int? Parse(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n <= Largest ? n : null;

    /// <summary>The stored form of a value; empty for "as the theme".</summary>
    public static string Format(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
}

/// <summary>What one output shows during a slide.</summary>
/// <param name="Text">The text; lines separated by '\n'.</param>
/// <param name="StepsLeft">How many clicks after this one still show the same text on this output.</param>
public sealed record OutputView(string Text, int StepsLeft = 0)
{
    /// <summary>The line of the section after the last one shown (0-based).</summary>
    public int EndLine { get; init; }

    /// <summary>Number of this text among the texts of the song on this output, from 1.</summary>
    public int Number { get; init; }

    /// <summary>Number of texts of the song on this output.</summary>
    public int Count { get; init; }
}

/// <summary>What the outputs show during a slide.</summary>
public sealed record SlideOutputs(OutputView Audience, OutputView Stream, OutputView Stage);

/// <summary>Where the text of a song slide comes from.</summary>
/// <param name="SectionIndex">Position of the section in the arrangement (0-based, repeats counted).</param>
/// <param name="FirstLine">First line within the section (0-based).</param>
/// <param name="LineCount">Number of lines.</param>
public sealed record SlideSource(int SectionIndex, int FirstLine, int LineCount)
{
    /// <summary>The line after the last one (0-based).</summary>
    public int EndLine => FirstLine + LineCount;
}

/// <summary>
/// Divides one section over the outputs. The smallest number of lines makes the steps (one click each, evenly filled). An
/// output that shows more gets as many whole steps as fit in its number, so its text changes only on a click and no line is
/// ever shown half: with 4 lines on the stage and 2 on the stream, every second click changes the stage. When the numbers do
/// not fit in each other (3 and 2) the larger one shows fewer lines than allowed rather than splitting a step.
/// </summary>
public readonly record struct SongDivision
{
    private int AudienceSteps { get; init; }

    private int StreamSteps { get; init; }

    private int StageSteps { get; init; }

    /// <summary>Number of clicks in the section.</summary>
    public int Steps { get; private init; }

    /// <summary>Lines per click (the last one can have fewer).</summary>
    public int StepLines { get; private init; }

    /// <summary>Divides a section.</summary>
    /// <param name="lineCount">Lines in the section (at least 1).</param>
    /// <param name="limits">The number of lines per output.</param>
    /// <param name="themeLines">The number of the theme; 0 or less = no limit.</param>
    public static SongDivision Of(int lineCount, SongLines limits, int themeLines)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentOutOfRangeException.ThrowIfLessThan(lineCount, 1);
        int Limit(int? own) => (own ?? themeLines) is > 0 and int n ? Math.Min(n, lineCount) : lineCount;
        int audience = Limit(limits.Audience);
        int stream = Limit(limits.Stream);
        int stage = Limit(limits.Stage);
        int smallest = Math.Min(audience, Math.Min(stream, stage));
        int steps = CeilDiv(lineCount, smallest);
        int size = CeilDiv(lineCount, steps);

        // Whole steps per block, spread evenly: no block of one step next to a block of three. A whole section is one block.
        int PerBlock(int limit) => limit >= lineCount ? steps : CeilDiv(steps, CeilDiv(steps, limit / size));
        return new SongDivision
        {
            Steps = steps,
            StepLines = size,
            AudienceSteps = PerBlock(audience),
            StreamSteps = PerBlock(stream),
            StageSteps = PerBlock(stage),
        };
    }

    /// <summary>What the outputs show at a step; null when they all show just the step.</summary>
    public SlideOutputs? ViewsOf(int step, IReadOnlyList<string> lines)
    {
        if (AudienceSteps == 1 && StreamSteps == 1 && StageSteps == 1)
        {
            return null;
        }

        return new SlideOutputs(View(step, AudienceSteps, lines), View(step, StreamSteps, lines), View(step, StageSteps, lines));
    }

    private OutputView View(int step, int perBlock, IReadOnlyList<string> lines)
    {
        int first = step / perBlock * perBlock;
        int last = Math.Min(first + perBlock, Steps) - 1;
        return new OutputView(string.Join('\n', lines.Skip(first * StepLines).Take(perBlock * StepLines)), last - step)
        {
            EndLine = Math.Min((last + 1) * StepLines, lines.Count),
        };
    }

    private static int CeilDiv(int a, int b) => (a + b - 1) / b;
}
