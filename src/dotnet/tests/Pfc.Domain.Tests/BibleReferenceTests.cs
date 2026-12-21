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
    [InlineData("5. Mose 6,4-5", 5, 6, 4, 6, 5)]
    [InlineData("4 Mose 6,24", 4, 6, 24, 6, 24)]
    [InlineData("Matthäus 5,3–12", 40, 5, 3, 5, 12)]
    [InlineData("Apg 2,42", 44, 2, 42, 2, 42)]
    [InlineData("1. Kön 8,27", 11, 8, 27, 8, 27)]
    [InlineData("Offb 21,1-4", 66, 21, 1, 21, 4)]
    [InlineData("Jean 3.16-21", 43, 3, 16, 3, 21)]
    [InlineData("1 Jean 4:8", 62, 4, 8, 4, 8)]
    [InlineData("Ésaïe 53:5", 23, 53, 5, 53, 5)]
    [InlineData("Cantique des cantiques 2:4", 22, 2, 4, 2, 4)]
    [InlineData("És 53:5", 23, 53, 5, 53, 5)]
    [InlineData("Es 4:14", 17, 4, 14, 4, 14)]
    [InlineData("1. Mos 1,1", 1, 1, 1, 1, 1)]
    [InlineData("1er Rois 8:27", 11, 8, 27, 8, 27)]
    [InlineData("2ème Corinthiens 5:17", 47, 5, 17, 5, 17)]
    [InlineData("1e Kor 13:4", 46, 13, 4, 13, 4)]
    [InlineData("Gen 1.1-2.3", 1, 1, 1, 2, 3)]
    [InlineData("Genese 1:1", 1, 1, 1, 1, 1)]
    [InlineData("2 Korintiers 5:17", 47, 5, 17, 5, 17)]
    [InlineData("2 Rois 5:1", 12, 5, 1, 5, 1)]
    [InlineData("Ap 21:1-4", 66, 21, 1, 21, 4)]
    public void Parses(string text, int book, int c1, int v1, int c2, int v2)
    {
        Assert.True(BibleReference.TryParse(text, out BibleReference? r));
        Assert.Equal(new BibleReference(book, c1, v1, c2, v2), r);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Nonsense 3:16")]
    [InlineData("John")]
    [InlineData("4 John 1:1")]
    [InlineData("5 Kor 1:1")]
    [InlineData("John 3:21-16")]
    [InlineData("John 0:1")]
    [InlineData("John 3:")]
    [InlineData("Joh 3,16-18.20")]
    [InlineData("3:16")]
    public void RejectsInvalid(string text) => Assert.False(BibleReference.TryParse(text, out _));

    [Fact]
    public void ParseThrowsOnInvalid() => Assert.Throws<FormatException>(() => BibleReference.Parse("xyz"));

    [Fact]
    public void FormatsInEveryLanguage()
    {
        var r = BibleReference.Parse("Joh 3:16-21");
        Assert.Equal("Johannes 3:16–21", r.Format("nl"));
        Assert.Equal("John 3:16–21", r.Format("en"));
        Assert.Equal("Johannes 3,16–21", r.Format("de"));
        Assert.Equal("Jean 3:16–21", r.Format("fr"));
        Assert.Equal("John 3:16–21", r.Format("es"));
        Assert.Equal("1. Mose 1,1–2,3", BibleReference.Parse("Gen 1:1-2:3").Format("de"));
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
    public void AllBooksAreFoundByTheNameInEveryLanguage()
    {
        foreach (UiLanguage language in UiLanguages.All)
        {
            for (int b = 1; b <= BibleBooks.Count; b++)
            {
                string name = BibleBooks.Name(b, language.Code);
                Assert.True(BibleBooks.TryFind(name, out int found), name);
                Assert.True(b == found, $"{name} gives book {found} instead of {b}");
            }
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
