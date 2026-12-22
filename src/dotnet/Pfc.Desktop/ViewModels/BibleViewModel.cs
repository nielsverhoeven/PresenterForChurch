// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>A book in the book list of the Bible workspace.</summary>
public sealed record BibleBookRow(int Number, string Name)
{
    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>A chapter to click.</summary>
public sealed partial class BibleChapterRow(int number) : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Chapter number.</summary>
    public int Number { get; } = number;

    /// <summary>The number as text.</summary>
    public string Text { get; } = number.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A verse to click, with its text.</summary>
public sealed partial class BibleVerseRow(int number, string text) : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Verse number.</summary>
    public int Number { get; } = number;

    /// <summary>The number as text.</summary>
    public string NumberText { get; } = number.ToString(CultureInfo.InvariantCulture);

    /// <summary>The text of the verse.</summary>
    public string Text { get; } = text;

    /// <summary>Accessible description.</summary>
    public string Description => NumberText + " " + Text;
}

/// <summary>A slide of the passage, drawn in the current theme.</summary>
public sealed record BibleSlideViewModel(Slide Slide, Theme Theme)
{
    /// <summary>Accessible description.</summary>
    public string Description => Slide.Label + ": " + Slide.Text.Replace('\n', ' ');
}

/// <summary>
/// The Bible workspace (work package UX7): choose a translation, type a reference or click book, chapter and verses, see the
/// passage as slides in the current theme, and add it to the service or show it at once. Looking up never changes what is live;
/// "Show now" goes through <see cref="ShowController.Execute"/> like every other live action (G-6). All reading from the library
/// runs off the UI thread (G-5); results are applied on the UI thread and a newer lookup replaces an older one.
/// </summary>
public sealed partial class BibleViewModel : ObservableObject, IDisposable
{
    /// <summary>The longest passage that is shown at once (the longest chapter of the Bible has 176 verses).</summary>
    public const int MaxVerses = 200;

    /// <summary>Setting in which the last chosen translation is remembered.</summary>
    public const string TranslationSetting = "bible.translation";

    private readonly LibraryDatabase _db;
    private readonly ServiceWorkspace _workspace;
    private readonly ShowController _show;
    private readonly ThemeCache _themes;
    private readonly UiPreferences _prefs;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private volatile OutlineCache? _outline;
    private BibleVerseRow[] _shownRows = [];
    private BibleReference? _current;
    private string? _currentTranslationId;
    private string? _wantedTranslationId;
    private int _anchorVerse;
    private int _generation;
    private int _refreshRequests;
    private Task _remembering = Task.CompletedTask; // the last write of the chosen translation (UI thread)
    private int _refreshShown; // the newest refresh whose list is on screen (UI thread)
    private int _refreshPending;
    private int _reloadPending;
    private bool _applying;
    private bool _settingLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LicenceNote), nameof(HasLicenceNote))]
    private Bible? _selectedTranslation;

    [ObservableProperty]
    private string _referenceText = string.Empty;

    [ObservableProperty]
    private string _feedback = string.Empty;

    [ObservableProperty]
    private bool _feedbackIsError;

    [ObservableProperty]
    private BibleBookRow? _selectedBook;

    [ObservableProperty]
    private string _passageTitle = string.Empty;

    [ObservableProperty]
    private string _passageSubtitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(ShowLookup))]
    private bool _hasTranslations;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(ShowLookup))]
    private bool _isLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(ShowLookup))]
    private bool _isDownloadsOpen;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddToServiceCommand), nameof(ShowNowCommand), nameof(PreviousPassageCommand), nameof(NextPassageCommand))]
    private bool _hasPassage;

    /// <summary>Creates the view model. Call <see cref="RefreshTranslationsAsync"/> to fill it.</summary>
    public BibleViewModel(LibraryDatabase db, ServiceWorkspace workspace, ShowController show, ThemeCache themes, UiPreferences prefs,
        IUiDispatcher ui, Action<Exception> onError)
    {
        _db = db;
        _workspace = workspace;
        _show = show;
        _themes = themes;
        _prefs = prefs;
        _ui = ui;
        _onError = onError;
        Downloads = new BibleDownloadsViewModel(db, ui, onError);
        _prefs.PropertyChanged += OnPrefsChanged;
    }

    /// <summary>Raised when the operator asks for the import page of the settings (a Bible file of their own).</summary>
    public event Action? ImportRequested;

    /// <summary>Raised after "Show now" put a passage live.</summary>
    public event Action? ShownLive;

    /// <summary>Raised when the reference field should take the focus.</summary>
    public event Action? ReferenceFocusRequested;

    /// <summary>The "Download free Bibles" page.</summary>
    public BibleDownloadsViewModel Downloads { get; }

    /// <summary>The installed translations.</summary>
    public ObservableCollection<Bible> Translations { get; } = [];

    /// <summary>The books of the chosen translation.</summary>
    public ObservableCollection<BibleBookRow> Books { get; } = [];

    /// <summary>The chapters of the chosen book.</summary>
    public ObservableCollection<BibleChapterRow> Chapters { get; } = [];

    /// <summary>The verses of the chapter that is shown.</summary>
    public ObservableCollection<BibleVerseRow> Verses { get; } = [];

    /// <summary>The passage as slides.</summary>
    public ObservableCollection<BibleSlideViewModel> Slides { get; } = [];

    /// <summary>The passage that is shown, or null.</summary>
    public BibleReference? CurrentReference => _current;

    /// <summary>The licence or copyright note of the chosen translation; Creative Commons texts require it to be shown.</summary>
    public string LicenceNote => SelectedTranslation?.LicenceNote?.Trim() ?? string.Empty;

    /// <summary>True when the chosen translation has a licence note.</summary>
    public bool HasLicenceNote => LicenceNote.Length > 0;

    /// <summary>True when the library has no translation yet (and the download page is closed).</summary>
    public bool ShowEmpty => IsLoaded && !HasTranslations && !IsDownloadsOpen;

    /// <summary>True when books, chapters, verses and slides are shown.</summary>
    public bool ShowLookup => HasTranslations && !IsDownloadsOpen;

    /// <summary>Tile width from the preferences.</summary>
    public double TileWidth => _prefs.TileWidth;

    /// <summary>Tile height (16:9).</summary>
    public double TileHeight => TileWidth * 9 / 16;

    /// <inheritdoc />
    public void Dispose()
    {
        _prefs.PropertyChanged -= OnPrefsChanged;
        Downloads.Dispose();
    }

    private void OnPrefsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UiPreferences.TileWidth))
        {
            OnPropertyChanged(nameof(TileWidth));
            OnPropertyChanged(nameof(TileHeight));
        }
    }

    // ------------------------------------------------------------------ translations

    /// <summary>
    /// Asks for <see cref="RefreshTranslationsAsync"/> once, however often it is called before that read starts (the library's own
    /// list changes entry by entry).
    /// </summary>
    /// <param name="contentChanged">True when a translation may have been imported or replaced: its books are read again.</param>
    public void ScheduleRefresh(bool contentChanged = false)
    {
        if (contentChanged)
        {
            Interlocked.Exchange(ref _reloadPending, 1);
        }

        if (Interlocked.Exchange(ref _refreshPending, 1) == 0)
        {
            _ = Task.Run(async () =>
            {
                Interlocked.Exchange(ref _refreshPending, 0);
                await RefreshTranslationsAsync(Interlocked.Exchange(ref _reloadPending, 0) == 1).ConfigureAwait(false);
            });
        }
    }

    /// <summary>Reads the installed translations; keeps the chosen one, or chooses the one used last.</summary>
    /// <param name="contentChanged">
    /// True when a translation may have been imported or replaced (also under the same id and name): the books of the chosen
    /// translation are read again.
    /// </param>
    public async Task RefreshTranslationsAsync(bool contentChanged = false)
    {
        int request = Interlocked.Increment(ref _refreshRequests);
        try
        {
            IReadOnlyList<Bible> list = await _db.Bibles.ListAsync().ConfigureAwait(false);
            string? remembered = null;
            if (!_settingLoaded)
            {
                remembered = await _db.Settings.GetAsync(TranslationSetting).ConfigureAwait(false);
            }

            _ui.Post(() =>
            {
                if (!_settingLoaded)
                {
                    _settingLoaded = true;
                    _wantedTranslationId ??= remembered;
                }

                string? keep = SelectedTranslation?.TranslationId ?? _wantedTranslationId;
                // Two refreshes can overlap. A list read before the one on screen may miss a new translation; it must not replace it.
                bool newest = request > _refreshShown;
                if (newest)
                {
                    _refreshShown = request;
                }

                if (newest && !Translations.SequenceEqual(list))
                {
                    _applying = true;
                    try
                    {
                        Translations.Clear();
                        foreach (Bible b in list)
                        {
                            Translations.Add(b);
                        }
                    }
                    finally
                    {
                        _applying = false;
                    }

                    contentChanged = true;
                }

                if (contentChanged)
                {
                    // A translation that was installed again keeps its id but may have other verses.
                    _outline = null;
                }

                HasTranslations = Translations.Count > 0;
                IsLoaded = true;
                Bible? select = Translations.FirstOrDefault(b => b.TranslationId == keep) ?? Translations.FirstOrDefault();
                if (!Equals(select, SelectedTranslation))
                {
                    SelectedTranslation = select;
                }
                else if (select is not null && (contentChanged || Books.Count == 0))
                {
                    _ = LoadTranslationAsync(select);
                }
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    partial void OnSelectedTranslationChanged(Bible? value)
    {
        if (_applying)
        {
            // The list is being rebuilt; the selection is set again when it is complete.
            return;
        }

        if (value is null)
        {
            Interlocked.Increment(ref _generation);
            Books.Clear();
            Chapters.Clear();
            Verses.Clear();
            ClearPassage();
            return;
        }

        if (_wantedTranslationId != value.TranslationId)
        {
            _wantedTranslationId = value.TranslationId;
            _remembering = RememberAsync(value.TranslationId, _remembering);
        }

        _ = LoadTranslationAsync(value);
    }

    /// <summary>Stores the choice after the previous one: writes that run side by side may finish in another order.</summary>
    private async Task RememberAsync(string translationId, Task previous)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            await _db.Settings.SetAsync(TranslationSetting, translationId).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Fills the book list of a translation and shows the current passage in it.</summary>
    private async Task LoadTranslationAsync(Bible bible)
    {
        try
        {
            // A lookup that the operator starts while the books are being read wins from showing the old passage again.
            int generation = _generation;
            BibleOutline outline = await OutlineAsync(bible).ConfigureAwait(false);
            string language = NameLanguage(bible);
            BibleBookRow[] books = [.. outline.Books.Where(b => b >= 1 && b <= BibleBooks.Count).Select(b => new BibleBookRow(b, BibleBooks.Name(b, language)))];
            _ui.Post(() =>
            {
                if (!Equals(SelectedTranslation, bible))
                {
                    return;
                }

                BibleReference? reference = _current;
                bool overtaken = generation != _generation;
                if (Books.SequenceEqual(books) && overtaken)
                {
                    return;
                }

                _applying = true;
                try
                {
                    Books.Clear();
                    foreach (BibleBookRow row in books)
                    {
                        Books.Add(row);
                    }

                    SelectedBook = null;
                    Chapters.Clear();
                    Verses.Clear();
                    _shownRows = [];
                }
                finally
                {
                    _applying = false;
                }

                if (overtaken)
                {
                    return;
                }

                if (reference is not null)
                {
                    // The same passage in this translation. When it does not have it, nothing of the other translation stays on screen.
                    _ = ShowPassageAsync(reference, _anchorVerse, exact: true, updateText: false, clearWhenRefused: true);
                }
                else
                {
                    ClearPassage();
                }
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    private async Task<BibleOutline> OutlineAsync(Bible bible)
    {
        if (_outline is { } cached && cached.TranslationId == bible.TranslationId)
        {
            return cached.Outline;
        }

        BibleOutline outline = await _db.Bibles.GetOutlineAsync(bible.TranslationId).ConfigureAwait(false);
        _outline = new OutlineCache(bible.TranslationId, outline);
        return outline;
    }

    /// <summary>The outline of one translation; replaced as a whole, so that a reader never sees half of it.</summary>
    private sealed record OutlineCache(string TranslationId, BibleOutline Outline);

    /// <summary>Book names follow the translation when PfC knows that language, otherwise the language of the interface.</summary>
    private static string NameLanguage(Bible bible) =>
        UiLanguages.All.Any(l => string.Equals(l.Code, bible.Language, StringComparison.OrdinalIgnoreCase)) ? bible.Language : Loc.Language;

    // ------------------------------------------------------------------ looking up

    /// <summary>Shows the passage of the reference field (Enter).</summary>
    [RelayCommand]
    public Task LookupAsync()
    {
        if (string.IsNullOrWhiteSpace(ReferenceText))
        {
            return Task.CompletedTask;
        }

        if (!BibleReference.TryParse(ReferenceText, out BibleReference? reference))
        {
            SetFeedback(Loc.Get("Bible.ReferenceInvalid"), true);
            return Task.CompletedTask;
        }

        return ShowPassageAsync(reference);
    }

    partial void OnSelectedBookChanged(BibleBookRow? value)
    {
        if (!_applying && value is not null)
        {
            // The first chapter the translation has of this book (a partial translation may start later).
            int chapter = 1;
            if (_outline is { } cached && cached.TranslationId == SelectedTranslation?.TranslationId)
            {
                int count = cached.Outline.ChapterCount(value.Number);
                while (chapter < count && cached.Outline.LastVerse(value.Number, chapter) == 0)
                {
                    chapter++;
                }
            }

            _ = ShowPassageAsync(new BibleReference(value.Number, chapter, 1, chapter, BibleReference.EndOfChapter));
        }
    }

    /// <summary>Shows a whole chapter of the chosen book.</summary>
    [RelayCommand]
    private Task SelectChapterAsync(BibleChapterRow? chapter) =>
        chapter is null || SelectedBook is null
            ? Task.CompletedTask
            : ShowPassageAsync(new BibleReference(SelectedBook.Number, chapter.Number, 1, chapter.Number, BibleReference.EndOfChapter));

    /// <summary>
    /// A click on a verse of the chapter that is shown: that verse alone, or with <paramref name="extend"/> (Shift) the range from
    /// the verse that was clicked before up to this one.
    /// </summary>
    public Task SelectVerseAsync(int verse, bool extend)
    {
        if (SelectedBook is null || Chapters.FirstOrDefault(c => c.IsSelected) is not { } chapter)
        {
            return Task.CompletedTask;
        }

        int from = extend && _anchorVerse > 0 ? Math.Min(_anchorVerse, verse) : verse;
        int to = extend && _anchorVerse > 0 ? Math.Max(_anchorVerse, verse) : verse;
        int anchor = extend && _anchorVerse > 0 ? _anchorVerse : verse;
        return ShowPassageAsync(new BibleReference(SelectedBook.Number, chapter.Number, from, chapter.Number, to), anchor, exact: true);
    }

    /// <summary>The passage before the one that is shown: the chapter before, or the same number of verses before.</summary>
    [RelayCommand(CanExecute = nameof(HasPassage))]
    private Task PreviousPassageAsync() => StepAsync(-1);

    /// <summary>The passage after the one that is shown: the next chapter, or the same number of verses after.</summary>
    [RelayCommand(CanExecute = nameof(HasPassage))]
    private Task NextPassageAsync() => StepAsync(1);

    private async Task StepAsync(int step)
    {
        if (_current is not { } current || SelectedTranslation is not { } bible)
        {
            return;
        }

        try
        {
            // Usually at hand; read again when an import has just set it aside, so that the button never does nothing.
            BibleOutline outline = await OutlineAsync(bible).ConfigureAwait(false);
            BibleReference? target = Neighbour(outline, current, step);
            if (target is null)
            {
                _ui.Post(() => SetFeedback(Loc.Get(step > 0 ? "Bible.NoNext" : "Bible.NoPrevious"), false));
                return;
            }

            await ShowPassageAsync(target, exact: true, step: step).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>
    /// The passage next to <paramref name="current"/>. Whole chapters and ranges across chapters step one chapter; verses within a
    /// chapter step by their own number of verses and move on into the neighbouring chapter (and book) at the end.
    /// </summary>
    internal static BibleReference? Neighbour(BibleOutline outline, BibleReference current, int step)
    {
        int book = current.Book;
        int last = outline.LastVerse(book, current.StartChapter);
        // Verses 1 to the last of one chapter (how a single-chapter book is always written) step like the chapter they are.
        bool verses = !current.IsWholeChapters && current.StartChapter == current.EndChapter && !(current.StartVerse == 1 && current.EndVerse >= last);
        if (verses)
        {
            int end = Math.Min(current.EndVerse, last);
            int count = Math.Max(1, end - current.StartVerse + 1);
            if (step > 0 && end < last)
            {
                return new BibleReference(book, current.StartChapter, end + 1, current.StartChapter, Math.Min(end + count, last));
            }

            if (step < 0 && current.StartVerse > 1)
            {
                return new BibleReference(book, current.StartChapter, Math.Max(1, current.StartVerse - count), current.StartChapter, current.StartVerse - 1);
            }

            (int Book, int Chapter)? next = NeighbourChapter(outline, book, current.StartChapter, step);
            if (next is not { } n)
            {
                return null;
            }

            int nLast = outline.LastVerse(n.Book, n.Chapter);
            return step > 0
                ? new BibleReference(n.Book, n.Chapter, 1, n.Chapter, Math.Min(count, nLast))
                : new BibleReference(n.Book, n.Chapter, Math.Max(1, nLast - count + 1), n.Chapter, nLast);
        }

        (int Book, int Chapter)? chapter = NeighbourChapter(outline, book, step > 0 ? current.EndChapter : current.StartChapter, step);
        return chapter is { } c ? new BibleReference(c.Book, c.Chapter, 1, c.Chapter, BibleReference.EndOfChapter) : null;
    }

    private static (int Book, int Chapter)? NeighbourChapter(BibleOutline outline, int book, int chapter, int step)
    {
        int count = outline.ChapterCount(book);
        for (int c = chapter + step; c >= 1 && c <= count; c += step)
        {
            if (outline.LastVerse(book, c) > 0)
            {
                return (book, c);
            }
        }

        for (int b = outline.NeighbourBook(book, step); b != 0; b = outline.NeighbourBook(b, step))
        {
            int chapters = outline.ChapterCount(b);
            for (int c = step > 0 ? 1 : chapters; c >= 1 && c <= chapters; c += step)
            {
                if (outline.LastVerse(b, c) > 0)
                {
                    return (b, c);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Checks a reference against what the translation contains. A range may cross chapters; an end past the last verse or chapter
    /// is brought back to it. Refused with a message: a book or chapter the translation does not have, a first verse that does not
    /// exist, and a passage of more than <see cref="MaxVerses"/> verses.
    /// </summary>
    internal static bool TryResolve(BibleOutline outline, BibleReference reference, string language, out BibleReference resolved, out string error)
    {
        resolved = reference;
        error = string.Empty;
        int book = reference.Book;
        string name = BibleBooks.Name(book, language);
        int chapters = outline.ChapterCount(book);
        if (chapters == 0)
        {
            error = Loc.Format("Bible.BookMissing", name);
            return false;
        }

        int startLast = outline.LastVerse(book, reference.StartChapter);
        if (reference.StartChapter > chapters || startLast == 0)
        {
            error = Loc.Format("Bible.ChapterMissing", name, chapters);
            return false;
        }

        if (reference.StartVerse > startLast)
        {
            error = Loc.Format("Bible.VerseMissing", name, reference.StartChapter, startLast);
            return false;
        }

        int endChapter = Math.Min(reference.EndChapter, chapters);
        while (endChapter > reference.StartChapter && outline.LastVerse(book, endChapter) == 0)
        {
            endChapter--;
        }

        int endLast = outline.LastVerse(book, endChapter);
        int endVerse = endChapter < reference.EndChapter ? endLast : Math.Min(reference.EndVerse, endLast);
        long count;
        if (endChapter == reference.StartChapter)
        {
            count = endVerse - reference.StartVerse + 1;
        }
        else
        {
            count = startLast - reference.StartVerse + 1 + endVerse;
            for (int c = reference.StartChapter + 1; c < endChapter; c++)
            {
                count += outline.LastVerse(book, c);
            }
        }

        if (count > MaxVerses)
        {
            error = Loc.Format("Bible.TooLong", count, MaxVerses);
            return false;
        }

        // A single-chapter book is always written with its verses: "Jude 1" reads back as verse 1, not as the chapter.
        resolved = reference.StartVerse == 1 && endVerse >= endLast && !BibleBooks.IsSingleChapter(book)
            ? new BibleReference(book, reference.StartChapter, 1, endChapter, BibleReference.EndOfChapter)
            : new BibleReference(book, reference.StartChapter, reference.StartVerse, endChapter, endVerse);
        return true;
    }

    /// <summary>Looks up a passage and shows it. <paramref name="exact"/> keeps a verse range that happens to cover the whole chapter as a range of verses.</summary>
    /// <param name="requested">The reference to show.</param>
    /// <param name="anchor">The verse a Shift+click extends from; the first verse by default.</param>
    /// <param name="exact">Keep a range of verses as verses, also when it covers the chapter.</param>
    /// <param name="updateText">Write the reference as shown into the reference field (not while the operator may be typing there).</param>
    /// <param name="clearWhenRefused">Remove the passage on screen when this one cannot be shown (after a change of translation).</param>
    /// <param name="step">1 or -1 when stepping: a gap in the translation is stepped over.</param>
    /// <param name="depth">Number of gaps stepped over so far.</param>
    private async Task ShowPassageAsync(BibleReference requested, int? anchor = null, bool exact = false, bool updateText = true,
        bool clearWhenRefused = false, int step = 0, int depth = 0)
    {
        Bible? bible = SelectedTranslation;
        if (bible is null)
        {
            SetFeedback(Loc.Get("Bible.NoTranslation"), true);
            return;
        }

        int generation = Interlocked.Increment(ref _generation);
        try
        {
            BibleOutline outline = await OutlineAsync(bible).ConfigureAwait(false);
            string language = NameLanguage(bible);
            if (!TryResolve(outline, requested, language, out BibleReference resolved, out string error))
            {
                _ui.Post(() =>
                {
                    if (generation == _generation)
                    {
                        Refuse(error, clearWhenRefused);
                    }
                });
                return;
            }

            if (exact && resolved.IsWholeChapters && !requested.IsWholeChapters)
            {
                resolved = resolved with { EndVerse = outline.LastVerse(resolved.Book, resolved.EndChapter) };
            }

            // One read: the whole chapters the passage touches. The first one fills the verse list, the passage is cut out of it.
            var chapters = new BibleReference(resolved.Book, resolved.StartChapter, 1, resolved.EndChapter, BibleReference.EndOfChapter);
            BiblePassage? read = await _db.Bibles.GetPassageAsync(bible.TranslationId, chapters).ConfigureAwait(false);
            if (read is null)
            {
                return;
            }

            BibleVerse[] inPassage = [.. read.Verses.Where(v => resolved.Contains(v.Chapter, v.Verse))];
            if (inPassage.Length == 0)
            {
                // The translation has no text here (verses joined into one, or left out). Stepping goes on to the nearest verse
                // in the direction of the step; anything else is refused and what was shown stays.
                BibleReference? onward = null;
                if (step != 0 && depth < 8 && generation == _generation)
                {
                    BibleVerse? near = step > 0
                        ? read.Verses.FirstOrDefault(v => v.Chapter == resolved.StartChapter && v.Verse > resolved.StartVerse)
                        : read.Verses.LastOrDefault(v => v.Chapter == resolved.StartChapter && v.Verse < resolved.StartVerse);
                    onward = near is not null
                        ? new BibleReference(resolved.Book, near.Chapter, near.Verse, near.Chapter, near.Verse)
                        : Neighbour(outline, new BibleReference(resolved.Book, resolved.StartChapter, 1, resolved.StartChapter, BibleReference.EndOfChapter), step);
                }

                if (onward is not null)
                {
                    await ShowPassageAsync(onward, exact: true, updateText: updateText, step: step, depth: depth + 1).ConfigureAwait(false);
                    return;
                }

                string none = Loc.Format("Bible.NoText", resolved.Format(language));
                _ui.Post(() =>
                {
                    if (generation != _generation)
                    {
                        return;
                    }

                    if (step != 0)
                    {
                        // Nothing further in this direction: the passage that is shown is the first or the last one.
                        SetFeedback(Loc.Get(step > 0 ? "Bible.NoNext" : "Bible.NoPrevious"), false);
                    }
                    else
                    {
                        Refuse(none, clearWhenRefused);
                    }
                });
                return;
            }

            var passage = new BiblePassage(bible, resolved, inPassage);
            Theme theme = _themes.DefaultFor(ThemeKind.Bible);
            IReadOnlyList<Slide> slides = SlideGenerator.ForPassage(passage, theme);
            BibleVerseRow[] rows = [.. read.Verses.Where(v => v.Chapter == resolved.StartChapter)
                .Select(v => new BibleVerseRow(v.Verse, v.Text) { IsSelected = resolved.Contains(v.Chapter, v.Verse) })];
            int chapterCount = outline.ChapterCount(resolved.Book);
            _ui.Post(() =>
            {
                if (generation == _generation && Equals(SelectedTranslation, bible))
                {
                    Apply(bible, resolved, anchor ?? resolved.StartVerse, rows, slides, theme, chapterCount, language, inPassage.Length, updateText);
                }
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    private void Apply(Bible bible, BibleReference reference, int anchor, BibleVerseRow[] rows, IReadOnlyList<Slide> slides, Theme theme,
        int chapterCount, string language, int verseCount, bool updateText)
    {
        _applying = true;
        try
        {
            _current = reference;
            _currentTranslationId = bible.TranslationId;
            _anchorVerse = anchor;
            if (SelectedBook?.Number != reference.Book || Chapters.Count != chapterCount)
            {
                SelectedBook = Books.FirstOrDefault(b => b.Number == reference.Book);
                Chapters.Clear();
                for (int c = 1; c <= chapterCount; c++)
                {
                    Chapters.Add(new BibleChapterRow(c));
                }
            }

            foreach (BibleChapterRow c in Chapters)
            {
                c.IsSelected = c.Number == reference.StartChapter;
            }

            // The same chapter with the same text: the rows stay (and with them the keyboard focus), only the marks change.
            if (_shownRows.Length == rows.Length && Verses.Count == rows.Length
                && _shownRows.Zip(rows).All(p => p.First.Number == p.Second.Number && p.First.Text == p.Second.Text))
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    _shownRows[i].IsSelected = rows[i].IsSelected;
                }
            }
            else
            {
                _shownRows = rows;
                Verses.Clear();
                foreach (BibleVerseRow row in rows)
                {
                    Verses.Add(row);
                }
            }

            Slides.Clear();
            foreach (Slide slide in slides)
            {
                Slides.Add(new BibleSlideViewModel(slide, theme));
            }

            string text = reference.Format(language);
            if (updateText)
            {
                ReferenceText = text;
            }

            PassageTitle = text;
            PassageSubtitle = bible.Name + " · " + Loc.Format("Bible.Counts", verseCount, slides.Count);
            HasPassage = slides.Count > 0;
            SetFeedback(string.Empty, false);
            OnPropertyChanged(nameof(CurrentReference));
        }
        finally
        {
            _applying = false;
        }
    }

    private void ClearPassage()
    {
        _current = null;
        _currentTranslationId = null;
        Slides.Clear();
        PassageTitle = string.Empty;
        PassageSubtitle = string.Empty;
        HasPassage = false;
        OnPropertyChanged(nameof(CurrentReference));
    }

    private void Refuse(string message, bool clear)
    {
        if (clear)
        {
            ClearPassage();
        }

        SetFeedback(message, true);
    }

    private void SetFeedback(string text, bool isError)
    {
        Feedback = text;
        FeedbackIsError = isError;
    }

    /// <summary>Draws the passage again (the theme may have changed) and reads the translations again. Called when the workspace opens.</summary>
    public void OnOpened()
    {
        ScheduleRefresh();
        if (_current is { } current && SelectedTranslation is not null)
        {
            _ = ShowPassageAsync(current, _anchorVerse, exact: true, updateText: false);
        }

        ReferenceFocusRequested?.Invoke();
    }

    // ------------------------------------------------------------------ into the service

    private BiblePassageItem? NewItem() =>
        _current is { } reference && _currentTranslationId is { } id && HasPassage ? new BiblePassageItem(id, reference) : null;

    /// <summary>Adds the passage at the end of the service. What is live stays live.</summary>
    [RelayCommand(CanExecute = nameof(HasPassage))]
    private async Task AddToServiceAsync()
    {
        if (NewItem() is not { } item || _workspace.Current is null)
        {
            return;
        }

        try
        {
            string title = PassageTitle;
            await _workspace.AddItemAsync(item).ConfigureAwait(false);
            _ui.Post(() => SetFeedback(Loc.Format("Bible.Added", title), false));
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Adds the passage after the item that is live (at the end when nothing is live) and puts its first slide live.</summary>
    [RelayCommand(CanExecute = nameof(HasPassage))]
    private async Task ShowNowAsync()
    {
        if (NewItem() is not { } item || _workspace.Current is not { } service)
        {
            return;
        }

        try
        {
            string? liveId = _show.State.Live?.ItemId;
            int live = liveId is null ? -1 : service.Items.ToList().FindIndex(i => i.Id == liveId);
            await _workspace.AddItemAsync(item, live >= 0 ? live + 1 : null).ConfigureAwait(false);
            CommandResult result = _show.Execute(new SlideGoto(item.Id, 0), CommandOrigin.Operator);
            _ui.Post(() =>
            {
                if (result.Status == CommandStatus.Ok)
                {
                    SetFeedback(string.Empty, false);
                    ShownLive?.Invoke();
                }
                else
                {
                    SetFeedback(Loc.Get("Bible.ShowFailed"), true);
                }
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    // ------------------------------------------------------------------ getting translations

    /// <summary>Opens the import page of the settings, for a Bible file of the operator's own.</summary>
    [RelayCommand]
    private void OpenImport() => ImportRequested?.Invoke();

    /// <summary>Opens the "Download free Bibles" page inside the workspace.</summary>
    [RelayCommand]
    public void OpenDownloads()
    {
        IsDownloadsOpen = true;
        _ = Downloads.LoadAsync();
    }

    /// <summary>Closes the download page; a running download goes on.</summary>
    [RelayCommand]
    private void CloseDownloads()
    {
        IsDownloadsOpen = false;
        ReferenceFocusRequested?.Invoke();
    }
}
