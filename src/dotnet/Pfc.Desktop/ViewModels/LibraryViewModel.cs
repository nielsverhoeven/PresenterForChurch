// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>A song in the contents list: number and title on one line.</summary>
/// <param name="Id">Song id.</param>
/// <param name="Title">Title.</param>
/// <param name="Detail">Songbook and number, shown after the title when the list holds songs of several songbooks.</param>
/// <param name="Number">Number in the songbook, shown before the title when the list holds one songbook.</param>
/// <param name="FirstLine">First line of the song when a search found it (tooltip).</param>
public sealed record SongRowViewModel(long Id, string Title, string Detail, string Number = "", string? FirstLine = null)
{
    /// <summary>Builds the row from a search result, for a list of all songs.</summary>
    public static SongRowViewModel From(SongSummary s) => From(s, false);

    /// <summary>Builds the row; <paramref name="inSongbook"/> says that the list holds one songbook only.</summary>
    public static SongRowViewModel From(SongSummary s, bool inSongbook)
    {
        ArgumentNullException.ThrowIfNull(s);
        string number = s.SongbookNumber is { } n ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
        string book = s.Songbook is { Length: > 0 } b ? $"{b} {number}".Trim() : string.Empty;
        return new SongRowViewModel(s.Id, s.Title, inSongbook ? string.Empty : book, inSongbook ? number : string.Empty, string.IsNullOrWhiteSpace(s.FirstLine) ? null : s.FirstLine);
    }
}

/// <summary>
/// The library: its sources (all songs, one per songbook, texts, pictures), the songs of the chosen source with the
/// search, and the actions that add something to the service.
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject, IDisposable
{
    /// <summary>The most songs a search shows; the count says when there are more.</summary>
    public const int MaxSearchResults = 500;

    private readonly LibraryDatabase _db;
    private readonly ServiceWorkspace _workspace;
    private readonly IFilePicker _picker;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private CancellationTokenSource? _pending;
    private int _searchGeneration;
    private IReadOnlyList<SongRowViewModel> _selectedSongs = [];
    private bool _quiet;

    /// <summary>The kind of library source that is shown: 0 songs, 2 text, 3 pictures (1 was the Bible form, which is the Bible workspace now).</summary>
    [ObservableProperty]
    private int _selectedTab;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private SongRowViewModel? _selectedSong;

    /// <summary>The songs of the chosen source, or what the search found in it. Replaced as a whole.</summary>
    [ObservableProperty]
    private IReadOnlyList<SongRowViewModel> _songs = [];

    /// <summary>The songbook whose songs are listed; null lists all songs.</summary>
    [ObservableProperty]
    private string? _songbook;

    /// <summary>The number of songs listed, as text; ends in + when the search found more than it shows.</summary>
    [ObservableProperty]
    private string _songCountText = string.Empty;

    [ObservableProperty]
    private string _textTitle = string.Empty;

    [ObservableProperty]
    private string _textBody = string.Empty;

    /// <summary>Creates the library panel.</summary>
    public LibraryViewModel(LibraryDatabase db, ServiceWorkspace workspace, IFilePicker picker, IUiDispatcher ui, Action<Exception> onError)
    {
        _db = db;
        _workspace = workspace;
        _picker = picker;
        _ui = ui;
        _onError = onError;
        Sources =
        [
            new SourceRowViewModel { Kind = SourceKind.AllSongs, Title = Loc.Get("Sources.AllSongs") },
            new SourceRowViewModel { Kind = SourceKind.Texts, Title = Loc.Get("Sources.Texts") },
            new SourceRowViewModel { Kind = SourceKind.Pictures, Title = Loc.Get("Sources.Pictures") },
        ];
    }

    /// <summary>Raised when the search box should take focus (Ctrl+F).</summary>
    public event Action? SearchFocusRequested;

    /// <summary>Raised when the song editor should open for a song id (null = new song).</summary>
    public event Action<long?>? EditSongRequested;

    /// <summary>The sources of the library: all songs, one per songbook, texts and pictures.</summary>
    public ObservableCollection<SourceRowViewModel> Sources { get; }

    /// <summary>Installed Bible translations (read at start-up, after an import and after a sync; the Bible workspace follows this list).</summary>
    public ObservableCollection<Bible> Bibles { get; } = [];

    /// <summary>
    /// All selected songs (the list allows several). The view sets it; a selection made from code through
    /// <see cref="SelectedSong"/> wins when the two differ.
    /// </summary>
    public IReadOnlyList<SongRowViewModel> SelectedSongs
    {
        get => SelectedSong is { } one && !_selectedSongs.Contains(one) ? [one] : SelectedSong is null ? [] : _selectedSongs;
        set => _selectedSongs = value ?? [];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _pending?.Cancel();
        _pending?.Dispose();
    }

    /// <summary>Ctrl+F: the search covers the whole library, whatever source was chosen, and the search box takes focus.</summary>
    public void FocusSearch()
    {
        SelectedTab = 0;
        if (Songbook is not null)
        {
            _ = ShowSongsAsync(null);
        }

        SearchFocusRequested?.Invoke();
    }

    /// <summary>Lists the songs of a songbook, or all songs (null), with an empty search box.</summary>
    public Task ShowSongsAsync(string? songbook, CancellationToken ct = default)
    {
        _quiet = true;
        try
        {
            Songbook = songbook;
            SearchText = string.Empty;
        }
        finally
        {
            _quiet = false;
        }

        return SearchNowAsync(string.Empty, ct);
    }

    partial void OnSearchTextChanged(string value)
    {
        if (_quiet)
        {
            return;
        }

        // No waiting for the typist to pause: a search takes a few milliseconds, and a newer keystroke cancels the older search.
        CancellationTokenSource next = new();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _pending, next);
        previous?.Cancel();
        previous?.Dispose();
        CancellationToken ct = next.Token;
        // The turn is taken here, in the order of the keystrokes; the searches themselves may start in any order.
        int generation = Interlocked.Increment(ref _searchGeneration);
        _ = Task.Run(() => SearchCoreAsync(value, false, generation, ct), CancellationToken.None);
    }

    /// <summary>Lists or searches the songs of the chosen source immediately, and reads the sources and their counts again.</summary>
    public Task SearchNowAsync(string text, CancellationToken ct = default) =>
        SearchCoreAsync(text, true, Interlocked.Increment(ref _searchGeneration), ct);

    private async Task SearchCoreAsync(string text, bool refreshSources, int generation, CancellationToken ct)
    {
        string? songbook = Songbook;
        try
        {
            bool searching = !string.IsNullOrWhiteSpace(text);
            IReadOnlyList<SongSummary> found = searching
                ? await _db.Songs.SearchInSongbookAsync(text, songbook, MaxSearchResults + 1, ct).ConfigureAwait(false)
                : songbook is null
                    ? await _db.Songs.ListAsync(0, int.MaxValue, ct).ConfigureAwait(false)
                    : await _db.Songs.ListBySongbookAsync(songbook, 0, int.MaxValue, ct).ConfigureAwait(false);
            bool more = searching && found.Count > MaxSearchResults;
            var rows = new SongRowViewModel[more ? MaxSearchResults : found.Count];
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i] = SongRowViewModel.From(found[i], songbook is not null);
            }

            string count = rows.Length.ToString(System.Globalization.CultureInfo.CurrentCulture) + (more ? "+" : string.Empty);
            _ui.Post(() =>
            {
                if (generation != _searchGeneration)
                {
                    return;
                }

                Songs = rows;
                SongCountText = count;
                SelectedSong = rows.Length > 0 ? rows[0] : null;
            });
            if (refreshSources)
            {
                await RefreshSourcesAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer keystroke replaced this search.
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Reads the songbooks and the number of songs of each source.</summary>
    public async Task RefreshSourcesAsync(CancellationToken ct = default)
    {
        try
        {
            long all = await _db.Songs.CountAsync(ct).ConfigureAwait(false);
            IReadOnlyList<SongbookSummary> books = await _db.Songs.ListSongbooksAsync(ct).ConfigureAwait(false);
            _ui.Post(() => ReplaceSources(all, books));
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    private void ReplaceSources(long all, IReadOnlyList<SongbookSummary> books)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        Sources[0].CountText = all.ToString(culture);
        for (int i = Sources.Count - 1; i >= 0; i--)
        {
            if (Sources[i].Kind == SourceKind.Songbook && books.All(b => !SameBook(b.Name, Sources[i].Songbook)))
            {
                Sources.RemoveAt(i);
            }
        }

        for (int i = 0; i < books.Count; i++)
        {
            SourceRowViewModel? row = Sources.FirstOrDefault(r => r.Kind == SourceKind.Songbook && SameBook(books[i].Name, r.Songbook));
            if (row is null)
            {
                row = new SourceRowViewModel { Kind = SourceKind.Songbook, Songbook = books[i].Name, Title = books[i].Name };
                Sources.Insert(1 + i, row);
            }
            else if (Sources.IndexOf(row) != 1 + i)
            {
                Sources.Move(Sources.IndexOf(row), 1 + i);
            }

            row.CountText = books[i].Count.ToString(culture);
        }

        SourcesListed?.Invoke();
    }

    /// <summary>Raised (UI thread) after the sources were read again.</summary>
    public event Action? SourcesListed;

    private static bool SameBook(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the Bible translations.</summary>
    public async Task RefreshBiblesAsync()
    {
        try
        {
            IReadOnlyList<Bible> list = await _db.Bibles.ListAsync().ConfigureAwait(false);
            _ui.Post(() =>
            {
                Bibles.Clear();
                foreach (Bible b in list)
                {
                    Bibles.Add(b);
                }
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Adds a song to the open service; without a parameter all selected songs, in the order of the list.</summary>
    [RelayCommand]
    private Task AddSongAsync(SongRowViewModel? row) => AddSongsAsync(row is not null ? [row] : SelectedSongs);

    /// <summary>
    /// Adds songs at the end of a service: the open one, or the one with <paramref name="serviceId"/>, which is then changed in
    /// the library without being opened.
    /// </summary>
    public async Task AddSongsAsync(IReadOnlyList<SongRowViewModel> rows, long? serviceId = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ServiceItem[] items = [.. rows.Select(r => new SongItem(r.Id))];
        try
        {
            if (serviceId is { } id)
            {
                await _workspace.AddItemsToServiceAsync(id, items).ConfigureAwait(false);
            }
            else
            {
                await _workspace.AddItemsAsync(items).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Opens the song editor for the selected song.</summary>
    [RelayCommand]
    private void EditSong(SongRowViewModel? row)
    {
        row ??= SelectedSong;
        if (row is not null)
        {
            EditSongRequested?.Invoke(row.Id);
        }
    }

    /// <summary>Opens the song editor for a new song.</summary>
    [RelayCommand]
    private void NewSong() => EditSongRequested?.Invoke(null);

    /// <summary>Adds a text-slides item: slides are separated by blank lines.</summary>
    [RelayCommand]
    private async Task AddTextAsync()
    {
        IReadOnlyList<string> slides = SplitSlides(TextBody);
        if (slides.Count == 0)
        {
            return;
        }

        string title = string.IsNullOrWhiteSpace(TextTitle) ? Loc.Get("Library.TextDefaultTitle") : TextTitle.Trim();
        await AddAsync(new TextSlidesItem(title, slides)).ConfigureAwait(false);
        _ui.Post(() =>
        {
            TextTitle = string.Empty;
            TextBody = string.Empty;
        });
    }

    /// <summary>Splits text into slides on blank lines.</summary>
    public static IReadOnlyList<string> SplitSlides(string? text) =>
        System.Text.RegularExpressions.Regex.Split((text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim(), @"\n[ \t]*\n+")
            .Select(s => s.Trim('\n', ' ', '\t'))
            .Where(s => s.Length > 0)
            .ToArray();

    /// <summary>Asks for an image file and adds it as an item.</summary>
    [RelayCommand]
    private async Task AddImageAsync()
    {
        string? path = await _picker.PickFileAsync(Loc.Get("Library.PickImage"), MediaLibrary.PicturePatterns).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(path))
        {
            await AddPicturesAsync([path]).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Adds picture files, in the order given: to the open service before the item with <paramref name="beforeItemId"/> (null = at
    /// the end), or at the end of the service with <paramref name="serviceId"/>. Each file is copied next to the library first.
    /// Files that cannot be shown or read are left out, and <see cref="NoticeRaised"/> says which.
    /// </summary>
    public async Task AddPicturesAsync(IReadOnlyList<string> paths, string? beforeItemId = null, long? serviceId = null)
    {
        ArgumentNullException.ThrowIfNull(paths);

        // The service that is open now: the copying may take a while, and another one may be opened meanwhile.
        if ((serviceId ?? _workspace.Current?.Id) is not { } target)
        {
            return;
        }

        var items = new List<ServiceItem>();
        var otherKind = new List<string>();
        var unreadable = new List<string>();
        bool added = true;
        try
        {
            // In the background from the first look at the files: they may be on a disk or a share that does not answer.
            await Task.Run(async () =>
            {
                foreach (string path in paths)
                {
                    string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                    if (!MediaLibrary.IsPicture(path) || Directory.Exists(path))
                    {
                        otherKind.Add(name);
                        continue;
                    }

                    try
                    {
                        items.Add(new ImageItem(await MediaLibrary.KeepAsync(_db.Path, path).ConfigureAwait(false)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                    {
                        unreadable.Add($"{name} ({ex.Message})");
                    }
                }
            }).ConfigureAwait(false);
            if (items.Count > 0)
            {
                added = await _workspace.InsertItemsAsync(target, items, beforeItemId).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
            return;
        }

        string[] notices =
        [
            .. added ? [] : new[] { Loc.Get("Sources.Drop.ServiceGone") },
            .. otherKind.Count > 0 ? new[] { Loc.Format("Sources.Drop.NotPictures", string.Join(", ", otherKind)) } : [],
            .. unreadable.Count > 0 ? new[] { Loc.Format("Sources.Drop.Unreadable", string.Join(", ", unreadable)) } : [],
        ];
        if (notices.Length > 0)
        {
            NoticeRaised?.Invoke(string.Join(" ", notices));
        }
    }

    /// <summary>Raised (from any thread) with a message for the operator.</summary>
    public event Action<string>? NoticeRaised;

    private async Task AddAsync(ServiceItem item)
    {
        try
        {
            await _workspace.AddItemAsync(item).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }
}
