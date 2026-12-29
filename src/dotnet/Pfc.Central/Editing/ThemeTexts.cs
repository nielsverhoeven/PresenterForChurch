// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Domain;
using Pfc.Domain.ThemeEditing;

namespace Pfc.Central.Editing;

/// <summary>
/// The texts of the theme pages, in one place. The names of kinds, blocks and templates are the same as in the desktop application
/// (<c>Pfc.Desktop/Resources/Areas/Edit.resx</c>, keys <c>Edit.Theme.*</c>).
/// </summary>
public static class ThemeTexts
{
    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        ["Themes.Title"] = "Themes",
        ["Themes.New"] = "New theme",
        ["Themes.Edit"] = "Edit theme",
        ["Themes.All"] = "All themes",
        ["Themes.Search"] = "Search themes by name",
        ["Themes.None"] = "There are no themes yet.",
        ["Themes.NoMatch"] = "No theme matches the search.",
        ["Themes.Missing"] = "This theme does not exist (any more).",
        ["Themes.Loading"] = "Loading…",
        ["Themes.PreviewOf"] = "Preview of the theme {0}",
        ["Themes.Choose"] = "Choose what the theme is for and a layout to start from. You can change everything afterwards.",
        ["Themes.CopyName"] = "{0} (copy)",
        ["Themes.Duplicate"] = "Duplicate",
        ["Themes.DuplicateNamed"] = "Duplicate {0}",
        ["Themes.Save"] = "Save",
        ["Themes.Delete"] = "Delete",
        ["Themes.DeleteTitle"] = "Delete this theme?",
        ["Themes.DeleteText"] = "\"{0}\" is removed for the whole church.",
        ["Themes.Deleted"] = "The theme is deleted.",
        ["Themes.NotDeleted"] = "Not deleted: this theme was changed by someone else. Reload it first.",
        ["Themes.Saved"] = "Saved.",
        ["Themes.NothingChanged"] = "Nothing had changed.",
        ["Themes.ChangedElsewhere"] = "This theme was changed by someone else while you had it open.",
        ["Themes.Reload"] = "Reload",
        ["Themes.Conflict"] = "Not saved: this theme was changed by someone else after you opened it.",
        ["Themes.ReloadTheirs"] = "Reload their version",
        ["Themes.OverwriteMine"] = "Overwrite with mine",
        ["Themes.NameMissing"] = "Give the theme a name.",
        ["Themes.ColorInvalid"] = "{0} is not a valid colour (use #RRGGBB).",
        ["Themes.Name"] = "Name",

        ["Themes.Kind.General"] = "General",
        ["Themes.Kind.Song"] = "Songs",
        ["Themes.Kind.Bible"] = "Bible texts",
        ["Themes.Kind.Presentation"] = "Presentations",

        ["Themes.Template.SongCentred"] = "Lyrics in the centre",
        ["Themes.Template.SongTitled"] = "Title above the lyrics",
        ["Themes.Template.SongLowerBand"] = "Lyrics in a band below",
        ["Themes.Template.BibleReferenceBelow"] = "Bible text, reference below",
        ["Themes.Template.BibleReferenceAbove"] = "Bible text, reference above",
        ["Themes.Template.BibleCard"] = "Bible text on a panel",
        ["Themes.Template.PresentationTitleText"] = "Title and text",
        ["Themes.Template.PresentationPanel"] = "Title on a coloured panel",
        ["Themes.Template.General"] = "One text block",

        ["Themes.Block.Text"] = "Text",
        ["Themes.Block.Title"] = "Title",
        ["Themes.Block.Subtitle"] = "Subtitle",
        ["Themes.Block.Authors"] = "Authors",
        ["Themes.Block.Copyright"] = "Copyright",
        ["Themes.Block.Footer"] = "Footer (authors and copyright)",
        ["Themes.Block.Reference"] = "Bible reference",
        ["Themes.Block.Translation"] = "Bible translation",
        ["Themes.Block.SlideNumber"] = "Slide number",
        ["Themes.Block.FixedText"] = "Own text",
        ["Themes.Block.Shape"] = "Colour box",
        ["Themes.Block.Picture"] = "Picture",

        ["Themes.Sample.Title"] = "Title of the slide",
        ["Themes.Sample.Subtitle"] = "A line below the title",
        ["Themes.Sample.Text"] = "First line of the text\nand a second line",
        ["Themes.Sample.Footer"] = "Title of the slide | Name of the author",
        ["Themes.Sample.Reference"] = "Book 1:2-3",
        ["Themes.Sample.Translation"] = "Translation",
        ["Themes.Sample.VerseA"] = "This is the text of the first verse, so that you see how it wraps.",
        ["Themes.Sample.VerseB"] = "And this is the second verse.",
        ["Themes.Sample.Author"] = "Name of the author",
        ["Themes.Sample.Copyright"] = "© Name of the publisher",

        ["Themes.Canvas"] = "Slide with the blocks of this theme",
        ["Themes.CanvasHint"] = "Drag a block or one of its handles. Shift: straight, or in proportion. Alt: no guides. Arrow keys: one pixel, with Shift ten.",
        ["Themes.PreviewNote"] = "The slide is an approximation: it uses the fonts of this browser. The computer that shows the slides needs the font as well.",
        ["Themes.Blocks"] = "Blocks",
        ["Themes.BlocksNote"] = "The first one is in front.",
        ["Themes.AddBlock"] = "Add block…",
        ["Themes.NewText"] = "Your text",
        ["Themes.Undo"] = "Undo (Ctrl+Z)",
        ["Themes.Redo"] = "Redo (Ctrl+Y)",
        ["Themes.Layout"] = "Layout",
        ["Themes.Layout.Content"] = "Content",
        ["Themes.Layout.Title"] = "Title slide",
        ["Themes.LongSample"] = "Long text",
        ["Themes.Show"] = "Show {0}",
        ["Themes.Hide"] = "Hide {0}",
        ["Themes.Lock"] = "Lock {0} in its place",
        ["Themes.Unlock"] = "Unlock {0}",
        ["Themes.Forward"] = "Bring forward",
        ["Themes.Backward"] = "Send backward",
        ["Themes.DuplicateBlock"] = "Duplicate block (Ctrl+D)",
        ["Themes.DeleteBlock"] = "Delete block (Delete)",

        ["Themes.BlockPage"] = "Block",
        ["Themes.ThemePage"] = "Theme",
        ["Themes.NoBlock"] = "Click a block on the slide or in the list to change it.",
        ["Themes.OwnText"] = "Text of this block",
        ["Themes.PictureLabel"] = "Picture (from Media)",
        ["Themes.PictureNone"] = "None",
        ["Themes.PictureGone"] = "(a picture that was deleted)",
        ["Themes.PictureDeleted"] = "The picture of this block was deleted. Choose another one or none.",
        ["Themes.BackgroundDeleted"] = "The background picture of this theme was deleted. Choose another one or none.",
        ["Themes.FitLabel"] = "Fit",
        ["Themes.Fit.Contain"] = "Fit inside the block",
        ["Themes.Fit.Cover"] = "Fill the block",
        ["Themes.Fit.Stretch"] = "Stretch",
        ["Themes.PlaceSection"] = "Place and size",
        ["Themes.PlaceNote"] = "pixels on 1920 × 1080",
        ["Themes.X"] = "X",
        ["Themes.Y"] = "Y",
        ["Themes.Width"] = "Width",
        ["Themes.Height"] = "Height",
        ["Themes.Place.Left"] = "Align left",
        ["Themes.Place.Center"] = "Centre horizontally",
        ["Themes.Place.Right"] = "Align right",
        ["Themes.Place.Top"] = "Align to the top",
        ["Themes.Place.Middle"] = "Centre vertically",
        ["Themes.Place.Bottom"] = "Align to the bottom",
        ["Themes.Place.Fill"] = "Fill the slide",
        ["Themes.TextSection"] = "Text",
        ["Themes.Font"] = "Font",
        ["Themes.Size"] = "Size",
        ["Themes.Color.Text"] = "Text colour",
        ["Themes.Bold"] = "Bold",
        ["Themes.Italic"] = "Italic",
        ["Themes.Uppercase"] = "Capitals",
        ["Themes.Alignment"] = "Alignment",
        ["Themes.Alignment.Left"] = "Left",
        ["Themes.Alignment.Center"] = "Centre",
        ["Themes.Alignment.Right"] = "Right",
        ["Themes.Vertical"] = "Vertical",
        ["Themes.Vertical.Top"] = "Top",
        ["Themes.Vertical.Middle"] = "Middle",
        ["Themes.Vertical.Bottom"] = "Bottom",
        ["Themes.Shrink"] = "Make long text smaller so that it fits",
        ["Themes.LineSpacing"] = "Line spacing",
        ["Themes.Padding"] = "Inner margin",
        ["Themes.Shadow"] = "Shadow",
        ["Themes.ShadowDistance"] = "Shadow distance",
        ["Themes.ShadowBlur"] = "Shadow blur",
        ["Themes.Color.Shadow"] = "Shadow colour",
        ["Themes.OutlineWidth"] = "Outline width",
        ["Themes.Color.Outline"] = "Outline colour",
        ["Themes.BoxSection"] = "Box",
        ["Themes.Fill"] = "Fill the block with a colour",
        ["Themes.Color.Fill"] = "Fill colour",
        ["Themes.BorderWidth"] = "Border",
        ["Themes.Color.Border"] = "Border colour",
        ["Themes.Corner"] = "Corners",
        ["Themes.Opacity"] = "Opacity (%)",
        ["Themes.AudienceOnly"] = "Only on the audience screen, not on the stream",
        ["Themes.ColorPicker"] = "{0}: choose",

        ["Themes.KindLabel"] = "Made for",
        ["Themes.KindNote"] = "This decides which blocks you can add and where the theme is offered.",
        ["Themes.BackgroundSection"] = "Background",
        ["Themes.Color.Background"] = "Background colour",
        ["Themes.BackgroundPicture"] = "Background picture (from Media)",
        ["Themes.SlidesSection"] = "Slides",
        ["Themes.MaxLines"] = "Lines per slide (0 = no limit)",
        ["Themes.VerseNumbers"] = "Show verse numbers",
        ["Themes.VerseLines"] = "Start each verse on a new line",
        ["Themes.TitleLayout"] = "Own layout for title slides",
        ["Themes.TitleNote"] = "A title slide is a slide with only a title. Start a line with # for the title and the next with ## for the subtitle.",
    };

    /// <summary>The invented texts of the sample slides.</summary>
    public static ThemeSampleTexts Sample { get; } = new()
    {
        Title = Get("Themes.Sample.Title"),
        Subtitle = Get("Themes.Sample.Subtitle"),
        Text = Get("Themes.Sample.Text"),
        Footer = Get("Themes.Sample.Footer"),
        Reference = Get("Themes.Sample.Reference"),
        Translation = Get("Themes.Sample.Translation"),
        VerseA = Get("Themes.Sample.VerseA"),
        VerseB = Get("Themes.Sample.VerseB"),
        Author = Get("Themes.Sample.Author"),
        Copyright = Get("Themes.Sample.Copyright"),
    };

    public static string Get(string key) => English[key];

    public static string Format(string key, params object?[] arguments) => string.Format(CultureInfo.CurrentCulture, English[key], arguments);

    public static string Kind(ThemeKind kind) => Get("Themes.Kind." + kind);

    public static string Template(string key) => Get("Themes.Template." + key);

    public static string Content(ThemeBlockContent content) => Get("Themes.Block." + content);

    public static string Color(ThemeColor color) => Get("Themes.Color." + color);

    /// <summary>The name of a block in the list: a block with a text of its own goes by that text.</summary>
    public static string Block(ThemeBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return block.Content == ThemeBlockContent.FixedText && !string.IsNullOrWhiteSpace(block.FixedText)
            ? block.FixedText.ReplaceLineEndings(" ").Trim()
            : Content(block.Content);
    }
}
