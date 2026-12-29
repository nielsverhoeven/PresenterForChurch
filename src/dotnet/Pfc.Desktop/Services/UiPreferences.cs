// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using Pfc.App;
using Pfc.Desktop.Hosting;
using Pfc.Domain;
using Pfc.Engine.Client;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.Desktop.Services;

/// <summary>
/// The operator's preferences, stored in the library settings. Shared by the main window and the Settings screen;
/// changes are written in the background in order (<see cref="FlushAsync"/> waits for them).
/// </summary>
public sealed partial class UiPreferences : ObservableObject
{
    private readonly LibraryDatabase _db;
    private readonly Action<Exception>? _onError;
    private readonly object _gate = new();
    private Task _chain = Task.CompletedTask;
    private bool _loading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveLanguage))]
    private string _language = string.Empty;

    /// <summary>The preferred language of the church. Not a setting of this computer: the sync writes it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveLanguage))]
    private string _preferredLanguage = UiLanguages.Default;

    /// <summary>The language of the interface: the own choice, else the preferred language of the church.</summary>
    public string EffectiveLanguage => Language.Length > 0 ? Language : PreferredLanguage;

    [ObservableProperty]
    private bool _previewMode;

    [ObservableProperty]
    private bool _stopAtEndOfItem;

    /// <summary>How the slides of an item are shown: <c>grid</c>, <c>text</c> or <c>list</c>.</summary>
    [ObservableProperty]
    private string _slideView = SlideViews.Grid;

    /// <summary>Width of a slide tile in pixels (<see cref="MinTileWidth"/> to <see cref="MaxTileWidth"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GridSize))]
    private int _tileWidth = TileWidthMedium;

    /// <summary>True when the arrangement bar is shown above the slides of a song.</summary>
    [ObservableProperty]
    private bool _arrangementBarVisible = true;

    /// <summary>True when the source panel (services and library) is shown.</summary>
    [ObservableProperty]
    private bool _sourcePanelVisible = true;

    /// <summary>True when the Live column is shown (a narrow window shows the strip instead).</summary>
    [ObservableProperty]
    private bool _liveColumnVisible = true;

    /// <summary>Width of the source panel in pixels.</summary>
    [ObservableProperty]
    private int _sourcePanelWidth = DefaultSourcePanelWidth;

    /// <summary>Width of the Live column in pixels.</summary>
    [ObservableProperty]
    private int _liveColumnWidth = DefaultLiveColumnWidth;

    /// <summary>
    /// The operator's own section colours as <c>Kind=#RRGGBB</c> pairs separated by <c>;</c> (kinds: the names of
    /// <see cref="SectionColorKind"/>). Empty = the colours of the design tokens. Read it through <see cref="SectionColors"/>.
    /// </summary>
    [ObservableProperty]
    private string _sectionColorOverrides = string.Empty;

    [ObservableProperty]
    private string _ccliLicenceNumber = string.Empty;

    [ObservableProperty]
    private string _defaultTransition = "cut";

    [ObservableProperty]
    private int _transitionMilliseconds = 400;

    [ObservableProperty]
    private string _logoImagePath = string.Empty;

    /// <summary>Lyric lines at a time on the audience output: null = as the theme, 0 = the whole section.</summary>
    [ObservableProperty]
    private int? _songLinesAudience;

    /// <summary>Lyric lines at a time on the stream output: null = as the theme, 0 = the whole section.</summary>
    [ObservableProperty]
    private int? _songLinesStream;

    /// <summary>Lyric lines at a time on the stage output: null = as the theme, 0 = the whole section.</summary>
    [ObservableProperty]
    private int? _songLinesStage;

    /// <summary>Where the audience output goes.</summary>
    public RoutePreferences Audience { get; } = new(OutputProfile.Audience, AppSettings.Audience, "PfC Audience");

    /// <summary>Where the stream output goes.</summary>
    public RoutePreferences Stream { get; } = new(OutputProfile.Stream, AppSettings.Stream, "PfC Stream");

    /// <summary>Where the stage output goes.</summary>
    public RoutePreferences Stage { get; } = new(OutputProfile.Stage, AppSettings.Stage, "PfC Stage");

    /// <summary>The three outputs, in their fixed order.</summary>
    public IReadOnlyList<RoutePreferences> Routes => [Audience, Stream, Stage];

    /// <summary>The preferences of one output.</summary>
    public RoutePreferences Of(OutputProfile output) => output switch
    {
        OutputProfile.Stream => Stream,
        OutputProfile.Stage => Stage,
        _ => Audience,
    };

    /// <summary>
    /// The other output that is switched on and uses the same monitor as <paramref name="output"/>, or null. A monitor shows
    /// one output: the engine refuses a second window, and the operator interface says so before it comes to that.
    /// </summary>
    public OutputProfile? MonitorInUseBy(OutputProfile output, IReadOnlyList<MonitorInfo> monitors)
    {
        RoutePreferences mine = Of(output);
        string place = mine.MonitorPlace(monitors);
        return place.Length == 0 ? null : Routes.FirstOrDefault(r => r != mine && r.ScreenEnabled && r.MonitorPlace(monitors) == place)?.Output;
    }

    /// <summary>True when two outputs that are both switched on use the same monitor.</summary>
    public bool HasMonitorConflict(IReadOnlyList<MonitorInfo> monitors) => Routes.Any(r => r.ScreenEnabled && MonitorInUseBy(r.Output, monitors) is not null);

    /// <summary>Raised when a preference of an output changed, with the name of the property.</summary>
    public event Action<RoutePreferences, string>? RouteChanged;

    /// <summary>True when AI tools on this computer may connect. Off until the operator switches it on.</summary>
    [ObservableProperty]
    private bool _aiEnabled;

    /// <summary>True when AI tools may also change what is on the screens. A choice of its own, off by default.</summary>
    [ObservableProperty]
    private bool _aiLiveControl;

    /// <summary>Tile width of the former size S.</summary>
    public const int TileWidthSmall = 150;

    /// <summary>Tile width of the former size M (the default).</summary>
    public const int TileWidthMedium = 210;

    /// <summary>Tile width of the former size L.</summary>
    public const int TileWidthLarge = 300;

    /// <summary>Smallest tile width.</summary>
    public const int MinTileWidth = 110;

    /// <summary>Largest tile width.</summary>
    public const int MaxTileWidth = 480;

    /// <summary>Default width of the source panel.</summary>
    public const int DefaultSourcePanelWidth = 290;

    /// <summary>Default width of the Live column.</summary>
    public const int DefaultLiveColumnWidth = 336;

    /// <summary>Smallest width of a side panel.</summary>
    public const int MinPanelWidth = 220;

    /// <summary>Largest width of a side panel.</summary>
    public const int MaxPanelWidth = 640;

    /// <summary>
    /// The slide size as S, M or L: the nearest of the three former sizes. Setting it sets <see cref="TileWidth"/>;
    /// it exists for the S/M/L buttons and the Settings screen of version 0.1.
    /// </summary>
    public string GridSize
    {
        get => TileWidth < (TileWidthSmall + TileWidthMedium) / 2 ? "S" : TileWidth < (TileWidthMedium + TileWidthLarge) / 2 ? "M" : "L";
        set => TileWidth = WidthOfSize(value);
    }

    private static int WidthOfSize(string? size) => size switch { "S" => TileWidthSmall, "L" => TileWidthLarge, _ => TileWidthMedium };

    private static int Number(string text, int fallback, int min, int max) =>
        int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, min, max) : fallback;

    /// <summary>Creates the preferences for a library; call <see cref="LoadAsync"/> next.</summary>
    public UiPreferences(LibraryDatabase db, Action<Exception>? onError = null)
    {
        _db = db;
        _onError = onError;
        foreach (RoutePreferences route in Routes)
        {
            route.PropertyChanged += OnRouteChanged;
        }
    }

    private void OnRouteChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var route = (RoutePreferences)sender!;
        if (!_loading && route.Entry(e.PropertyName) is { } entry)
        {
            Queue(entry.Key, entry.Value);
        }

        if (e.PropertyName is { } name)
        {
            RouteChanged?.Invoke(route, name);
        }
    }

    /// <summary>How the text of a song is divided over the outputs.</summary>
    public SongLines SongLines => new(SongLinesAudience, SongLinesStream, SongLinesStage);

    /// <summary>The output part of the preferences, as the host wants it.</summary>
    public OutputSettings ToOutputSettings() => new()
    {
        Audience = Audience.ToSettings(),
        Stream = Stream.ToSettings(),
        Stage = Stage.ToSettings(),
        DefaultTransition = DefaultTransition,
        TransitionMilliseconds = TransitionMilliseconds,
        LogoImagePath = string.IsNullOrWhiteSpace(LogoImagePath) ? null : LogoImagePath,
    };

    /// <summary>Reads the stored values.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyDictionary<string, string> all = await _db.Settings.GetAllAsync(cancellationToken).ConfigureAwait(false);
        string Get(string key, string fallback) => all.TryGetValue(key, out string? v) ? v : fallback;
        _loading = true;
        try
        {
            Language = Get(SettingNames.Language, string.Empty) is { Length: > 0 } own ? UiLanguages.Normalize(own) : string.Empty;
            PreferredLanguage = UiLanguages.Normalize(Get(SyncSettingKeys.Language, UiLanguages.Default));
            PreviewMode = Get(SettingNames.PreviewMode, "0") == "1";
            StopAtEndOfItem = Get(SettingNames.StopAtEnd, "0") == "1";
            // The tile width took over from the sizes S, M and L of version 0.1: without a stored width the old size decides.
            TileWidth = Number(Get(SettingNames.TileWidth, string.Empty), WidthOfSize(Get(SettingNames.GridSize, "M")), MinTileWidth, MaxTileWidth);
            SlideView = SlideViews.Normalize(Get(SettingNames.SlideView, SlideViews.Grid));
            ArrangementBarVisible = Get(SettingNames.ArrangementBar, "1") != "0";
            SourcePanelVisible = Get(SettingNames.SourcePanel, "1") != "0";
            LiveColumnVisible = Get(SettingNames.LiveColumn, "1") != "0";
            SourcePanelWidth = Number(Get(SettingNames.SourcePanelWidth, string.Empty), DefaultSourcePanelWidth, MinPanelWidth, MaxPanelWidth);
            LiveColumnWidth = Number(Get(SettingNames.LiveColumnWidth, string.Empty), DefaultLiveColumnWidth, MinPanelWidth, MaxPanelWidth);
            SectionColorOverrides = Get(SettingNames.SectionColors, string.Empty);
            CcliLicenceNumber = Get(SettingKeys.CcliLicenceNumber, string.Empty);
            DefaultTransition = Get(SettingNames.Transition, "cut") == "fade" ? "fade" : "cut";
            TransitionMilliseconds = int.TryParse(Get(SettingNames.TransitionMs, "400"), out int ms) ? Math.Clamp(ms, 50, 5000) : 400;
            LogoImagePath = Get(SettingNames.LogoPath, string.Empty);
            SongLinesAudience = Pfc.Domain.SongLines.Parse(Get(SettingKeys.SongLinesAudience, string.Empty));
            SongLinesStream = Pfc.Domain.SongLines.Parse(Get(SettingKeys.SongLinesStream, string.Empty));
            SongLinesStage = Pfc.Domain.SongLines.Parse(Get(SettingKeys.SongLinesStage, string.Empty));
            foreach (RoutePreferences route in Routes)
            {
                route.Load(Get);
            }

            AiLiveControl = Get(SettingNames.AiLiveControl, "0") == "1";
            AiEnabled = Get(SettingNames.AiEnabled, "0") == "1";
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Waits until all queued writes are done.</summary>
    public Task FlushAsync()
    {
        lock (_gate)
        {
            return _chain;
        }
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading || e.PropertyName is null)
        {
            return;
        }

        (string Key, string Value)? entry = e.PropertyName switch
        {
            nameof(Language) => (SettingNames.Language, Language),
            nameof(PreviewMode) => (SettingNames.PreviewMode, PreviewMode ? "1" : "0"),
            nameof(StopAtEndOfItem) => (SettingNames.StopAtEnd, StopAtEndOfItem ? "1" : "0"),
            nameof(TileWidth) => (SettingNames.TileWidth, Invariant(TileWidth)),
            nameof(SlideView) => (SettingNames.SlideView, SlideViews.Normalize(SlideView)),
            nameof(ArrangementBarVisible) => (SettingNames.ArrangementBar, ArrangementBarVisible ? "1" : "0"),
            nameof(SourcePanelVisible) => (SettingNames.SourcePanel, SourcePanelVisible ? "1" : "0"),
            nameof(LiveColumnVisible) => (SettingNames.LiveColumn, LiveColumnVisible ? "1" : "0"),
            nameof(SourcePanelWidth) => (SettingNames.SourcePanelWidth, Invariant(SourcePanelWidth)),
            nameof(LiveColumnWidth) => (SettingNames.LiveColumnWidth, Invariant(LiveColumnWidth)),
            nameof(SectionColorOverrides) => (SettingNames.SectionColors, SectionColorOverrides),
            nameof(CcliLicenceNumber) => (SettingKeys.CcliLicenceNumber, CcliLicenceNumber.Trim()),
            nameof(DefaultTransition) => (SettingNames.Transition, DefaultTransition),
            nameof(TransitionMilliseconds) => (SettingNames.TransitionMs, TransitionMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            nameof(LogoImagePath) => (SettingNames.LogoPath, LogoImagePath),
            nameof(SongLinesAudience) => (SettingKeys.SongLinesAudience, Pfc.Domain.SongLines.Format(SongLinesAudience)),
            nameof(SongLinesStream) => (SettingKeys.SongLinesStream, Pfc.Domain.SongLines.Format(SongLinesStream)),
            nameof(SongLinesStage) => (SettingKeys.SongLinesStage, Pfc.Domain.SongLines.Format(SongLinesStage)),
            nameof(AiEnabled) => (SettingNames.AiEnabled, AiEnabled ? "1" : "0"),
            nameof(AiLiveControl) => (SettingNames.AiLiveControl, AiLiveControl ? "1" : "0"),
            _ => null,
        };

        if (entry is { } kv)
        {
            Queue(kv.Key, kv.Value);
        }
    }

    private static string Invariant(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void Queue(string key, string value)
    {
        lock (_gate)
        {
            _chain = _chain.ContinueWith(
                async _ =>
                {
                    try
                    {
                        if (value.Length == 0 && (key is SettingNames.LogoPath or SettingNames.SectionColors or SettingKeys.CcliLicenceNumber
                            or SettingKeys.SongLinesAudience or SettingKeys.SongLinesStream or SettingKeys.SongLinesStage || Routes.Any(r => r.IsMonitorKey(key))))
                        {
                            await _db.Settings.DeleteAsync(key).ConfigureAwait(false);
                        }
                        else
                        {
                            await _db.Settings.SetAsync(key, value).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
                    {
                        _onError?.Invoke(ex);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();
        }
    }
}

/// <summary>
/// The operator's preferences for one output: a window on a local screen, an NDI source, both or neither. The keys and the
/// writing are those of <see cref="UiPreferences"/>.
/// </summary>
public sealed partial class RoutePreferences : ObservableObject
{
    private readonly OutputRouteKeys _keys;
    private readonly string _defaultNdiName;

    /// <summary>Whether the window is asked for.</summary>
    [ObservableProperty]
    private bool _screenEnabled;

    [ObservableProperty]
    private string _monitorId = string.Empty;

    /// <summary>The chosen monitor's rectangle (<c>x,y,width,height</c>); empty until the operator chose a monitor.</summary>
    [ObservableProperty]
    private string _monitorRect = string.Empty;

    /// <summary>The system's name of the chosen monitor (empty for a choice stored before names were kept).</summary>
    [ObservableProperty]
    private string _monitorName = string.Empty;

    /// <summary>The set of monitors that was connected when the monitor was chosen (empty for an older choice).</summary>
    [ObservableProperty]
    private string _monitorLayout = string.Empty;

    /// <summary>Whether the output is sent over NDI.</summary>
    [ObservableProperty]
    private bool _ndiEnabled = true;

    [ObservableProperty]
    private string _ndiName;

    internal RoutePreferences(OutputProfile output, OutputRouteKeys keys, string ndiName)
    {
        Output = output;
        _keys = keys;
        _defaultNdiName = ndiName;
        _ndiName = ndiName;
    }

    /// <summary>Which output this is.</summary>
    public OutputProfile Output { get; }

    /// <summary>The chosen monitor, when it is connected; never a guess (<see cref="MonitorInfo.Chosen"/>).</summary>
    public MonitorInfo? ChosenMonitor(IEnumerable<MonitorInfo> monitors) => MonitorInfo.Chosen(monitors, MonitorRect, MonitorId, MonitorName, MonitorLayout);

    /// <summary>
    /// The place of the chosen monitor, connected or not; empty when none was chosen. Two outputs with the same place would
    /// cover each other.
    /// </summary>
    public string MonitorPlace(IEnumerable<MonitorInfo> monitors) => ChosenMonitor(monitors)?.Rect ?? MonitorRect;

    /// <summary>These preferences as the host wants them.</summary>
    public OutputRouteSettings ToSettings()
    {
        static string? Null(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
        return new OutputRouteSettings(NdiName, NdiEnabled, ScreenEnabled, Null(MonitorId), Null(MonitorRect), Null(MonitorName), Null(MonitorLayout));
    }

    internal void Load(Func<string, string, string> get)
    {
        // Off until the operator chose a monitor: a window on the wrong screen cannot be dealt with during a service.
        ScreenEnabled = get(_keys.ScreenEnabled, "0") == "1";
        MonitorId = get(_keys.Monitor, string.Empty);
        MonitorRect = get(_keys.MonitorRect, string.Empty);
        MonitorName = get(_keys.MonitorName, string.Empty);
        MonitorLayout = get(_keys.MonitorLayout, string.Empty);
        // On without a stored value: the NDI sources had no switch before.
        NdiEnabled = get(_keys.NdiEnabled, "1") != "0";
        NdiName = get(_keys.NdiName, _defaultNdiName);
    }

    internal bool IsMonitorKey(string key) => key == _keys.Monitor || key == _keys.MonitorRect || key == _keys.MonitorName || key == _keys.MonitorLayout;

    internal (string Key, string Value)? Entry(string? property) => property switch
    {
        nameof(ScreenEnabled) => (_keys.ScreenEnabled, ScreenEnabled ? "1" : "0"),
        nameof(MonitorId) => (_keys.Monitor, MonitorId),
        nameof(MonitorRect) => (_keys.MonitorRect, MonitorRect),
        nameof(MonitorName) => (_keys.MonitorName, MonitorName),
        nameof(MonitorLayout) => (_keys.MonitorLayout, MonitorLayout),
        nameof(NdiEnabled) => (_keys.NdiEnabled, NdiEnabled ? "1" : "0"),
        nameof(NdiName) => (_keys.NdiName, NdiName),
        _ => null,
    };
}

/// <summary>The ways to show the slides of an item (stored values of <see cref="UiPreferences.SlideView"/>).</summary>
public static class SlideViews
{
    /// <summary>Tiles in a grid (the default).</summary>
    public const string Grid = "grid";

    /// <summary>Text only.</summary>
    public const string Text = "text";

    /// <summary>A list: a small slide with the full text beside it.</summary>
    public const string List = "list";

    /// <summary>A stored value as one of the three views; anything else is the grid.</summary>
    public static string Normalize(string? value) => value is Text or List ? value : Grid;
}
