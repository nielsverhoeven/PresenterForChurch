// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Services;
using Pfc.Domain;

namespace Pfc.Desktop.Tests;

/// <summary>The preferences that the new layout needs: slide view, tile width, panels and section colours.</summary>
public class PreferencesTests
{
    [Fact]
    public async Task New_preferences_have_the_defaults_of_version_0_1()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        UiPreferences p = env.Prefs;
        Assert.Equal(SlideViews.Grid, p.SlideView);
        Assert.Equal(UiPreferences.TileWidthMedium, p.TileWidth);
        Assert.Equal("M", p.GridSize);
        Assert.True(p.ArrangementBarVisible);
        Assert.True(p.SourcePanelVisible);
        Assert.True(p.LiveColumnVisible);
        Assert.Equal(UiPreferences.DefaultSourcePanelWidth, p.SourcePanelWidth);
        Assert.Equal(UiPreferences.DefaultLiveColumnWidth, p.LiveColumnWidth);
        Assert.Equal(string.Empty, p.SectionColorOverrides);
    }

    [Fact]
    public async Task New_preferences_survive_a_restart()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        UiPreferences p = env.Prefs;
        p.SlideView = SlideViews.List;
        p.TileWidth = 264;
        p.ArrangementBarVisible = false;
        p.SourcePanelVisible = false;
        p.LiveColumnVisible = false;
        p.SourcePanelWidth = 310;
        p.LiveColumnWidth = 420;
        p.SectionColorOverrides = SectionColors.WithOverride(string.Empty, SectionColorKind.Chorus, "#112233");
        await p.FlushAsync();

        var fresh = new UiPreferences(env.Db);
        await fresh.LoadAsync();
        Assert.Equal(SlideViews.List, fresh.SlideView);
        Assert.Equal(264, fresh.TileWidth);
        Assert.False(fresh.ArrangementBarVisible);
        Assert.False(fresh.SourcePanelVisible);
        Assert.False(fresh.LiveColumnVisible);
        Assert.Equal(310, fresh.SourcePanelWidth);
        Assert.Equal(420, fresh.LiveColumnWidth);
        Assert.Equal("#112233", SectionColors.OverrideOf(fresh.SectionColorOverrides, SectionColorKind.Chorus));
    }

    [Theory]
    [InlineData("S", UiPreferences.TileWidthSmall)]
    [InlineData("M", UiPreferences.TileWidthMedium)]
    [InlineData("L", UiPreferences.TileWidthLarge)]
    public async Task The_tile_width_takes_over_from_the_stored_size_of_version_0_1(string size, int width)
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Db.Settings.SetAsync(SettingNames.GridSize, size);
        var fresh = new UiPreferences(env.Db);
        await fresh.LoadAsync();
        Assert.Equal(width, fresh.TileWidth);
        Assert.Equal(size, fresh.GridSize);

        // Once a width is stored it wins over the old size.
        await env.Db.Settings.SetAsync(SettingNames.TileWidth, "400");
        await fresh.LoadAsync();
        Assert.Equal(400, fresh.TileWidth);
        Assert.Equal("L", fresh.GridSize);
    }

    [Fact]
    public async Task Stored_values_out_of_range_are_brought_back()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Db.Settings.SetAsync(SettingNames.TileWidth, "9000");
        await env.Db.Settings.SetAsync(SettingNames.SourcePanelWidth, "3");
        await env.Db.Settings.SetAsync(SettingNames.LiveColumnWidth, "not a number");
        await env.Db.Settings.SetAsync(SettingNames.SlideView, "mosaic");
        var fresh = new UiPreferences(env.Db);
        await fresh.LoadAsync();
        Assert.Equal(UiPreferences.MaxTileWidth, fresh.TileWidth);
        Assert.Equal(UiPreferences.MinPanelWidth, fresh.SourcePanelWidth);
        Assert.Equal(UiPreferences.DefaultLiveColumnWidth, fresh.LiveColumnWidth);
        Assert.Equal(SlideViews.Grid, fresh.SlideView);
    }

    [Fact]
    public async Task The_tiles_follow_the_tile_width_and_the_size_buttons_set_it()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Main.Workspace.AddItemAsync(new SongItem(env.Song1, "Standard"));
        env.Show.Execute(new Pfc.Show.ItemSelect(env.Show.State.Service!.Items[0].ItemId), Pfc.Show.CommandOrigin.Operator);
        await TestEnv.WaitForAsync(() => env.Main.Grid.Tiles.Count > 0);
        env.Prefs.GridSize = "L";
        Assert.Equal(UiPreferences.TileWidthLarge, env.Prefs.TileWidth);
        Assert.All(env.Main.Grid.Tiles, t => Assert.Equal(UiPreferences.TileWidthLarge, t.Width));
        env.Prefs.TileWidth = 240;
        Assert.All(env.Main.Grid.Tiles, t => Assert.Equal(240, t.Width));
        // A tile is a 16:9 picture with the footer bar of its section below it.
        Assert.All(env.Main.Grid.Tiles, t => Assert.Equal(135 + Pfc.Desktop.ViewModels.SlideGridViewModel.TileBarHeight, t.Height));
        Assert.Equal("M", env.Prefs.GridSize);
    }

    [Fact]
    public async Task Panel_preferences_show_and_hide_the_panels()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        var changed = new List<string?>();
        env.Main.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(env.Main.ShowSourcePanel && env.Main.ShowLiveColumn && env.Main.ShowArrangementBar);
        env.Prefs.SourcePanelVisible = false;
        env.Prefs.LiveColumnVisible = false;
        env.Prefs.ArrangementBarVisible = false;
        Assert.False(env.Main.ShowSourcePanel || env.Main.ShowLiveColumn || env.Main.ShowArrangementBar);
        Assert.Contains(nameof(env.Main.ShowSourcePanel), changed);
        Assert.Contains(nameof(env.Main.ShowLiveColumn), changed);
        Assert.Contains(nameof(env.Main.ShowArrangementBar), changed);

        // A narrow window shows the strip instead of the column, whatever the preference says.
        env.Prefs.LiveColumnVisible = true;
        env.Main.IsNarrow = true;
        Assert.False(env.Main.ShowLiveColumn);
    }

    [Fact]
    public void Section_colours_come_from_the_tokens_unless_the_operator_chose_his_own()
    {
        Assert.Equal(6, SectionColors.Kinds.Count);
        Assert.Equal("SectionVerse", SectionColors.TokenOf(SectionColors.KindOf(SectionKind.Verse)));
        Assert.Equal("SectionChorus", SectionColors.TokenOf(SectionColors.KindOf(SectionKind.Chorus)));
        Assert.Equal("SectionBridge", SectionColors.TokenOf(SectionColors.KindOf(SectionKind.Bridge)));
        Assert.Equal("SectionPreChorus", SectionColors.TokenOf(SectionColors.KindOf(SectionKind.PreChorus)));
        Assert.Equal("SectionIntroEnding", SectionColors.TokenOf(SectionColors.KindOf(SectionKind.Intro)));
        Assert.Equal("SectionIntroEnding", SectionColors.TokenOf(SectionColors.KindOf(SectionKind.Ending)));
        Assert.Equal("SectionOther", SectionColors.TokenOf(SectionColors.KindOf(SectionKind.Other)));

        Assert.Null(SectionColors.OverrideOf(string.Empty, SectionColorKind.Verse));
        Assert.Null(SectionColors.OverrideOf(null, SectionColorKind.Verse));
        string stored = SectionColors.WithOverride(string.Empty, SectionColorKind.Bridge, " #a1b2c3 ");
        stored = SectionColors.WithOverride(stored, SectionColorKind.Verse, "#000080");
        Assert.Equal("Verse=#000080;Bridge=#A1B2C3", stored);
        Assert.Equal("#A1B2C3", SectionColors.OverrideOf(stored, SectionColorKind.Bridge));
        Assert.Null(SectionColors.OverrideOf(stored, SectionColorKind.Chorus));

        // Back to the token, and nonsense in the stored text is ignored.
        Assert.Equal("Verse=#000080", SectionColors.WithOverride(stored, SectionColorKind.Bridge, null));
        Assert.Equal("Verse=#000080;Bridge=#A1B2C3", SectionColors.WithOverride(stored, SectionColorKind.Chorus, "green"));
        Assert.Null(SectionColors.OverrideOf("Chorus=red;Nonsense=#112233;=;7=#112233", SectionColorKind.Chorus));
        Assert.Null(SectionColors.OverrideOf("Chorus=# 12345", SectionColorKind.Chorus));
        Assert.Null(SectionColors.OverrideOf("Chorus=#+12345", SectionColorKind.Chorus));
    }
}
