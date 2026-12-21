// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Headless.XUnit;
using Pfc.Desktop.Views;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>The Show workspace: title strip, arrangement and slides.</summary>
public class SlidesScreenshotTests
{
    [AvaloniaFact]
    public async Task Main_window_with_large_slides_and_blank_active()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Prefs.GridSize = "L";
            env.Show.Execute(new OutputBlank(true), CommandOrigin.Operator);
            Shots.Shot(window, "main-large-blank-en");
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Main_window_without_the_arrangement_bar_and_the_side_panels()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Prefs.ArrangementBarVisible = false;
            env.Prefs.SourcePanelVisible = false;
            env.Prefs.LiveColumnVisible = false;
            Shots.Shot(window, "main-slides-only-en");
            Assert.False(window.Sources.IsVisible);
            Assert.False(window.LiveColumn.IsVisible);
            Assert.True(window.Slides.Bounds.Width > 1590);
            window.Close();
        }
    }

    /// <summary>The three views of the slides at the operator's screen and at the preparer's laptop.</summary>
    [AvaloniaTheory]
    [InlineData("grid", 1600, 900)]
    [InlineData("text", 1600, 900)]
    [InlineData("list", 1600, 900)]
    [InlineData("grid", 1000, 700)]
    [InlineData("text", 1000, 700)]
    [InlineData("list", 1000, 700)]
    public async Task Slides_in_every_view_and_size(string view, int width, int height)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("nl", width, height);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Prefs.SlideView = view;
            Shots.Shot(window, $"slides-{view}-{width}-nl");
            Assert.Equal(6, env.Main.Grid.Tiles.Count);
            Assert.True(window.Slides.Bounds.Width >= 320);
            window.Close();
        }
    }
}
