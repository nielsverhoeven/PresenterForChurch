// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Import;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>A song that was downloaded, opened or pasted and can be imported.</summary>
public sealed partial class SongSelectCandidate : ObservableObject
{
    /// <summary>Id of the song in the library with the same CCLI song number; null when it is new.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State))]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    private long? _existingSongId;

    /// <summary>True once this song was imported in this session.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State))]
    private bool _imported;

    /// <summary>Creates the candidate.</summary>
    public SongSelectCandidate(SongSelectSong parsed, string origin)
    {
        Parsed = parsed;
        Origin = origin;
    }

    /// <summary>The parsed song.</summary>
    public SongSelectSong Parsed { get; }

    /// <summary>File name, or the word for the clipboard.</summary>
    public string Origin { get; }

    /// <summary>Title.</summary>
    public string Title => Parsed.Song.Title;

    /// <summary>Authors, comma separated.</summary>
    public string Authors => string.Join(", ", Parsed.Song.Authors);

    /// <summary>CCLI song number, or a dash.</summary>
    public string CcliNumber => Parsed.Song.CcliNumber ?? "–";

    /// <summary>Copyright line.</summary>
    public string Copyright => Parsed.Song.Copyright ?? string.Empty;

    /// <summary>The section labels in order ("V1 V2 R B").</summary>
    public string Sections => string.Join("  ", Parsed.Song.Sections.Select(s => s.Label));

    /// <summary>Key and tempo when the file states them.</summary>
    public string Extra => string.Join(" · ", new[] { Parsed.Key, Parsed.Tempo }.Where(x => !string.IsNullOrEmpty(x)));

    /// <summary>One line for the list.</summary>
    public string Summary => Loc.Format("SongSelect.CandidateSummary", CcliNumber, Parsed.Song.Sections.Count, Origin);

    /// <summary>"New", "Already in the library" or "Imported".</summary>
    public string State => Imported ? Loc.Get("SongSelect.StateImported") : ExistingSongId is null ? Loc.Get("SongSelect.StateNew") : Loc.Get("SongSelect.StateExists");

    /// <summary>Text of the import button for this song.</summary>
    public string ActionText => ExistingSongId is null ? Loc.Get("SongSelect.Import") : Loc.Get("SongSelect.Replace");
}

/// <summary>
/// The "Import from SongSelect" screen: the SongSelect site in an embedded browser next to the songs the user downloaded there.
/// The user signs in, searches and presses the site's own download button; this screen only reads the downloaded file
/// (or a file or clipboard text the user hands over) and stores the song. It never reads the pages and sends no requests itself.
/// </summary>
public sealed partial class SongSelectViewModel : ObservableObject, IScreenViewModel, IDisposable
{
    /// <summary>Settings key of the watched download folder.</summary>
    public const string DownloadFolderKey = "songselect.download_folder";

    private readonly LibraryDatabase _db;
    private readonly ServiceWorkspace _workspace;
    private readonly IFilePicker _picker;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private SongSelectDownloadWatcher? _watcher;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(ImportText))]
    private SongSelectCandidate? _selected;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    private bool _busy;

    [ObservableProperty]
    private bool _addToService;

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private string _downloadFolder = string.Empty;

    [ObservableProperty]
    private string _watchStatus = string.Empty;

    /// <summary>The address the embedded browser shows (set by the view).</summary>
    [ObservableProperty]
    private string _address = string.Empty;

    /// <summary>False when no embedded browser is available on this computer.</summary>
    [ObservableProperty]
    private bool _browserAvailable = true;

    /// <summary>Creates the screen. Call <see cref="StartAsync"/> next.</summary>
    public SongSelectViewModel(LibraryDatabase db, ServiceWorkspace workspace, IFilePicker picker, IUiDispatcher ui, Action<Exception> onError)
    {
        _db = db;
        _workspace = workspace;
        _picker = picker;
        _ui = ui;
        _onError = onError;
        _addToService = workspace.Current is not null;
    }

    /// <summary>The page the browser opens.</summary>
    public static Uri StartPage { get; } = new("https://songselect.ccli.com/");

    /// <inheritdoc />
    public event Action? CloseRequested;

    /// <summary>Raised after a song was stored (the library list and the open service refresh).</summary>
    public event Action? SongsChanged;

    /// <summary>Opens an address in the user's own browser; replaced by tests.</summary>
    public Action<Uri> OpenExternal { get; set; } = OpenWithShell;

    /// <summary>Reads the clipboard text; set by the view.</summary>
    public Func<Task<string?>>? ReadClipboard { get; set; }

    /// <summary>The songs found, newest first.</summary>
    public ObservableCollection<SongSelectCandidate> Candidates { get; } = [];

    /// <summary>True when a song is selected.</summary>
    public bool HasSelection => Selected is not null;

    /// <summary>Text of the import button.</summary>
    public string ImportText => Selected?.ActionText ?? Loc.Get("SongSelect.Import");

    /// <summary>True when a service is open (the song can be added to it).</summary>
    public bool CanAddToService => _workspace.Current is not null;

    /// <summary>Reads the stored download folder and starts watching it.</summary>
    public async Task StartAsync()
    {
        string? stored = null;
        try
        {
            stored = await _db.Settings.GetAsync(DownloadFolderKey).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }

        Watch(string.IsNullOrWhiteSpace(stored) ? SongSelectDownloadWatcher.DefaultFolder() : stored);
    }

    /// <summary>True once the screen's window closed.</summary>
    public bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        IsDisposed = true;
        _watcher?.Dispose();
        _watcher = null;
    }

    private void Watch(string folder)
    {
        _watcher?.Dispose();
        var watcher = new SongSelectDownloadWatcher(folder);
        watcher.Found += d => _ = OfferAsync(d.Song, Path.GetFileName(d.Path));
        bool ok = watcher.Start();
        _watcher = watcher;
        _ui.Post(() =>
        {
            DownloadFolder = folder;
            WatchStatus = ok ? Loc.Format("SongSelect.Watching", folder) : Loc.Format("SongSelect.NotWatching", folder);
        });
    }

    /// <summary>Adds a parsed song to the list (replacing an earlier entry of the same song) and selects it.</summary>
    public async Task OfferAsync(SongSelectSong parsed, string origin)
    {
        var candidate = new SongSelectCandidate(parsed, origin);
        try
        {
            candidate.ExistingSongId = await SongSelectImporter.FindExistingAsync(_db, parsed.Song).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }

        _ui.Post(() =>
        {
            SongSelectCandidate? same = Candidates.FirstOrDefault(c =>
                c.Parsed.Song.CcliNumber is { } n ? n == parsed.Song.CcliNumber : c.Title == parsed.Song.Title && parsed.Song.CcliNumber is null);
            if (same is not null)
            {
                Candidates.Remove(same);
            }

            Candidates.Insert(0, candidate);
            Selected = candidate;
            Status = Loc.Format("SongSelect.Found", candidate.Title);
        });
    }

    private bool CanImport() => Selected is not null && !Busy;

    /// <summary>Stores the selected song in the library and, when asked, adds it to the open service.</summary>
    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        SongSelectCandidate? candidate = Selected;
        if (candidate is null)
        {
            return;
        }

        _ui.Post(() => Busy = true);
        try
        {
            SongSelectImportResult result = await SongSelectImporter.ImportAsync(_db, candidate.Parsed.Song, candidate.ExistingSongId).ConfigureAwait(false);

            // The song is stored from here on: a second press replaces it, also when adding it to the service fails below.
            _ui.Post(() => candidate.ExistingSongId = result.SongId);
            bool added = false;
            try
            {
                if (AddToService && _workspace.Current is not null)
                {
                    await _workspace.AddItemAsync(new SongItem(result.SongId)).ConfigureAwait(false);
                    added = true;
                }
            }
            finally
            {
                SongsChanged?.Invoke();
            }

            _ui.Post(() =>
            {
                candidate.Imported = true;
                OnPropertyChanged(nameof(ImportText));
                string key = result.Created ? "SongSelect.DoneCreated" : "SongSelect.DoneReplaced";
                Status = Loc.Format(key, candidate.Title) + (added ? " " + Loc.Get("SongSelect.DoneAdded") : string.Empty);
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
            _ui.Post(() => Status = Loc.Format("SongSelect.Failed", ex.Message));
        }
        finally
        {
            _ui.Post(() => Busy = false);
        }
    }

    /// <summary>Asks for a downloaded file and offers the song in it.</summary>
    [RelayCommand]
    private async Task OpenFileAsync()
    {
        string? path = await _picker.PickFileAsync(Loc.Get("SongSelect.PickFile"), SongSelectFile.Extensions.Select(e => "*" + e).ToArray()).ConfigureAwait(false);
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            SongSelectSong? song = await SongSelectFile.ReadAsync(path).ConfigureAwait(false);
            if (song is null)
            {
                _ui.Post(() => Status = Loc.Format("SongSelect.NotASong", Path.GetFileName(path)));
                return;
            }

            await OfferAsync(song, Path.GetFileName(path)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ui.Post(() => Status = Loc.Format("SongSelect.Failed", ex.Message));
        }
    }

    /// <summary>Offers the song in the clipboard text (the lyrics page's copy button).</summary>
    [RelayCommand]
    private async Task PasteAsync()
    {
        string? text = null;
        try
        {
            text = ReadClipboard is null ? null : await ReadClipboard().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or TimeoutException or NotSupportedException)
        {
            // The clipboard is held by another program: the same message as an empty one.
        }

        if (SongSelectFile.TryParse(text, null, out SongSelectSong? song) && song is not null)
        {
            await OfferAsync(song, Loc.Get("SongSelect.Clipboard")).ConfigureAwait(false);
        }
        else
        {
            _ui.Post(() => Status = Loc.Get("SongSelect.ClipboardEmpty"));
        }
    }

    /// <summary>Chooses another download folder to watch.</summary>
    [RelayCommand]
    private async Task PickFolderAsync()
    {
        string? folder = await _picker.PickFolderAsync(Loc.Get("SongSelect.PickFolder")).ConfigureAwait(false);
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        try
        {
            await _db.Settings.SetAsync(DownloadFolderKey, folder).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }

        Watch(folder);
    }

    /// <summary>Looks in the download folder again (for folders that report no changes).</summary>
    [RelayCommand]
    private async Task RescanAsync()
    {
        if (_watcher is { } watcher)
        {
            bool ok = await watcher.ScanAsync().ConfigureAwait(false);
            string folder = watcher.Folder;
            _ui.Post(() => WatchStatus = ok ? Loc.Format("SongSelect.Watching", folder) : Loc.Format("SongSelect.NotWatching", folder));
        }
    }

    /// <summary>Opens SongSelect in the user's own browser.</summary>
    [RelayCommand]
    private void OpenInBrowser()
    {
        try
        {
            OpenExternal(StartPage);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException or FileNotFoundException)
        {
            Status = Loc.Format("SongSelect.Failed", ex.Message);
        }
    }

    /// <summary>Closes the screen.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    private static void OpenWithShell(Uri uri)
    {
        using Process? p = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}
