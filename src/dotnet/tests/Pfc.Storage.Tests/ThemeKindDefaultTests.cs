// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Storage.Tests;

public class ThemeKindDefaultTests
{
    [Fact]
    public async Task A_kind_has_its_own_default_until_it_is_cleared_or_deleted()
    {
        await using TestDb t = await TestDb.CreateAsync();
        ThemeRepository themes = t.Db.Themes;
        Assert.Empty(await themes.GetKindDefaultsAsync());
        long general = (await themes.GetDefaultAsync()).Id;
        long song = await themes.SaveAsync(ThemeTemplates.For(ThemeKind.Song)[0].Theme);
        long bible = await themes.SaveAsync(ThemeTemplates.For(ThemeKind.Bible)[0].Theme);

        await themes.SetKindDefaultAsync(ThemeKind.Song, song);
        await themes.SetKindDefaultAsync(ThemeKind.Bible, bible);
        Assert.Equal(general, (await themes.GetDefaultAsync()).Id);
        IReadOnlyDictionary<ThemeKind, long> defaults = await themes.GetKindDefaultsAsync();
        Assert.Equal((2, song, bible), (defaults.Count, defaults[ThemeKind.Song], defaults[ThemeKind.Bible]));

        var service = new Service { Name = "S", Items = [new TextSlidesItem("T", ["x"])] };
        PrefetchedServiceContent content = await PrefetchedServiceContent.LoadAsync(t.Db, service);
        Assert.Equal(song, content.DefaultThemeId(ServiceItemKind.Song));
        Assert.Equal(song, content.GetTheme(song).Id);
        Assert.Null(content.DefaultThemeId(ServiceItemKind.TextSlides));

        await themes.SetKindDefaultAsync(ThemeKind.Song, null);
        Assert.Equal([ThemeKind.Bible], (await themes.GetKindDefaultsAsync()).Keys);

        // The id of a deleted theme can come back; the new theme is not the default then.
        await themes.DeleteAsync(bible);
        await themes.SaveAsync(Theme.Default with { Id = 0, Name = "Later" });
        Assert.Empty(await themes.GetKindDefaultsAsync());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => themes.SetKindDefaultAsync(ThemeKind.General, general));
    }

    [Fact]
    public async Task Blocks_are_stored_and_read_back()
    {
        await using TestDb t = await TestDb.CreateAsync();
        Theme theme = ThemeTemplates.For(ThemeKind.Presentation)[0].Theme;
        Theme back = (await t.Db.Themes.GetAsync(await t.Db.Themes.SaveAsync(theme)))!;
        Assert.Equal(ThemeKind.Presentation, back.Kind);
        Assert.Equal(theme.Blocks!, back.Blocks!);
        Assert.Equal(theme.TitleBlocks!, back.TitleBlocks!);
    }

    [Fact]
    public async Task The_song_lines_per_output_come_from_the_settings()
    {
        await using TestDb t = await TestDb.CreateAsync();
        var service = new Service { Name = "S", Items = [] };
        Assert.Equal(SongLines.FollowTheme, (await PrefetchedServiceContent.LoadAsync(t.Db, service)).Options!.Lines);
        await t.Db.Settings.SetAsync(SettingKeys.SongLinesStream, "2");
        await t.Db.Settings.SetAsync(SettingKeys.SongLinesStage, "0");
        await t.Db.Settings.SetAsync(SettingKeys.SongLinesAudience, "many");
        Assert.Equal(new SongLines(null, 2, 0), (await PrefetchedServiceContent.LoadAsync(t.Db, service)).Options!.Lines);
    }
}
