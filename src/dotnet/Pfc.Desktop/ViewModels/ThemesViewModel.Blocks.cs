// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;

namespace Pfc.Desktop.ViewModels;

/// <summary>A block in the list of blocks; the first one is in front.</summary>
public sealed partial class ThemeBlockRowViewModel(string id, Action<ThemeBlockRowViewModel> toggled) : ObservableObject
{
    private bool _updating;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private bool _isShown = true;

    [ObservableProperty]
    private bool _isLocked;

    /// <summary>Id of the block.</summary>
    public string Id { get; } = id;

    /// <summary>What the block shows.</summary>
    public ThemeBlockContent Content { get; private set; }

    internal void Update(ThemeBlock block)
    {
        _updating = true;
        Content = block.Content;
        Name = block.Content == ThemeBlockContent.FixedText && !string.IsNullOrWhiteSpace(block.FixedText)
            ? block.FixedText.ReplaceLineEndings(" ")
            : ThemeSamples.ContentName(block.Content);
        IsShown = !block.Hidden;
        IsLocked = block.Locked;
        _updating = false;
    }

    partial void OnIsShownChanged(bool value) => Toggled();

    partial void OnIsLockedChanged(bool value) => Toggled();

    private void Toggled()
    {
        if (!_updating)
        {
            toggled(this);
        }
    }
}

/// <summary>Where a block goes with the align buttons.</summary>
public enum BlockPlace
{
    /// <summary>To the left edge.</summary>
    Left,

    /// <summary>To the middle, sideways.</summary>
    Center,

    /// <summary>To the right edge.</summary>
    Right,

    /// <summary>To the top edge.</summary>
    Top,

    /// <summary>To the middle, up and down.</summary>
    Middle,

    /// <summary>To the bottom edge.</summary>
    Bottom,

    /// <summary>Over the whole slide.</summary>
    Fill,
}

/// <content>The draft: its blocks, the selected block, undo, and the properties of the inspector.</content>
public sealed partial class ThemesViewModel
{
    private const string DragKey = "drag";
    private const int UndoSteps = 100;

    /// <summary>Changes of the same property within this time are one step of undo.</summary>
    private const long SameChangeMilliseconds = 1000;

    private readonly record struct Step(Theme Theme, string? BlockId, bool Title);

    private readonly List<Step> _undo = [];
    private readonly List<Step> _redo = [];
    private readonly Dictionary<string, string> _typed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _invalid = new(StringComparer.Ordinal);
    private string? _lastKey;
    private long _lastChange;
    private string? _selectedId;
    private bool _syncingRows;

    /// <summary>True while the layout for title slides is on the canvas.</summary>
    [ObservableProperty]
    private bool _editingTitle;

    /// <summary>True to show the sample with more text.</summary>
    [ObservableProperty]
    private bool _longSample;

    /// <summary>The page of the inspector: 0 = the block, 1 = the theme.</summary>
    [ObservableProperty]
    private int _inspectorPage;

    /// <summary>The blocks of the layout on the canvas, the front one first.</summary>
    public ObservableCollection<ThemeBlockRowViewModel> Blocks { get; } = [];

    /// <summary>Horizontal alignments.</summary>
    public IReadOnlyList<Choice<TextAlignment>> AlignmentOptions { get; } = Options.Alignments();

    /// <summary>Vertical alignments.</summary>
    public IReadOnlyList<Choice<VerticalAlignment>> VerticalOptions { get; } = Options.VerticalAlignments();

    /// <summary>The kinds of themes.</summary>
    public IReadOnlyList<Choice<ThemeKind>> KindOptions { get; } = [.. Enum.GetValues<ThemeKind>().Select(k => new Choice<ThemeKind>(k, ThemeSamples.KindName(k)))];

    /// <summary>How a picture fills its block.</summary>
    public IReadOnlyList<Choice<PictureFit>> FitOptions { get; } = [.. Enum.GetValues<PictureFit>().Select(f => new Choice<PictureFit>(f, Loc.Get("Edit.Theme.Fit." + f)))];

    /// <summary>What can be added to this theme; it depends on the kind.</summary>
    public IReadOnlyList<Choice<ThemeBlockContent>> AddOptions { get; private set; } = [];

    /// <summary>The slide on the canvas.</summary>
    public Slide Sample { get; private set; } = new(string.Empty, string.Empty);

    /// <summary>The blocks of the layout on the canvas, from back to front.</summary>
    public IReadOnlyList<ThemeBlock> CurrentBlocks => EditingTitle && _draft.TitleBlocks is { } title ? title : ThemeLayout.BlocksOf(_draft);

    /// <summary>The selected block, or null.</summary>
    public ThemeBlock? SelectedBlock => CurrentBlocks.FirstOrDefault(b => b.Id == _selectedId);

    /// <summary>The row of the selected block.</summary>
    public ThemeBlockRowViewModel? SelectedRow
    {
        get => Blocks.FirstOrDefault(r => r.Id == _selectedId);
        set
        {
            if (!_syncingRows && value is not null)
            {
                SelectBlock(value.Id);
            }
        }
    }

    /// <summary>True when a block is selected.</summary>
    public bool HasBlock => SelectedBlock is not null;

    /// <summary>True when the selected block shows text.</summary>
    public bool IsTextBlock => SelectedBlock?.IsText == true;

    /// <summary>True when the selected block has a text of its own.</summary>
    public bool IsFixedText => SelectedBlock?.Content == ThemeBlockContent.FixedText;

    /// <summary>True when the selected block is a picture.</summary>
    public bool IsPicture => SelectedBlock?.Content == ThemeBlockContent.Picture;

    /// <summary>The name of the selected block.</summary>
    public string SelectedBlockName => SelectedBlock is { } b ? ThemeSamples.ContentName(b.Content) : string.Empty;

    /// <summary>True when there is something to undo.</summary>
    public bool CanUndo => _undo.Count > 0;

    /// <summary>True when there is something to do again.</summary>
    public bool CanRedo => _redo.Count > 0;

    private ThemeBlock? MainBlock() => CurrentBlocks.LastOrDefault(b => b.Content == ThemeBlockContent.Text) ?? (CurrentBlocks is [.., { } last] ? last : null);

    partial void OnEditingTitleChanged(bool value)
    {
        if (CurrentBlocks.All(b => b.Id != _selectedId))
        {
            _selectedId = MainBlock()?.Id;
        }

        ForgetTyped();
        _lastKey = null;
        Show();
    }

    partial void OnLongSampleChanged(bool value) => Show();

    // ------------------------------------------------------------------ changing the draft

    /// <summary>Replaces the draft. Changes with the same key that follow each other quickly are one step of undo.</summary>
    private void Edit(Func<Theme, Theme> change, string? key = null)
    {
        Theme before = _draft;
        Theme after = change(before);
        if (after == before)
        {
            // Nothing changed: the controls get their value back.
            Show();
            return;
        }

        long now = Environment.TickCount64;
        if (key is null || key != _lastKey || (key != DragKey && now - _lastChange > SameChangeMilliseconds))
        {
            _undo.Add(new Step(before, _selectedId, EditingTitle));
            if (_undo.Count > UndoSteps)
            {
                _undo.RemoveAt(0);
            }
        }

        _redo.Clear();
        _lastKey = key;
        _lastChange = now;
        _draft = after;
        ConfirmingDelete = false;
        Show();
    }

    private static Theme WithLayout(Theme theme, bool title, IReadOnlyList<ThemeBlock> blocks) => title
        ? ThemeLayout.WithBlocks(theme, ThemeLayout.BlocksOf(theme), blocks)
        : ThemeLayout.WithBlocks(theme, blocks, theme.TitleBlocks);

    private void EditBlocks(Func<IReadOnlyList<ThemeBlock>, IReadOnlyList<ThemeBlock>> change, string? key = null)
    {
        bool title = EditingTitle;
        Edit(t => WithLayout(t, title, change(CurrentBlocks)), key);
    }

    private void EditBlock(Func<ThemeBlock, ThemeBlock> change, [CallerMemberName] string? key = null)
    {
        if (SelectedBlock is { } selected && change(selected) is { } changed && changed != selected)
        {
            EditBlocks(blocks => [.. blocks.Select(b => b.Id == selected.Id ? changed : b)], key);
        }
    }

    private void EditStyle(Func<TextStyle, TextStyle> change, [CallerMemberName] string? key = null) =>
        EditBlock(b => b.Style is { } style ? b with { Style = change(style) } : b, key);

    /// <summary>Everything the view shows comes from the draft: after a change all of it is read again.</summary>
    private void Show()
    {
        Sample = ThemeSamples.For(_draft, EditingTitle, LongSample);
        if (AddOptions.Count == 0 || !AddOptions.Select(o => o.Value).SequenceEqual(ThemeLayout.ContentsFor(_draft.Kind)))
        {
            AddOptions = [.. ThemeLayout.ContentsFor(_draft.Kind).Select(c => new Choice<ThemeBlockContent>(c, ThemeSamples.ContentName(c)))];
        }

        ShowRows();
        Errors = string.Join('\n', _invalid.Values);
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(new PropertyChangedEventArgs(string.Empty));
    }

    private void ShowRows()
    {
        _syncingRows = true;
        try
        {
            ThemeBlock[] front = [.. CurrentBlocks.Reverse()];
            if (!Blocks.Select(r => r.Id).SequenceEqual(front.Select(b => b.Id)))
            {
                Blocks.Clear();
                foreach (ThemeBlock block in front)
                {
                    Blocks.Add(new ThemeBlockRowViewModel(block.Id, OnRowToggled));
                }
            }

            for (int i = 0; i < front.Length; i++)
            {
                Blocks[i].Update(front[i]);
            }
        }
        finally
        {
            _syncingRows = false;
        }
    }

    private void OnRowToggled(ThemeBlockRowViewModel row) =>
        EditBlocks(blocks => [.. blocks.Select(b => b.Id == row.Id ? b with { Hidden = !row.IsShown, Locked = row.IsLocked } : b)]);

    // ------------------------------------------------------------------ selecting, dragging, keys

    /// <summary>Selects a block (null = none) and shows its properties.</summary>
    public void SelectBlock(string? id)
    {
        if (id == _selectedId)
        {
            return;
        }

        _selectedId = id;
        _lastKey = null;
        ForgetTyped();
        InspectorPage = SelectedBlock is null ? 1 : 0;
        Show();
    }

    /// <summary>A drag starts; all moves until <see cref="EndDrag"/> are one step of undo.</summary>
    public void BeginDrag() => _lastKey = null;

    /// <summary>The drag has brought the selected block here.</summary>
    public void DragTo(BlockRect rect) =>
        EditBlock(b => b with { X = rect.X, Y = rect.Y, Width = rect.Width, Height = rect.Height }, DragKey);

    /// <summary>The drag ends; when cancelled the block goes back.</summary>
    public void EndDrag(bool cancelled)
    {
        if (cancelled && _lastKey == DragKey)
        {
            Undo();
            _redo.Clear();
            Show();
        }

        _lastKey = null;
    }

    /// <summary>Moves the selected block (arrow keys).</summary>
    public void Nudge(double dx, double dy)
    {
        if (SelectedBlock is { Locked: false } block)
        {
            BlockRect rect = BlockGeometry.KeepVisible(BlockRect.Of(block) with { X = block.X + dx, Y = block.Y + dy });
            EditBlock(b => b with { X = rect.X, Y = rect.Y });
        }
    }

    /// <summary>Takes back the last change.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => Go(_undo, _redo);

    /// <summary>Does the change that was taken back again.</summary>
    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => Go(_redo, _undo);

    private void Go(List<Step> from, List<Step> to)
    {
        if (from.Count == 0)
        {
            return;
        }

        Step step = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(new Step(_draft, _selectedId, EditingTitle));
        _draft = step.Theme;
        _selectedId = step.BlockId;
        _lastKey = null;
        ForgetTyped();
        EditingTitle = step.Title && _draft.TitleBlocks is not null;
        Show();
    }

    // ------------------------------------------------------------------ blocks

    /// <summary>Adds a block in front of the others and selects it.</summary>
    [RelayCommand]
    private void AddBlock(ThemeBlockContent content)
    {
        ThemeBlock block = ThemeTemplates.NewBlock(content, _draft.Text) with { FixedText = content == ThemeBlockContent.FixedText ? Loc.Get("Edit.Theme.NewText") : null };
        Insert(CurrentBlocks.Count, block);
    }

    /// <summary>Adds a copy of the selected block.</summary>
    [RelayCommand]
    private void DuplicateBlock()
    {
        if (SelectedBlock is { } block)
        {
            Insert(IndexOfSelected() + 1, block with { Id = new ThemeBlock().Id, Locked = false, X = block.X + 40, Y = block.Y + 40 });
        }
    }

    private void Insert(int index, ThemeBlock block)
    {
        if (CurrentBlocks.Count >= ThemeLayout.MaxBlocks)
        {
            return;
        }

        while (CurrentBlocks.Any(b => b.X == block.X && b.Y == block.Y))
        {
            block = block with { X = block.X + 20, Y = block.Y + 20 };
        }

        BlockRect rect = BlockGeometry.KeepVisible(BlockRect.Of(block));
        block = block with { X = rect.X, Y = rect.Y };
        EditBlocks(blocks => [.. blocks.Take(index), block, .. blocks.Skip(index)]);
        SelectBlock(block.Id);
    }

    /// <summary>Removes the selected block.</summary>
    [RelayCommand]
    private void DeleteBlock()
    {
        if (SelectedBlock is not { } block)
        {
            return;
        }

        int index = IndexOfSelected();
        EditBlocks(blocks => [.. blocks.Where(b => b.Id != block.Id)]);
        SelectBlock(CurrentBlocks.ElementAtOrDefault(Math.Max(0, index - 1))?.Id);
    }

    /// <summary>One place to the front.</summary>
    [RelayCommand]
    private void BringForward() => Reorder(1);

    /// <summary>One place to the back.</summary>
    [RelayCommand]
    private void SendBackward() => Reorder(-1);

    private void Reorder(int step)
    {
        int from = IndexOfSelected();
        int to = from + step;
        if (from < 0 || to < 0 || to >= CurrentBlocks.Count)
        {
            return;
        }

        EditBlocks(blocks =>
        {
            ThemeBlock[] list = [.. blocks];
            (list[from], list[to]) = (list[to], list[from]);
            return list;
        });
    }

    private int IndexOfSelected() => CurrentBlocks.ToList().FindIndex(b => b.Id == _selectedId);

    /// <summary>Puts the selected block against an edge, in the middle or over the whole slide.</summary>
    [RelayCommand]
    private void PlaceBlock(BlockPlace place) => EditBlock(b => place switch
    {
        BlockPlace.Left => b with { X = 0 },
        BlockPlace.Center => b with { X = Math.Round((ThemeLayout.CanvasWidth - b.Width) / 2) },
        BlockPlace.Right => b with { X = ThemeLayout.CanvasWidth - b.Width },
        BlockPlace.Top => b with { Y = 0 },
        BlockPlace.Middle => b with { Y = Math.Round((ThemeLayout.CanvasHeight - b.Height) / 2) },
        BlockPlace.Bottom => b with { Y = ThemeLayout.CanvasHeight - b.Height },
        _ => b with { X = 0, Y = 0, Width = ThemeLayout.CanvasWidth, Height = ThemeLayout.CanvasHeight },
    }, null);

    /// <summary>Chooses the picture of the selected block.</summary>
    [RelayCommand]
    private async Task PickPictureAsync()
    {
        string? id = _selectedId;
        if (await PickAsync().ConfigureAwait(false) is { } path)
        {
            _ui.Post(() =>
            {
                if (id == _selectedId)
                {
                    PicturePath = path;
                }
            });
        }
    }

    /// <summary>Chooses the background picture.</summary>
    [RelayCommand]
    private async Task PickBackgroundAsync()
    {
        long id = _draft.Id;
        if (await PickAsync().ConfigureAwait(false) is { } path)
        {
            _ui.Post(() =>
            {
                if (id == _draft.Id)
                {
                    BackgroundImagePath = path;
                }
            });
        }
    }

    private Task<string?> PickAsync() => _picker.PickFileAsync(Loc.Get("Library.PickImage"), MediaLibrary.PicturePatterns);

    // ------------------------------------------------------------------ properties of the theme

    /// <summary>Name of the theme.</summary>
    public string Name
    {
        get => _draft.Name;
        set => EditTheme(t => t with { Name = value ?? string.Empty });
    }

    private void EditTheme(Func<Theme, Theme> change, [CallerMemberName] string? key = null) => Edit(change, key);

    /// <summary>What the theme is made for.</summary>
    public Choice<ThemeKind> Kind
    {
        get => KindOptions.First(o => o.Value == _draft.Kind);
        set
        {
            if (value is not null && value.Value != _draft.Kind)
            {
                EditTheme(t => t with { Kind = value.Value });
            }
        }
    }

    /// <summary>Background colour.</summary>
    public string BackgroundColor
    {
        get => Typed(_draft.BackgroundColor);
        set => SetColor(value, "Themes.BackgroundColor", c => EditTheme(t => t with { BackgroundColor = c }, nameof(BackgroundColor)));
    }

    /// <summary>File of the background picture; empty = none.</summary>
    public string BackgroundImagePath
    {
        get => _draft.BackgroundImagePath ?? string.Empty;
        set => EditTheme(t => t with { BackgroundImagePath = string.IsNullOrWhiteSpace(value) ? null : value.Trim() });
    }

    /// <summary>Most lines on a slide; 0 = no limit.</summary>
    public decimal MaxLines
    {
        get => _draft.MaxLinesPerSlide;
        set => EditTheme(t => t with { MaxLinesPerSlide = (int)Math.Clamp(value, 0, 20) });
    }

    /// <summary>True when the lines per slide matter: presentation slides are divided by hand.</summary>
    public bool HasLineLimit => _draft.Kind != ThemeKind.Presentation;

    /// <summary>True when the theme can be used for Bible texts.</summary>
    public bool HasVerseOptions => _draft.Kind is ThemeKind.Bible or ThemeKind.General;

    /// <summary>Verse numbers in Bible texts.</summary>
    public bool ShowVerseNumbers
    {
        get => !_draft.HideVerseNumbers;
        set => EditTheme(t => t with { HideVerseNumbers = !value });
    }

    /// <summary>Each verse on a new line.</summary>
    public bool VersesOnNewLines
    {
        get => !_draft.RunOnVerses;
        set => EditTheme(t => t with { RunOnVerses = !value });
    }

    /// <summary>True when the theme can have a layout of its own for title slides.</summary>
    public bool CanHaveTitleLayout => HasTitleLayout || _draft.Kind is ThemeKind.Presentation or ThemeKind.General;

    /// <summary>Title slides have a layout of their own.</summary>
    public bool HasTitleLayout
    {
        get => _draft.TitleBlocks is not null;
        set
        {
            if (value == HasTitleLayout)
            {
                return;
            }

            EditTheme(t => ThemeLayout.WithBlocks(t, ThemeLayout.BlocksOf(t), value ? NewTitleLayout(t) : null), null);
            EditingTitle = value;
        }
    }

    /// <summary>The title slide of the first presentation template, in the font and colour of the theme.</summary>
    private static IReadOnlyList<ThemeBlock> NewTitleLayout(Theme theme) =>
    [
        .. ThemeTemplates.For(ThemeKind.Presentation)[0].Theme.TitleBlocks!.Select(b => b with
        {
            Id = new ThemeBlock().Id,
            Style = b.Style is { } s ? s with { FontFamily = theme.Text.FontFamily, Color = theme.Text.Color, Shadow = theme.Text.Shadow, Outline = theme.Text.Outline } : null,
        }),
    ];

    // ------------------------------------------------------------------ properties of the selected block

    private TextStyle Style => SelectedBlock?.Style ?? _draft.Text;

    /// <summary>Left edge.</summary>
    public decimal X { get => Number(SelectedBlock?.X); set => EditBlock(b => b with { X = Clamp(value, -2 * ThemeLayout.CanvasWidth, ThemeLayout.CanvasWidth) }); }

    /// <summary>Top edge.</summary>
    public decimal Y { get => Number(SelectedBlock?.Y); set => EditBlock(b => b with { Y = Clamp(value, -2 * ThemeLayout.CanvasHeight, ThemeLayout.CanvasHeight) }); }

    /// <summary>Width.</summary>
    public decimal BlockWidth { get => Number(SelectedBlock?.Width); set => EditBlock(b => b with { Width = Clamp(value, ThemeLayout.MinimumSize, ThemeLayout.CanvasWidth * 2) }); }

    /// <summary>Height.</summary>
    public decimal BlockHeight { get => Number(SelectedBlock?.Height); set => EditBlock(b => b with { Height = Clamp(value, ThemeLayout.MinimumSize, ThemeLayout.CanvasHeight * 2) }); }

    /// <summary>The text of a block with a text of its own.</summary>
    public string FixedText { get => SelectedBlock?.FixedText ?? string.Empty; set => EditBlock(b => b with { FixedText = value }); }

    /// <summary>The file of a picture block.</summary>
    public string PicturePath { get => SelectedBlock?.ImagePath ?? string.Empty; set => EditBlock(b => b with { ImagePath = string.IsNullOrWhiteSpace(value) ? null : value.Trim() }); }

    /// <summary>How the picture fills its block.</summary>
    public Choice<PictureFit> Fit
    {
        get => FitOptions.First(o => o.Value == (SelectedBlock?.PictureFit ?? PictureFit.Contain));
        set => EditBlock(b => value is null ? b : b with { PictureFit = value.Value });
    }

    /// <summary>Font.</summary>
    public string FontFamily { get => Style.FontFamily; set => EditStyle(s => string.IsNullOrWhiteSpace(value) ? s : s with { FontFamily = value }); }

    /// <summary>Font size.</summary>
    public decimal FontSize { get => Number(Style.FontSize); set => EditStyle(s => s with { FontSize = Clamp(value, 8, 400) }); }

    /// <summary>Colour of the text.</summary>
    public string TextColor
    {
        get => Typed(Style.Color);
        set => SetColor(value, "Themes.TextColor", c => EditStyle(s => s with { Color = c }, nameof(TextColor)));
    }

    /// <summary>Bold.</summary>
    public bool Bold { get => Style.Bold; set => EditStyle(s => s with { Bold = value }, null); }

    /// <summary>Italic.</summary>
    public bool Italic { get => Style.Italic; set => EditStyle(s => s with { Italic = value }, null); }

    /// <summary>Capitals.</summary>
    public bool Uppercase { get => SelectedBlock?.Uppercase == true; set => EditBlock(b => b with { Uppercase = value }, null); }

    /// <summary>Smaller letters when the text does not fit.</summary>
    public bool ShrinkToFit { get => SelectedBlock?.ShrinkToFit == true; set => EditBlock(b => b with { ShrinkToFit = value }, null); }

    /// <summary>Horizontal alignment.</summary>
    public Choice<TextAlignment> Alignment
    {
        get => AlignmentOptions.First(o => o.Value == Style.Alignment);
        set => EditStyle(s => value is null ? s : s with { Alignment = value.Value });
    }

    /// <summary>Vertical alignment.</summary>
    public Choice<VerticalAlignment> VerticalAlignment
    {
        get => VerticalOptions.First(o => o.Value == (SelectedBlock?.VerticalAlignment ?? Domain.VerticalAlignment.Middle));
        set => EditBlock(b => value is null ? b : b with { VerticalAlignment = value.Value });
    }

    /// <summary>Line height as a multiple of the font size.</summary>
    public decimal LineSpacing { get => Number(SelectedBlock?.LineSpacing); set => EditBlock(b => b with { LineSpacing = Clamp(value, 0.7, 3) }); }

    /// <summary>Space around the text.</summary>
    public decimal Padding { get => Number(SelectedBlock?.Padding); set => EditBlock(b => b with { Padding = Clamp(value, 0, 400) }); }

    /// <summary>Shadow behind the text.</summary>
    public bool ShadowEnabled { get => Style.Shadow is not null; set => EditStyle(s => s with { Shadow = value ? s.Shadow ?? new TextShadow(2, 2, 6, "#CC000000") : null }, null); }

    /// <summary>Distance of the shadow, to the right and down.</summary>
    public decimal ShadowDistance
    {
        get => Number(Style.Shadow is { } s ? Math.Max(Math.Abs(s.OffsetX), Math.Abs(s.OffsetY)) : 0);
        set => EditStyle(s => s.Shadow is { } shadow ? s with { Shadow = shadow with { OffsetX = Clamp(value, 0, 50), OffsetY = Clamp(value, 0, 50) } } : s);
    }

    /// <summary>Blur of the shadow.</summary>
    public decimal ShadowBlur
    {
        get => Number(Style.Shadow?.Blur);
        set => EditStyle(s => s.Shadow is { } shadow ? s with { Shadow = shadow with { Blur = Clamp(value, 0, 60) } } : s);
    }

    /// <summary>Colour of the shadow.</summary>
    public string ShadowColor
    {
        get => Typed(Style.Shadow?.Color ?? string.Empty);
        set => SetColor(value, "Edit.Theme.ShadowColor", c => EditStyle(s => s.Shadow is { } shadow ? s with { Shadow = shadow with { Color = c } } : s, nameof(ShadowColor)));
    }

    /// <summary>Width of the outline around the letters; 0 = none.</summary>
    public decimal OutlineWidth
    {
        get => Number(Style.Outline?.Width);
        set => EditStyle(s => s with { Outline = value > 0 ? new TextOutline(Clamp(value, 0, 20), s.Outline?.Color ?? "#000000") : null });
    }

    /// <summary>True when the letters have an outline.</summary>
    public bool HasOutline => Style.Outline is not null;

    /// <summary>Colour of the outline.</summary>
    public string OutlineColor
    {
        get => Typed(Style.Outline?.Color ?? string.Empty);
        set => SetColor(value, "Themes.OutlineColor", c => EditStyle(s => s.Outline is { } outline ? s with { Outline = outline with { Color = c } } : s, nameof(OutlineColor)));
    }

    /// <summary>A colour behind the block.</summary>
    public bool FillEnabled { get => SelectedBlock?.FillColor is not null; set => EditBlock(b => b with { FillColor = value ? b.FillColor ?? "#99000000" : null }, null); }

    /// <summary>The colour behind the block.</summary>
    public string FillColor
    {
        get => Typed(SelectedBlock?.FillColor ?? string.Empty);
        set => SetColor(value, "Edit.Theme.FillColor", c => EditBlock(b => b.FillColor is null ? b : b with { FillColor = c }, nameof(FillColor)));
    }

    /// <summary>Width of the border; 0 = none.</summary>
    public decimal BorderWidth
    {
        get => Number(SelectedBlock?.BorderWidth);
        set => EditBlock(b => b with { BorderWidth = Clamp(value, 0, 100), BorderColor = value > 0 ? b.BorderColor ?? "#FFFFFF" : b.BorderColor });
    }

    /// <summary>True when the block has a border.</summary>
    public bool HasBorder => SelectedBlock?.BorderWidth > 0;

    /// <summary>Colour of the border.</summary>
    public string BorderColor
    {
        get => Typed(SelectedBlock?.BorderColor ?? string.Empty);
        set => SetColor(value, "Edit.Theme.BorderColor", c => EditBlock(b => b with { BorderColor = c }, nameof(BorderColor)));
    }

    /// <summary>Radius of the corners.</summary>
    public decimal CornerRadius { get => Number(SelectedBlock?.CornerRadius); set => EditBlock(b => b with { CornerRadius = Clamp(value, 0, 540) }); }

    /// <summary>Opacity in percent.</summary>
    public decimal OpacityPercent { get => Math.Round(Number(SelectedBlock?.Opacity) * 100); set => EditBlock(b => b with { Opacity = Clamp(value, 0, 100) / 100 }); }

    /// <summary>Left out of the transparent output for the stream.</summary>
    public bool AudienceOnly { get => SelectedBlock?.AudienceOnly == true; set => EditBlock(b => b with { AudienceOnly = value }, null); }

    private static decimal Number(double? value) => (decimal)Math.Round(value ?? 0, 2);

    private static double Clamp(decimal value, double low, double high) => Math.Clamp((double)value, low, high);

    // ------------------------------------------------------------------ colours

    /// <summary>What was typed in a colour field stays as it was typed; the draft gets it once it is a colour.</summary>
    private string Typed(string stored, [CallerMemberName] string property = "") => _typed.GetValueOrDefault(property) ?? stored;

    private void SetColor(string? value, string field, Action<string> apply, [CallerMemberName] string property = "")
    {
        if (value is null || value == Typed(string.Empty, property))
        {
            return;
        }

        _typed[property] = value;
        if (Normalised(value) is { } color)
        {
            _invalid.Remove(property);
            apply(color);
        }
        else
        {
            _invalid[property] = Loc.Format("Themes.ErrColor", Loc.Get(field));
        }

        Show();
    }

    private void ForgetTyped()
    {
        _typed.Clear();
        _invalid.Clear();
    }

    /// <summary>#RRGGBB or #AARRGGBB, which every drawing layer understands; null when the text is no colour.</summary>
    private static string? Normalised(string value)
    {
        string text = value.Trim();
        return !ColorText().IsMatch(text) ? null
            : text.Length == 4 ? string.Concat("#", new string(text[1], 2), new string(text[2], 2), new string(text[3], 2)) : text;
    }

    [GeneratedRegex(@"\A#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z")]
    private static partial Regex ColorText();
}
