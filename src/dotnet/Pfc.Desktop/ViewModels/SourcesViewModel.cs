// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;

namespace Pfc.Desktop.ViewModels;

/// <summary>What a row of the source list stands for.</summary>
public enum SourceKind
{
    /// <summary>A service.</summary>
    Service,

    /// <summary>All songs of the library.</summary>
    AllSongs,

    /// <summary>The songs of one songbook.</summary>
    Songbook,

    /// <summary>Text items (an "add" action).</summary>
    Texts,

    /// <summary>Pictures (an "add" action).</summary>
    Pictures,

    /// <summary>Bible passages (an "add" action).</summary>
    Bible,
}

/// <summary>What the view should give the keyboard focus.</summary>
public enum SourceFocus
{
    /// <summary>The filter field at the bottom.</summary>
    Filter,

    /// <summary>The list or the first field of the contents.</summary>
    Contents,
}

/// <summary>One row of the source list: a service or a part of the library.</summary>
public sealed partial class SourceRowViewModel : ObservableObject
{
    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>Number of items or songs, as text; empty for a source without a count.</summary>
    [ObservableProperty]
    private string _countText = string.Empty;

    /// <summary>Extra text for the tooltip (the date of a service).</summary>
    [ObservableProperty]
    private string _detail = string.Empty;

    /// <summary>True for the service that is open: its items are in the grid and on the remotes.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>True while a new name is being typed in the row.</summary>
    [ObservableProperty]
    private bool _isRenaming;

    /// <summary>The name as it is being typed.</summary>
    [ObservableProperty]
    private string _editName = string.Empty;

    /// <summary>What the row stands for.</summary>
    public required SourceKind Kind { get; init; }

    /// <summary>Id of the service (kind <see cref="SourceKind.Service"/>).</summary>
    public long ServiceId { get; init; }

    /// <summary>Name of the songbook (kind <see cref="SourceKind.Songbook"/>).</summary>
    public string? Songbook { get; init; }
}

/// <summary>
/// The source panel: one chosen source out of the services and the library, and below it the contents of that source with a
/// count and a filter. Choosing a source never changes what is live: a service is opened with a command that keeps the live
/// slide, and the library is only listed.
/// </summary>
public sealed partial class SourcesViewModel : ObservableObject
{
    private readonly UiPreferences? _prefs;
    private bool _syncing;
    private long? _wantedServiceId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsServiceChosen))]
    [NotifyPropertyChangedFor(nameof(IsSongsChosen))]
    [NotifyPropertyChangedFor(nameof(IsTextsChosen))]
    [NotifyPropertyChangedFor(nameof(IsPicturesChosen))]
    [NotifyPropertyChangedFor(nameof(IsBibleChosen))]
    [NotifyPropertyChangedFor(nameof(ContentsTitle))]
    [NotifyPropertyChangedFor(nameof(ContentsCount))]
    [NotifyPropertyChangedFor(nameof(FilterHint))]
    [NotifyPropertyChangedFor(nameof(IsServiceEmpty))]
    [NotifyPropertyChangedFor(nameof(IsSongListEmpty))]
    private SourceRowViewModel? _selected;

    /// <summary>The chosen row when it is a service (the upper list); null while a library source is chosen.</summary>
    [ObservableProperty]
    private SourceRowViewModel? _selectedService;

    /// <summary>The chosen row when it is a library source (the lower list); null while a service is chosen.</summary>
    [ObservableProperty]
    private SourceRowViewModel? _selectedLibrary;

    [ObservableProperty]
    private string _filterText = string.Empty;

    /// <summary>Creates the panel on top of the services and the library.</summary>
    public SourcesViewModel(ServicePanelViewModel services, LibraryViewModel library, UiPreferences? prefs = null)
    {
        ServicePanel = services;
        Library = library;
        _prefs = prefs;
        services.OpenServiceChanged += OnOpenServiceChanged;
        services.OpenFailed += OnOpenFailed;
        services.ServicesListed += OnServicesListed;
        services.Items.CollectionChanged += (_, _) => NotifyContents();
        services.PropertyChanged += OnServicePanelChanged;
        library.PropertyChanged += OnLibraryChanged;
        library.SearchFocusRequested += OnSearchFocusRequested;
        ChooseOpenService();
    }

    /// <summary>The services and the items of the open one.</summary>
    public ServicePanelViewModel ServicePanel { get; }

    /// <summary>The library.</summary>
    public LibraryViewModel Library { get; }

    /// <summary>Raised when the view should move the keyboard focus.</summary>
    public event Action<SourceFocus>? FocusRequested;

    /// <summary>True when the contents are the items of the open service.</summary>
    public bool IsServiceChosen => Selected?.Kind == SourceKind.Service;

    /// <summary>True when the contents are songs.</summary>
    public bool IsSongsChosen => Selected?.Kind is SourceKind.AllSongs or SourceKind.Songbook;

    /// <summary>True when the contents are the fields for a new text item.</summary>
    public bool IsTextsChosen => Selected?.Kind == SourceKind.Texts;

    /// <summary>True when the contents are the action that adds a picture.</summary>
    public bool IsPicturesChosen => Selected?.Kind == SourceKind.Pictures;

    /// <summary>True when the contents are the fields for a Bible passage.</summary>
    public bool IsBibleChosen => Selected?.Kind == SourceKind.Bible;

    /// <summary>The name of the chosen source, in capitals, for the header above the contents.</summary>
    public string ContentsTitle => (Selected?.Title ?? string.Empty).ToUpper(System.Globalization.CultureInfo.GetCultureInfo(Loc.Language));

    /// <summary>The count beside that header: items of the service, songs of the source, or "shown of all" while a filter is on.</summary>
    public string ContentsCount
    {
        get
        {
            if (IsServiceChosen)
            {
                int all = ServicePanel.Items.Count;
                return ServicePanel.ShownCount == all
                    ? all.ToString(System.Globalization.CultureInfo.CurrentCulture)
                    : Loc.Format("Sources.CountOf", ServicePanel.ShownCount, all);
            }

            return IsSongsChosen ? Library.SongCountText : string.Empty;
        }
    }

    /// <summary>The hint in the empty filter field.</summary>
    public string FilterHint => Loc.Get(IsServiceChosen ? "Sources.Filter.Service" : "Sources.Filter.Songs");

    /// <summary>True when the chosen service has no items yet (the contents show how to add one).</summary>
    public bool IsServiceEmpty => IsServiceChosen && ServicePanel.Items.Count == 0;

    /// <summary>True when the chosen song source shows no song.</summary>
    public bool IsSongListEmpty => IsSongsChosen && Library.Songs.Count == 0;

    /// <summary>Chooses a source: a service is opened, a part of the library is listed. What is live stays as it is.</summary>
    public void Choose(SourceRowViewModel? row)
    {
        if (row is null || ReferenceEquals(row, Selected))
        {
            return;
        }

        _syncing = true;
        try
        {
            Selected = row;
            SelectedService = row.Kind == SourceKind.Service ? row : null;
            SelectedLibrary = row.Kind == SourceKind.Service ? null : row;
            FilterText = string.Empty;
            ServicePanel.FilterText = string.Empty;
            Library.SelectedTab = row.Kind switch
            {
                SourceKind.Bible => 1,
                SourceKind.Texts => 2,
                SourceKind.Pictures => 3,
                _ => row.Kind == SourceKind.Service ? Library.SelectedTab : 0,
            };
        }
        finally
        {
            _syncing = false;
        }

        switch (row.Kind)
        {
            case SourceKind.Service:
                // Compared with the service that is on its way, when one is: the last choice wins, also while another one is
                // still being opened.
                if (row.ServiceId != (_wantedServiceId ?? ServicePanel.OpenServiceId))
                {
                    _wantedServiceId = row.ServiceId;
                    _ = ServicePanel.OpenAsync(row.ServiceId);
                }

                break;
            case SourceKind.AllSongs:
            case SourceKind.Songbook:
                if (Library.Songbook != row.Songbook || Library.SearchText.Length > 0)
                {
                    _ = Library.ShowSongsAsync(row.Songbook);
                }

                break;
        }
    }

    /// <summary>
    /// The service that the context menu of the service list is about: the row under the pointer, which is not opened by that,
    /// or the chosen row when the menu was asked for with the keyboard.
    /// </summary>
    [ObservableProperty]
    private SourceRowViewModel? _menuService;

    partial void OnSelectedServiceChanged(SourceRowViewModel? value)
    {
        if (!_syncing && value is not null)
        {
            Choose(value);
        }
    }

    partial void OnSelectedLibraryChanged(SourceRowViewModel? value)
    {
        if (!_syncing && value is not null)
        {
            Choose(value);
        }
    }

    partial void OnFilterTextChanged(string value)
    {
        if (_syncing)
        {
            return;
        }

        if (IsServiceChosen)
        {
            ServicePanel.FilterText = value;
            return;
        }

        if (!IsSongsChosen && value.Length > 0)
        {
            // Typing in the filter while a form is shown searches the songs.
            _syncing = true;
            try
            {
                SourceRowViewModel all = Library.Sources[0];
                Selected = all;
                SelectedService = null;
                SelectedLibrary = all;
                Library.SelectedTab = 0;
                Library.Songbook = null;
            }
            finally
            {
                _syncing = false;
            }
        }

        Library.SearchText = value;
    }

    /// <summary>Shows all songs with the cursor in the filter field (the "add a song" action of a service).</summary>
    [RelayCommand]
    private void ShowSongs()
    {
        Choose(Library.Sources[0]);
        FocusRequested?.Invoke(SourceFocus.Filter);
    }

    /// <summary>Shows the fields for a new text item, with the cursor in the first one.</summary>
    [RelayCommand]
    private void ShowTexts() => ChooseForm(SourceKind.Texts);

    /// <summary>Shows the action that adds a picture.</summary>
    [RelayCommand]
    private void ShowPictures() => ChooseForm(SourceKind.Pictures);

    /// <summary>Shows the fields for a Bible passage, with the cursor in the reference.</summary>
    [RelayCommand]
    private void ShowBible() => ChooseForm(SourceKind.Bible);

    /// <summary>Goes back to the items of the open service.</summary>
    [RelayCommand]
    private void ShowOpenService() => ChooseOpenService();

    private void ChooseForm(SourceKind kind)
    {
        _prefs?.SourcePanelVisible = true;
        Choose(Library.Sources.First(r => r.Kind == kind));
        FocusRequested?.Invoke(SourceFocus.Contents);
    }

    private void ChooseOpenService()
    {
        if (ServicePanel.ServiceRows.FirstOrDefault(r => r.ServiceId == ServicePanel.OpenServiceId) is { } row)
        {
            _wantedServiceId = null;
            Choose(row);
        }
        else
        {
            _wantedServiceId = ServicePanel.OpenServiceId;
        }
    }

    private void OnOpenServiceChanged()
    {
        if (_wantedServiceId is { } wanted)
        {
            if (wanted != ServicePanel.OpenServiceId)
            {
                // An earlier choice arrives while a later one is still on its way: that one decides.
                NotifyContents();
                return;
            }

            _wantedServiceId = null;
            if (Selected is not { Kind: SourceKind.Service })
            {
                // Chosen here, but the library was chosen since (Ctrl+F, a songbook): that choice stays.
                NotifyContents();
                return;
            }
        }

        // Another service was opened (here, by Ctrl+N, from a menu or by undo): the source list follows it.
        ChooseOpenService();
        NotifyContents();
    }

    private void OnOpenFailed(long id)
    {
        if (_wantedServiceId == id)
        {
            _wantedServiceId = null;
        }

        // The row must not keep naming a service whose items are not the ones shown.
        if (Selected is { Kind: SourceKind.Service } row && row.ServiceId != ServicePanel.OpenServiceId)
        {
            ChooseOpenService();
            NotifyContents();
        }
    }

    private void OnServicesListed()
    {
        if (Selected is { Kind: SourceKind.Service } gone && !ServicePanel.ServiceRows.Contains(gone))
        {
            Selected = null;
            SelectedService = null;
            ChooseOpenService();
        }
        else if (Selected is null || (_wantedServiceId is { } wanted && wanted == ServicePanel.OpenServiceId))
        {
            ChooseOpenService();
        }

        OnPropertyChanged(nameof(ContentsTitle));
    }

    private void OnSearchFocusRequested()
    {
        // Ctrl+F searches the whole library, whatever source was chosen.
        Choose(Library.Sources[0]);
        FocusRequested?.Invoke(SourceFocus.Filter);
    }

    private void OnServicePanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ServicePanelViewModel.ShownCount) or nameof(ServicePanelViewModel.ServiceName))
        {
            NotifyContents();
        }
    }

    private void OnLibraryChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LibraryViewModel.SongCountText):
            case nameof(LibraryViewModel.Songs):
                NotifyContents();
                break;
            case nameof(LibraryViewModel.SelectedTab) when !_syncing:
                // Another area asked for a kind of library source by its number (0 songs, 1 Bible, 2 text, 3 pictures).
                SourceKind kind = Library.SelectedTab switch
                {
                    1 => SourceKind.Bible,
                    2 => SourceKind.Texts,
                    3 => SourceKind.Pictures,
                    _ => SourceKind.AllSongs,
                };
                if (Selected?.Kind != kind && !(kind == SourceKind.AllSongs && IsSongsChosen))
                {
                    Choose(Library.Sources.First(r => r.Kind == kind));
                }

                break;
        }
    }

    private void NotifyContents()
    {
        OnPropertyChanged(nameof(ContentsTitle));
        OnPropertyChanged(nameof(ContentsCount));
        OnPropertyChanged(nameof(IsServiceEmpty));
        OnPropertyChanged(nameof(IsSongListEmpty));
    }
}
