// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Desktop.Resources;
using Pfc.Domain;
using Pfc.Domain.ThemeEditing;

namespace Pfc.Desktop.ViewModels;

/// <summary>The names of what themes consist of, and slides with invented text for their pictures, in the language of the user.</summary>
public static class ThemeSamples
{
    /// <summary>The names of the kinds of themes.</summary>
    public static string KindName(ThemeKind kind) => Loc.Get("Edit.Theme.Kind." + kind);

    /// <summary>The name of what a block shows.</summary>
    public static string ContentName(ThemeBlockContent content) => Loc.Get("Edit.Theme.Block." + content);

    /// <summary>A sample slide for a theme.</summary>
    /// <param name="theme">The theme.</param>
    /// <param name="titleSlide">A title slide instead of a slide with text.</param>
    /// <param name="longText">More text, to see whether it still fits.</param>
    public static Slide For(Theme theme, bool titleSlide = false, bool longText = false) => ThemeSample.For(
        theme,
        new ThemeSampleTexts
        {
            Title = Loc.Get("Edit.Theme.Sample.Title"),
            Subtitle = Loc.Get("Edit.Theme.Sample.Subtitle"),
            Text = Loc.Get("Themes.Sample"),
            Footer = Loc.Get("Themes.SampleFooter"),
            Reference = Loc.Get("Edit.Theme.Sample.Reference"),
            Translation = Loc.Get("Edit.Theme.Sample.Translation"),
            VerseA = Loc.Get("Edit.Theme.Sample.VerseA"),
            VerseB = Loc.Get("Edit.Theme.Sample.VerseB"),
            Author = Loc.Get("Edit.Theme.Sample.Author"),
            Copyright = Loc.Get("Edit.Theme.Sample.Copyright"),
        },
        titleSlide, longText);
}
