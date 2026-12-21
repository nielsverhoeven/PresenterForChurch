// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Headless.XUnit;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Domain;

namespace Pfc.Desktop.Tests;

/// <summary>The source panel: sources above, the contents of the chosen source below (invented sample data).</summary>
public class SourcesScreenshotTests
{
    /// <summary>A library with two songbooks, loose songs and three services.</summary>
    internal static async Task FillAsync(TestEnv env)
    {
        string[] titles = ["Morning Light", "Harbour Song", "Evening Bells", "Open Door", "River Road", "Market Day", "Lantern Street", "Quiet Hills"];
        for (int i = 0; i < titles.Length; i++)
        {
            await env.Db.Songs.SaveAsync(TestEnv.MakeSong(titles[i], "An invented first line " + i, i < 5 ? "Sample Songbook" : i < 7 ? "Other Book" : null, i < 7 ? 10 + (i * 7) : null));
        }

        await env.Db.Services.SaveAsync(new Service { Name = "Youth evening", Date = new DateOnly(2026, 1, 9) });
        await env.Db.Services.SaveAsync(new Service { Name = "Midweek", Date = new DateOnly(2026, 1, 7), Items = [new TextSlidesItem("Welcome", ["Welcome"])] });
        await env.Main.Library.SearchNowAsync(string.Empty);
        await env.Main.ServicePanel.RefreshServicesAsync();
        Shots.Settle();
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Sources_with_the_open_service_in_every_language(string language)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language);
        await using (env)
        try
        {
            await Shots.BuildDemoServiceAsync(env);
            await FillAsync(env);
            Shots.Shot(window, "sources-service-" + language);
            Assert.True(env.Main.Sources.IsServiceChosen);
            Assert.Equal("5", env.Main.Sources.ContentsCount);
        }
        finally
        {
            // Also after a failed assertion: a window that stays open keeps the test process from ending.
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Sources_with_a_songbook_and_with_a_search_on_a_narrow_window()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en", Shots.Narrow.Width, Shots.Narrow.Height);
        await using (env)
        try
        {
            await Shots.BuildDemoServiceAsync(env);
            await FillAsync(env);
            env.Main.Sources.Choose(env.Main.Library.Sources.First(s => s.Kind == SourceKind.Songbook && s.Title == "Sample Songbook"));
            await TestEnv.WaitForAsync(() =>
            {
                Shots.Settle();
                return env.Main.Library.Songs.Count == 5;
            });
            Shots.Shot(window, "sources-songbook-narrow-en");
            Assert.Equal(["10", "17", "24", "31", "38"], env.Main.Library.Songs.Select(s => s.Number));

            env.Main.Sources.FilterText = "placeholder";
            await TestEnv.WaitForAsync(() =>
            {
                Shots.Settle();
                return env.Main.Sources.Selected!.Kind == SourceKind.Songbook && env.Main.Library.Songs.Count == 0;
            });
            Shots.Shot(window, "sources-songbook-nothing-found-en");
        }
        finally
        {
            // Also after a failed assertion: a window that stays open keeps the test process from ending.
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("de")]
    public async Task Sources_with_all_songs_the_undo_bar_and_the_forms(string language)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language);
        await using (env)
        try
        {
            await Shots.BuildDemoServiceAsync(env);
            await FillAsync(env);
            env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items[0];
            Shots.Settle();
            await env.Main.ServicePanel.RemoveSelectedCommand.ExecuteAsync(null);
            await TestEnv.WaitForAsync(() =>
            {
                Shots.Settle();
                return env.Main.ServicePanel.HasUndo;
            });
            env.Main.Sources.Choose(env.Main.Library.Sources[0]);
            await TestEnv.WaitForAsync(() =>
            {
                Shots.Settle();
                return env.Main.Library.Songs.Count == 11;
            });
            Shots.Shot(window, "sources-all-songs-undo-" + language);

            env.Main.Sources.ShowTextsCommand.Execute(null);
            Shots.Shot(window, "sources-texts-" + language);
            env.Main.Sources.ShowBibleCommand.Execute(null);
            Shots.Shot(window, "sources-bible-" + language);
            env.Main.Sources.ShowPicturesCommand.Execute(null);
            Shots.Shot(window, "sources-pictures-" + language);
        }
        finally
        {
            // Also after a failed assertion: a window that stays open keeps the test process from ending.
            window.Close();
        }
    }
}
