// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.Desktop.ViewModels;

/// <summary>The colour of a section: a design token and, when the operator chose one, a colour of their own (<c>#RRGGBB</c>).</summary>
public sealed record SectionPaint(string Token, string? Override);

/// <summary>One slide of the song as it will be shown, in the editor.</summary>
public sealed partial class EditorSlideViewModel : ObservableObject
{
    [ObservableProperty]
    private string _label = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private string? _footer;

    [ObservableProperty]
    private Slide? _slide;

    [ObservableProperty]
    private SectionPaint _paint = new("SectionOther", null);

    [ObservableProperty]
    private Theme _theme = Theme.Default;

    [ObservableProperty]
    private bool _isCurrent;
}

/// <summary>One section in the song editor.</summary>
public sealed partial class SectionEditorViewModel : ObservableObject
{
    [ObservableProperty]
    private Choice<SectionKind> _kind;

    [ObservableProperty]
    private int _number = 1;

    [ObservableProperty]
    private string _customName = string.Empty;

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private string? _colorOverride;

    /// <summary>Creates a section row.</summary>
    public SectionEditorViewModel(Choice<SectionKind> kind) => _kind = kind;

    /// <summary>Where the section starts in the lyrics text of the editor.</summary>
    public int Offset { get; internal set; }

    /// <summary>Where the lines of the section start in the lyrics text (after its heading).</summary>
    public int TextOffset { get; internal set; }

    /// <summary>The full name of the section ("Verse 1", "Chorus").</summary>
    public string FullName => SongLyrics.FullName(Kind.Value, Number, CustomName);

    /// <summary>The colour of the section: the operator's own colour, otherwise the design token of its kind.</summary>
    public SectionPaint Paint => new(SectionColors.TokenOf(SectionColors.KindOf(Kind.Value)), ColorOverride);

    /// <summary>The label this section will get (V1, R, ...).</summary>
    public string Label => SongSection.LabelFor(Kind.Value, Number, CustomName);

    /// <summary>First line of the text, for the section list.</summary>
    public string Preview => Text.Split('\n', 2)[0].Trim();

    /// <summary>True when the kind is "Other" (the custom name is used).</summary>
    public bool IsOther => Kind.Value == SectionKind.Other;

    partial void OnKindChanged(Choice<SectionKind> value)
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(FullName));
        OnPropertyChanged(nameof(IsOther));
        OnPropertyChanged(nameof(Paint));
    }

    partial void OnNumberChanged(int value)
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(FullName));
    }

    partial void OnTextChanged(string value) => OnPropertyChanged(nameof(Preview));

    partial void OnCustomNameChanged(string value)
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(FullName));
    }

    partial void OnColorOverrideChanged(string? value) => OnPropertyChanged(nameof(Paint));

    /// <summary>Converts to the domain section.</summary>
    public SongSection ToSection() =>
        new(Kind.Value, Math.Max(1, Number), Text.Length == 0 ? [] : Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.TrimEnd()).ToArray(),
            Kind.Value == SectionKind.Other && CustomName.Length > 0 ? CustomName.Trim() : null);
}

/// <summary>One arrangement in the song editor: a name and a list of section labels.</summary>
public sealed partial class ArrangementRowViewModel : ObservableObject
{
    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _labelsText = string.Empty;

    /// <summary>The labels, split on spaces and commas.</summary>
    public IReadOnlyList<string> Labels => LabelsText.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// The song editor of the Edit workspace. The lyrics are one text (<see cref="LyricsText"/>) next to the list of sections; the
/// two follow each other: typing or pasting text is read into sections (<see cref="SongLyrics.Parse"/>), and a change to a
/// section (kind, number, order) writes the text again. <see cref="Slides"/> shows the slides that result, while typing.
/// </summary>
public sealed partial class SongEditorViewModel : ObservableObject, IScreenViewModel
{
    private static readonly HashSet<string> FormProperties =
    [
        nameof(Title), nameof(Authors), nameof(Copyright), nameof(CcliNumber), nameof(Songbook), nameof(SongbookNumber),
        nameof(Language), nameof(DefaultArrangement), nameof(LyricsText),
    ];

    private readonly LibraryDatabase _db;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private readonly Func<Theme> _theme;
    private readonly Func<string?> _sectionColours;
    private readonly Func<SongLines> _songLines;
    private Song? _original;
    private bool _syncing;
    private bool _loading;
    private bool _selectingFromCaret;
    private int _revision;
    private Task? _saving;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _authors = string.Empty;

    [ObservableProperty]
    private string _copyright = string.Empty;

    [ObservableProperty]
    private string _ccliNumber = string.Empty;

    [ObservableProperty]
    private string _songbook = string.Empty;

    [ObservableProperty]
    private string _songbookNumber = string.Empty;

    [ObservableProperty]
    private string _language = string.Empty;

    [ObservableProperty]
    private string _defaultArrangement = string.Empty;

    [ObservableProperty]
    private SectionEditorViewModel? _selectedSection;

    [ObservableProperty]
    private string _errors = string.Empty;

    [ObservableProperty]
    private bool _confirmingDelete;

    [ObservableProperty]
    private bool _wasSaved;

    [ObservableProperty]
    private string _lyricsText = string.Empty;

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRepeats))]
    private IReadOnlyList<string>? _repeatedOrder;

    /// <summary>Creates the editor; <paramref name="song"/> null = a new song.</summary>
    /// <param name="db">The library.</param>
    /// <param name="song">The song to edit, or null for a new one.</param>
    /// <param name="ui">The UI dispatcher.</param>
    /// <param name="onError">Receives storage errors.</param>
    /// <param name="theme">The theme the slides are split and drawn with (default: the built-in theme).</param>
    /// <param name="sectionColours">The operator's own section colours (see <see cref="SectionColors"/>).</param>
    /// <param name="songLines">The number of lines per output, so that the slides are the clicks of the show (default: as the theme).</param>
    public SongEditorViewModel(LibraryDatabase db, Song? song, IUiDispatcher ui, Action<Exception> onError, Func<Theme>? theme = null, Func<string?>? sectionColours = null, Func<SongLines>? songLines = null)
    {
        _db = db;
        _ui = ui;
        _onError = onError;
        _theme = theme ?? (() => Theme.Default);
        _sectionColours = sectionColours ?? (() => null);
        _songLines = songLines ?? (() => SongLines.FollowTheme);
        _original = song;
        Sections.CollectionChanged += OnSectionsChanged;
        Arrangements.CollectionChanged += OnArrangementsChanged;
        _loading = true;
        try
        {
            if (song is null)
            {
                Sections.Add(new SectionEditorViewModel(KindOptions[0]) { Number = 1 });
            }
            else
            {
                _title = song.Title;
                _authors = string.Join("; ", song.Authors);
                _copyright = song.Copyright ?? string.Empty;
                _ccliNumber = song.CcliNumber ?? string.Empty;
                _songbook = song.Songbook ?? string.Empty;
                _songbookNumber = song.SongbookNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                _language = song.Language ?? string.Empty;
                _defaultArrangement = song.DefaultArrangement ?? string.Empty;
                foreach (SongSection s in song.Sections)
                {
                    Sections.Add(new SectionEditorViewModel(KindOptions.First(k => k.Value == s.Kind))
                    {
                        Number = s.Number,
                        CustomName = s.CustomName ?? string.Empty,
                        Text = string.Join('\n', s.Lines),
                    });
                }

                foreach (Arrangement a in song.Arrangements)
                {
                    Arrangements.Add(new ArrangementRowViewModel { Name = a.Name, LabelsText = string.Join(' ', a.SectionLabels) });
                }
            }

            WriteLyrics();
            SelectedSection = Sections.FirstOrDefault();
        }
        finally
        {
            _loading = false;
        }

        RefreshSlides();
    }

    /// <inheritdoc />
    public event Action? CloseRequested;

    /// <summary>Raised after the song was saved or deleted (library lists and the open service must be refreshed).</summary>
    public event Action? Saved;

    /// <summary>Raised with the new title when the song had changed underneath and the edit became a local copy.</summary>
    public event Action<string>? SavedAsCopy;

    /// <summary>The section kinds.</summary>
    public IReadOnlyList<Choice<SectionKind>> KindOptions { get; } = Options.SectionKinds();

    /// <summary>The sections.</summary>
    public ObservableCollection<SectionEditorViewModel> Sections { get; } = [];

    /// <summary>The arrangements.</summary>
    public ObservableCollection<ArrangementRowViewModel> Arrangements { get; } = [];

    /// <summary>The slides the song gives with its sections in order, in the current theme.</summary>
    public ObservableCollection<EditorSlideViewModel> Slides { get; } = [];

    /// <summary>Raised when the caret of the lyrics text should move to a position (a section was chosen in the list).</summary>
    public event Action<int>? CaretRequested;

    /// <summary>Database id of the song; 0 for a song that is not stored yet.</summary>
    public long SongId => _original?.Id ?? 0;

    /// <summary>True when the lyrics text repeats sections: the order of the text can then be kept as an arrangement.</summary>
    public bool HasRepeats => RepeatedOrder is not null;

    /// <summary>True for a song that is not stored yet.</summary>
    public bool IsNew => _original is null || _original.Id == 0;

    /// <summary>Heading of the screen.</summary>
    public string Heading => Loc.Get(IsNew ? "SongEditor.New" : "SongEditor.Edit");

    /// <summary>Adds a section after the selected one, numbered as the next of its kind.</summary>
    [RelayCommand]
    private void AddSection()
    {
        SectionEditorViewModel? basis = SelectedSection ?? Sections.LastOrDefault();
        Choice<SectionKind> kind = basis?.Kind ?? KindOptions[0];
        int number = Sections.Where(s => s.Kind.Value == kind.Value).Select(s => s.Number).DefaultIfEmpty(0).Max() + 1;
        var section = new SectionEditorViewModel(kind) { Number = number };
        int at = basis is null ? Sections.Count : Sections.IndexOf(basis) + 1;
        Sections.Insert(at, section);
        SelectedSection = section;
    }

    /// <summary>Removes the selected section.</summary>
    [RelayCommand]
    private void RemoveSection()
    {
        if (SelectedSection is { } s)
        {
            int i = Sections.IndexOf(s);
            Sections.Remove(s);
            SelectedSection = Sections.Count == 0 ? null : Sections[Math.Min(i, Sections.Count - 1)];
        }
    }

    /// <summary>Moves the selected section up.</summary>
    [RelayCommand]
    private void MoveSectionUp()
    {
        if (SelectedSection is { } s && Sections.IndexOf(s) is var i && i > 0)
        {
            Sections.Move(i, i - 1);
            SelectedSection = s;
        }
    }

    /// <summary>Moves the selected section down.</summary>
    [RelayCommand]
    private void MoveSectionDown()
    {
        if (SelectedSection is { } s && Sections.IndexOf(s) is var i && i >= 0 && i < Sections.Count - 1)
        {
            Sections.Move(i, i + 1);
            SelectedSection = s;
        }
    }

    /// <summary>Adds an empty arrangement.</summary>
    [RelayCommand]
    private void AddArrangement() =>
        Arrangements.Add(new ArrangementRowViewModel { Name = Loc.Get("Arrangement.DefaultName"), LabelsText = string.Join(' ', Sections.Select(s => s.Label)) });

    /// <summary>Removes an arrangement.</summary>
    [RelayCommand]
    private void RemoveArrangement(ArrangementRowViewModel? row)
    {
        if (row is not null)
        {
            Arrangements.Remove(row);
        }
    }

    /// <summary>Builds the song from the form, or reports the problems and returns null.</summary>
    public Song? Build()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Title))
        {
            problems.Add(Loc.Get("SongEditor.ErrTitle"));
        }

        int? number = null;
        if (!string.IsNullOrWhiteSpace(SongbookNumber))
        {
            if (int.TryParse(SongbookNumber.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n))
            {
                number = n;
            }
            else
            {
                problems.Add(Loc.Get("SongEditor.ErrNumber"));
            }
        }

        string[] labels = Sections.Select(s => s.Label).ToArray();
        foreach (string dup in labels.GroupBy(l => l, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key))
        {
            problems.Add(Loc.Format("SongEditor.ErrDuplicate", dup));
        }

        foreach (ArrangementRowViewModel a in Arrangements)
        {
            if (string.IsNullOrWhiteSpace(a.Name))
            {
                problems.Add(Loc.Get("SongEditor.ErrArrangementName"));
            }

            foreach (string label in a.Labels.Where(l => !labels.Contains(l, StringComparer.OrdinalIgnoreCase)))
            {
                problems.Add(Loc.Format("SongEditor.ErrUnknownLabel", a.Name, label));
            }
        }

        Errors = string.Join('\n', problems);
        if (problems.Count > 0)
        {
            return null;
        }

        string? Opt(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        string? defaultArrangement = Opt(DefaultArrangement);
        return (_original ?? new Song()) with
        {
            Title = Title.Trim(),
            Authors = Authors.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Copyright = Opt(Copyright),
            CcliNumber = Opt(CcliNumber),
            Songbook = Opt(Songbook),
            SongbookNumber = number,
            Language = Opt(Language),
            Sections = Sections.Select(s => s.ToSection()).ToArray(),
            Arrangements = Arrangements.Select(a => new Arrangement(a.Name.Trim(), a.Labels)).ToArray(),
            DefaultArrangement = defaultArrangement is not null && Arrangements.Any(a => string.Equals(a.Name.Trim(), defaultArrangement, StringComparison.OrdinalIgnoreCase)) ? defaultArrangement : null,
        };
    }

    /// <summary>Saves the song. The editor stays open. A save that is asked for while one is running waits for that one and does not store twice.</summary>
    [RelayCommand]
    private Task SaveAsync() => _saving is { IsCompleted: false } running ? running : _saving = SaveCoreAsync();

    private async Task SaveCoreAsync()
    {
        if (Build() is not { } song)
        {
            return;
        }

        int revision = _revision;

        LocalSave saved;
        Song? stored;
        try
        {
            // Through LocalEdits: when a sync changed the song meanwhile, the edit is kept as a copy and does not overwrite it.
            saved = await LocalEdits.SaveSongAsync(_db, _original, song).ConfigureAwait(false);
            stored = await _db.Songs.GetAsync(saved.Id).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
            return;
        }

        _ui.Post(() =>
        {
            // The editor stays open: it now edits the stored song (as it was read back, so that the next save compares like with like).
            _original = stored ?? song with { Id = saved.Id };
            if (saved.SavedAsCopy)
            {
                Title = saved.Name;
                revision = _revision;
                SavedAsCopy?.Invoke(saved.Name);
            }

            if (revision == _revision)
            {
                // Only when nothing was typed while the song was being stored: otherwise there are unsaved changes again.
                IsDirty = false;
                WasSaved = true;
            }

            ConfirmingDelete = false;
            OnPropertyChanged(nameof(IsNew));
            OnPropertyChanged(nameof(Heading));
            OnPropertyChanged(nameof(SongId));
            Saved?.Invoke();
        });
    }

    /// <summary>Deletes the song after a second confirming click.</summary>
    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (_original is null || _original.Id == 0)
        {
            return;
        }

        if (!ConfirmingDelete)
        {
            ConfirmingDelete = true;
            return;
        }

        try
        {
            await _db.Songs.DeleteAsync(_original.Id).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
            return;
        }

        _ui.Post(() =>
        {
            Saved?.Invoke();
            CloseRequested?.Invoke();
        });
    }

    /// <summary>Closes without saving.</summary>
    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke();

    /// <summary>Keeps the order of the lyrics text, repeats included, as an arrangement and takes the repeats out of the text.</summary>
    [RelayCommand]
    private void KeepOrderAsArrangement()
    {
        if (RepeatedOrder is not { } order)
        {
            return;
        }

        // Never over an arrangement that is there: a name that is taken gets a number.
        string basis = Loc.Get("Arrangement.DefaultName");
        string name = basis;
        for (int n = 2; Arrangements.Any(a => string.Equals(a.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)); n++)
        {
            name = basis + " " + n.ToString(CultureInfo.InvariantCulture);
        }

        Arrangements.Add(new ArrangementRowViewModel { Name = name, LabelsText = string.Join(' ', order) });
        if (string.IsNullOrWhiteSpace(DefaultArrangement))
        {
            DefaultArrangement = name;
        }

        WriteLyrics();
    }

    // ------------------------------------------------------------------ text and sections follow each other

    /// <summary>Selects the section the caret of the lyrics text is in.</summary>
    public void SelectSectionAt(int caret)
    {
        SectionEditorViewModel? at = Sections.LastOrDefault(s => s.Offset <= caret) ?? Sections.FirstOrDefault();
        if (at is null || ReferenceEquals(at, SelectedSection))
        {
            return;
        }

        _selectingFromCaret = true;
        try
        {
            SelectedSection = at;
        }
        finally
        {
            _selectingFromCaret = false;
        }
    }

    partial void OnSelectedSectionChanged(SectionEditorViewModel? value)
    {
        foreach (EditorSlideViewModel slide in Slides)
        {
            slide.IsCurrent = value is not null && SlideBelongsTo(slide.Label, value.Label);
        }

        if (value is not null && !_selectingFromCaret && !_syncing && !_loading)
        {
            CaretRequested?.Invoke(Math.Min(LyricsText.Length, value.TextOffset));
        }
    }

    partial void OnLyricsTextChanged(string value)
    {
        if (_syncing)
        {
            return;
        }

        ReadLyrics(SongLyrics.Parse(value, Sections.Select(s => (s.Kind.Value, s.Number, s.IsOther && s.CustomName.Length > 0 ? s.CustomName : null))));
    }

    /// <summary>The text was typed or pasted: bring the sections in line with it, keeping the rows that are there.</summary>
    private void ReadLyrics(ParsedLyrics parsed)
    {
        _syncing = true;
        try
        {
            for (int i = 0; i < parsed.Sections.Count; i++)
            {
                LyricsSection p = parsed.Sections[i];
                Choice<SectionKind> kind = KindOptions.First(k => k.Value == p.Kind);
                if (i == Sections.Count)
                {
                    Sections.Add(new SectionEditorViewModel(kind));
                }

                SectionEditorViewModel row = Sections[i];
                row.Kind = kind;
                row.Number = p.Number;
                row.CustomName = p.CustomName ?? string.Empty;
                row.Text = p.Text;
                row.Offset = p.Offset;
                row.TextOffset = p.TextOffset;
            }

            while (Sections.Count > parsed.Sections.Count)
            {
                Sections.RemoveAt(Sections.Count - 1);
            }

            if (SelectedSection is null || !Sections.Contains(SelectedSection))
            {
                SelectedSection = Sections.LastOrDefault();
            }

            RepeatedOrder = parsed.HasRepeats ? parsed.Order : null;
        }
        finally
        {
            _syncing = false;
        }

        RefreshSlides();
    }

    /// <summary>The sections changed (kind, number, order, added, removed): write the lyrics text again.</summary>
    private void WriteLyrics()
    {
        bool was = _syncing;
        _syncing = true;
        try
        {
            LyricsText = SongLyrics.Format(Sections.Select(s => (s.Kind.Value, s.Number, s.IsOther && s.CustomName.Length > 0 ? s.CustomName : null, s.Text)), out IReadOnlyList<int> offsets);
            for (int i = 0; i < Sections.Count; i++)
            {
                SectionEditorViewModel s = Sections[i];
                s.Offset = offsets[i];
                s.TextOffset = offsets[i] + SongLyrics.Heading(s.Kind.Value, s.Number, s.IsOther && s.CustomName.Length > 0 ? s.CustomName : null).Length + 1;
            }

            RepeatedOrder = null;
        }
        finally
        {
            _syncing = was;
        }

        RefreshSlides();
    }

    private void OnSectionsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        foreach (SectionEditorViewModel s in e.OldItems?.OfType<SectionEditorViewModel>() ?? [])
        {
            s.PropertyChanged -= OnSectionChanged;
        }

        foreach (SectionEditorViewModel s in e.NewItems?.OfType<SectionEditorViewModel>() ?? [])
        {
            s.PropertyChanged += OnSectionChanged;
        }

        if (!_syncing && !_loading)
        {
            WriteLyrics();
            Touch();
        }
    }

    private void OnSectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_syncing || _loading)
        {
            return;
        }

        if (e.PropertyName is nameof(SectionEditorViewModel.Kind) or nameof(SectionEditorViewModel.Number)
            or nameof(SectionEditorViewModel.CustomName) or nameof(SectionEditorViewModel.Text))
        {
            WriteLyrics();
            Touch();
        }
    }

    private void OnArrangementsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        foreach (ArrangementRowViewModel a in e.OldItems?.OfType<ArrangementRowViewModel>() ?? [])
        {
            a.PropertyChanged -= OnArrangementChanged;
        }

        foreach (ArrangementRowViewModel a in e.NewItems?.OfType<ArrangementRowViewModel>() ?? [])
        {
            a.PropertyChanged += OnArrangementChanged;
        }

        Touch();
    }

    private void OnArrangementChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Touch();

    /// <inheritdoc />
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is { } name && FormProperties.Contains(name))
        {
            Touch();
            if (name is nameof(Title) or nameof(Authors) or nameof(Copyright) or nameof(CcliNumber))
            {
                RefreshSlides();
            }
        }
    }

    private void Touch()
    {
        if (!_loading)
        {
            _revision++;
            IsDirty = true;
            WasSaved = false;
        }
    }

    /// <summary>Draws the slides again (the theme or the section colours changed outside the editor).</summary>
    public void RefreshSlides()
    {
        if (_loading)
        {
            return;
        }

        Theme theme = _theme();
        string? colours = _sectionColours();
        foreach (SectionEditorViewModel s in Sections)
        {
            s.ColorOverride = SectionColors.OverrideOf(colours, SectionColors.KindOf(s.Kind.Value));
        }

        var draft = new Song
        {
            Title = Title.Trim(),
            Authors = Authors.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Copyright = string.IsNullOrWhiteSpace(Copyright) ? null : Copyright.Trim(),
            CcliNumber = string.IsNullOrWhiteSpace(CcliNumber) ? null : CcliNumber.Trim(),
            Sections = Sections.Select(s => s.ToSection()).ToArray(),
        };
        IReadOnlyList<Slide> slides = SlideGenerator.ForSong(draft, null, theme, new SlideOptions { Lines = _songLines() });
        for (int i = 0; i < slides.Count; i++)
        {
            if (i == Slides.Count)
            {
                Slides.Add(new EditorSlideViewModel());
            }

            Slide slide = slides[i];
            SectionKind kind = slide.Section ?? SectionKind.Other;
            SectionEditorViewModel? owner = Sections.FirstOrDefault(s => SlideBelongsTo(slide.Label, s.Label));
            EditorSlideViewModel row = Slides[i];
            row.Label = slide.Label;
            row.Name = owner?.FullName ?? slide.Label;
            row.Text = slide.Text;
            row.Footer = slide.Footer;
            row.Slide = slide;
            row.Theme = theme;
            row.Paint = new SectionPaint(SectionColors.TokenOf(SectionColors.KindOf(kind)), SectionColors.OverrideOf(colours, SectionColors.KindOf(kind)));
            row.IsCurrent = SelectedSection is { } selected && SlideBelongsTo(slide.Label, selected.Label);
        }

        while (Slides.Count > slides.Count)
        {
            Slides.RemoveAt(Slides.Count - 1);
        }
    }

    /// <summary>True when a slide label (V1, V1b, ...) is of the section with <paramref name="sectionLabel"/>.</summary>
    private static bool SlideBelongsTo(string slideLabel, string sectionLabel) =>
        slideLabel.Length >= sectionLabel.Length && slideLabel.StartsWith(sectionLabel, StringComparison.Ordinal)
        && slideLabel.Length - sectionLabel.Length <= 2 && slideLabel[sectionLabel.Length..].All(char.IsAsciiLetterLower);
}
