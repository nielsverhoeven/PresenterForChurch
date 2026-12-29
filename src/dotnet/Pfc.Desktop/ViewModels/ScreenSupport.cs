// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Desktop.Resources;
using Pfc.Domain;

namespace Pfc.Desktop.ViewModels;

/// <summary>A secondary screen that can ask its window to close.</summary>
public interface IScreenViewModel
{
    /// <summary>Raised when the screen wants its window closed.</summary>
    event Action? CloseRequested;
}

/// <summary>A value with a localised display name, for combo boxes.</summary>
public sealed record Choice<T>(T Value, string Name)
{
    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>Option lists shared by the forms.</summary>
public static class Options
{
    /// <summary>Section kinds with their names.</summary>
    public static IReadOnlyList<Choice<SectionKind>> SectionKinds() =>
    [
        new(SectionKind.Verse, Loc.Get("Section.Verse")),
        new(SectionKind.Chorus, Loc.Get("Section.Chorus")),
        new(SectionKind.Bridge, Loc.Get("Section.Bridge")),
        new(SectionKind.PreChorus, Loc.Get("Section.PreChorus")),
        new(SectionKind.Ending, Loc.Get("Section.Ending")),
        new(SectionKind.Intro, Loc.Get("Section.Intro")),
        new(SectionKind.Other, Loc.Get("Section.Other")),
    ];

    /// <summary>Horizontal alignments.</summary>
    public static IReadOnlyList<Choice<TextAlignment>> Alignments() =>
    [
        new(TextAlignment.Left, Loc.Get("Align.Left")),
        new(TextAlignment.Center, Loc.Get("Align.Center")),
        new(TextAlignment.Right, Loc.Get("Align.Right")),
    ];

    /// <summary>Vertical alignments.</summary>
    public static IReadOnlyList<Choice<VerticalAlignment>> VerticalAlignments() =>
    [
        new(VerticalAlignment.Top, Loc.Get("Align.Top")),
        new(VerticalAlignment.Middle, Loc.Get("Align.Middle")),
        new(VerticalAlignment.Bottom, Loc.Get("Align.Bottom")),
    ];

    /// <summary>Transitions.</summary>
    public static IReadOnlyList<Choice<string>> Transitions() =>
    [
        new("cut", Loc.Get("Transition.Cut")),
        new("fade", Loc.Get("Transition.Fade")),
    ];

    /// <summary>How many lyric lines an output shows at a time (<see cref="SongLines"/>).</summary>
    public static IReadOnlyList<Choice<int?>> SongLineCounts() =>
    [
        new(null, Loc.Get("Settings.SongLines.Theme")),
        new(1, Loc.Get("Settings.SongLines.One")),
        .. Enumerable.Range(2, SongLines.Largest - 1).Select(n => new Choice<int?>(n, Loc.Format("Settings.SongLines.Count", n))),
        new(0, Loc.Get("Settings.SongLines.Section")),
    ];

    /// <summary>Languages (names are always written in their own language).</summary>
    public static IReadOnlyList<Choice<string>> Languages() =>
        [new Choice<string>(string.Empty, Loc.Get("Settings.Language.Preferred")), .. UiLanguages.All.Select(l => new Choice<string>(l.Code, l.NativeName))];

    /// <summary>"1 slide" or "6 slides".</summary>
    public static string SlideCount(int count) => count == 1 ? Loc.Get("Service.SlideCountOne") : Loc.Format("Service.SlideCount", count);

    /// <summary>The translated reason why an item has no slides (see <see cref="ServiceProblems"/>), or null.</summary>
    public static string? ProblemText(string? problem) => problem switch
    {
        ServiceProblems.SongNotFound => Loc.Get("Problem.SongNotFound"),
        ServiceProblems.PassageNotAvailable => Loc.Get("Problem.PassageNotAvailable"),
        _ => problem,
    };

    /// <summary>Grid sizes.</summary>
    public static IReadOnlyList<Choice<string>> GridSizes() => [new("S", "S"), new("M", "M"), new("L", "L")];
}
