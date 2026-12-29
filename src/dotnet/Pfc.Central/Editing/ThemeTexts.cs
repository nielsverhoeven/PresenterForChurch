// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Resources;
using Pfc.Domain;
using Pfc.Domain.ThemeEditing;

namespace Pfc.Central.Editing;

/// <summary>
/// The names of the parts of a theme, from <c>Resources/Themes.resx</c>. The names of kinds, blocks and templates are the same as in
/// the desktop application (<c>Pfc.Desktop/Resources/Areas/Edit.resx</c>, keys <c>Edit.Theme.*</c>).
/// </summary>
public static class ThemeTexts
{
    extension(UiText text)
    {
        public string Kind(ThemeKind kind) => text["Themes.Kind." + kind];

        public string Template(string key) => text["Themes.Template." + key];

        public string Content(ThemeBlockContent content) => text["Themes.Block." + content];

        public string Color(ThemeColor color) => text["Themes.Color." + color];

        /// <summary>The name of a block in the list: a block with a text of its own goes by that text.</summary>
        public string Block(ThemeBlock block)
        {
            ArgumentNullException.ThrowIfNull(block);
            return block.Content == ThemeBlockContent.FixedText && !string.IsNullOrWhiteSpace(block.FixedText)
                ? block.FixedText.ReplaceLineEndings(" ").Trim()
                : text.Content(block.Content);
        }

        /// <summary>The invented texts of the sample slides.</summary>
        public ThemeSampleTexts SampleTexts() => new()
        {
            Title = text["Themes.Sample.Title"],
            Subtitle = text["Themes.Sample.Subtitle"],
            Text = text["Themes.Sample.Text"],
            Footer = text["Themes.Sample.Footer"],
            Reference = text["Themes.Sample.Reference"],
            Translation = text["Themes.Sample.Translation"],
            VerseA = text["Themes.Sample.VerseA"],
            VerseB = text["Themes.Sample.VerseB"],
            Author = text["Themes.Sample.Author"],
            Copyright = text["Themes.Sample.Copyright"],
        };
    }
}
