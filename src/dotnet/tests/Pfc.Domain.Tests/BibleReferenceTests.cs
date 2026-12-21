// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Domain.Tests;

public class BibleReferenceTests
{
    [Theory]
    [InlineData("Joh 3:16-21", 43, 3, 16, 3, 21)]
    [InlineData("John 3:16", 43, 3, 16, 3, 16)]
    [InlineData("Johannes 3:16–21", 43, 3, 16, 3, 21)]
    [InlineData("Joh. 3,16-21", 43, 3, 16, 3, 21)]
    [InlineData("1 Kor 13:4-7", 46, 13, 4, 13, 7)]
    [InlineData("1Kor 13:4-7", 46, 13, 4, 13, 7)]
    [InlineData("I Kor 13:4-7", 46, 13, 4, 13, 7)]
    [InlineData("2 Korintiërs 5:17", 47, 5, 17, 5, 17)]
    [InlineData("1 Corinthians 13", 46, 13, 1, 13, int.MaxValue)]
    [InlineData("Genesis 1:1-2:3", 1, 1, 1, 2, 3)]
    [InlineData("Gen 1:1 - 2:3", 1, 1, 1, 2, 3)]
    [InlineData("Ps 23", 19, 23, 1, 23, int.MaxValue)]
    [InlineData("Psalmen 23-24", 19, 23, 1, 24, int.MaxValue)]
    [InlineData("Is 53:5", 23, 53, 5, 53, 5)]
    [InlineData("Eerste Petrus 1:3", 60, 1, 3, 1, 3)]
    [InlineData("Openb 21:1-4", 66, 21, 1, 21, 4)]
    [InlineData("Jude 5-7", 65, 1, 5, 1, 7)]
    [InlineData("Song of Solomon 2:4", 22, 2, 4, 2, 4)]
    public void Parses(string text, int book, int c1, int v1, int c2, int v2)
    {
        Assert.True(BibleReference.TryParse(text, out BibleReference? r));
        Assert.Equal(new BibleReference(book, c1, v1, c2, v2), r);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Nonsense 3:16")]
    [InlineData("John")]
    [InlineData("John 3:21-16")]
    [InlineData("John 0:1")]
    [InlineData("John 3:")]
    [InlineData("3:16")]
    public void RejectsInvalid(string text) => Assert.False(BibleReference.TryParse(text, out _));

    [Fact]
    public void ParseThrowsOnInvalid() => Assert.Throws<FormatException>(() => BibleReference.Parse("xyz"));

    [Fact]
    public void FormatsInBothLanguages()
    {
        var r = BibleReference.Parse("Joh 3:16-21");
        Assert.Equal("Johannes 3:16–21", r.Format("nl"));
        Assert.Equal("John 3:16–21", r.Format("en"));
        Assert.Equal("John 3:16-21", r.ToString());
        Assert.Equal("Genesis 1:1–2:3", BibleReference.Parse("Gen 1:1-2:3").Format("en"));
        Assert.Equal("Psalmen 23", BibleReference.Parse("Ps 23").Format("nl"));
    }

    [Theory]
    [InlineData("John 3:16-21")]
    [InlineData("Genesis 1:1-2:3")]
    [InlineData("Psalms 23")]
    [InlineData("1 Corinthians 13:4-7")]
    public void CanonicalTextRoundTrips(string text)
    {
        var r = BibleReference.Parse(text);
        Assert.Equal(r, BibleReference.Parse(r.ToString()));
    }

    [Fact]
    public void ContainsChecksRange()
    {
        var r = BibleReference.Parse("Gen 1:30-2:3");
        Assert.True(r.Contains(1, 31));
        Assert.True(r.Contains(2, 3));
        Assert.False(r.Contains(2, 4));
        Assert.False(r.Contains(1, 29));
    }

    [Fact]
    public void AllBooksAreFoundByBothNames()
    {
        for (int b = 1; b <= BibleBooks.Count; b++)
        {
            Assert.True(BibleBooks.TryFind(BibleBooks.Name(b, "en"), out int en));
            Assert.Equal(b, en);
            Assert.True(BibleBooks.TryFind(BibleBooks.Name(b, "nl"), out int nl));
            Assert.Equal(b, nl);
        }
    }

    [Fact]
    public void JsonRoundTrip()
    {
        var r = BibleReference.Parse("Joh 3:16-21");
        string json = System.Text.Json.JsonSerializer.Serialize(r);
        Assert.Equal("\"John 3:16-21\"", json);
        Assert.Equal(r, System.Text.Json.JsonSerializer.Deserialize<BibleReference>(json));
    }
}
