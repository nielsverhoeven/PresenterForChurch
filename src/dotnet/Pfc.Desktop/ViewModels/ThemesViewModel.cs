// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.Desktop.ViewModels;

/// <summary>A theme in the list.</summary>
public sealed partial class ThemeRowViewModel : ObservableObject
{
    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private bool _isDefault;

    /// <summary>Creates a row.</summary>
    public ThemeRowViewModel(long id, string name, bool isDefault, Theme? theme = null)
    {
        Theme = theme ?? Theme.Default;
        Id = id;
        _name = name;
        _isDefault = isDefault;
    }

    /// <summary>Database id.</summary>
    public long Id { get; }

    /// <summary>The theme as stored, for the small picture in the list.</summary>
    public Theme Theme { get; }
}

/// <summary>The theme editor of the Edit workspace: a form (no free-form editor) with a live preview.</summary>
public sealed partial class ThemesViewModel : ObservableObject, IScreenViewModel
{
    private static readonly HashSet<string> FormProperties =
    [
        nameof(Name), nameof(FontFamily), nameof(FontSize), nameof(TextColor), nameof(Bold), nameof(Italic), nameof(Alignment),
        nameof(VerticalAlignment), nameof(ShadowEnabled), nameof(OutlineWidth), nameof(OutlineColor), nameof(MarginLeft), nameof(MarginTop),
        nameof(MarginRight), nameof(MarginBottom), nameof(BackgroundColor), nameof(BackgroundImagePath), nameof(MaxLines), nameof(FooterEnabled),
    ];

    private readonly LibraryDatabase _db;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private Theme _model = Theme.Default;
    private bool _loading;
    private long _defaultId;

    [ObservableProperty]
    private ThemeRowViewModel? _selectedTheme;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _fontFamily = "Inter";

    [ObservableProperty]
    private decimal _fontSize = 72;

    [ObservableProperty]
    private string _textColor = "#FFFFFF";

    [ObservableProperty]
    private bool _bold;

    [ObservableProperty]
    private bool _italic;

    [ObservableProperty]
    private Choice<TextAlignment> _alignment;

    [ObservableProperty]
    private Choice<VerticalAlignment> _verticalAlignment;

    [ObservableProperty]
    private bool _shadowEnabled = true;

    [ObservableProperty]
    private decimal _outlineWidth;

    [ObservableProperty]
    private string _outlineColor = "#000000";

    [ObservableProperty]
    private decimal _marginLeft = 96;

    [ObservableProperty]
    private decimal _marginTop = 72;

    [ObservableProperty]
    private decimal _marginRight = 96;

    [ObservableProperty]
    private decimal _marginBottom = 140;

    [ObservableProperty]
    private string _backgroundColor = "#000000";

    [ObservableProperty]
    private string _backgroundImagePath = string.Empty;

    [ObservableProperty]
    private decimal _maxLines = 4;

    [ObservableProperty]
    private bool _footerEnabled = true;

    [ObservableProperty]
    private Theme _previewTheme = Theme.Default;

    [ObservableProperty]
    private string _errors = string.Empty;

    [ObservableProperty]
    private bool _confirmingDelete;

    /// <summary>Creates the screen. Call <see cref="LoadAsync"/> next.</summary>
    public ThemesViewModel(LibraryDatabase db, IUiDispatcher ui, Action<Exception> onError)
    {
        _db = db;
        _ui = ui;
        _onError = onError;
        _alignment = AlignmentOptions[1];
        _verticalAlignment = VerticalOptions[1];
        Fonts = InstalledFonts();
    }

    /// <inheritdoc />
    public event Action? CloseRequested;

    /// <summary>Raised after a theme was saved, deleted or made the default (the open service must be compiled again).</summary>
    public event Action? ThemesChanged;

    /// <summary>Raised with the new name when the theme had changed underneath and the edit became a local copy.</summary>
    public event Action<string>? SavedAsCopy;

    /// <summary>The themes.</summary>
    public ObservableCollection<ThemeRowViewModel> Themes { get; } = [];

    /// <summary>Installed font families.</summary>
    public IReadOnlyList<string> Fonts { get; }

    /// <summary>Horizontal alignments.</summary>
    public IReadOnlyList<Choice<TextAlignment>> AlignmentOptions { get; } = Options.Alignments();

    /// <summary>Vertical alignments.</summary>
    public IReadOnlyList<Choice<VerticalAlignment>> VerticalOptions { get; } = Options.VerticalAlignments();

    /// <summary>Sample text for the preview.</summary>
    public string SampleText { get; } = Loc.Get("Themes.Sample");

    /// <summary>True when the selected theme is the default theme.</summary>
    public bool SelectedIsDefault => SelectedTheme?.Id == _defaultId;

    private static string[] InstalledFonts()
    {
        try
        {
            return Avalonia.Media.FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (InvalidOperationException)
        {
            return ["Inter"];
        }
    }

    /// <summary>Reads the themes and selects the default one.</summary>
    public async Task LoadAsync(long? select = null)
    {
        try
        {
            IReadOnlyList<Theme> all = await _db.Themes.ListAsync().ConfigureAwait(false);
            Theme def = await _db.Themes.GetDefaultAsync().ConfigureAwait(false);
            _defaultId = def.Id;
            _ui.Post(() =>
            {
                Themes.Clear();
                foreach (Theme t in all)
                {
                    Themes.Add(new ThemeRowViewModel(t.Id, t.Name, t.Id == _defaultId, t));
                }

                SelectedTheme = Themes.FirstOrDefault(t => t.Id == (select ?? _defaultId)) ?? Themes.FirstOrDefault();
                OnPropertyChanged(nameof(SelectedIsDefault));
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    partial void OnSelectedThemeChanged(ThemeRowViewModel? value)
    {
        ConfirmingDelete = false;
        OnPropertyChanged(nameof(SelectedIsDefault));
        if (value is not null)
        {
            _ = SelectAsync(value.Id);
        }
    }

    private async Task SelectAsync(long id)
    {
        try
        {
            Theme? theme = await _db.Themes.GetAsync(id).ConfigureAwait(false);
            if (theme is not null)
            {
                _ui.Post(() => Load(theme));
            }
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Fills the form from a theme.</summary>
    public void Load(Theme theme)
    {
        _loading = true;
        try
        {
            _model = theme;
            Name = theme.Name;
            FontFamily = theme.Text.FontFamily;
            FontSize = (decimal)theme.Text.FontSize;
            TextColor = theme.Text.Color;
            Bold = theme.Text.Bold;
            Italic = theme.Text.Italic;
            Alignment = AlignmentOptions.First(o => o.Value == theme.Text.Alignment);
            VerticalAlignment = VerticalOptions.First(o => o.Value == theme.VerticalAlignment);
            ShadowEnabled = theme.Text.Shadow is not null;
            OutlineWidth = (decimal)(theme.Text.Outline?.Width ?? 0);
            OutlineColor = theme.Text.Outline?.Color ?? "#000000";
            MarginLeft = (decimal)theme.Margins.Left;
            MarginTop = (decimal)theme.Margins.Top;
            MarginRight = (decimal)theme.Margins.Right;
            MarginBottom = (decimal)theme.Margins.Bottom;
            BackgroundColor = theme.BackgroundColor;
            BackgroundImagePath = theme.BackgroundImagePath ?? string.Empty;
            MaxLines = theme.MaxLinesPerSlide;
            FooterEnabled = theme.FooterEnabled;
            Errors = string.Empty;
        }
        finally
        {
            _loading = false;
        }

        PreviewTheme = Build(out _);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && e.PropertyName is { } n && FormProperties.Contains(n))
        {
            PreviewTheme = Build(out _);
        }
    }

    /// <summary>Builds the theme from the form; invalid colours keep the previous value and are reported in <see cref="Errors"/>.</summary>
    public Theme Build(out bool valid)
    {
        var problems = new List<string>();
        string Color(string value, string fallback, string field)
        {
            if (Avalonia.Media.Color.TryParse(value.Trim(), out _))
            {
                return value.Trim();
            }

            problems.Add(Loc.Format("Themes.ErrColor", field));
            return fallback;
        }

        string text = Color(TextColor, _model.Text.Color, Loc.Get("Themes.TextColor"));
        string bg = Color(BackgroundColor, _model.BackgroundColor, Loc.Get("Themes.BackgroundColor"));
        string outline = Color(OutlineColor, _model.Text.Outline?.Color ?? "#000000", Loc.Get("Themes.OutlineColor"));
        Errors = string.Join('\n', problems);
        valid = problems.Count == 0 && !string.IsNullOrWhiteSpace(Name);
        return _model with
        {
            Name = string.IsNullOrWhiteSpace(Name) ? _model.Name : Name.Trim(),
            Text = _model.Text with
            {
                FontFamily = string.IsNullOrWhiteSpace(FontFamily) ? "Inter" : FontFamily,
                FontSize = (double)Math.Clamp(FontSize, 12, 300),
                Color = text,
                Bold = Bold,
                Italic = Italic,
                Alignment = Alignment.Value,
                Shadow = ShadowEnabled ? _model.Text.Shadow ?? new TextShadow(2, 2, 6, "#CC000000") : null,
                Outline = OutlineWidth > 0 ? new TextOutline((double)OutlineWidth, outline) : null,
            },
            VerticalAlignment = VerticalAlignment.Value,
            Margins = new Margins((double)MarginLeft, (double)MarginTop, (double)MarginRight, (double)MarginBottom),
            BackgroundColor = bg,
            BackgroundImagePath = string.IsNullOrWhiteSpace(BackgroundImagePath) ? null : BackgroundImagePath.Trim(),
            MaxLinesPerSlide = (int)MaxLines,
            FooterEnabled = FooterEnabled,
        };
    }

    /// <summary>Saves the theme in the form.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        Theme theme = Build(out bool valid);
        if (!valid)
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                Errors = Loc.Get("Themes.ErrName");
            }

            return;
        }

        try
        {
            LocalSave saved = await LocalEdits.SaveThemeAsync(_db, _model, theme).ConfigureAwait(false);
            // The form now holds what is stored, also before the list has been read again.
            _model = await _db.Themes.GetAsync(saved.Id).ConfigureAwait(false) ?? _model;
            if (saved.SavedAsCopy)
            {
                SavedAsCopy?.Invoke(saved.Name);
            }

            await LoadAsync(saved.Id).ConfigureAwait(false);
            ThemesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Creates a new theme (a copy of the current form) and selects it.</summary>
    [RelayCommand]
    private async Task NewThemeAsync()
    {
        try
        {
            Theme copy = Build(out _) with { Id = 0, Name = Loc.Get("Themes.NewName") };
            long id = await _db.Themes.SaveAsync(copy).ConfigureAwait(false);
            await LoadAsync(id).ConfigureAwait(false);
            ThemesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Makes the selected theme the default one.</summary>
    [RelayCommand]
    private async Task SetDefaultAsync()
    {
        if (SelectedTheme is not { } row)
        {
            return;
        }

        try
        {
            await _db.Themes.SetDefaultAsync(row.Id).ConfigureAwait(false);
            await LoadAsync(row.Id).ConfigureAwait(false);
            ThemesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Deletes the selected theme (not the default one) after a second click.</summary>
    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (SelectedTheme is not { } row || row.Id == _defaultId)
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
            await _db.Themes.DeleteAsync(row.Id).ConfigureAwait(false);
            await LoadAsync().ConfigureAwait(false);
            ThemesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Closes the screen.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}
