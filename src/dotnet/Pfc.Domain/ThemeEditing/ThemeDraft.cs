// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Pfc.Domain.ThemeEditing;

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

/// <summary>The colours of a theme that can be typed.</summary>
public enum ThemeColor
{
    /// <summary>Behind the whole slide.</summary>
    Background,

    /// <summary>The letters of the selected block.</summary>
    Text,

    /// <summary>The shadow of the letters.</summary>
    Shadow,

    /// <summary>The outline of the letters.</summary>
    Outline,

    /// <summary>Behind the selected block.</summary>
    Fill,

    /// <summary>The border of the selected block.</summary>
    Border,
}

/// <summary>
/// A theme while it is being edited, for every theme editor of the suite. It is one immutable <see cref="Domain.Theme"/>; every change
/// replaces it, so undo is a list of earlier themes. A theme from before the blocks gets them with the first change to its layout.
/// The properties of a block apply to the selected block, and all numbers are brought within their bounds.
/// </summary>
public sealed partial class ThemeDraft
{
    private const string DragKey = "drag";
    private const int UndoSteps = 100;

    /// <summary>Changes of the same property within this time are one step of undo.</summary>
    private const long SameChangeMilliseconds = 1000;

    private readonly record struct Step(Theme Theme, string? BlockId, bool Title);

    private readonly List<Step> _undo = [];
    private readonly List<Step> _redo = [];
    private readonly Dictionary<ThemeColor, string> _typed = [];
    private readonly HashSet<ThemeColor> _invalid = [];
    private string? _lastKey;
    private long _lastChange;
    private bool _editingTitle;

    /// <summary>Starts with a theme.</summary>
    public ThemeDraft(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        Stored = Theme = theme;
        SelectedId = MainBlock()?.Id;
    }

    /// <summary>Raised after every change, also when a control has to show its old value again.</summary>
    public event Action? Changed;

    /// <summary>Raised when another block (or none) was selected.</summary>
    public event Action? BlockSelected;

    /// <summary>The theme as it is now.</summary>
    public Theme Theme { get; private set; }

    /// <summary>The theme as it was loaded or saved.</summary>
    public Theme Stored { get; private set; }

    /// <summary>True when there are changes that are not saved.</summary>
    public bool IsDirty => !ReferenceEquals(Theme, Stored);

    /// <summary>
    /// The theme to save. Undone to before the blocks after those were saved, it still gets blocks: the server and the other computers
    /// keep a theme with blocks one.
    /// </summary>
    public Theme ToSave => Stored.Blocks is not null && Theme.Blocks is null ? ThemeLayout.WithBlocks(Theme, ThemeLayout.BlocksOf(Theme)) : Theme;

    /// <summary>True while the layout for title slides is being edited.</summary>
    public bool EditingTitle
    {
        get => _editingTitle;
        set
        {
            value &= HasTitleLayout;
            if (value == _editingTitle)
            {
                return;
            }

            _editingTitle = value;
            if (CurrentBlocks.All(b => b.Id != SelectedId))
            {
                SelectedId = MainBlock()?.Id;
            }

            ForgetTyped();
            _lastKey = null;
            Changed?.Invoke();
        }
    }

    /// <summary>The blocks of the layout that is being edited, from back to front.</summary>
    public IReadOnlyList<ThemeBlock> CurrentBlocks => _editingTitle && Theme.TitleBlocks is { } title ? title : ThemeLayout.BlocksOf(Theme);

    /// <summary>The draft with the layout that is being edited as its only one, so that a sample always uses it.</summary>
    public Theme CurrentLayout => Theme with { Blocks = CurrentBlocks, TitleBlocks = null };

    /// <summary>Id of the selected block, or null.</summary>
    public string? SelectedId { get; private set; }

    /// <summary>The selected block, or null.</summary>
    public ThemeBlock? SelectedBlock => CurrentBlocks.FirstOrDefault(b => b.Id == SelectedId);

    /// <summary>True when there is something to undo.</summary>
    public bool CanUndo => _undo.Count > 0;

    /// <summary>True when there is something to do again.</summary>
    public bool CanRedo => _redo.Count > 0;

    /// <summary>The colours whose text is no colour.</summary>
    public IReadOnlyCollection<ThemeColor> InvalidColors => _invalid;

    private ThemeBlock? MainBlock() => CurrentBlocks.LastOrDefault(b => b.Content == ThemeBlockContent.Text) ?? (CurrentBlocks is [.., { } last] ? last : null);

    // ------------------------------------------------------------------ loading and saving

    /// <summary>Starts again with a theme.</summary>
    /// <param name="theme">The theme.</param>
    /// <param name="keepUndo">The same theme as it is stored now: the steps before it can still be undone.</param>
    public void Load(Theme theme, bool keepUndo = false)
    {
        ArgumentNullException.ThrowIfNull(theme);
        Stored = Theme = theme;
        ForgetTyped();
        _lastKey = null;
        if (!keepUndo)
        {
            _undo.Clear();
            _redo.Clear();
            _editingTitle = false;
        }

        _editingTitle &= HasTitleLayout;
        if (!keepUndo || CurrentBlocks.All(b => b.Id != SelectedId))
        {
            SelectedId = MainBlock()?.Id;
        }

        Changed?.Invoke();
    }

    /// <summary>Something was changed while the theme was being saved: that stays, as a change to what is stored now.</summary>
    public void Rebase(Theme stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        Stored = stored;
        Theme = Theme with { Id = stored.Id };
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ changing the draft

    /// <summary>Changes the theme. Changes with the same key that follow each other quickly are one step of undo; without a key each is one.</summary>
    public void Edit(Func<Theme, Theme> change, [CallerMemberName] string? key = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        Theme before = Theme;
        Theme after = change(before);
        if (after == before)
        {
            // Nothing changed: the controls get their value back.
            Changed?.Invoke();
            return;
        }

        long now = Environment.TickCount64;
        if (key is null || key != _lastKey || (key != DragKey && now - _lastChange > SameChangeMilliseconds))
        {
            _undo.Add(new Step(before, SelectedId, _editingTitle));
            if (_undo.Count > UndoSteps)
            {
                _undo.RemoveAt(0);
            }
        }

        _redo.Clear();
        _lastKey = key;
        _lastChange = now;
        Theme = after;
        Changed?.Invoke();
    }

    private void EditBlocks(Func<IReadOnlyList<ThemeBlock>, IReadOnlyList<ThemeBlock>> change, string? key = null)
    {
        bool title = _editingTitle;
        IReadOnlyList<ThemeBlock> blocks = change(CurrentBlocks);
        Edit(t => title ? ThemeLayout.WithBlocks(t, ThemeLayout.BlocksOf(t), blocks) : ThemeLayout.WithBlocks(t, blocks, t.TitleBlocks), key);
    }

    /// <summary>Changes the selected block.</summary>
    public void EditBlock(Func<ThemeBlock, ThemeBlock> change, [CallerMemberName] string? key = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (SelectedBlock is { } selected && change(selected) is { } changed && changed != selected)
        {
            EditBlocks(blocks => [.. blocks.Select(b => b.Id == selected.Id ? changed : b)], key);
        }
    }

    private void EditStyle(Func<TextStyle, TextStyle> change, [CallerMemberName] string? key = null) =>
        EditBlock(b => b.Style is { } style ? b with { Style = change(style) } : b, key);

    // ------------------------------------------------------------------ selecting, dragging, keys

    /// <summary>Selects a block; null = none.</summary>
    public void SelectBlock(string? id)
    {
        if (id == SelectedId)
        {
            return;
        }

        SelectedId = id;
        _lastKey = null;
        ForgetTyped();
        BlockSelected?.Invoke();
        Changed?.Invoke();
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
            Changed?.Invoke();
        }

        _lastKey = null;
    }

    /// <summary>Moves the selected block (arrow keys).</summary>
    public void Nudge(double dx, double dy)
    {
        if (SelectedBlock is { Locked: false } block && double.IsFinite(dx) && double.IsFinite(dy))
        {
            BlockRect rect = BlockGeometry.KeepVisible(BlockRect.Of(block) with { X = block.X + dx, Y = block.Y + dy });
            EditBlock(b => b with { X = rect.X, Y = rect.Y });
        }
    }

    /// <summary>Takes back the last change.</summary>
    public void Undo() => Go(_undo, _redo);

    /// <summary>Does the change that was taken back again.</summary>
    public void Redo() => Go(_redo, _undo);

    private void Go(List<Step> from, List<Step> to)
    {
        if (from.Count == 0)
        {
            return;
        }

        Step step = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(new Step(Theme, SelectedId, _editingTitle));
        // The number of the theme can have changed since: a new theme that was saved.
        Theme = step.Theme.Id == Stored.Id ? step.Theme : step.Theme with { Id = Stored.Id };
        SelectedId = step.BlockId;
        _lastKey = null;
        ForgetTyped();
        _editingTitle = step.Title && HasTitleLayout;
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ blocks

    /// <summary>Adds a block in front of the others and selects it.</summary>
    /// <param name="content">What it shows.</param>
    /// <param name="ownText">The first text of a block with a text of its own.</param>
    public void AddBlock(ThemeBlockContent content, string? ownText = null) =>
        Insert(CurrentBlocks.Count, ThemeTemplates.NewBlock(content, Theme.Text) with { FixedText = content == ThemeBlockContent.FixedText ? ownText : null });

    /// <summary>Adds a copy of the selected block.</summary>
    public void DuplicateBlock()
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
    public void DeleteBlock()
    {
        if (SelectedBlock is not { } block)
        {
            return;
        }

        int index = IndexOfSelected();
        EditBlocks(blocks => [.. blocks.Where(b => b.Id != block.Id)]);
        SelectBlock(CurrentBlocks.ElementAtOrDefault(Math.Max(0, index - 1))?.Id);
    }

    /// <summary>Puts the selected block a number of places to the front, or to the back when negative.</summary>
    public void Reorder(int step)
    {
        int from = IndexOfSelected();
        int to = from + step;
        if (from < 0 || to < 0 || to >= CurrentBlocks.Count)
        {
            return;
        }

        EditBlocks(blocks =>
        {
            List<ThemeBlock> list = [.. blocks];
            ThemeBlock moved = list[from];
            list.RemoveAt(from);
            list.Insert(to, moved);
            return list;
        });
    }

    private int IndexOfSelected() => CurrentBlocks.ToList().FindIndex(b => b.Id == SelectedId);

    /// <summary>Shows or hides a block, or locks it in its place.</summary>
    public void Mark(string id, bool shown, bool locked) =>
        EditBlocks(blocks => [.. blocks.Select(b => b.Id == id ? b with { Hidden = !shown, Locked = locked } : b)]);

    /// <summary>Puts the selected block against an edge, in the middle or over the whole slide.</summary>
    public void PlaceBlock(BlockPlace place) => EditBlock(b => place switch
    {
        BlockPlace.Left => b with { X = 0 },
        BlockPlace.Center => b with { X = Math.Round((ThemeLayout.CanvasWidth - b.Width) / 2) },
        BlockPlace.Right => b with { X = ThemeLayout.CanvasWidth - b.Width },
        BlockPlace.Top => b with { Y = 0 },
        BlockPlace.Middle => b with { Y = Math.Round((ThemeLayout.CanvasHeight - b.Height) / 2) },
        BlockPlace.Bottom => b with { Y = ThemeLayout.CanvasHeight - b.Height },
        _ => b with { X = 0, Y = 0, Width = ThemeLayout.CanvasWidth, Height = ThemeLayout.CanvasHeight },
    }, null);

    // ------------------------------------------------------------------ properties of the theme

    /// <summary>Name of the theme.</summary>
    public string Name { get => Theme.Name; set => Edit(t => t with { Name = value ?? string.Empty }); }

    /// <summary>What the theme is made for.</summary>
    public ThemeKind Kind { get => Theme.Kind; set => Edit(t => t with { Kind = value }); }

    /// <summary>Most lines on a slide; 0 = no limit.</summary>
    public double MaxLines { get => Theme.MaxLinesPerSlide; set => Edit(t => t with { MaxLinesPerSlide = (int)Clamp(value, 0, 20, t.MaxLinesPerSlide) }); }

    /// <summary>True when the lines per slide matter: presentation slides are divided by hand.</summary>
    public bool HasLineLimit => Theme.Kind != ThemeKind.Presentation;

    /// <summary>True when the theme can be used for Bible texts.</summary>
    public bool HasVerseOptions => Theme.Kind is ThemeKind.Bible or ThemeKind.General;

    /// <summary>Verse numbers in Bible texts.</summary>
    public bool ShowVerseNumbers { get => !Theme.HideVerseNumbers; set => Edit(t => t with { HideVerseNumbers = !value }); }

    /// <summary>Each verse on a new line.</summary>
    public bool VersesOnNewLines { get => !Theme.RunOnVerses; set => Edit(t => t with { RunOnVerses = !value }); }

    /// <summary>True when the theme can have a layout of its own for title slides.</summary>
    public bool CanHaveTitleLayout => HasTitleLayout || Theme.Kind is ThemeKind.Presentation or ThemeKind.General;

    /// <summary>Title slides have a layout of their own.</summary>
    public bool HasTitleLayout
    {
        get => Theme.TitleBlocks is not null;
        set
        {
            if (value != HasTitleLayout)
            {
                Edit(t => ThemeLayout.WithBlocks(t, ThemeLayout.BlocksOf(t), value ? NewTitleLayout(t) : null), null);
                EditingTitle = value;
            }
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

    /// <summary>The style of the text of the selected block; without one that of the theme.</summary>
    public TextStyle Style => SelectedBlock?.Style ?? Theme.Text;

    /// <summary>Left edge.</summary>
    public double X { get => SelectedBlock?.X ?? 0; set => EditBlock(b => b with { X = Clamp(value, -2 * ThemeLayout.CanvasWidth, ThemeLayout.CanvasWidth, b.X) }); }

    /// <summary>Top edge.</summary>
    public double Y { get => SelectedBlock?.Y ?? 0; set => EditBlock(b => b with { Y = Clamp(value, -2 * ThemeLayout.CanvasHeight, ThemeLayout.CanvasHeight, b.Y) }); }

    /// <summary>Width.</summary>
    public double Width { get => SelectedBlock?.Width ?? 0; set => EditBlock(b => b with { Width = Clamp(value, ThemeLayout.MinimumSize, ThemeLayout.CanvasWidth * 2, b.Width) }); }

    /// <summary>Height.</summary>
    public double Height { get => SelectedBlock?.Height ?? 0; set => EditBlock(b => b with { Height = Clamp(value, ThemeLayout.MinimumSize, ThemeLayout.CanvasHeight * 2, b.Height) }); }

    /// <summary>The text of a block with a text of its own.</summary>
    public string FixedText { get => SelectedBlock?.FixedText ?? string.Empty; set => EditBlock(b => b with { FixedText = value }); }

    /// <summary>The file of a picture block on this computer. Another file is another picture than the one of the central library.</summary>
    public string? PicturePath
    {
        get => SelectedBlock?.ImagePath;
        set
        {
            string? path = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            EditBlock(b => path == b.ImagePath ? b : b with { ImagePath = path, MediaId = null });
        }
    }

    /// <summary>The picture of a picture block in the central library.</summary>
    public Guid? PictureMediaId { get => SelectedBlock?.MediaId; set => EditBlock(b => value == b.MediaId ? b : b with { MediaId = value, ImagePath = null }); }

    /// <summary>How the picture fills its block.</summary>
    public PictureFit Fit { get => SelectedBlock?.PictureFit ?? PictureFit.Contain; set => EditBlock(b => b with { PictureFit = value }); }

    /// <summary>Font.</summary>
    public string FontFamily { get => Style.FontFamily; set => EditStyle(s => string.IsNullOrWhiteSpace(value) ? s : s with { FontFamily = value.Trim() }); }

    /// <summary>Font size.</summary>
    public double FontSize { get => Style.FontSize; set => EditStyle(s => s with { FontSize = Clamp(value, 8, 400, s.FontSize) }); }

    /// <summary>Bold.</summary>
    public bool Bold { get => Style.Bold; set => EditStyle(s => s with { Bold = value }, null); }

    /// <summary>Italic.</summary>
    public bool Italic { get => Style.Italic; set => EditStyle(s => s with { Italic = value }, null); }

    /// <summary>Capitals.</summary>
    public bool Uppercase { get => SelectedBlock?.Uppercase == true; set => EditBlock(b => b with { Uppercase = value }, null); }

    /// <summary>Smaller letters when the text does not fit.</summary>
    public bool ShrinkToFit { get => SelectedBlock?.ShrinkToFit == true; set => EditBlock(b => b with { ShrinkToFit = value }, null); }

    /// <summary>Horizontal alignment.</summary>
    public TextAlignment Alignment { get => Style.Alignment; set => EditStyle(s => s with { Alignment = value }); }

    /// <summary>Vertical alignment.</summary>
    public VerticalAlignment VerticalAlignment { get => SelectedBlock?.VerticalAlignment ?? VerticalAlignment.Middle; set => EditBlock(b => b with { VerticalAlignment = value }); }

    /// <summary>Line height as a multiple of the font size.</summary>
    public double LineSpacing { get => SelectedBlock?.LineSpacing ?? 0; set => EditBlock(b => b with { LineSpacing = Clamp(value, 0.7, 3, b.LineSpacing) }); }

    /// <summary>Space around the text.</summary>
    public double Padding { get => SelectedBlock?.Padding ?? 0; set => EditBlock(b => b with { Padding = Clamp(value, 0, 400, b.Padding) }); }

    /// <summary>Shadow behind the text.</summary>
    public bool HasShadow { get => Style.Shadow is not null; set => Toggle(ThemeColor.Shadow, () => EditStyle(s => s with { Shadow = value ? s.Shadow ?? new TextShadow(2, 2, 6, "#CC000000") : null }, null)); }

    /// <summary>Distance of the shadow, to the right and down.</summary>
    public double ShadowDistance
    {
        get => Style.Shadow is { } s ? Math.Max(Math.Abs(s.OffsetX), Math.Abs(s.OffsetY)) : 0;
        set => EditStyle(s => s.Shadow is { } shadow && double.IsFinite(value) ? s with { Shadow = shadow with { OffsetX = Math.Clamp(value, 0, 50), OffsetY = Math.Clamp(value, 0, 50) } } : s);
    }

    /// <summary>Blur of the shadow.</summary>
    public double ShadowBlur
    {
        get => Style.Shadow?.Blur ?? 0;
        set => EditStyle(s => s.Shadow is { } shadow ? s with { Shadow = shadow with { Blur = Clamp(value, 0, 60, shadow.Blur) } } : s);
    }

    /// <summary>Width of the outline around the letters; 0 = none.</summary>
    public double OutlineWidth
    {
        get => Style.Outline?.Width ?? 0;
        set => Toggle(ThemeColor.Outline, () => EditStyle(s => s with { Outline = value > 0 ? new TextOutline(Clamp(value, 0, 20, 0), s.Outline?.Color ?? "#000000") : null }, nameof(OutlineWidth)));
    }

    /// <summary>A colour behind the block.</summary>
    public bool HasFill { get => SelectedBlock?.FillColor is not null; set => Toggle(ThemeColor.Fill, () => EditBlock(b => b with { FillColor = value ? b.FillColor ?? "#99000000" : null }, null)); }

    /// <summary>Width of the border; 0 = none.</summary>
    public double BorderWidth
    {
        get => SelectedBlock?.BorderWidth ?? 0;
        set => Toggle(ThemeColor.Border, () => EditBlock(
            b => b with { BorderWidth = Clamp(value, 0, 100, b.BorderWidth), BorderColor = value > 0 ? b.BorderColor ?? "#FFFFFF" : b.BorderColor }, nameof(BorderWidth)));
    }

    /// <summary>Radius of the corners.</summary>
    public double CornerRadius { get => SelectedBlock?.CornerRadius ?? 0; set => EditBlock(b => b with { CornerRadius = Clamp(value, 0, 540, b.CornerRadius) }); }

    /// <summary>Opacity in percent.</summary>
    public double OpacityPercent { get => Math.Round((SelectedBlock?.Opacity ?? 0) * 100); set => EditBlock(b => b with { Opacity = Clamp(value, 0, 100, b.Opacity * 100) / 100 }); }

    /// <summary>Left out of the transparent output for the stream.</summary>
    public bool AudienceOnly { get => SelectedBlock?.AudienceOnly == true; set => EditBlock(b => b with { AudienceOnly = value }, null); }

    private static double Clamp(double value, double low, double high, double old) => double.IsFinite(value) ? Math.Clamp(value, low, high) : old;

    // ------------------------------------------------------------------ colours

    /// <summary>A colour as it was typed, or as the theme has it; empty when there is none.</summary>
    public string ColorText(ThemeColor which) => _typed.GetValueOrDefault(which) ?? ColorOf(which) ?? string.Empty;

    /// <summary>A colour as the theme has it, or null.</summary>
    public string? ColorOf(ThemeColor which) => which switch
    {
        ThemeColor.Background => Theme.BackgroundColor,
        ThemeColor.Text => Style.Color,
        ThemeColor.Shadow => Style.Shadow?.Color,
        ThemeColor.Outline => Style.Outline?.Color,
        ThemeColor.Fill => SelectedBlock?.FillColor,
        _ => SelectedBlock?.BorderColor,
    };

    /// <summary>A colour was typed. The text stays as it was typed; the theme gets it once it is a colour.</summary>
    public void SetColor(ThemeColor which, string? value)
    {
        if (value is null || value == (_typed.GetValueOrDefault(which) ?? string.Empty))
        {
            return;
        }

        _typed[which] = value;
        if (Normalised(value) is not { } color)
        {
            _invalid.Add(which);
            Changed?.Invoke();
            return;
        }

        _invalid.Remove(which);
        string key = "Color." + which;
        switch (which)
        {
            case ThemeColor.Background:
                Edit(t => t with { BackgroundColor = color }, key);
                break;
            case ThemeColor.Text:
                EditStyle(s => s with { Color = color }, key);
                break;
            case ThemeColor.Shadow:
                EditStyle(s => s.Shadow is { } shadow ? s with { Shadow = shadow with { Color = color } } : s, key);
                break;
            case ThemeColor.Outline:
                EditStyle(s => s.Outline is { } outline ? s with { Outline = outline with { Color = color } } : s, key);
                break;
            case ThemeColor.Fill:
                EditBlock(b => b.FillColor is null ? b : b with { FillColor = color }, key);
                break;
            default:
                EditBlock(b => b with { BorderColor = color }, key);
                break;
        }

        // A block that did not change reports nothing, but the text can have become valid.
        Changed?.Invoke();
    }

    /// <summary>A change that can take the field of a colour away: what was typed there goes with it.</summary>
    private void Toggle(ThemeColor which, Action change)
    {
        change();
        if (!HasColor(which) && _typed.Remove(which))
        {
            _invalid.Remove(which); // only typed text can be invalid
            Changed?.Invoke();
        }
    }

    private bool HasColor(ThemeColor which) => which switch
    {
        ThemeColor.Shadow => HasShadow,
        ThemeColor.Outline => OutlineWidth > 0,
        ThemeColor.Fill => HasFill,
        ThemeColor.Border => BorderWidth > 0,
        _ => true,
    };

    private void ForgetTyped()
    {
        _typed.Clear();
        _invalid.Clear();
    }

    /// <summary>#RRGGBB or #AARRGGBB, which every drawing layer understands; null when the text is no colour.</summary>
    private static string? Normalised(string value)
    {
        string text = value.Trim();
        return !ColorPattern().IsMatch(text) ? null
            : text.Length == 4 ? string.Concat("#", new string(text[1], 2), new string(text[2], 2), new string(text[3], 2)) : text;
    }

    [GeneratedRegex(@"\A#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z")]
    private static partial Regex ColorPattern();
}
