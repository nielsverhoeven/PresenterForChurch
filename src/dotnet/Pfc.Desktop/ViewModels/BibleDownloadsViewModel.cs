// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Bibles;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>One translation of the catalogue in the "Download free Bibles" list.</summary>
public sealed partial class BibleDownloadRowViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall), nameof(HasInstalledNote))]
    private bool _isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstalledNote))]
    private string _installedLicenceNote = string.Empty;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    /// <summary>Creates the row.</summary>
    public BibleDownloadRowViewModel(BibleCatalogEntry entry)
    {
        Entry = entry;
        string scope = entry.Scope switch
        {
            "Bible" => Loc.Get("Bible.Scope.Bible"),
            "New Testament" => Loc.Get("Bible.Scope.NewTestament"),
            "Part of the Bible" => Loc.Get("Bible.Scope.Part"),
            _ => entry.Scope,
        };
        string licence = entry.IsPublicDomain ? Loc.Get("Bible.Licence.PublicDomain") : entry.Licence;
        // The size is not known beforehand for a live list.
        Details = string.Join(" · ", entry.Bytes > 0 ? [scope, BibleDownloadsViewModel.Megabytes(entry.Bytes), licence] : new[] { scope, licence });
    }

    /// <summary>The catalogue entry.</summary>
    public BibleCatalogEntry Entry { get; }

    /// <summary>Name of the translation.</summary>
    public string Name => Entry.Name;

    /// <summary>Scope, size and licence on one line.</summary>
    public string Details { get; }

    /// <summary>What the operator should know about this file (numbering, completeness), or empty.</summary>
    public string Note => Entry.Note is { } note && !string.IsNullOrWhiteSpace(note)
        ? Translated("Bible.Note." + Entry.Id, note.Trim())
        : string.Empty;

    /// <summary>True when the entry has a note.</summary>
    public bool HasNote => Note.Length > 0;

    /// <summary>True when the installed translation has a licence note to show.</summary>
    public bool HasInstalledNote => IsInstalled && InstalledLicenceNote.Length > 0;

    /// <summary>True when there is a status line to show.</summary>
    public bool HasStatus => Status.Length > 0;

    /// <summary>True when the translation can be chosen for download.</summary>
    public bool CanInstall => !IsInstalled && !IsBusy;

    /// <summary>Accessible name of the row's check box.</summary>
    public string CheckName => Loc.Format("Bible.Download.Choose", Name);

    /// <summary>True when the search text occurs in the language (as shown or in English), a name or the id; accents do not matter.</summary>
    internal bool Matches(string search, string languageName) =>
        new[] { languageName, Entry.LanguageName, Name, Note, Entry.Id }.Any(t =>
            CultureInfo.InvariantCulture.CompareInfo.IndexOf(t, search, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);

    // Catalogue texts have a key per entry or language; an entry the tables do not know yet keeps the catalogue's English.
    internal static string Translated(string key, string fallback)
    {
        string text = Loc.Get(key);
        return text == key ? fallback : text;
    }
}

/// <summary>The translations of one language.</summary>
public sealed record BibleLanguageGroup(string LanguageName, IReadOnlyList<BibleDownloadRowViewModel> Rows);

/// <summary>
/// The "Download free Bibles" page of the Bible workspace: the catalogue of <c>Pfc.Bibles</c> grouped by language, with what is
/// installed, and installing with progress and cancel. Downloading is network and disk work on background threads; nothing here
/// is called from the live path, and a failed or cancelled download leaves the library as it was.
/// </summary>
public sealed partial class BibleDownloadsViewModel : ObservableObject, IDisposable
{
    private readonly LibraryDatabase _db;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private HttpClient? _http;
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _cancel;
    private Dictionary<string, BibleDownloadRowViewModel> _rows = new(StringComparer.Ordinal);
    private bool _disposed;
    private IReadOnlyList<BibleLanguageGroup> _all = [];
    private BibleCatalog? _live;
    private BibleCatalog? _shown;

    [ObservableProperty]
    private IReadOnlyList<BibleLanguageGroup> _groups = [];

    /// <summary>What is typed in the search box.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>0: the catalogue that ships with the application; 1: the live list of eBible.org.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceLine), nameof(ShowFetching))]
    private int _sourceIndex;

    /// <summary>True while the live list is being fetched.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFetching))]
    private bool _isFetching;

    /// <summary>Why the live list could not be fetched, or empty.</summary>
    [ObservableProperty]
    private string _fetchError = string.Empty;

    /// <summary>True when the search leaves nothing over.</summary>
    [ObservableProperty]
    private bool _hasNoMatch;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(InstallCheckedCommand), nameof(CancelCommand))]
    [NotifyPropertyChangedFor(nameof(CanChooseSource))]
    private bool _isInstalling;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCheckedCommand))]
    private int _checkedCount;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private string _result = string.Empty;

    [ObservableProperty]
    private bool _resultIsError;

    /// <summary>Creates the page. Nothing is read until <see cref="LoadAsync"/>.</summary>
    public BibleDownloadsViewModel(LibraryDatabase db, IUiDispatcher ui, Action<Exception> onError)
    {
        _db = db;
        _ui = ui;
        _onError = onError;
    }

    /// <summary>Raised (from a background thread) when at least one translation was installed.</summary>
    public event Action? BiblesChanged;

    /// <summary>Makes the HTTP client for the downloads; tests put a fake server here.</summary>
    internal Func<HttpClient> HttpFactory { get; set; } = BibleDownloader.CreateHttpClient;

    /// <summary>The catalogue; null is the one that ships with the application.</summary>
    internal BibleCatalog? Catalog { get; set; }

    /// <summary>The names in the source list.</summary>
    public IReadOnlyList<string> Sources { get; } = [Loc.Get("Bible.Download.SourceBuiltIn"), Loc.Format("Bible.Download.SourceLive", EbibleCatalog.SourceName)];

    /// <summary>The source cannot be changed while a download runs.</summary>
    public bool CanChooseSource => !IsInstalling;

    /// <summary>True while the chosen source waits for its list.</summary>
    public bool ShowFetching => IsFetching && IsLive;

    private bool IsLive => SourceIndex == 1;

    /// <summary>Where the files come from, for the line under the title.</summary>
    public string SourceLine
    {
        get
        {
            if (IsLive)
            {
                return Loc.Format("Bible.Download.LiveNote", EbibleCatalog.SourceName);
            }

            BibleCatalogSource source = (Catalog ?? BibleCatalog.Default).Source;
            return Loc.Format("Bible.Download.Source", source.Name, source.LicencesCheckedOn);
        }
    }

    /// <summary>A size in megabytes, in the notation of the interface language.</summary>
    public static string Megabytes(long bytes) =>
        Loc.Format("Bible.Download.Megabytes", (bytes / 1048576.0).ToString("0.0", CultureInfo.GetCultureInfo(Loc.Language)));

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
        _cancel?.Cancel();
        _closing.Cancel();
        _closing.Dispose();
        _http?.Dispose();
        _http = null;
    }

    private BibleDownloader Downloader() => new(_db.Bibles, _http ??= HttpFactory());

    partial void OnSourceIndexChanged(int value) => _ = LoadAsync();

    partial void OnSearchTextChanged(string value) => ApplySearch();

    /// <summary>
    /// Reads the catalogue and what is installed. The network is only used for the live list, which is fetched once and kept until
    /// the application closes.
    /// </summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        bool live = IsLive;
        FetchError = string.Empty;
        BibleCatalog catalog = Catalog ?? BibleCatalog.Default;
        if (live)
        {
            if (_live is null && !await FetchAsync().ConfigureAwait(false))
            {
                return;
            }

            catalog = _live!;
        }

        try
        {
            IReadOnlyList<Bible> installed = await _db.Bibles.ListAsync().ConfigureAwait(false);
            _ui.Post(() =>
            {
                // Someone can have chosen the other source in the meantime.
                if (live == IsLive)
                {
                    ApplyStatus(catalog, installed);
                }
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    private async Task<bool> FetchAsync()
    {
        // The rows of the other source must not stay under this one. A fetch that runs already shows its list when it is done.
        SetRows([], null);
        if (IsFetching || _disposed)
        {
            return false;
        }

        IsFetching = true;
        string error = string.Empty;
        try
        {
            HttpClient http = _http ??= HttpFactory();
            _live = await Task.Run(() => EbibleCatalog.FetchAsync(http, _closing.Token)).ConfigureAwait(false);
            return true;
        }
        catch (BibleDownloadException ex)
        {
            error = Describe(ex);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // the application closes
        }
        finally
        {
            _ui.Post(() =>
            {
                IsFetching = false;
                FetchError = IsLive ? error : string.Empty;
            });
        }

        return false;
    }

    private void ApplySearch()
    {
        string search = SearchText.Trim();
        Groups = search.Length == 0 ? _all
            : [.. _all.Select(g => g with { Rows = [.. g.Rows.Where(r => r.Matches(search, g.LanguageName))] }).Where(g => g.Rows.Count > 0)];
        HasNoMatch = Groups.Count == 0 && _all.Count > 0;
    }

    private void SetRows(IReadOnlyList<BibleCatalogEntry> entries, BibleCatalog? catalog)
    {
        foreach (BibleDownloadRowViewModel old in _rows.Values)
        {
            old.PropertyChanged -= OnRowChanged;
        }

        _shown = catalog;
        _rows = entries.ToDictionary(e => e.Id, e => new BibleDownloadRowViewModel(e), StringComparer.Ordinal);
        foreach (BibleDownloadRowViewModel row in _rows.Values)
        {
            row.PropertyChanged += OnRowChanged;
        }

        // Catalogue order, which puts Dutch and English first; a language keeps the place of its first translation.
        _all = [.. entries.GroupBy(e => e.LanguageName, StringComparer.Ordinal)
            .Select(g => new BibleLanguageGroup(
                BibleDownloadRowViewModel.Translated("Bible.Language." + g.First().Language, g.Key), [.. g.Select(e => _rows[e.Id])]))];
        ApplySearch();
        UpdateCounts();
    }

    private void ApplyStatus(BibleCatalog catalog, IReadOnlyList<Bible> installed)
    {
        var byId = installed.ToDictionary(b => b.TranslationId, StringComparer.Ordinal);
        if (!ReferenceEquals(_shown, catalog))
        {
            SetRows(catalog.Translations, catalog);
            OnPropertyChanged(nameof(SourceLine));
        }

        foreach (BibleDownloadRowViewModel row in _rows.Values)
        {
            Bible? bible = byId.GetValueOrDefault(row.Entry.Id);
            row.IsInstalled = bible is not null;
            row.InstalledLicenceNote = bible?.LicenceNote?.Trim() ?? string.Empty;
            if (row.IsInstalled)
            {
                row.IsChecked = false;
                if (!row.HasError && !row.IsBusy)
                {
                    row.Status = string.Empty;
                }
            }
        }

        UpdateCounts();
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BibleDownloadRowViewModel.IsChecked) or nameof(BibleDownloadRowViewModel.IsInstalled))
        {
            UpdateCounts();
        }
    }

    private void UpdateCounts()
    {
        CheckedCount = _rows.Values.Count(r => r.IsChecked && !r.IsInstalled);
        Summary = _rows.Count == 0 ? string.Empty : Loc.Format("Bible.Download.Summary", _rows.Values.Count(r => r.IsInstalled), _rows.Count);
    }

    private bool CanStart() => !IsInstalling;

    private bool CanStartChecked() => !IsInstalling && CheckedCount > 0;

    /// <summary>Downloads one translation.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task InstallAsync(BibleDownloadRowViewModel? row) =>
        row is null || row.IsInstalled ? Task.CompletedTask : RunAsync([row]);

    /// <summary>Downloads the translations that are ticked, one after another.</summary>
    [RelayCommand(CanExecute = nameof(CanStartChecked))]
    private Task InstallCheckedAsync() =>
        RunAsync([.. _all.SelectMany(g => g.Rows).Where(r => r.IsChecked && !r.IsInstalled)]);

    /// <summary>Stops the running download; translations that are already installed stay.</summary>
    [RelayCommand(CanExecute = nameof(IsInstalling))]
    private void Cancel() => _cancel?.Cancel();

    private async Task RunAsync(IReadOnlyList<BibleDownloadRowViewModel> rows)
    {
        if (IsInstalling || rows.Count == 0 || _disposed)
        {
            return;
        }

        IsInstalling = true;
        Result = string.Empty;
        ResultIsError = false;
        foreach (BibleDownloadRowViewModel row in rows)
        {
            row.IsBusy = true;
            row.IsDownloading = false;
            row.HasError = false;
            row.Progress = 0;
            row.Status = Loc.Get("Bible.Download.Waiting");
        }

        var cancel = new CancellationTokenSource();
        _cancel = cancel;
        IReadOnlyList<BibleInstallResult> results = [];
        bool cancelled = false;
        string? failure = null;
        try
        {
            var progress = new UiProgress(this);
            // Task.Run: also the first, synchronous part of the download stays off the UI thread.
            results = await Task.Run(() => Downloader().InstallManyAsync(rows.Select(r => r.Entry), skipInstalled: true, progress, cancel.Token), cancel.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (BibleDownloadException ex)
        {
            failure = Describe(ex);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException or HttpRequestException or IOException)
        {
            failure = ex.Message;
        }

        IReadOnlyList<Bible> installed = [];
        try
        {
            installed = await _db.Bibles.ListAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }

        var have = installed.Select(b => b.TranslationId).ToHashSet(StringComparer.Ordinal);
        int done = rows.Count(r => have.Contains(r.Entry.Id));
        _ui.Post(() =>
        {
            var errors = results.Where(r => !r.Succeeded).ToDictionary(r => r.Entry.Id, r => r.Failure is { } f ? Describe(f) : r.Error ?? string.Empty, StringComparer.Ordinal);
            foreach (BibleDownloadRowViewModel row in rows)
            {
                row.IsBusy = false;
                row.IsDownloading = false;
                if (have.Contains(row.Entry.Id))
                {
                    row.HasError = false;
                    row.Status = string.Empty;
                }
                else if (errors.TryGetValue(row.Entry.Id, out string? error))
                {
                    row.HasError = true;
                    row.Status = error;
                }
                else if (failure is not null)
                {
                    row.HasError = true;
                    row.Status = failure;
                }
                else
                {
                    row.Status = cancelled ? Loc.Get("Bible.Download.Cancelled") : string.Empty;
                }
            }

            ApplyStatus(_shown ?? Catalog ?? BibleCatalog.Default, installed);
            int failed = rows.Count(r => r.HasError);
            ResultIsError = failed > 0;
            Result = cancelled ? Loc.Format("Bible.Download.ResultCancelled", done)
                : failed > 0 ? Loc.Format("Bible.Download.ResultFailed", done, failed)
                : Loc.Format("Bible.Download.ResultDone", done);
            IsInstalling = false;
            if (ReferenceEquals(_cancel, cancel))
            {
                _cancel = null;
            }

            cancel.Dispose();
        });

        if (done > 0)
        {
            BiblesChanged?.Invoke();
        }
    }

    /// <summary>The failure in the interface language; a reason without a text keeps the downloader's English message.</summary>
    internal static string Describe(BibleDownloadException ex)
    {
        string key = "Bible.Error." + ex.Error;
        return Loc.Get(key) == key ? ex.Message : Loc.Format(key, ex.TranslationName, ex.Detail);
    }

    private void Report(BibleInstallProgress p)
    {
        if (!_rows.TryGetValue(p.TranslationId, out BibleDownloadRowViewModel? row) || !row.IsBusy)
        {
            return;
        }

        row.IsDownloading = p.Stage == BibleInstallStage.Downloading;
        switch (p.Stage)
        {
            case BibleInstallStage.Downloading:
                row.Progress = p.BytesTotal > 0 ? Math.Clamp(100.0 * p.BytesDone / p.BytesTotal, 0, 100) : 0;
                if (p.BytesTotal > 0)
                {
                    row.Status = Loc.Format("Bible.Download.Downloading", Megabytes(p.BytesDone), Megabytes(p.BytesTotal));
                }

                break;
            case BibleInstallStage.Verifying:
                row.Progress = 100;
                row.Status = Loc.Get("Bible.Download.Verifying");
                break;
            case BibleInstallStage.Importing:
                row.Progress = 100;
                row.Status = Loc.Get("Bible.Download.Importing");
                break;
            case BibleInstallStage.Done:
                row.Progress = 100;
                row.Status = Loc.Get("Bible.Download.Done");
                break;
            case BibleInstallStage.Failed:
                row.HasError = true;
                row.Status = Loc.Get("Bible.Download.Failed");
                break;
        }
    }

    /// <summary>Brings the downloader's progress, which is reported on background threads, to the UI thread.</summary>
    private sealed class UiProgress(BibleDownloadsViewModel owner) : IProgress<BibleInstallProgress>
    {
        public void Report(BibleInstallProgress value) => owner._ui.Post(() => owner.Report(value));
    }
}
