// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Import;

namespace Pfc.Import.Tests;

public class RtfReaderTests
{
    [Fact]
    public void ParagraphsBecomeLines()
    {
        Assert.Equal("line one\nline two\n\nnext block", RtfReader.ToPlainText(Rtf.Make("line one", "line two", "", "next block")));
    }

    [Fact]
    public void HexEscapesUseTheCodePage()
    {
        Assert.Equal("café één ëë", RtfReader.ToPlainText(Rtf.Make("café één ëë")));
        Assert.Equal("‘quoted’ – “dash”", RtfReader.ToPlainText(@"{\rtf1\ansi\ansicpg1252 \'91quoted\'92 \'96 \'93dash\'94}"));
    }

    [Fact]
    public void UnicodeEscapesSkipTheFallbackCharacters()
    {
        Assert.Equal("price € only", RtfReader.ToPlainText(@"{\rtf1\ansi\uc1 price \u8364? only}"));
        Assert.Equal("a€b", RtfReader.ToPlainText(@"{\rtf1\ansi\uc2 a\u8364xxb}"));
        Assert.Equal("a€b", RtfReader.ToPlainText(@"{\rtf1\ansi\uc0 a\u8364b}"));
        Assert.Equal("a€b", RtfReader.ToPlainText(@"{\rtf1\ansi\uc1 a\u8364\'80b}"));
        Assert.Equal("\u0141", RtfReader.ToPlainText(@"{\rtf1\ansi \u321?}"));
        Assert.Equal("\uD83C\uDFB5", RtfReader.ToPlainText(@"{\rtf1\ansi \u-10180?\u-8267?}")); // surrogate pair as two signed escapes
    }

    [Fact]
    public void NegativeUnicodeValuesWrap()
    {
        Assert.Equal("\uF0B7", RtfReader.ToPlainText(@"{\rtf1\ansi \u-3913?}"));
    }

    [Fact]
    public void OtherCodePagesAreHonoured()
    {
        Assert.Equal("П", RtfReader.ToPlainText(@"{\rtf1\ansi\ansicpg1251 \'cf}"));
        Assert.Equal("é", RtfReader.ToPlainText(@"{\rtf1\ansi\ansicpg1250 \'e9}"));
    }

    [Fact]
    public void FontAndColourTablesAndIgnorableDestinationsAreSkipped()
    {
        string rtf = @"{\rtf1\ansi{\fonttbl{\f0 Arial;}{\f1 Times;}}{\colortbl;\red255\green0\blue0;}{\stylesheet{\s0 Normal;}}{\info{\title Secret Title}}{\*\generator Foo 1;}{\*\unknown stuff} visible text}";
        Assert.Equal("visible text", RtfReader.ToPlainText(rtf));
    }

    [Fact]
    public void LineTabAndEscapedCharacters()
    {
        Assert.Equal("one\ntwo\tthree {braces} back\\slash", RtfReader.ToPlainText(@"{\rtf1 one\line two\tab three \{braces\} back\\slash}"));
        Assert.Equal("non breaking", RtfReader.ToPlainText(@"{\rtf1 non\~breaking}"));
    }

    [Fact]
    public void FormattingGroupsKeepTheirText()
    {
        Assert.Equal("bold and italic", RtfReader.ToPlainText(@"{\rtf1 {\b bold} and {\i italic}}"));
        Assert.Equal("a b", RtfReader.ToPlainText(@"{\rtf1\pard\plain\f0\fs24 a\cf1  b}"));
    }

    [Fact]
    public void DelimiterSpaceBelongsToTheControlWord()
    {
        Assert.Equal("ab", RtfReader.ToPlainText(@"{\rtf1 a\b b}"));
        Assert.Equal("a b", RtfReader.ToPlainText(@"{\rtf1 a\b  b}"));
    }

    [Fact]
    public void PlainTextIsReturnedNormalised()
    {
        Assert.Equal("a\n\nb", RtfReader.ToPlainText("a  \r\n\r\n\r\n\r\nb\r\n"));
        Assert.Equal(string.Empty, RtfReader.ToPlainText(null));
        Assert.Equal(string.Empty, RtfReader.ToPlainText(""));
    }

    [Fact]
    public void ToleratesBrokenInput()
    {
        Assert.Equal("text", RtfReader.ToPlainText(@"{\rtf1 {\b text"));
        Assert.Equal("text", RtfReader.ToPlainText(@"{\rtf1 text}}}}"));
        Assert.Equal("x", RtfReader.ToPlainText(@"{\rtf1 x\"));
        Assert.Equal("x", RtfReader.ToPlainText(@"{\rtf1 x\'"));
        Assert.Equal("xz", RtfReader.ToPlainText(@"{\rtf1 x\'z"));
        Assert.Equal("x", RtfReader.ToPlainText(@"{\rtf1 x\u"));
    }

    [Fact]
    public void BlankLinesAreCollapsedAndTrimmed()
    {
        Assert.Equal("a\n\nb", RtfReader.ToPlainText(@"{\rtf1 \par\par a\par\par\par\par b\par\par}"));
    }

    [Fact]
    public void LargeInputIsFast()
    {
        string rtf = Rtf.Make(Enumerable.Range(0, 5000).Select(i => $"placeholder line number {i} é").ToArray());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string text = RtfReader.ToPlainText(rtf);
        Assert.True(sw.ElapsedMilliseconds < 1000);
        Assert.Equal(5000, text.Split('\n').Length);
    }
}
