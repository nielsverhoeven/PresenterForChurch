// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Import;

namespace Pfc.Desktop.Tests;

/// <summary>The "Import from SongSelect" screen, with an invented download (no real lyrics).</summary>
public class SongSelectViewModelTests
{
    /// <summary>An invented lyrics download.</summary>
    public const string Download =
        "Invented Download\n\nVerse 1\nplaceholder line one\nplaceholder line two\n\nChorus\nplaceholder chorus\n\n" +
        "A. Writer | B. Composer\nCCLI Song # 9999101\n© 2004 Example Publishing\nCCLI License # 123456\n";

    private static SongSelectViewModel Screen(TestEnv env) =>
        new(env.Db, env.Main.Workspace, env.Picker, new ImmediateUiDispatcher(), _ => { });

    [Fact]
    public async Task A_downloaded_song_is_imported_and_added_to_the_open_service()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        using SongSelectViewModel vm = Screen(env);
        int changed = 0;
        vm.SongsChanged += () => changed++;
        Assert.False(vm.ImportCommand.CanExecute(null));
        Assert.True(vm.CanAddToService);
        Assert.True(vm.AddToService);
        int before = env.Main.Workspace.Current!.Items.Count;

        string file = Path.Combine(env.Dir, "invented-lyrics.txt");
        await File.WriteAllTextAsync(file, Download);
        env.Picker.File = file;
        await vm.OpenFileCommand.ExecuteAsync(null);

        SongSelectCandidate candidate = Assert.Single(vm.Candidates);
        Assert.Same(candidate, vm.Selected);
        Assert.Null(candidate.ExistingSongId);
        Assert.Equal("9999101", candidate.CcliNumber);
        Assert.Equal("A. Writer, B. Composer", candidate.Authors);
        Assert.Equal("V1  R", candidate.Sections);

        await vm.ImportCommand.ExecuteAsync(null);
        Assert.Equal(1, changed);
        Assert.True(candidate.Imported);
        long id = candidate.ExistingSongId!.Value;
        Song stored = (await env.Db.Songs.GetAsync(id))!;
        Assert.Equal("Invented Download", stored.Title);
        Assert.Equal("9999101", stored.CcliNumber);
        Assert.Equal("2004 Example Publishing", stored.Copyright);
        ServiceItem last = env.Main.Workspace.Current!.Items[^1];
        Assert.Equal(before + 1, env.Main.Workspace.Current.Items.Count);
        Assert.Equal(id, Assert.IsType<SongItem>(last).SongId);

        // The same song again is offered as a replacement of the stored one, not as a second copy.
        await vm.OfferAsync(candidate.Parsed, "again.txt");
        SongSelectCandidate again = Assert.Single(vm.Candidates);
        Assert.Equal(id, again.ExistingSongId);
        vm.AddToService = false;
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.Equal(before + 1, env.Main.Workspace.Current.Items.Count);
        Assert.Single(await env.Db.Songs.FindIdsByCcliNumberAsync("9999101"));
    }

    [Fact]
    public async Task Pasted_text_is_offered_and_other_text_is_refused()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        using SongSelectViewModel vm = Screen(env);
        vm.ReadClipboard = () => Task.FromResult<string?>("just one line");
        await vm.PasteCommand.ExecuteAsync(null);
        Assert.Empty(vm.Candidates);
        Assert.NotEqual(string.Empty, vm.Status);

        vm.ReadClipboard = () => Task.FromResult<string?>(Download);
        await vm.PasteCommand.ExecuteAsync(null);
        Assert.Equal("Invented Download", Assert.Single(vm.Candidates).Title);
    }

    [Fact]
    public async Task A_file_that_is_no_song_gives_a_message()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        using SongSelectViewModel vm = Screen(env);
        string file = Path.Combine(env.Dir, "empty.txt");
        await File.WriteAllTextAsync(file, "nothing");
        env.Picker.File = file;
        await vm.OpenFileCommand.ExecuteAsync(null);
        Assert.Empty(vm.Candidates);
        Assert.Contains("empty.txt", vm.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_download_folder_is_watched_and_can_be_changed()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        using SongSelectViewModel vm = Screen(env);
        string folder = Path.Combine(env.Dir, "downloads");
        Directory.CreateDirectory(folder);
        env.Picker.Folder = folder;
        await vm.PickFolderCommand.ExecuteAsync(null);
        Assert.Equal(folder, vm.DownloadFolder);
        Assert.Equal(folder, await env.Db.Settings.GetAsync(SongSelectViewModel.DownloadFolderKey));

        await File.WriteAllTextAsync(Path.Combine(folder, "invented.txt"), Download);
        try
        {
            await TestEnv.WaitForAsync(() => vm.Candidates.Count == 1, 4000);
        }
        catch (TimeoutException)
        {
            await vm.RescanCommand.ExecuteAsync(null);
            await TestEnv.WaitForAsync(() => vm.Candidates.Count == 1, 10000);
        }

        Assert.Equal("invented.txt", vm.Candidates[0].Origin);
    }

    [Fact]
    public async Task The_own_browser_opens_the_start_page()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        using SongSelectViewModel vm = Screen(env);
        Uri? opened = null;
        vm.OpenExternal = u => opened = u;
        vm.OpenInBrowserCommand.Execute(null);
        Assert.Equal(SongSelectViewModel.StartPage, opened);
        Assert.Equal("songselect.ccli.com", opened!.Host);
    }
}
