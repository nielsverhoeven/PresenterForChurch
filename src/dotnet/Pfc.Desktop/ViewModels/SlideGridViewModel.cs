// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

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

    /// <summary>Accessible description.</summary>
    public string Description => Slide.Label + ": " + Slide.Text.Replace('\n', ' ');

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
            if (e.PropertyName == nameof(UiPreferences.GridSize))
            {
                OnPropertyChanged(nameof(TileWidth));
                OnPropertyChanged(nameof(TileHeight));
                foreach (SlideTileViewModel t in Tiles)
                {
                    t.Width = TileWidth;
                    t.Height = TileHeight;
                }
            }
        };
    }

    /// <summary>The tiles of the selected item.</summary>
    public ObservableCollection<SlideTileViewModel> Tiles { get; } = [];

    /// <summary>Tile width for the chosen size (S/M/L).</summary>
    public double TileWidth => _prefs.GridSize switch { "S" => 150, "L" => 300, _ => 210 };

    /// <summary>Tile height (16:9).</summary>
    public double TileHeight => TileWidth * 9 / 16;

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
        foreach (SlideTileViewModel t in Tiles)
        {
            t.IsLive = t.Index == live;
            t.IsNext = t.Index == next && t.Index != live;
            t.IsPreview = t.Index == prev;
        }
    }

    /// <summary>Rebuilds the tiles (after a theme change).</summary>
    public void Invalidate() => _built = null;

    private void Rebuild(CompiledServiceItem? item)
    {
        _built = item;
        Tiles.Clear();
        Problem = item?.Problem switch
        {
            ServiceProblems.SongNotFound => Loc.Get("Problem.SongNotFound"),
            ServiceProblems.PassageNotAvailable => Loc.Get("Problem.PassageNotAvailable"),
            var other => other,
        };
        ItemTitle = item?.Title ?? string.Empty;
        ItemSubtitle = item is null ? string.Empty : Loc.Format("Service.SlideCount", item.Slides.Count);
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

                _arrangementItemId = si?.Id;
                _arrangementSource = si;
                Arrangement = song is null || si is null ? null : new ArrangementEditorViewModel(song, si, ApplyArrangementAsync, SaveArrangementAsync);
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
        var list = song.Arrangements.Where(a => !string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        list.Add(new Arrangement(name, labels));
        Song updated = song with { Arrangements = list };
        await _db.Songs.SaveAsync(updated).ConfigureAwait(false);
        if (_arrangementItemId is { } id)
        {
            await _workspace.SetArrangementAsync(id, name).ConfigureAwait(false);
        }

        return updated;
    }

    /// <summary>The song item currently shown in the arrangement editor, if any.</summary>
    internal SongItem? ArrangementSource => _arrangementSource;
}

/// <summary>Editor of the order of sections of a song item: pick a named arrangement, or build a new sequence and save it.</summary>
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
    private int _selectedIndex = -1;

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
            AvailableSections.Add(s.Label);
        }

        LoadSequence();
    }

    /// <summary>Entry of the arrangement list that stands for the sections in their natural order.</summary>
    public static string NaturalOrder => Loc.Get("Arrangement.Natural");

    /// <summary>The arrangement names (first the natural order).</summary>
    public ObservableCollection<string> Names { get; } = [];

    /// <summary>The section labels one can add.</summary>
    public ObservableCollection<string> AvailableSections { get; } = [];

    /// <summary>The working sequence of labels.</summary>
    public ObservableCollection<string> Sequence { get; } = [];

    /// <summary>The sequence as one line ("V1 R V2 R").</summary>
    public string SequenceText => string.Join(' ', Sequence);

    partial void OnSelectedArrangementChanged(string value)
    {
        if (_loading)
        {
            return;
        }

        LoadSequence();
        _ = _apply(value == NaturalOrder ? string.Empty : value);
    }

    private void LoadSequence()
    {
        Sequence.Clear();
        string? name = SelectedArrangement == NaturalOrder ? null : SelectedArrangement;
        foreach (SongSection s in _song.ResolveSections(name ?? string.Empty))
        {
            Sequence.Add(s.Label);
        }

        NewName = name ?? string.Empty;
        OnPropertyChanged(nameof(SequenceText));
    }

    /// <summary>Appends a section to the working sequence.</summary>
    [RelayCommand]
    private void AddSection(string? label)
    {
        if (!string.IsNullOrEmpty(label))
        {
            Sequence.Add(label);
            OnPropertyChanged(nameof(SequenceText));
        }
    }

    /// <summary>Removes the selected entry of the working sequence.</summary>
    [RelayCommand]
    private void RemoveEntry()
    {
        if (SelectedIndex >= 0 && SelectedIndex < Sequence.Count)
        {
            Sequence.RemoveAt(SelectedIndex);
            SelectedIndex = Math.Min(SelectedIndex, Sequence.Count - 1);
            OnPropertyChanged(nameof(SequenceText));
        }
    }

    /// <summary>Moves the selected entry one place left.</summary>
    [RelayCommand]
    private void MoveLeft()
    {
        int i = SelectedIndex;
        if (i > 0 && i < Sequence.Count)
        {
            Sequence.Move(i, i - 1);
            SelectedIndex = i - 1;
            OnPropertyChanged(nameof(SequenceText));
        }
    }

    /// <summary>Moves the selected entry one place right.</summary>
    [RelayCommand]
    private void MoveRight()
    {
        int i = SelectedIndex;
        if (i >= 0 && i < Sequence.Count - 1)
        {
            Sequence.Move(i, i + 1);
            SelectedIndex = i + 1;
            OnPropertyChanged(nameof(SequenceText));
        }
    }

    /// <summary>Saves the working sequence under <see cref="NewName"/> on the song and uses it for this item.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        string name = string.IsNullOrWhiteSpace(NewName) ? Loc.Get("Arrangement.DefaultName") : NewName.Trim();
        if (Sequence.Count == 0)
        {
            return;
        }

        _song = await _save(_song, name, Sequence.ToArray());
        _loading = true;
        if (!Names.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            Names.Add(name);
        }

        SelectedArrangement = Names.First(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        _loading = false;
    }
}
