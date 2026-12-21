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

    /// <summary>Creates a section row.</summary>
    public SectionEditorViewModel(Choice<SectionKind> kind) => _kind = kind;

    /// <summary>The label this section will get (V1, R, ...).</summary>
    public string Label => SongSection.LabelFor(Kind.Value, Number, CustomName);

    /// <summary>First line of the text, for the section list.</summary>
    public string Preview => Text.Split('\n', 2)[0].Trim();

    /// <summary>True when the kind is "Other" (the custom name is used).</summary>
    public bool IsOther => Kind.Value == SectionKind.Other;

    partial void OnKindChanged(Choice<SectionKind> value)
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(IsOther));
    }

    partial void OnNumberChanged(int value) => OnPropertyChanged(nameof(Label));

    partial void OnTextChanged(string value) => OnPropertyChanged(nameof(Preview));

    partial void OnCustomNameChanged(string value) => OnPropertyChanged(nameof(Label));

    /// <summary>Converts to the domain section.</summary>
    public SongSection ToSection() =>
        new(Kind.Value, Math.Max(1, Number), Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.TrimEnd()).ToArray(),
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

/// <summary>The "Edit song" screen.</summary>
public sealed partial class SongEditorViewModel : ObservableObject, IScreenViewModel
{
    private readonly LibraryDatabase _db;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private readonly Song? _original;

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

    /// <summary>Creates the editor; <paramref name="song"/> null = a new song.</summary>
    public SongEditorViewModel(LibraryDatabase db, Song? song, IUiDispatcher ui, Action<Exception> onError)
    {
        _db = db;
        _ui = ui;
        _onError = onError;
        _original = song;
        if (song is null)
        {
            Sections.Add(new SectionEditorViewModel(KindOptions[0]) { Number = 1 });
            SelectedSection = Sections[0];
            return;
        }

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

        SelectedSection = Sections.FirstOrDefault();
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
        }
    }

    /// <summary>Moves the selected section down.</summary>
    [RelayCommand]
    private void MoveSectionDown()
    {
        if (SelectedSection is { } s && Sections.IndexOf(s) is var i && i >= 0 && i < Sections.Count - 1)
        {
            Sections.Move(i, i + 1);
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

    /// <summary>Saves the song and closes the screen.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Build() is not { } song)
        {
            return;
        }

        LocalSave saved;
        try
        {
            saved = await LocalEdits.SaveSongAsync(_db, _original, song).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
            return;
        }

        _ui.Post(() =>
        {
            WasSaved = true;
            if (saved.SavedAsCopy)
            {
                SavedAsCopy?.Invoke(saved.Name);
            }

            Saved?.Invoke();
            CloseRequested?.Invoke();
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
}
