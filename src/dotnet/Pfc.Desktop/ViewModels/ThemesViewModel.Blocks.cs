// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Domain.ThemeEditing;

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

/// <content>The draft: its blocks, the selected block, undo, and the properties of the inspector.</content>
public sealed partial class ThemesViewModel
{
    private readonly ThemeDraft _draft = new(Theme.Default);
    private bool _syncingRows;

    /// <summary>True while the layout for title slides is on the canvas.</summary>
    public bool EditingTitle { get => _draft.EditingTitle; set => _draft.EditingTitle = value; }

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
    public IReadOnlyList<ThemeBlock> CurrentBlocks => _draft.CurrentBlocks;

    /// <summary>The theme with the layout on the canvas as its only one, so that the sample always uses it.</summary>
    public Theme CanvasTheme => _draft.CurrentLayout;

    /// <summary>The selected block, or null.</summary>
    public ThemeBlock? SelectedBlock => _draft.SelectedBlock;

    /// <summary>The row of the selected block.</summary>
    public ThemeBlockRowViewModel? SelectedRow
    {
        get => Blocks.FirstOrDefault(r => r.Id == _draft.SelectedId);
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
    public bool CanUndo => _draft.CanUndo;

    /// <summary>True when there is something to do again.</summary>
    public bool CanRedo => _draft.CanRedo;

    partial void OnLongSampleChanged(bool value) => Show();

    // ------------------------------------------------------------------ showing the draft

    private void OnDraftChanged()
    {
        ConfirmingDelete = false;
        Show();
    }

    /// <summary>Everything the view shows comes from the draft: after a change all of it is read again.</summary>
    private void Show()
    {
        Sample = ThemeSamples.For(_draft.Theme, EditingTitle, LongSample);
        if (AddOptions.Count == 0 || !AddOptions.Select(o => o.Value).SequenceEqual(ThemeLayout.ContentsFor(_draft.Kind)))
        {
            AddOptions = [.. ThemeLayout.ContentsFor(_draft.Kind).Select(c => new Choice<ThemeBlockContent>(c, ThemeSamples.ContentName(c)))];
        }

        ShowRows();
        Errors = string.Join('\n', _draft.InvalidColors.Select(c => Loc.Format("Themes.ErrColor", Loc.Get(FieldOf(c)))));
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

    private void OnRowToggled(ThemeBlockRowViewModel row) => _draft.Mark(row.Id, row.IsShown, row.IsLocked);

    private void OnBlockSelected() => InspectorPage = SelectedBlock is null ? 1 : 0;

    // ------------------------------------------------------------------ selecting, dragging, keys

    /// <summary>Selects a block (null = none) and shows its properties.</summary>
    public void SelectBlock(string? id) => _draft.SelectBlock(id);

    /// <summary>A drag starts; all moves until <see cref="EndDrag"/> are one step of undo.</summary>
    public void BeginDrag() => _draft.BeginDrag();

    /// <summary>The drag has brought the selected block here.</summary>
    public void DragTo(BlockRect rect) => _draft.DragTo(rect);

    /// <summary>The drag ends; when cancelled the block goes back.</summary>
    public void EndDrag(bool cancelled) => _draft.EndDrag(cancelled);

    /// <summary>Moves the selected block (arrow keys).</summary>
    public void Nudge(double dx, double dy) => _draft.Nudge(dx, dy);

    /// <summary>Takes back the last change.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => _draft.Undo();

    /// <summary>Does the change that was taken back again.</summary>
    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => _draft.Redo();

    // ------------------------------------------------------------------ blocks

    /// <summary>Adds a block in front of the others and selects it.</summary>
    [RelayCommand]
    private void AddBlock(ThemeBlockContent content) => _draft.AddBlock(content, Loc.Get("Edit.Theme.NewText"));

    /// <summary>Adds a copy of the selected block.</summary>
    [RelayCommand]
    private void DuplicateBlock() => _draft.DuplicateBlock();

    /// <summary>Removes the selected block.</summary>
    [RelayCommand]
    private void DeleteBlock() => _draft.DeleteBlock();

    /// <summary>One place to the front.</summary>
    [RelayCommand]
    private void BringForward() => _draft.Reorder(1);

    /// <summary>One place to the back.</summary>
    [RelayCommand]
    private void SendBackward() => _draft.Reorder(-1);

    /// <summary>Puts the selected block against an edge, in the middle or over the whole slide.</summary>
    [RelayCommand]
    private void PlaceBlock(BlockPlace place) => _draft.PlaceBlock(place);

    /// <summary>Chooses the picture of the selected block.</summary>
    [RelayCommand]
    private async Task PickPictureAsync()
    {
        string? id = _draft.SelectedId;
        if (await PickAsync().ConfigureAwait(false) is { } path)
        {
            _ui.Post(() =>
            {
                if (id == _draft.SelectedId)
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
        long id = _draft.Theme.Id;
        if (await PickAsync().ConfigureAwait(false) is { } path)
        {
            _ui.Post(() =>
            {
                if (id == _draft.Theme.Id)
                {
                    BackgroundImagePath = path;
                }
            });
        }
    }

    private Task<string?> PickAsync() => _picker.PickFileAsync(Loc.Get("Library.PickImage"), MediaLibrary.PicturePatterns);

    // ------------------------------------------------------------------ properties of the theme

    /// <summary>Name of the theme.</summary>
    public string Name { get => _draft.Name; set => _draft.Name = value; }

    /// <summary>What the theme is made for.</summary>
    public Choice<ThemeKind> Kind
    {
        get => KindOptions.First(o => o.Value == _draft.Kind);
        set
        {
            if (value is not null && value.Value != _draft.Kind)
            {
                _draft.Kind = value.Value;
            }
        }
    }

    /// <summary>Background colour.</summary>
    public string BackgroundColor { get => _draft.ColorText(ThemeColor.Background); set => _draft.SetColor(ThemeColor.Background, value); }

    /// <summary>File of the background picture; empty = none.</summary>
    public string BackgroundImagePath
    {
        get => _draft.Theme.BackgroundImagePath ?? string.Empty;
        set => _draft.Edit(t => t with { BackgroundImagePath = string.IsNullOrWhiteSpace(value) ? null : value.Trim() });
    }

    /// <summary>Most lines on a slide; 0 = no limit.</summary>
    public decimal MaxLines { get => Number(_draft.MaxLines); set => _draft.MaxLines = (double)value; }

    /// <summary>True when the lines per slide matter: presentation slides are divided by hand.</summary>
    public bool HasLineLimit => _draft.HasLineLimit;

    /// <summary>True when the theme can be used for Bible texts.</summary>
    public bool HasVerseOptions => _draft.HasVerseOptions;

    /// <summary>Verse numbers in Bible texts.</summary>
    public bool ShowVerseNumbers { get => _draft.ShowVerseNumbers; set => _draft.ShowVerseNumbers = value; }

    /// <summary>Each verse on a new line.</summary>
    public bool VersesOnNewLines { get => _draft.VersesOnNewLines; set => _draft.VersesOnNewLines = value; }

    /// <summary>True when the theme can have a layout of its own for title slides.</summary>
    public bool CanHaveTitleLayout => _draft.CanHaveTitleLayout;

    /// <summary>Title slides have a layout of their own.</summary>
    public bool HasTitleLayout { get => _draft.HasTitleLayout; set => _draft.HasTitleLayout = value; }

    // ------------------------------------------------------------------ properties of the selected block

    /// <summary>Left edge.</summary>
    public decimal X { get => Number(_draft.X); set => _draft.X = (double)value; }

    /// <summary>Top edge.</summary>
    public decimal Y { get => Number(_draft.Y); set => _draft.Y = (double)value; }

    /// <summary>Width.</summary>
    public decimal BlockWidth { get => Number(_draft.Width); set => _draft.Width = (double)value; }

    /// <summary>Height.</summary>
    public decimal BlockHeight { get => Number(_draft.Height); set => _draft.Height = (double)value; }

    /// <summary>The text of a block with a text of its own.</summary>
    public string FixedText { get => _draft.FixedText; set => _draft.FixedText = value; }

    /// <summary>The file of a picture block.</summary>
    public string PicturePath { get => _draft.PicturePath ?? string.Empty; set => _draft.PicturePath = value; }

    /// <summary>How the picture fills its block.</summary>
    public Choice<PictureFit> Fit { get => FitOptions.First(o => o.Value == _draft.Fit); set => _draft.Fit = value?.Value ?? _draft.Fit; }

    /// <summary>Font.</summary>
    public string FontFamily { get => _draft.FontFamily; set => _draft.FontFamily = value; }

    /// <summary>Font size.</summary>
    public decimal FontSize { get => Number(_draft.FontSize); set => _draft.FontSize = (double)value; }

    /// <summary>Colour of the text.</summary>
    public string TextColor { get => _draft.ColorText(ThemeColor.Text); set => _draft.SetColor(ThemeColor.Text, value); }

    /// <summary>Bold.</summary>
    public bool Bold { get => _draft.Bold; set => _draft.Bold = value; }

    /// <summary>Italic.</summary>
    public bool Italic { get => _draft.Italic; set => _draft.Italic = value; }

    /// <summary>Capitals.</summary>
    public bool Uppercase { get => _draft.Uppercase; set => _draft.Uppercase = value; }

    /// <summary>Smaller letters when the text does not fit.</summary>
    public bool ShrinkToFit { get => _draft.ShrinkToFit; set => _draft.ShrinkToFit = value; }

    /// <summary>Horizontal alignment.</summary>
    public Choice<TextAlignment> Alignment { get => AlignmentOptions.First(o => o.Value == _draft.Alignment); set => _draft.Alignment = value?.Value ?? _draft.Alignment; }

    /// <summary>Vertical alignment.</summary>
    public Choice<VerticalAlignment> VerticalAlignment
    {
        get => VerticalOptions.First(o => o.Value == _draft.VerticalAlignment);
        set => _draft.VerticalAlignment = value?.Value ?? _draft.VerticalAlignment;
    }

    /// <summary>Line height as a multiple of the font size.</summary>
    public decimal LineSpacing { get => Number(_draft.LineSpacing); set => _draft.LineSpacing = (double)value; }

    /// <summary>Space around the text.</summary>
    public decimal Padding { get => Number(_draft.Padding); set => _draft.Padding = (double)value; }

    /// <summary>Shadow behind the text.</summary>
    public bool ShadowEnabled { get => _draft.HasShadow; set => _draft.HasShadow = value; }

    /// <summary>Distance of the shadow, to the right and down.</summary>
    public decimal ShadowDistance { get => Number(_draft.ShadowDistance); set => _draft.ShadowDistance = (double)value; }

    /// <summary>Blur of the shadow.</summary>
    public decimal ShadowBlur { get => Number(_draft.ShadowBlur); set => _draft.ShadowBlur = (double)value; }

    /// <summary>Colour of the shadow.</summary>
    public string ShadowColor { get => _draft.ColorText(ThemeColor.Shadow); set => _draft.SetColor(ThemeColor.Shadow, value); }

    /// <summary>Width of the outline around the letters; 0 = none.</summary>
    public decimal OutlineWidth { get => Number(_draft.OutlineWidth); set => _draft.OutlineWidth = (double)value; }

    /// <summary>True when the letters have an outline.</summary>
    public bool HasOutline => _draft.Style.Outline is not null;

    /// <summary>Colour of the outline.</summary>
    public string OutlineColor { get => _draft.ColorText(ThemeColor.Outline); set => _draft.SetColor(ThemeColor.Outline, value); }

    /// <summary>A colour behind the block.</summary>
    public bool FillEnabled { get => _draft.HasFill; set => _draft.HasFill = value; }

    /// <summary>The colour behind the block.</summary>
    public string FillColor { get => _draft.ColorText(ThemeColor.Fill); set => _draft.SetColor(ThemeColor.Fill, value); }

    /// <summary>Width of the border; 0 = none.</summary>
    public decimal BorderWidth { get => Number(_draft.BorderWidth); set => _draft.BorderWidth = (double)value; }

    /// <summary>True when the block has a border.</summary>
    public bool HasBorder => _draft.BorderWidth > 0;

    /// <summary>Colour of the border.</summary>
    public string BorderColor { get => _draft.ColorText(ThemeColor.Border); set => _draft.SetColor(ThemeColor.Border, value); }

    /// <summary>Radius of the corners.</summary>
    public decimal CornerRadius { get => Number(_draft.CornerRadius); set => _draft.CornerRadius = (double)value; }

    /// <summary>Opacity in percent.</summary>
    public decimal OpacityPercent { get => Number(_draft.OpacityPercent); set => _draft.OpacityPercent = (double)value; }

    /// <summary>Left out of the transparent output for the stream.</summary>
    public bool AudienceOnly { get => _draft.AudienceOnly; set => _draft.AudienceOnly = value; }

    private static decimal Number(double value) => (decimal)Math.Round(value, 2);

    private static string FieldOf(ThemeColor color) => color switch
    {
        ThemeColor.Background => "Themes.BackgroundColor",
        ThemeColor.Text => "Themes.TextColor",
        ThemeColor.Shadow => "Edit.Theme.ShadowColor",
        ThemeColor.Outline => "Themes.OutlineColor",
        ThemeColor.Fill => "Edit.Theme.FillColor",
        _ => "Edit.Theme.BorderColor",
    };
}
