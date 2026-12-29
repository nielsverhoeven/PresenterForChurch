// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Headless.XUnit;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Pfc.Desktop.ViewModels;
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

    /// <summary>Every menu open once, in every language: the items, their keys and their check marks.</summary>
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Every_menu_opens(string language)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            await env.Main.ServicePanel.RefreshServicesAsync();
            Menu bar = window.MenuBar.GetVisualDescendants().OfType<Menu>().Single();
            string[] names = ["file", "edit", "live", "outputs", "view", "help"];
            MenuItem[] menus = [.. bar.Items.OfType<MenuItem>()];
            Assert.Equal(names.Length, menus.Length);
            for (int i = 0; i < menus.Length; i++)
            {
                menus[i].Focus();
                bar.Open();
                menus[i].Open();
                Shots.Settle();
                Assert.True(menus[i].IsSubMenuOpen);
                Shots.Shot(window, $"shell-menu-{names[i]}-{language}");
                bar.Close();
                Shots.Settle();
            }

            window.Close();
        }
    }

    /// <summary>The popovers of the output buttons of the tool bar, wide and on a small screen.</summary>
    [AvaloniaTheory]
    [InlineData("en", 1600, 900)]
    [InlineData("nl", 1000, 700)]
    public async Task Output_popovers_open(string language, int width, int height)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language, width, height);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Host.RemoteHost.ConnectedClients = [new Pfc.Desktop.Hosting.ConnectedClient("d1", "Tablet (minister)", Pfc.Domain.RemoteRole.Remote, DateTimeOffset.UtcNow)];
            env.Host.RemoteHost.Raise();
            Shots.Settle();
            Button[] buttons = [.. window.Toolbar.GetVisualDescendants().OfType<Button>().Where(b => b.Name is "ToolButton" or "PhonesButton")];
            string[] names = ["audience", "stream", "stage", "phones"];
            Assert.Equal(names.Length, buttons.Length);
            foreach ((string name, Button button) in names.Zip(buttons))
            {
                button.Flyout!.ShowAt(button);
                Shots.Settle();
                Assert.True(button.Flyout.IsOpen);
                Shots.Shot(window, $"shell-popover-{name}-{language}");
                button.Flyout.Hide();
                Shots.Settle();
            }

            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Help_screens_render(string language)
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync(language);
        await using (env)
        {
            env.Main.OpenShortcutsCommand.Execute(null);
            Shots.Settle();
            Assert.IsType<ShortcutsViewModel>(screens.Last!.ScreenViewModel);
            Shots.Shot(screens.Last, "shell-shortcuts-" + language);
            screens.Last.Close();
            env.Main.OpenAboutCommand.Execute(null);
            Shots.Settle();
            Assert.IsType<AboutViewModel>(screens.Last!.ScreenViewModel);
            Shots.Shot(screens.Last, "shell-about-" + language);
            screens.Last.Close();
            window.Close();
        }
    }
}
