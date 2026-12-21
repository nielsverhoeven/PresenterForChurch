// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Pfc.Desktop.Views;

namespace Pfc.Desktop.Tests;

/// <summary>The whole main window: menu bar, tool bar, the areas and the status bar.</summary>
public class ShellScreenshotTests
{
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Main_window_renders(string language)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            WriteableBitmap frame = Shots.Shot(window, "main-" + language);
            Assert.Equal(1600, frame.PixelSize.Width);
            Assert.Equal(900, frame.PixelSize.Height);
            Assert.Equal(6, env.Main.Grid.Tiles.Count);
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Main_window_renders_on_a_small_screen(string language)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language, Shots.Narrow.Width, Shots.Narrow.Height);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            WriteableBitmap frame = Shots.Shot(window, "main-small-" + language);
            Assert.Equal(1000, frame.PixelSize.Width);
            Assert.Equal(700, frame.PixelSize.Height);
            window.Close();
        }
    }
}
