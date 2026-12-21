// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>A song in the library list.</summary>
public sealed record SongRowViewModel(long Id, string Title, string Detail)
{
    /// <summary>Builds the row from a search result.</summary>
    public static SongRowViewModel From(SongSummary s)
    {
        string book = s.Songbook is { Length: > 0 } b && s.SongbookNumber is { } n ? $"{b} {n}" : string.Empty;
        string detail = string.Join(" · ", new[] { book, s.FirstLine ?? string.Empty }.Where(x => x.Length > 0));
        return new SongRowViewModel(s.Id, s.Title, detail);
    }
}

/// <summary>The LIBRARY panel: songs, Bible, text and media.</summary>
public sealed partial class LibraryViewModel : ObservableObject, IDisposable
{
    private readonly LibraryDatabase _db;
    private readonly ServiceWorkspace _workspace;
    private readonly IFilePicker _picker;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private CancellationTokenSource? _debounce;
    private int _searchGeneration;

    [ObservableProperty]
    private int _selectedTab;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private SongRowViewModel? _selectedSong;

    [ObservableProperty]
    private Bible? _selectedBible;

    [ObservableProperty]
    private string _referenceText = string.Empty;

    [ObservableProperty]
    private string _referenceFeedback = string.Empty;

    [ObservableProperty]
    private bool _referenceValid;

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
    }

    /// <summary>Raised when the search box should take focus (Ctrl+F).</summary>
    public event Action? SearchFocusRequested;

    /// <summary>Raised when the song editor should open for a song id (null = new song).</summary>
    public event Action<long?>? EditSongRequested;

    /// <summary>Search results (or the first songs when the box is empty).</summary>
    public ObservableCollection<SongRowViewModel> Songs { get; } = [];

    /// <summary>Installed Bible translations.</summary>
    public ObservableCollection<Bible> Bibles { get; } = [];

    /// <inheritdoc />
    public void Dispose()
    {
        _debounce?.Cancel();
        _debounce?.Dispose();
    }

    /// <summary>Moves focus to the search box on the Songs tab.</summary>
    public void FocusSearch()
    {
        SelectedTab = 0;
        SearchFocusRequested?.Invoke();
    }

    partial void OnSearchTextChanged(string value) => ScheduleSearch(value);

    private void ScheduleSearch(string text)
    {
        _debounce?.Cancel();
        _debounce = new CancellationTokenSource();
        CancellationToken ct = _debounce.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, ct).ConfigureAwait(false);
                await SearchNowAsync(text, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // A newer keystroke replaced this search.
            }
        }, ct);
    }

    /// <summary>Runs a search immediately (the debounce calls this).</summary>
    public async Task SearchNowAsync(string text, CancellationToken ct = default)
    {
        int generation = Interlocked.Increment(ref _searchGeneration);
        try
        {
            IReadOnlyList<SongSummary> found = string.IsNullOrWhiteSpace(text)
                ? await _db.Songs.ListAsync(0, 50, ct).ConfigureAwait(false)
                : await _db.Songs.SearchAsync(text, 50, ct).ConfigureAwait(false);
            _ui.Post(() =>
            {
                if (generation != _searchGeneration)
                {
                    return;
                }

                Songs.Clear();
                foreach (SongSummary s in found)
                {
                    Songs.Add(SongRowViewModel.From(s));
                }

                SelectedSong = Songs.FirstOrDefault();
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Reads the Bible translations.</summary>
    public async Task RefreshBiblesAsync()
    {
        try
        {
            IReadOnlyList<Bible> list = await _db.Bibles.ListAsync().ConfigureAwait(false);
            _ui.Post(() =>
            {
                string? keep = SelectedBible?.TranslationId;
                Bibles.Clear();
                foreach (Bible b in list)
                {
                    Bibles.Add(b);
                }

                SelectedBible = Bibles.FirstOrDefault(b => b.TranslationId == keep) ?? Bibles.FirstOrDefault();
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    partial void OnReferenceTextChanged(string value) => ValidateReference();

    partial void OnSelectedBibleChanged(Bible? value) => ValidateReference();

    private void ValidateReference()
    {
        if (string.IsNullOrWhiteSpace(ReferenceText))
        {
            ReferenceValid = false;
            ReferenceFeedback = string.Empty;
        }
        else if (BibleReference.TryParse(ReferenceText, out BibleReference? r))
        {
            ReferenceValid = SelectedBible is not null;
            ReferenceFeedback = r.Format(SelectedBible?.Language ?? Loc.Language);
        }
        else
        {
            ReferenceValid = false;
            ReferenceFeedback = Loc.Get("Library.ReferenceInvalid");
        }

        AddPassageCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Adds a song to the service.</summary>
    [RelayCommand]
    private async Task AddSongAsync(SongRowViewModel? row)
    {
        row ??= SelectedSong;
        if (row is not null)
        {
            await AddAsync(new SongItem(row.Id)).ConfigureAwait(false);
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

    /// <summary>Adds the Bible passage of the reference box.</summary>
    [RelayCommand(CanExecute = nameof(ReferenceValid))]
    private async Task AddPassageAsync()
    {
        if (SelectedBible is { } bible && BibleReference.TryParse(ReferenceText, out BibleReference? reference))
        {
            await AddAsync(new BiblePassageItem(bible.TranslationId, reference)).ConfigureAwait(false);
            _ui.Post(() => ReferenceText = string.Empty);
        }
    }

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
        string? path = await _picker.PickFileAsync(Loc.Get("Library.PickImage"), ["*.png", "*.jpg", "*.jpeg", "*.webp"]).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(path))
        {
            await AddAsync(new ImageItem(path)).ConfigureAwait(false);
        }
    }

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
