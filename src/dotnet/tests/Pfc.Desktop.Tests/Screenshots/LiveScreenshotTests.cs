// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Headless.XUnit;
using Pfc.Desktop.Views;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>The Live column, its strip on a narrow window, the preview column and the banners.</summary>
public class LiveScreenshotTests
{
    [AvaloniaFact]
    public async Task Main_window_in_preview_mode_and_with_a_stage_message()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Prefs.PreviewMode = true;
            string song = env.Show.State.SelectedItemId!;
            env.Show.Execute(new PreviewSelect(song, 3), CommandOrigin.Operator);
            env.Main.Handle(new Pfc.Desktop.Services.KeyAction(Pfc.Desktop.Services.KeyCommand.StageMessageInput));
            env.Main.Prompt!.Text = "Five minutes left";
            Shots.Shot(window, "main-preview-prompt-en");
            Assert.Equal(0, window.Banners.Bounds.Height);
            window.Close();
        }
    }

    /// <summary>The Live column with layers on screen, in every language and at both window sizes.</summary>
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Live_column_with_layers_on_screen(string language)
    {
        foreach ((int width, int height) in new[] { Shots.Wide, Shots.Narrow })
        {
            (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language, width, height);
            await using (env)
            {
                await Shots.BuildDemoServiceAsync(env);
                env.Show.Execute(new LowerThirdShow("A. Speaker", "Guest"), CommandOrigin.Operator);
                env.Show.Execute(new MessageShow("Doors open"), CommandOrigin.Operator);
                env.Show.Execute(new OutputLogo(true), CommandOrigin.Operator);
                env.Main.Handle(new Pfc.Desktop.Services.KeyAction(Pfc.Desktop.Services.KeyCommand.LowerThirdInput));
                Shots.Shot(window, $"live-layers-{language}-{width}");
                Assert.Equal(width < 1180, window.LiveStrip.IsVisible);
                Assert.Equal(3, env.Main.Layers.Count(l => l.IsOn) - 1);
                window.Close();
            }
        }
    }

    [AvaloniaFact]
    public async Task Live_column_with_all_three_outputs_and_at_its_smallest_width()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("de");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Main.Live.ToggleAllCommand.Execute(null);
            env.Host.PreviewSource.NewFrame();
            Shots.Settle();
            env.Main.Live.Tick();
            Shots.Shot(window, "live-all-outputs-de");
            Assert.All(env.Main.Live.Views, v => Assert.True(v.HasSignal));

            env.Main.Live.ToggleAllCommand.Execute(null);
            env.Prefs.LiveColumnWidth = Pfc.Desktop.Services.UiPreferences.MinPanelWidth;
            Shots.Shot(window, "live-column-smallest-de");
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Main_window_narrow_collapses_the_live_panel()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en", 1000, 760);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            Assert.True(env.Main.IsNarrow);
            Shots.Shot(window, "main-narrow-en");
            Assert.True(window.LiveStrip.IsVisible);
            Assert.False(window.LiveColumn.IsVisible);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Main_window_with_an_error_and_a_phone_that_wants_to_pair()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Main.ReportError(new InvalidOperationException("the library file is read-only"));
            env.Show.Execute(new OutputLogo(true), CommandOrigin.Operator);
            env.Host.RemoteHost.PendingPairing = new Pfc.Desktop.Hosting.PairingRequestInfo("Tablet (minister)", "Android", "remote", DateTimeOffset.UtcNow.AddMinutes(2), "192.0.2.14", "4821");
            env.Host.RemoteHost.Raise();
            Shots.Shot(window, "main-error-pairing-logo-en");
            Assert.NotNull(env.Main.ErrorMessage);
            Assert.Equal("4821", env.Main.PairingCheckCode);
            Assert.True(window.Banners.Bounds.Height > 60, "Both banners are shown");
            window.Close();
        }
    }
}
