// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.Desktop.ViewModels;

/// <summary>One thumbnail of the slide grid.</summary>
public sealed partial class SlideTileViewModel : ObservableObject
{
    private readonly Action<SlideTileViewModel> _activate;

    [ObservableProperty]
    private bool _isLive;

    [ObservableProperty]
    private bool _isNext;

    [ObservableProperty]
    private bool _isPreview;

    [ObservableProperty]
    private double _width = 210;

    [ObservableProperty]
    private double _height = 118;

    /// <summary>Creates a tile.</summary>
    public SlideTileViewModel(string itemId, int index, Slide slide, Theme theme, Action<SlideTileViewModel> activate)
    {
        ItemId = itemId;
        Index = index;
        Slide = slide;
        Theme = theme;
        _activate = activate;
    }

    /// <summary>Id of the service item.</summary>
    public string ItemId { get; }

    /// <summary>Slide index within the item.</summary>
    public int Index { get; }

    /// <summary>The slide.</summary>
    public Slide Slide { get; }

    /// <summary>The theme the slide is drawn with.</summary>
    public Theme Theme { get; }

    /// <summary>Label chip (V1, R, ...).</summary>
    public string Label => Slide.Label;

    /// <summary>Slide text.</summary>
    public string Text => Slide.Text;

    /// <summary>The number of the slide within the item, counted from 1.</summary>
    public string Number => (Index + 1).ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>The full name of the section ("Verse 1", "Chorus"); for other items the label of the slide, or nothing when that is only its number.</summary>
    public string SectionName => SectionNames.Of(Slide, Index);

    /// <summary>The short label (V1, V1b, R) of a song slide; empty when the section name already says it.</summary>
    public string ShortLabel => Slide.Section is null or SectionKind.Other ? string.Empty : Slide.Label;

    /// <summary>The colour group of the footer bar.</summary>
    public SectionColorKind ColorKind => Slide.Section is { } kind ? SectionColors.KindOf(kind) : SectionColorKind.Other;

    /// <summary>Accessible description.</summary>
    public string Description => (Number + ". " + SectionName).TrimEnd() + ": " + Slide.Text.Replace('\n', ' ');

    /// <summary>Puts the slide live (or in the preview, in preview mode).</summary>
    [RelayCommand]
    private void Activate() => _activate(this);
}

/// <summary>The slide grid of the selected item, with the arrangement editor for songs.</summary>
public sealed partial class SlideGridViewModel : ObservableObject
{
    private readonly ShowController _show;
    private readonly ThemeCache _themes;
    private readonly UiPreferences _prefs;
    private readonly ServiceWorkspace _workspace;
    private readonly LibraryDatabase _db;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private CompiledServiceItem? _built;
    private string? _arrangementItemId;
    private SongItem? _arrangementSource;
    private string? _songbook;

    [ObservableProperty]
    private string _itemTitle = string.Empty;

    [ObservableProperty]
    private string _itemSubtitle = string.Empty;

    [ObservableProperty]
    private string? _problem;

    [ObservableProperty]
    private ArrangementEditorViewModel? _arrangement;

    [ObservableProperty]
    private bool _canEditSong;

    /// <summary>The tile of the live slide when it is in the item that is shown; the view scrolls it into sight.</summary>
    [ObservableProperty]
    private SlideTileViewModel? _liveTile;

    /// <summary>Height of the footer bar below the picture of a tile.</summary>
    public const double TileBarHeight = 22;

    /// <summary>One step of "larger slides" and "smaller slides".</summary>
    public const int TileWidthStep = 30;

    /// <summary>Creates the grid.</summary>
    public SlideGridViewModel(ShowController show, ThemeCache themes, UiPreferences prefs, ServiceWorkspace workspace, LibraryDatabase db, IUiDispatcher ui, Action<Exception> onError)
    {
        _show = show;
        _themes = themes;
        _prefs = prefs;
        _workspace = workspace;
        _db = db;
        _ui = ui;
        _onError = onError;
        _prefs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UiPreferences.TileWidth))
            {
                OnPropertyChanged(nameof(TileWidth));
                OnPropertyChanged(nameof(TileHeight));
                OnPropertyChanged(nameof(TileWidthValue));
                LargerSlidesCommand.NotifyCanExecuteChanged();
                SmallerSlidesCommand.NotifyCanExecuteChanged();
                foreach (SlideTileViewModel t in Tiles)
                {
                    t.Width = TileWidth;
                    t.Height = TileHeight;
                }
            }
            else if (e.PropertyName == nameof(UiPreferences.SlideView))
            {
                OnPropertyChanged(nameof(SlideView));
            }
            else if (e.PropertyName == nameof(UiPreferences.PreviewMode))
            {
                OnPropertyChanged(nameof(CanPreview));
            }
        };
    }

    /// <summary>The tiles of the selected item.</summary>
    public ObservableCollection<SlideTileViewModel> Tiles { get; } = [];

    /// <summary>Tile width from the preferences.</summary>
    public double TileWidth => _prefs.TileWidth;

    /// <summary>Tile height: a 16:9 picture and the footer bar below it.</summary>
    public double TileHeight => Math.Round(TileWidth * 9 / 16.0) + TileBarHeight;

    /// <summary>The tile width for the slider (a slider works with fractions; the preference is whole pixels).</summary>
    public double TileWidthValue
    {
        get => _prefs.TileWidth;
        set => _prefs.TileWidth = (int)Math.Clamp(Math.Round(value), UiPreferences.MinTileWidth, UiPreferences.MaxTileWidth);
    }

    /// <summary>How the slides are shown: one of <see cref="SlideViews"/>.</summary>
    public string SlideView => SlideViews.Normalize(_prefs.SlideView);

    /// <summary>True in preview mode: a slide can be put in the preview.</summary>
    public bool CanPreview => _prefs.PreviewMode;

    /// <summary>
    /// The label of the section the operator asked to edit from the slide menu. The song editor opens through the existing
    /// command; an editor that can open one section reads this. It is cleared when another item is shown.
    /// </summary>
    public string? SectionToEdit { get; set; }

    /// <summary>Shows the slides as a grid, as text or as a list (title strip and View menu share this command).</summary>
    [RelayCommand]
    private void SetSlideView(string? view) => _prefs.SlideView = SlideViews.Normalize(view);

    /// <summary>Larger slides.</summary>
    [RelayCommand(CanExecute = nameof(CanLarger))]
    private void LargerSlides() => TileWidthValue = _prefs.TileWidth + TileWidthStep;

    /// <summary>Smaller slides.</summary>
    [RelayCommand(CanExecute = nameof(CanSmaller))]
    private void SmallerSlides() => TileWidthValue = _prefs.TileWidth - TileWidthStep;

    private bool CanLarger() => _prefs.TileWidth < UiPreferences.MaxTileWidth;

    private bool CanSmaller() => _prefs.TileWidth > UiPreferences.MinTileWidth;

    /// <summary>Shows or hides the arrangement bar.</summary>
    [RelayCommand]
    private void ToggleArrangementBar() => _prefs.ArrangementBarVisible = !_prefs.ArrangementBarVisible;

    /// <summary>Puts a slide live, also in preview mode (slide menu).</summary>
    public void PutLive(SlideTileViewModel tile) => _show.Execute(new SlideGoto(tile.ItemId, tile.Index), CommandOrigin.Operator);

    /// <summary>Puts a slide in the preview (slide menu, preview mode only).</summary>
    public void Preview(SlideTileViewModel tile)
    {
        if (CanPreview)
        {
            _show.Execute(new PreviewSelect(tile.ItemId, tile.Index), CommandOrigin.Operator);
        }
    }

    /// <summary>The id of the item that is shown, or null.</summary>
    public string? ItemId => _built?.ItemId;

    /// <summary>Renders the state (UI thread).</summary>
    public void Update(ShowState state)
    {
        CompiledServiceItem? item = state.SelectedItemId is { } id ? _show.Service?.Items.FirstOrDefault(i => i.ItemId == id) : null;
        if (!ReferenceEquals(item, _built))
        {
            Rebuild(item);
        }

        string? itemId = item?.ItemId;
        int live = state.Live is { } l && l.ItemId == itemId ? l.Index : -1;
        int next = state.Next is { } n && n.ItemId == itemId ? n.Index : -1;
        int prev = state.Preview is { } p && p.ItemId == itemId ? p.Index : -1;
        SlideTileViewModel? liveTile = null;
        foreach (SlideTileViewModel t in Tiles)
        {
            t.IsLive = t.Index == live;
            t.IsNext = t.Index == next && t.Index != live;
            t.IsPreview = t.Index == prev && t.Index != live;
            if (t.IsLive)
            {
                liveTile = t;
            }
        }

        LiveTile = liveTile;
    }

    /// <summary>Rebuilds the tiles (after a theme change).</summary>
    public void Invalidate() => _built = null;

    private void Rebuild(CompiledServiceItem? item)
    {
        if (item?.ItemId != _built?.ItemId)
        {
            SectionToEdit = null;
        }

        _built = item;
        Tiles.Clear();
        Problem = Options.ProblemText(item?.Problem);
        ItemTitle = item?.Title ?? string.Empty;
        _songbook = null;
        ItemSubtitle = Subtitle(item);
        CanEditSong = item?.Kind == ServiceItemKind.Song;
        if (item is not null)
        {
            Theme theme = _themes.Get(item.ThemeId);
            for (int i = 0; i < item.Slides.Count; i++)
            {
                Tiles.Add(new SlideTileViewModel(item.ItemId, i, item.Slides[i], theme, Activate) { Width = TileWidth, Height = TileHeight });
            }
        }

        _ = LoadArrangementAsync(item);
    }

    private string Subtitle(CompiledServiceItem? item)
    {
        if (item is null)
        {
            return string.Empty;
        }

        string count = Loc.Format("Service.SlideCount", item.Slides.Count);
        return _songbook is null ? count : _songbook + "  ·  " + count;
    }

    private void Activate(SlideTileViewModel tile)
    {
        ShowCommand command = _prefs.PreviewMode ? new PreviewSelect(tile.ItemId, tile.Index) : new SlideGoto(tile.ItemId, tile.Index);
        _show.Execute(command, CommandOrigin.Operator);
    }

    private async Task LoadArrangementAsync(CompiledServiceItem? item)
    {
        try
        {
            Service? service = _workspace.Current;
            SongItem? si = item is { Kind: ServiceItemKind.Song } ? service?.Items.OfType<SongItem>().FirstOrDefault(s => s.Id == item.ItemId) : null;
            Song? song = si is null ? null : await _db.Songs.GetAsync(si.SongId).ConfigureAwait(false);
            _ui.Post(() =>
            {
                if (!ReferenceEquals(_built, item))
                {
                    return;
                }

                // The service is compiled again after every edit of it; an order that was not saved yet survives that.
                ArrangementEditorViewModel? previous = _arrangementItemId is not null && _arrangementItemId == si?.Id ? Arrangement : null;
                _arrangementItemId = si?.Id;
                _arrangementSource = si;
                _songbook = song is { Songbook.Length: > 0 }
                    ? (song.Songbook + " " + song.SongbookNumber?.ToString(System.Globalization.CultureInfo.CurrentCulture)).TrimEnd()
                    : null;
                ItemSubtitle = Subtitle(item);
                ArrangementEditorViewModel? editor = song is null || si is null ? null : new ArrangementEditorViewModel(song, si, ApplyArrangementAsync, SaveArrangementAsync);
                if (previous is not null)
                {
                    editor?.TakeOver(previous);
                }

                Arrangement = editor;
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    private async Task ApplyArrangementAsync(string? name)
    {
        if (_arrangementItemId is { } id)
        {
            await _workspace.SetArrangementAsync(id, name).ConfigureAwait(false);
        }
    }

    private async Task<Song> SaveArrangementAsync(Song song, string name, IReadOnlyList<string> labels)
    {
        // The item is read before the save: the operator may select another song while the save runs.
        string? itemId = _arrangementItemId;
        var list = song.Arrangements.Where(a => !string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        list.Add(new Arrangement(name, labels));
        Song updated = song with { Arrangements = list };
        // Through LocalEdits, so that a sync that replaced the song meanwhile is not overwritten: the edit is then kept as a copy.
        LocalSave saved = await LocalEdits.SaveSongAsync(_db, song, updated).ConfigureAwait(false);
        if (saved.SavedAsCopy)
        {
            // The item of the service still shows the song from the server, which does not have this arrangement.
            return song;
        }

        if (itemId is { } id)
        {
            await _workspace.SetArrangementAsync(id, name).ConfigureAwait(false);
        }

        return updated;
    }

    /// <summary>The song item currently shown in the arrangement editor, if any.</summary>
    internal SongItem? ArrangementSource => _arrangementSource;
}

/// <summary>The full names of song sections, in the language of the interface.</summary>
public static class SectionNames
{
    /// <summary>"Verse 1", "Chorus", "Chorus 2"; a section of kind Other keeps its own name.</summary>
    public static string Of(SectionKind kind, int number, string label)
    {
        if (kind == SectionKind.Other)
        {
            return label;
        }

        string name = Loc.Get("Section." + kind);
        return kind == SectionKind.Verse || number > 1
            ? name + " " + Math.Max(1, number).ToString(System.Globalization.CultureInfo.CurrentCulture)
            : name;
    }

    /// <summary>The name for the footer bar of a slide: the section of a song, otherwise the label unless that is only the slide number.</summary>
    public static string Of(Slide slide, int index)
    {
        if (slide.Section is { } kind)
        {
            return Of(kind, slide.SectionNumber, slide.Label);
        }

        return slide.Label == (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) ? string.Empty : slide.Label;
    }
}

/// <summary>One section in the arrangement bar: a coloured chip with the short label.</summary>
public sealed class ArrangementChipViewModel
{
    /// <summary>Creates a chip for a section.</summary>
    public ArrangementChipViewModel(SongSection section)
    {
        Label = section.Label;
        Name = SectionNames.Of(section.Kind, section.Number, section.Label);
        ColorKind = SectionColors.KindOf(section.Kind);
    }

    /// <summary>Short label (V1, R).</summary>
    public string Label { get; }

    /// <summary>Full name ("Verse 1").</summary>
    public string Name { get; }

    /// <summary>The full name: what a screen reader says for the chip.</summary>
    public override string ToString() => Name;

    /// <summary>Colour group.</summary>
    public SectionColorKind ColorKind { get; }
}

/// <summary>
/// The arrangement bar of a song item: pick a named arrangement, or build a new order of sections (add, move, remove) and
/// save it under a name. The slides, and whatever is live, only follow when an arrangement is picked or saved.
/// </summary>
public sealed partial class ArrangementEditorViewModel : ObservableObject
{
    private readonly Func<string?, Task> _apply;
    private readonly Func<Song, string, IReadOnlyList<string>, Task<Song>> _save;
    private Song _song;
    private bool _loading;

    [ObservableProperty]
    private string _selectedArrangement;

    [ObservableProperty]
    private string _newName = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveEntryCommand), nameof(MoveLeftCommand), nameof(MoveRightCommand))]
    private int _selectedIndex = -1;

    /// <summary>True when the order in the bar differs from the arrangement that is in use (not saved yet).</summary>
    [ObservableProperty]
    private bool _isModified;

    /// <summary>Creates the editor for a song item.</summary>
    public ArrangementEditorViewModel(Song song, SongItem item, Func<string?, Task> apply, Func<Song, string, IReadOnlyList<string>, Task<Song>> save)
    {
        _song = song;
        _apply = apply;
        _save = save;
        _loading = true;
        Names.Add(NaturalOrder);
        foreach (Arrangement a in song.Arrangements)
        {
            Names.Add(a.Name);
        }

        string? chosen = item.Arrangement ?? song.DefaultArrangement;
        _selectedArrangement = chosen is { Length: > 0 } n && Names.FirstOrDefault(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase)) is { } found
            ? found
            : NaturalOrder;
        _loading = false;
        foreach (SongSection s in song.Sections)
        {
            AvailableSections.Add(new ArrangementChipViewModel(s));
        }

        LoadSequence();
    }

    /// <summary>Entry of the arrangement list that stands for the sections in their natural order.</summary>
    public static string NaturalOrder => Loc.Get("Arrangement.Natural");

    /// <summary>The arrangement names (first the natural order).</summary>
    public ObservableCollection<string> Names { get; } = [];

    /// <summary>The sections one can add.</summary>
    public ObservableCollection<ArrangementChipViewModel> AvailableSections { get; } = [];

    /// <summary>The working sequence.</summary>
    public ObservableCollection<ArrangementChipViewModel> Sequence { get; } = [];

    /// <summary>The sequence as one line ("V1 R V2 R").</summary>
    public string SequenceText => string.Join(' ', Sequence.Select(c => c.Label));

    partial void OnSelectedArrangementChanged(string value)
    {
        if (_loading)
        {
            return;
        }

        LoadSequence();
        _ = _apply(value == NaturalOrder ? string.Empty : value);
    }

    private IEnumerable<SongSection> Stored() => _song.ResolveSections(SelectedArrangement == NaturalOrder ? string.Empty : SelectedArrangement);

    private void LoadSequence()
    {
        Sequence.Clear();
        foreach (SongSection s in Stored())
        {
            Sequence.Add(new ArrangementChipViewModel(s));
        }

        NewName = SelectedArrangement == NaturalOrder ? string.Empty : SelectedArrangement;
        SelectedIndex = -1;
        Changed();
    }

    private void Changed()
    {
        IsModified = !Stored().Select(s => s.Label).SequenceEqual(Sequence.Select(c => c.Label), StringComparer.Ordinal);
        OnPropertyChanged(nameof(SequenceText));
        RemoveEntryCommand.NotifyCanExecuteChanged();
        MoveLeftCommand.NotifyCanExecuteChanged();
        MoveRightCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Takes the order that was not saved yet over from the editor this one replaces (the same song item, compiled again),
    /// as far as the song and the arrangement in use are still the same.
    /// </summary>
    internal void TakeOver(ArrangementEditorViewModel previous)
    {
        if (!previous.IsModified || previous._song.Id != _song.Id || !string.Equals(previous.SelectedArrangement, SelectedArrangement, StringComparison.Ordinal))
        {
            return;
        }

        Sequence.Clear();
        foreach (SongSection section in previous.Sequence
                     .Select(chip => _song.Sections.FirstOrDefault(s => string.Equals(s.Label, chip.Label, StringComparison.OrdinalIgnoreCase)))
                     .OfType<SongSection>())
        {
            Sequence.Add(new ArrangementChipViewModel(section));
        }

        NewName = previous.NewName;
        SelectedIndex = Math.Min(previous.SelectedIndex, Sequence.Count - 1);
        Changed();
    }

    /// <summary>Uses a named arrangement (or the natural order) for this item.</summary>
    [RelayCommand]
    private void SelectArrangement(string? name)
    {
        if (name is not null && Names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) is { } found)
        {
            SelectedArrangement = found;
        }
    }

    /// <summary>Throws the changes away: back to the arrangement that is in use.</summary>
    [RelayCommand]
    private void Revert() => LoadSequence();

    /// <summary>Appends a section to the working sequence.</summary>
    [RelayCommand]
    private void AddSection(string? label)
    {
        if (_song.Sections.FirstOrDefault(s => string.Equals(s.Label, label, StringComparison.OrdinalIgnoreCase)) is { } section)
        {
            Sequence.Add(new ArrangementChipViewModel(section));
            SelectedIndex = Sequence.Count - 1;
            Changed();
        }
    }

    /// <summary>Moves an entry to another place (drag and drop). Returns false when nothing moved.</summary>
    public bool Move(int from, int to)
    {
        if (from < 0 || from >= Sequence.Count)
        {
            return false;
        }

        to = Math.Clamp(to, 0, Sequence.Count - 1);
        if (to == from)
        {
            return false;
        }

        // Clear the selection first: the list box that shows the sequence would otherwise follow the move with a stale index.
        SelectedIndex = -1;
        Sequence.Move(from, to);
        SelectedIndex = to;
        Changed();
        return true;
    }

    /// <summary>Removes the selected entry of the working sequence.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void RemoveEntry()
    {
        int i = SelectedIndex;
        if (i >= 0 && i < Sequence.Count)
        {
            SelectedIndex = -1;
            Sequence.RemoveAt(i);
            SelectedIndex = Math.Min(i, Sequence.Count - 1);
            Changed();
        }
    }

    /// <summary>Moves the selected entry one place left.</summary>
    [RelayCommand(CanExecute = nameof(CanMoveLeft))]
    private void MoveLeft() => Move(SelectedIndex, SelectedIndex - 1);

    /// <summary>Moves the selected entry one place right.</summary>
    [RelayCommand(CanExecute = nameof(CanMoveRight))]
    private void MoveRight() => Move(SelectedIndex, SelectedIndex + 1);

    private bool HasSelection() => SelectedIndex >= 0 && SelectedIndex < Sequence.Count;

    private bool CanMoveLeft() => SelectedIndex > 0 && SelectedIndex < Sequence.Count;

    private bool CanMoveRight() => SelectedIndex >= 0 && SelectedIndex < Sequence.Count - 1;

    private bool CanSave() => Sequence.Count > 0;

    /// <summary>Saves the working sequence under <see cref="NewName"/> on the song and uses it for this item.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        // The entry for the natural order is not a name an arrangement can have.
        string name = string.IsNullOrWhiteSpace(NewName) || string.Equals(NewName.Trim(), NaturalOrder, StringComparison.OrdinalIgnoreCase)
            ? Loc.Get("Arrangement.DefaultName")
            : NewName.Trim();
        if (Sequence.Count == 0)
        {
            return;
        }

        _song = await _save(_song, name, Sequence.Select(c => c.Label).ToArray());
        _loading = true;
        if (!Names.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            Names.Add(name);
        }

        SelectedArrangement = Names.First(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        _loading = false;
        NewName = SelectedArrangement;
        Changed();
    }
}
