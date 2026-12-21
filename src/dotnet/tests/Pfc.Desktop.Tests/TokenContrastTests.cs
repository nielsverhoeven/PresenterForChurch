// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Pfc.Desktop.Tests;

/// <summary>
/// The design tokens of <c>design/07-ui-refresh.md</c>: the values of the plan are the values in <c>Styles/Tokens.axaml</c>,
/// every pair of text and background that the interface uses reaches its contrast (WCAG 2.x formula), and no view, style or
/// control carries a colour of its own.
/// </summary>
public partial class TokenContrastTests
{
    private static readonly Dictionary<string, string> Colours = ReadTokens();

    private static string DesktopDir()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Pfc.Desktop", "Pfc.Desktop.csproj")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return Path.Combine(dir ?? throw new InvalidOperationException("src/dotnet not found"), "Pfc.Desktop");
    }

    private static Dictionary<string, string> ReadTokens()
    {
        XNamespace av = "https://github.com/avaloniaui";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XDocument doc = XDocument.Load(Path.Combine(DesktopDir(), "Styles", "Tokens.axaml"));
        return doc.Descendants(av + "Color").ToDictionary(e => e.Attribute(x + "Key")!.Value, e => e.Value.Trim());
    }

    private static double Luminance(string hex)
    {
        Assert.True(hex.Length == 7 && hex[0] == '#', "An opaque #RRGGBB colour is expected: " + hex);
        static double Channel(string h, int at)
        {
            double c = int.Parse(h.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(hex, 1)) + (0.7152 * Channel(hex, 3)) + (0.0722 * Channel(hex, 5));
    }

    private static double Contrast(string foreground, string background)
    {
        double a = Luminance(Colours[foreground]);
        double b = Luminance(Colours[background]);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    [Theory]
    [InlineData("Bg0", "#161718")]
    [InlineData("Bg1", "#232527")]
    [InlineData("Bg2", "#2E3134")]
    [InlineData("Bg3", "#3A3E42")]
    [InlineData("Bg4", "#4A4F54")]
    [InlineData("Line", "#121314")]
    [InlineData("LineSoft", "#4A4F54")]
    [InlineData("TextStrong", "#F4F5F6")]
    [InlineData("TextNormal", "#DADDE0")]
    [InlineData("TextMuted", "#B4B9BE")]
    [InlineData("Accent", "#1F6FD1")]
    [InlineData("AccentText", "#8DBDFF")]
    [InlineData("LiveRed", "#FF5A5F")]
    [InlineData("LiveFill", "#A3262C")]
    [InlineData("Ok", "#4CC46A")]
    [InlineData("Warn", "#F0A03C")]
    [InlineData("Bad", "#FF8A8D")]
    [InlineData("SectionVerse", "#2C6CB0")]
    [InlineData("SectionChorus", "#1C7A60")]
    [InlineData("SectionBridge", "#7A4FC0")]
    [InlineData("SectionPreChorus", "#9A4A8C")]
    [InlineData("SectionIntroEnding", "#756A1C")]
    [InlineData("SectionOther", "#5C636B")]
    public void A_token_has_the_value_of_the_design(string token, string value) => Assert.Equal(value, Colours[token]);

    /// <summary>Text on the three depths of grey and on the bars: AA for normal text (4.5 : 1).</summary>
    [Theory]
    [InlineData("TextStrong")]
    [InlineData("TextNormal")]
    [InlineData("TextMuted")]
    [InlineData("AccentText")]
    [InlineData("Ok")]
    [InlineData("Warn")]
    [InlineData("Bad")]
    public void Text_and_status_colours_reach_AA_on_every_panel_colour(string foreground)
    {
        foreach (string background in new[] { "Bg0", "Bg1", "Bg2", "Bg3" })
        {
            double ratio = Contrast(foreground, background);
            Assert.True(ratio >= 4.5, $"{foreground} on {background}: {ratio:F2}");
        }
    }

    /// <summary>The ratios the design states for text on the tool bar colour (it gives them to one decimal).</summary>
    [Theory]
    [InlineData("TextStrong", 9.9)]
    [InlineData("TextNormal", 7.9)]
    [InlineData("TextMuted", 5.4)]
    public void Text_on_the_tool_bar_has_the_contrast_of_the_design(string foreground, double stated) =>
        Assert.True(Math.Round(Contrast(foreground, "Bg3"), 1) >= stated, $"{foreground} on Bg3: {Contrast(foreground, "Bg3"):F2}");

    /// <summary>On buttons and hover (Bg4) only strong and normal text are used; muted and coloured text are not.</summary>
    [Theory]
    [InlineData("TextStrong")]
    [InlineData("TextNormal")]
    public void Strong_and_normal_text_reach_AA_on_buttons(string foreground) =>
        Assert.True(Contrast(foreground, "Bg4") >= 4.5, $"{foreground} on Bg4: {Contrast(foreground, "Bg4"):F2}");

    /// <summary>White text on the coloured fills: selection, primary button, an output state that is on, the banners.</summary>
    [Theory]
    [InlineData("Accent", 4.5)]
    [InlineData("AccentHover", 4.5)]
    [InlineData("LiveFill", 4.5)]
    [InlineData("BadSurface", 4.5)]
    [InlineData("WarnSurface", 4.5)]
    [InlineData("SectionVerse", 5.2)]
    [InlineData("SectionChorus", 5.2)]
    [InlineData("SectionBridge", 5.2)]
    [InlineData("SectionPreChorus", 5.2)]
    [InlineData("SectionIntroEnding", 5.2)]
    [InlineData("SectionOther", 5.2)]
    public void White_text_reaches_its_contrast_on_a_coloured_fill(string background, double minimum) =>
        Assert.True(Contrast("TextOnColor", background) >= minimum, $"TextOnColor on {background}: {Contrast("TextOnColor", background):F2}");

    /// <summary>Strong text on the banners, and the danger colour on the dark button it sits on.</summary>
    [Theory]
    [InlineData("TextStrong", "BadSurface")]
    [InlineData("TextStrong", "WarnSurface")]
    [InlineData("TextMuted", "Bg0")]
    [InlineData("Bad", "Bg1")]
    [InlineData("Bad", "Bg0")]
    [InlineData("Ink", "Paper")]
    public void Other_text_pairs_reach_AA(string foreground, string background) =>
        Assert.True(Contrast(foreground, background) >= 4.5, $"{foreground} on {background}: {Contrast(foreground, background):F2}");

    /// <summary>The live ring and dot are graphics, not text: 3 : 1 against every surface they are drawn on (WCAG 1.4.11).</summary>
    [Theory]
    [InlineData("LiveRed")]
    [InlineData("AccentText")]
    [InlineData("Warn")]
    [InlineData("Ok")]
    [InlineData("Bad")]
    [InlineData("Idle")]
    public void Rings_and_dots_reach_3_to_1_on_every_panel_colour(string colour)
    {
        foreach (string background in new[] { "Bg0", "Bg1", "Bg2", "Bg3" })
        {
            Assert.True(Contrast(colour, background) >= 3.0, $"{colour} on {background}: {Contrast(colour, background):F2}");
        }
    }

    /// <summary>
    /// On a selected (blue) row nothing coloured or muted is drawn: icons, muted text and the warning mark turn white, and the
    /// red live dot gets a white ring, because red, orange and grey on the blue do not reach their contrast.
    /// </summary>
    [Fact]
    public void On_the_selection_colour_marks_are_white()
    {
        Assert.True(Contrast("LiveRed", "Accent") < 3.0 && Contrast("Warn", "Accent") < 4.5 && Contrast("TextMuted", "Accent") < 4.5, "The reason for the rule below no longer holds");
        Assert.True(Contrast("TextOnColor", "Accent") >= 4.5);
        string styles = File.ReadAllText(Path.Combine(DesktopDir(), "Styles", "Controls.axaml"));
        foreach (string selector in new[] { "ListBoxItem:selected TextBlock.muted", "ListBoxItem:selected c|Icon", "ListBoxItem:selected TextBlock.warn", "ListBoxItem:selected Ellipse.live" })
        {
            Assert.Contains($"<Style Selector=\"{selector}\">", styles, StringComparison.Ordinal);
        }

        // A colour set on the element itself would win from those styles: inside a list row, marks get their colour from a class.
        string sources = File.ReadAllText(Path.Combine(DesktopDir(), "Views", "Sources", "SourcesView.axaml"));
        Assert.DoesNotContain("Foreground=\"{StaticResource TextMutedBrush}\"", sources, StringComparison.Ordinal);
        Assert.DoesNotContain("Foreground=\"{StaticResource WarnBrush}\"", sources, StringComparison.Ordinal);
        Assert.DoesNotContain("Fill=\"{StaticResource LiveRedBrush}\"", sources, StringComparison.Ordinal);
    }

    /// <summary>The standard controls use the same one blue as the rest of the interface.</summary>
    [Fact]
    public void The_accent_of_the_standard_controls_is_the_accent_token()
    {
        Assert.Equal(Colours["Accent"], Colours["SystemAccentColor"]);
        Assert.Equal(Colours["AccentHover"], Colours["SystemAccentColorDark1"]);
        Assert.Equal(Colours["AccentText"], Colours["SystemAccentColorLight2"]);
    }

    /// <summary>The three depths differ visibly and in the order of the design: work area darkest, bars lightest.</summary>
    [Fact]
    public void The_greys_go_from_dark_to_light()
    {
        string[] order = ["Line", "Bg0", "Bg1", "Bg2", "Bg3", "Bg4"];
        for (int i = 1; i < order.Length; i++)
        {
            Assert.True(Luminance(Colours[order[i]]) > Luminance(Colours[order[i - 1]]), order[i] + " must be lighter than " + order[i - 1]);
        }
    }

    /// <summary>Accept of UX0: no literal colours left in views. Styles and controls are held to the same rule; only Tokens.axaml defines colours.</summary>
    [Fact]
    public void No_view_style_or_control_has_a_colour_of_its_own()
    {
        var offenders = new List<string>();
        string root = DesktopDir();
        foreach (string file in Directory.EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "Tokens.axaml" || file.Contains("/obj/", StringComparison.Ordinal) || file.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            string text = File.ReadAllText(file);
            foreach (Match m in XamlColour().Matches(text))
            {
                offenders.Add($"{Path.GetRelativePath(root, file)}: {m.Value}");
            }
        }

        foreach (string folder in new[] { "Controls", "Views" })
        {
            foreach (string file in Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file) == "Tokens.cs")
                {
                    continue;
                }

                foreach (Match m in CodeColour().Matches(File.ReadAllText(file)))
                {
                    offenders.Add($"{Path.GetRelativePath(root, file)}: {m.Value}");
                }
            }
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    /// <summary>Every brush that a view, a style or a control asks for exists as a token.</summary>
    [Fact]
    public void Every_brush_that_is_used_is_a_token()
    {
        var known = Colours.Keys.Select(k => k + "Brush").ToHashSet();
        var missing = new List<string>();
        string root = DesktopDir();
        foreach (string file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".axaml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                                 && !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal)))
        {
            string text = File.ReadAllText(file);
            foreach (Match m in BrushReference().Matches(text))
            {
                string key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value + "Brush";
                if (!known.Contains(key))
                {
                    missing.Add($"{Path.GetRelativePath(root, file)}: {key}");
                }
            }
        }

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    // A hex colour, or a named colour, as the value of a colour-like attribute or setter.
    [GeneratedRegex("""(?:Background|Foreground|BorderBrush|Fill|Stroke|Color|Value)="(?:#[0-9A-Fa-f]{3,8}|White|Black|Red|Green|Blue|Gray|Grey|Transparent|Yellow|Orange)"|>#[0-9A-Fa-f]{6,8}<""")]
    private static partial Regex XamlColour();

    [GeneratedRegex("""Color\.Parse\(|Color\.FromArgb\(|Color\.FromRgb\(|\bBrushes\.[A-Z]|\bColors\.[A-Z]|\x22#[0-9A-Fa-f]{6,8}\x22""")]
    private static partial Regex CodeColour();

    [GeneratedRegex("""(?:StaticResource|DynamicResource) ([A-Za-z0-9]+Brush)\}|Tokens\.Brush\("([A-Za-z0-9]+)"\)""")]
    private static partial Regex BrushReference();
}
