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
public sealed class ThemeRowViewModel
{
    /// <summary>Creates a row.</summary>
    public ThemeRowViewModel(Theme theme, bool isGeneralDefault, bool isKindDefault)
    {
        ArgumentNullException.ThrowIfNull(theme);
        Theme = theme;
        IsGeneralDefault = isGeneralDefault;
        IsDefault = isGeneralDefault || isKindDefault;
        Sample = ThemeSamples.For(theme);
    }

    /// <summary>Database id.</summary>
    public long Id => Theme.Id;

    /// <summary>Name.</summary>
    public string Name => Theme.Name;

    /// <summary>What the theme is made for.</summary>
    public string KindName => ThemeSamples.KindName(Theme.Kind);

    /// <summary>The default for everything that has no other default.</summary>
    public bool IsGeneralDefault { get; }

    /// <summary>The default for everything or for its kind.</summary>
    public bool IsDefault { get; }

    /// <summary>The theme as stored, for the small picture in the list.</summary>
    public Theme Theme { get; }

    /// <summary>The slide in that picture.</summary>
    public Slide Sample { get; }
}

/// <summary>A starting point for a new theme.</summary>
public sealed class ThemeTemplateViewModel
{
    /// <summary>Creates a template.</summary>
    public ThemeTemplateViewModel(ThemeTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        Name = Loc.Get("Edit.Theme.Template." + template.Key);
        Theme = template.Theme;
        Sample = ThemeSamples.For(Theme);
    }

    /// <summary>Its name, also of the theme made from it.</summary>
    public string Name { get; }

    /// <summary>The theme.</summary>
    public Theme Theme { get; }

    /// <summary>The slide in the picture.</summary>
    public Slide Sample { get; }
}

/// <summary>The templates of one kind.</summary>
public sealed record ThemeTemplateGroup(string Name, IReadOnlyList<ThemeTemplateViewModel> Templates);

/// <summary>
/// The theme editor of the Edit workspace: a canvas with movable blocks, the list of themes and the properties of the selected
/// block and of the theme. What is being edited is one immutable <see cref="Theme"/> (<see cref="PreviewTheme"/>); every change
/// replaces it, so undo is a list of earlier themes. The blocks are in <c>ThemesViewModel.Blocks.cs</c>.
/// </summary>
public sealed partial class ThemesViewModel : ObservableObject, IScreenViewModel
{
    private readonly LibraryDatabase _db;
    private readonly IUiDispatcher _ui;
    private readonly IFilePicker _picker;
    private readonly Action<Exception> _onError;
    private Theme _model = Theme.Default;
    private Theme _draft = Theme.Default;
    private int _selectRequest;
    private Func<Task>? _afterQuestion;

    [ObservableProperty]
    private ThemeRowViewModel? _selectedTheme;

    [ObservableProperty]
    private string _errors = string.Empty;

    [ObservableProperty]
    private bool _confirmingDelete;

    /// <summary>True while the bar asks what to do with unsaved changes.</summary>
    [ObservableProperty]
    private bool _isAsking;

    /// <summary>Creates the screen. Call <see cref="LoadAsync"/> next.</summary>
    public ThemesViewModel(LibraryDatabase db, IUiDispatcher ui, Action<Exception> onError, IFilePicker? picker = null)
    {
        _db = db;
        _ui = ui;
        _onError = onError;
        _picker = picker ?? new NoFilePicker();
        Fonts = InstalledFonts();
        Templates = [.. new[] { ThemeKind.Song, ThemeKind.Bible, ThemeKind.Presentation, ThemeKind.General }
            .Select(k => new ThemeTemplateGroup(ThemeSamples.KindName(k), [.. ThemeTemplates.For(k).Select(t => new ThemeTemplateViewModel(t))]))];
        Show();
    }

    /// <inheritdoc />
    public event Action? CloseRequested;

    /// <summary>Raised after a theme was saved, deleted or made the default (the open service must be compiled again).</summary>
    public event Action? ThemesChanged;

    /// <summary>Raised with the new name when the theme had changed underneath and the edit became a local copy.</summary>
    public event Action<string>? SavedAsCopy;

    /// <summary>The themes, by kind and name.</summary>
    public ObservableCollection<ThemeRowViewModel> Themes { get; } = [];

    /// <summary>What a new theme can start from.</summary>
    public IReadOnlyList<ThemeTemplateGroup> Templates { get; }

    /// <summary>Installed font families.</summary>
    public IReadOnlyList<string> Fonts { get; }

    /// <summary>The theme as it is being edited.</summary>
    public Theme PreviewTheme => _draft;

    /// <summary>True when there are changes that are not saved.</summary>
    public bool IsDirty => !ReferenceEquals(_draft, _model);

    /// <summary>True when the selected theme is the default theme, for everything or for its kind.</summary>
    public bool SelectedIsDefault => SelectedTheme?.IsDefault == true;

    /// <summary>True when the selected theme is the default for its kind only; that can be taken back.</summary>
    public bool SelectedIsKindDefault => SelectedTheme is { IsDefault: true, IsGeneralDefault: false };

    /// <summary>The text of the button that makes the theme the default.</summary>
    public string SetDefaultText => Loc.Get((SelectedTheme?.Theme.Kind ?? ThemeKind.General) switch
    {
        ThemeKind.Song => "Edit.Theme.DefaultForSongs",
        ThemeKind.Bible => "Edit.Theme.DefaultForBible",
        ThemeKind.Presentation => "Edit.Theme.DefaultForPresentations",
        _ => "Themes.SetDefault",
    });

    private static string[] InstalledFonts()
    {
        try
        {
            return Avalonia.Media.FontManager.Current.SystemFonts.Select(f => f.Name).Append("Inter").Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (InvalidOperationException)
        {
            return ["Inter"];
        }
    }

    /// <summary>Reads the themes and selects the default one. Unsaved changes stay.</summary>
    public async Task LoadAsync(long? select = null)
    {
        try
        {
            IReadOnlyList<Theme> all = await _db.Themes.ListAsync().ConfigureAwait(false);
            long defaultId = (await _db.Themes.GetDefaultAsync().ConfigureAwait(false)).Id;
            IReadOnlyDictionary<ThemeKind, long> kinds = await _db.Themes.GetKindDefaultsAsync().ConfigureAwait(false);
            _ui.Post(() =>
            {
                Themes.Clear();
                foreach (Theme t in all.OrderBy(t => t.Kind).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Themes.Add(new ThemeRowViewModel(t, t.Id == defaultId, kinds.TryGetValue(t.Kind, out long id) && id == t.Id));
                }

                long wanted = IsDirty && _draft.Id != 0 ? _draft.Id : select ?? defaultId;
                SelectedTheme = Themes.FirstOrDefault(t => t.Id == wanted) ?? (IsDirty ? null : Themes.FirstOrDefault());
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
        OnPropertyChanged(nameof(SelectedIsKindDefault));
        OnPropertyChanged(nameof(SetDefaultText));
        if (value is null)
        {
            return;
        }

        if (IsDirty && value.Id != _draft.Id)
        {
            // The list goes back to the theme on the canvas until the question is answered.
            long wanted = value.Id;
            _ui.Post(() =>
            {
                SelectedTheme = Themes.FirstOrDefault(t => t.Id == _draft.Id);
                _ = WhenSavedAsync(() =>
                {
                    SelectedTheme = Themes.FirstOrDefault(t => t.Id == wanted);
                    return Task.CompletedTask;
                });
            });
            return;
        }

        _ = SelectAsync(value.Id);
    }

    private async Task SelectAsync(long id)
    {
        int request = Interlocked.Increment(ref _selectRequest);
        try
        {
            Theme? theme = await _db.Themes.GetAsync(id).ConfigureAwait(false);
            if (theme is not null)
            {
                _ui.Post(() =>
                {
                    // A newer choice wins, and what was changed meanwhile is never replaced.
                    if (request == _selectRequest && !IsDirty)
                    {
                        Load(theme, keepUndo: true);
                    }
                });
            }
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Puts a theme on the canvas. Undo starts again.</summary>
    /// <param name="theme">The theme.</param>
    /// <param name="keepUndo">The same theme as it is stored now: the steps before it can still be undone.</param>
    public void Load(Theme theme, bool keepUndo = false)
    {
        ArgumentNullException.ThrowIfNull(theme);
        bool same = theme.Id == _draft.Id && theme.Id != 0;
        _model = theme;
        _draft = theme;
        ForgetTyped();
        if (!same || !keepUndo)
        {
            _undo.Clear();
            _redo.Clear();
        }

        _lastKey = null;
        Errors = string.Empty;
        if (!same)
        {
            EditingTitle = false;
        }

        if (!same || CurrentBlocks.All(b => b.Id != _selectedId))
        {
            _selectedId = MainBlock()?.Id;
        }

        EditingTitle &= HasTitleLayout;
        Show();
    }

    // ------------------------------------------------------------------ unsaved changes

    /// <summary>Does something that would lose unsaved changes: at once when there are none, else after the bar was answered.</summary>
    private Task WhenSavedAsync(Func<Task> action)
    {
        if (!IsDirty)
        {
            return action();
        }

        _afterQuestion = action;
        IsAsking = true;
        return Task.CompletedTask;
    }

    /// <summary>The bar: save, then go on. A theme that cannot be saved stays with its problem shown.</summary>
    [RelayCommand]
    private async Task SaveAndContinueAsync()
    {
        await SaveAsync().ConfigureAwait(false);
        _ui.Post(() =>
        {
            Func<Task>? next = _afterQuestion;
            KeepEditing();
            if (!IsDirty)
            {
                _ = next?.Invoke();
            }
        });
    }

    /// <summary>The bar: drop the changes and go on.</summary>
    [RelayCommand]
    private void DiscardAndContinue()
    {
        Func<Task>? next = _afterQuestion;
        KeepEditing();
        Load(_model);
        _ = next?.Invoke();
    }

    /// <summary>The bar: go on editing this theme.</summary>
    [RelayCommand]
    private void KeepEditing()
    {
        _afterQuestion = null;
        IsAsking = false;
    }

    // ------------------------------------------------------------------ commands

    /// <summary>Saves the theme.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        Theme draft = _draft;
        if (_invalid.Count > 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(draft.Name))
        {
            Errors = Loc.Get("Themes.ErrName");
            return;
        }

        try
        {
            Theme loaded = _model;
            // Undone to before the blocks after those were saved: the server and the other computers keep a theme with blocks one.
            Theme change = loaded.Blocks is not null && draft.Blocks is null ? ThemeLayout.WithBlocks(draft, ThemeLayout.BlocksOf(draft)) : draft;
            LocalSave saved = await LocalEdits.SaveThemeAsync(_db, loaded, change with { Name = draft.Name.Trim() }).ConfigureAwait(false);
            Theme stored = await _db.Themes.GetAsync(saved.Id).ConfigureAwait(false) ?? draft with { Id = saved.Id };
            if (loaded.Kind != stored.Kind
                && (await _db.Themes.GetKindDefaultsAsync().ConfigureAwait(false)).TryGetValue(loaded.Kind, out long kindDefault) && kindDefault == stored.Id)
            {
                // It was the default for songs and is a theme for Bible texts now.
                await _db.Themes.SetKindDefaultAsync(loaded.Kind, null).ConfigureAwait(false);
            }

            _ui.Post(() =>
            {
                if (ReferenceEquals(_draft, draft))
                {
                    Load(stored, keepUndo: true);
                }
                else
                {
                    // Something was changed while saving: that stays, as a change to what is stored now.
                    _model = stored;
                    _draft = _draft with { Id = stored.Id };
                    Show();
                }
            });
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

    /// <summary>Makes a new theme from a template (without one: the general template) and selects it.</summary>
    [RelayCommand]
    private Task NewThemeAsync(ThemeTemplateViewModel? template) => WhenSavedAsync(() => AddAsync(
        (template?.Theme ?? ThemeTemplates.For(ThemeKind.General)[0].Theme) with { Name = template?.Name ?? Loc.Get("Themes.NewName") }));

    /// <summary>Makes a copy of the theme and selects it.</summary>
    [RelayCommand]
    private Task DuplicateAsync() => WhenSavedAsync(() => AddAsync(_draft with { Name = Loc.Format("Edit.Theme.CopyName", _draft.Name) }));

    private async Task AddAsync(Theme theme)
    {
        try
        {
            Theme copy = theme with { Id = 0 };
            long id = await _db.Themes.SaveAsync(copy).ConfigureAwait(false);
            await LoadAsync(id).ConfigureAwait(false);
            ThemesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Makes the selected theme the default: a general theme for everything, another one for its kind.</summary>
    [RelayCommand]
    private Task SetDefaultAsync() => SelectedTheme is not { } row ? Task.CompletedTask
        : ChangeAsync(row.Id, row.Theme.Kind == ThemeKind.General ? _db.Themes.SetDefaultAsync(row.Id) : _db.Themes.SetKindDefaultAsync(row.Theme.Kind, row.Id));

    /// <summary>The kind of the selected theme follows the general default again.</summary>
    [RelayCommand]
    private Task ClearDefaultAsync() => SelectedTheme is not { } row || !SelectedIsKindDefault ? Task.CompletedTask
        : ChangeAsync(row.Id, _db.Themes.SetKindDefaultAsync(row.Theme.Kind, null));

    /// <summary>Deletes the selected theme (not a default one) after a second click.</summary>
    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (SelectedTheme is not { IsDefault: false } row)
        {
            return;
        }

        if (!ConfirmingDelete)
        {
            ConfirmingDelete = true;
            return;
        }

        // Its unsaved changes go with it.
        Load(_model);
        await ChangeAsync(null, _db.Themes.DeleteAsync(row.Id)).ConfigureAwait(false);
    }

    private async Task ChangeAsync(long? select, Task change)
    {
        try
        {
            await change.ConfigureAwait(false);
            await LoadAsync(select).ConfigureAwait(false);
            ThemesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Closes the screen; with unsaved changes the bar asks first.</summary>
    [RelayCommand]
    private Task CloseAsync() => WhenSavedAsync(() =>
    {
        CloseRequested?.Invoke();
        return Task.CompletedTask;
    });
}
