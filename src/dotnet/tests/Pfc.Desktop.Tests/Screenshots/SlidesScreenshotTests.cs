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
}
