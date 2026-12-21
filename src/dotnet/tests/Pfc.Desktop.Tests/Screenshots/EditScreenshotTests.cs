// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Headless.XUnit;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Domain;

namespace Pfc.Desktop.Tests;

/// <summary>The song editor and the themes.</summary>
public class EditScreenshotTests
{
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Song_editor_and_themes_render(string language)
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync(language);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);

            await env.Main.OpenSongEditorAsync(env.Song1);
            Shots.Settle();
            Shots.Shot(screens.Last!, "song-editor-" + language);
            screens.Last!.Close();

            await env.Main.OpenThemesCommand.ExecuteAsync(null);
            Shots.Settle();
            await TestEnv.WaitForAsync(() => ((ThemesViewModel)screens.Last!.ScreenViewModel).SelectedTheme is not null);
            Shots.Settle();
            Shots.Shot(screens.Last!, "themes-" + language);
            screens.Last!.Close();

            window.Close();
        }
    }
}
