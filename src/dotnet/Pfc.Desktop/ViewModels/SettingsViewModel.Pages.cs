// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Controls;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;

namespace Pfc.Desktop.ViewModels;

/// <summary>
/// What the settings window knows about one page: its name, its icon and the strings that the search looks through.
/// <para>
/// A new page (for example for a link with a central server) needs four things: a value in <see cref="SettingsPage"/>, a line
/// in <see cref="SettingsIndex.Pages"/>, a view in <c>Views/Settings</c> that <c>SettingsView.axaml</c> shows for that value, and
/// its strings in <c>Resources/Areas/Settings*.resx</c>. <c>SettingsTests</c> checks that the index and the views agree.
/// </para>
/// </summary>
/// <param name="Page">The page.</param>
/// <param name="TitleKey">String key of the name in the side list.</param>
/// <param name="IconKey">Resource key of the icon.</param>
/// <param name="ViewFile">The view of the page, relative to the project folder (the tests read its rows).</param>
/// <param name="RowKeys">String keys of the rows of the page: the search finds them and names them as hits.</param>
/// <param name="ExtraKeys">String keys that the search also looks through (explanations, group names, key words).</param>
public sealed record SettingsPageInfo(SettingsPage Page, string TitleKey, string IconKey, string ViewFile, IReadOnlyList<string> RowKeys, IReadOnlyList<string> ExtraKeys);

/// <summary>The pages of the settings window, in the order of the side list, with what the search finds on each.</summary>
public static class SettingsIndex
{
    /// <summary>All pages.</summary>
    public static IReadOnlyList<SettingsPageInfo> Pages { get; } =
    [
        new(SettingsPage.General, "Settings.Page.General", "IconSettings", "Views/Settings/GeneralPage.axaml",
            ["Settings.Language", "Settings.PreviewMode", "Settings.Row.StopAtEnd"],
            ["Settings.Row.LanguageHelp", "Settings.PreviewModeHelp", "Settings.Row.StopAtEndHelp", "Settings.Keywords.General"]),
        new(SettingsPage.Slides, "Settings.Page.Slides", "IconShow", "Views/Settings/SlidesPage.axaml",
            ["Settings.Transition", "Settings.Row.TransitionMs", "Settings.GridSize", "Settings.LogoImage", "Settings.Row.SectionColors"],
            ["Settings.Row.TransitionHelp", "Settings.Row.TransitionMsHelp", "Settings.Row.GridSizeHelp", "Settings.Row.SectionColorsHelp",
             "Section.Verse", "Section.Chorus", "Section.Bridge", "Section.PreChorus", "Settings.Row.SectionIntroEnding", "Section.Other", "Settings.Keywords.Slides"]),
        new(SettingsPage.Outputs, "Screen.Outputs", "IconOutputs", "Views/OutputsView.axaml",
            ["Outputs.AudienceEnabled", "Outputs.Monitor", "Outputs.ConfirmMonitor", "Settings.Row.SongLinesAudience", "Settings.Row.SongLinesStream", "Settings.Row.SongLinesStage", "Settings.Row.NdiAudience", "Settings.Row.NdiStream", "Settings.Row.NdiStage", "Outputs.RestartEngine"],
            ["Settings.SongLines.Help", "Outputs.List", "Outputs.NdiNames", "Outputs.State", "Settings.Row.AudienceHelp", "Settings.Row.NdiNameHelp", "Outputs.RestartEngineHint", "Outputs.Apply", "Settings.Keywords.Outputs"]),
        new(SettingsPage.Phones, "Settings.Page.Phones", "IconPhone", "Views/RemoteView.axaml",
            ["Remote.Pair"],
            ["Remote.PairHelp", "Remote.Code", "Remote.Role", "Remote.Revoke", "Remote.Paired", "Remote.ConnectedNow", "Screen.Remote", "Settings.Keywords.Phones"]),
        new(SettingsPage.Import, "Settings.Page.Import", "IconImport", "Views/Settings/ImportPage.axaml",
            ["Settings.LegacyFolder", "Settings.Row.ImportServices", "Settings.Row.ImportLegacy", "Settings.Row.SongSelect", "Settings.BibleFile", "Settings.Row.BibleDetails", "Settings.Row.ImportBible"],
            ["Settings.Group.ImportLegacy", "Settings.ImportSongsHelp", "Settings.Row.ImportServicesHelp", "Settings.Row.SongSelectHelp", "Settings.Group.ImportBible", "Settings.ImportBibleHelp", "Settings.Keywords.Import"]),
        new(SettingsPage.Central, "Settings.Page.Central", "IconCentral", "Views/Settings/CentralPage.axaml",
            ["Settings.Row.CentralServer", "Settings.Row.CentralSyncOnStart", "Settings.Row.CentralPushChanges", "Settings.Row.CentralSync"],
            ["Central.Help", "Settings.Row.CentralSyncOnStartHelp", "Settings.Row.CentralPushChangesHelp", "Central.SyncNow", "Central.Disconnect", "Settings.Keywords.Central"]),
        new(SettingsPage.AiTools, "Settings.Page.Ai", "IconAi", "Views/Settings/AiPage.axaml",
            ["Settings.Row.AiEnabled", "Settings.Row.AiLive", "Settings.Row.AiClaude", "Settings.Row.AiClaudeCode", "Settings.Row.AiOther"],
            ["Settings.Row.AiEnabledHelp", "Settings.Row.AiLiveHelp", "Settings.Row.AiClaudeHelp", "Settings.Keywords.Ai"]),
        new(SettingsPage.Ccli, "Settings.Page.Ccli", "IconLicence", "Views/Settings/CcliPage.axaml",
            ["Settings.CcliLicence", "Settings.Row.ReportPeriod", "Settings.Row.ReportExport"],
            ["Settings.CcliHelp", "Settings.Group.UsageReport", "Settings.Row.ReportExportHelp", "Settings.Keywords.Ccli"]),
        new(SettingsPage.Logs, "Settings.Page.Logs", "IconText", "Views/Settings/LogsPage.axaml",
            ["Settings.Row.LogFolder"],
            ["Settings.LogsHelp", "Settings.OpenLogFolder", "Settings.Keywords.Logs"]),
    ];

    /// <summary>The index entry of a page.</summary>
    public static SettingsPageInfo Of(SettingsPage page) => Pages.First(p => p.Page == page);

    /// <summary>
    /// The rows of <paramref name="info"/> that match <paramref name="query"/>, by their names in the active language; an empty
    /// list with <paramref name="found"/> true when only the page name, an explanation or a key word matches. The search looks
    /// through every language of the application, without regard to case or accents: "taal" finds the language also while
    /// the window is in English.
    /// </summary>
    public static IReadOnlyList<string> Search(SettingsPageInfo info, string query, out bool found)
    {
        ArgumentNullException.ThrowIfNull(info);
        string text = (query ?? string.Empty).Trim();
        var rows = new List<string>();
        foreach (string key in info.RowKeys)
        {
            if (Matches(key, text))
            {
                rows.Add(Loc.Get(key));
            }
        }

        found = rows.Count > 0 || Matches(info.TitleKey, text) || info.ExtraKeys.Any(k => Matches(k, text));
        return rows;
    }

    /// <summary>True when the name of the page or of one of its rows matches: such a page goes before one where only an explanation matches.</summary>
    public static bool IsDirectHit(SettingsPageInfo info, string query)
    {
        ArgumentNullException.ThrowIfNull(info);
        string text = (query ?? string.Empty).Trim();
        return Matches(info.TitleKey, text) || info.RowKeys.Any(k => Matches(k, text));
    }

    private static bool Matches(string key, string text) => UiLanguages.All.Any(l => StartsAWord(Loc.Get(key, l.Code), text));

    // The typed text must be the start of a word: "ndi" finds NDI and not "ending".
    private static bool StartsAWord(string value, string text)
    {
        CompareInfo compare = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        for (int at = compare.IndexOf(value, text, Loose); at >= 0 && text.Length > 0; at = at + 1 < value.Length ? compare.IndexOf(value, text, at + 1, Loose) : -1)
        {
            if (at == 0 || !char.IsLetterOrDigit(value[at - 1]))
            {
                return true;
            }
        }

        return text.Length == 0;
    }
}

/// <summary>A page in the side list of the settings window.</summary>
public sealed partial class SettingsPageViewModel : ObservableObject
{
    private readonly Action<SettingsPage> _select;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHits))]
    private string _hits = string.Empty;

    /// <summary>Creates the entry.</summary>
    public SettingsPageViewModel(SettingsPageInfo info, Action<SettingsPage> select)
    {
        Info = info;
        _select = select;
    }

    /// <summary>The index entry.</summary>
    public SettingsPageInfo Info { get; }

    /// <summary>The page.</summary>
    public SettingsPage Page => Info.Page;

    /// <summary>The name.</summary>
    public string Title => Loc.Get(Info.TitleKey);

    /// <summary>The icon (null without a running application).</summary>
    public Geometry? Icon => Tokens.Resource(Info.IconKey) as Geometry;

    /// <summary>True while a search names rows of this page.</summary>
    public bool HasHits => Hits.Length > 0;

    /// <summary>Opens the page.</summary>
    [RelayCommand]
    private void Select() => _select(Page);
}

/// <summary>One section colour on the Slides page: the colour of the bar below a slide for one kind of section.</summary>
public sealed partial class SectionColorRowViewModel : ObservableObject
{
    // White text must stay readable on the bar (4.5 : 1, as for the design's own section colours).
    private const double MinContrastWithWhite = 4.5;
    private readonly UiPreferences _prefs;
    private bool _updating;

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private string _problem = string.Empty;

    /// <summary>Creates the row.</summary>
    public SectionColorRowViewModel(UiPreferences prefs, SectionColorKind kind)
    {
        _prefs = prefs;
        Kind = kind;
        Refresh();
    }

    /// <summary>The colour group.</summary>
    public SectionColorKind Kind { get; }

    /// <summary>The name of the group.</summary>
    public string Name => Loc.Get(Kind switch
    {
        SectionColorKind.Verse => "Section.Verse",
        SectionColorKind.Chorus => "Section.Chorus",
        SectionColorKind.Bridge => "Section.Bridge",
        SectionColorKind.PreChorus => "Section.PreChorus",
        SectionColorKind.IntroEnding => "Settings.Row.SectionIntroEnding",
        _ => "Section.Other",
    });

    /// <summary>Name for screen readers of the input ("Chorus: colour code").</summary>
    public string InputName => Loc.Format("Settings.Row.ColorCodeOf", Name);

    /// <summary>The operator's own colour, or null while the colour of the design applies.</summary>
    public string? Override => SectionColors.OverrideOf(_prefs.SectionColorOverrides, Kind);

    /// <summary>True when the operator chose a colour of their own.</summary>
    public bool IsCustom => Override is not null;

    /// <summary>The colour in use as <c>#RRGGBB</c> (the swatch shows it).</summary>
    public string Effective => Override ?? DefaultText;

    /// <summary>The colour of the design as <c>#RRGGBB</c>.</summary>
    public string DefaultText
    {
        get
        {
            Color c = Tokens.Color(SectionColors.TokenOf(Kind));
            return string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
        }
    }

    /// <summary>True when "Default" has something to undo: a colour of the operator's own, or a text that is not a colour.</summary>
    public bool CanReset => IsCustom || HasProblem;

    /// <summary>Name for screen readers of the button ("Chorus: default colour").</summary>
    public string ResetName => Loc.Format("Settings.Row.ColorResetOf", Name);

    /// <summary>True when there is something to say about the typed colour.</summary>
    public bool HasProblem => Problem.Length > 0;

    partial void OnProblemChanged(string value)
    {
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(CanReset));
    }

    partial void OnTextChanged(string value)
    {
        if (_updating)
        {
            return;
        }

        string typed = value.Trim();
        if (typed.Length == 0 || string.Equals(typed, DefaultText, StringComparison.OrdinalIgnoreCase))
        {
            Store(null);
            Problem = string.Empty;
            return;
        }

        // Only a complete #RRGGBB counts; while the operator is still typing nothing is stored.
        string stored = SectionColors.WithOverride(string.Empty, Kind, typed);
        if (stored.Length == 0)
        {
            Problem = Loc.Get("Settings.Row.ColorInvalid");
            return;
        }

        Store(typed);
        Problem = ContrastWithWhite(Effective) < MinContrastWithWhite ? Loc.Get("Settings.Row.ColorTooLight") : string.Empty;
    }

    /// <summary>Back to the colour of the design.</summary>
    [RelayCommand]
    private void Reset()
    {
        Store(null);
        Refresh();
    }

    /// <summary>Reads the preferences again.</summary>
    public void Refresh()
    {
        _updating = true;
        try
        {
            Text = Effective;
            Problem = string.Empty;
        }
        finally
        {
            _updating = false;
        }

        Notify();
    }

    private void Store(string? colour)
    {
        _prefs.SectionColorOverrides = SectionColors.WithOverride(_prefs.SectionColorOverrides, Kind, colour);
        Notify();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(Override));
        OnPropertyChanged(nameof(IsCustom));
        OnPropertyChanged(nameof(CanReset));
        OnPropertyChanged(nameof(Effective));
    }

    /// <summary>The WCAG contrast of white text on a colour written as <c>#RRGGBB</c> (1 when it is not a colour).</summary>
    internal static double ContrastWithWhite(string colour)
    {
        if (colour.Length != 7 || colour[0] != '#' || !int.TryParse(colour.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
        {
            return 1;
        }

        static double Channel(int v)
        {
            double c = v / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        double luminance = (0.2126 * Channel((rgb >> 16) & 0xFF)) + (0.7152 * Channel((rgb >> 8) & 0xFF)) + (0.0722 * Channel(rgb & 0xFF));
        return 1.05 / (luminance + 0.05);
    }
}

/// <summary>The pages, the search and the section colours of the settings window.</summary>
public sealed partial class SettingsViewModel
{
    private OutputsViewModel? _outputs;
    private RemoteViewModel? _phones;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentTitle))]
    private SettingsPage _currentPage = SettingsPage.General;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _searchMessage = string.Empty;

    /// <summary>Every page, in the order of the side list.</summary>
    public IReadOnlyList<SettingsPageViewModel> AllPages { get; private set; } = [];

    /// <summary>The pages in the side list: all of them, or the ones the search found.</summary>
    public ObservableCollection<SettingsPageViewModel> Pages { get; } = [];

    /// <summary>The name of the open page.</summary>
    public string CurrentTitle => Loc.Get(SettingsIndex.Of(CurrentPage).TitleKey);

    /// <summary>The section colours of the Slides page.</summary>
    public IReadOnlyList<SectionColorRowViewModel> SectionColorRows { get; private set; } = [];

    /// <summary>The Outputs page when it was already made, so that reading its state does not make it before the host is ready.</summary>
    public OutputsViewModel? OutputsIfMade => _outputs;

    /// <summary>The Outputs page.</summary>
    public OutputsViewModel Outputs => _outputs ??= new OutputsViewModel(_main.Host.Outputs, Prefs, _picker, _main.Ui, _main.ReportError);

    /// <summary>The Phones page. The list of devices is read when the window first asks for it.</summary>
    public RemoteViewModel Phones
    {
        get
        {
            if (_phones is null)
            {
                _phones = new RemoteViewModel(_main.Host.Remote, _main.Time, _main.Ui, _main.ReportError);
                _ = _phones.RefreshAsync();
            }

            return _phones;
        }
    }

    private void CreatePages()
    {
        AllPages = [.. SettingsIndex.Pages.Select(p => new SettingsPageViewModel(p, page => CurrentPage = page))];
        SectionColorRows = [.. SectionColors.Kinds.Select(k => new SectionColorRowViewModel(Prefs, k))];
        ApplySearch();
        MarkSelected();
    }

    /// <summary>Opens a page; a search that was left in the field is cleared, so that the page is in the list.</summary>
    public void Open(SettingsPage page)
    {
        if (!IsOpen)
        {
            ReadPreferences();
            ReportTo = DateTime.Today;
        }

        SearchText = string.Empty;
        CurrentPage = page;
    }

    partial void OnCurrentPageChanged(SettingsPage value) => MarkSelected();

    partial void OnSearchTextChanged(string value) => ApplySearch();

    private void MarkSelected()
    {
        foreach (SettingsPageViewModel page in AllPages)
        {
            page.IsSelected = page.Page == CurrentPage;
        }
    }

    private void ApplySearch()
    {
        string query = SearchText.Trim();
        var found = new List<SettingsPageViewModel>();
        foreach (SettingsPageViewModel page in AllPages)
        {
            if (query.Length == 0)
            {
                page.Hits = string.Empty;
                found.Add(page);
                continue;
            }

            IReadOnlyList<string> rows = SettingsIndex.Search(page.Info, query, out bool match);
            page.Hits = string.Join(" · ", rows);
            if (match)
            {
                found.Add(page);
            }
        }

        if (query.Length > 0)
        {
            found = [.. found.OrderByDescending(p => SettingsIndex.IsDirectHit(p.Info, query))];
        }

        if (!Pages.SequenceEqual(found))
        {
            Pages.Clear();
            foreach (SettingsPageViewModel page in found)
            {
                Pages.Add(page);
            }
        }

        SearchMessage = found.Count == 0 ? Loc.Format("Settings.SearchNone", query) : string.Empty;

        // A search leads to the page: the first one found opens, unless the open page itself has a row (or the name) that matches.
        if (query.Length > 0 && found.Count > 0 && !found.Any(p => p.Page == CurrentPage && SettingsIndex.IsDirectHit(p.Info, query)))
        {
            CurrentPage = found[0].Page;
        }
    }

    /// <summary>Clears the search field.</summary>
    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    /// <summary>Updates the countdown of a pairing code (the view calls it once a second while the window is open).</summary>
    public void Tick() => _phones?.Tick();

    /// <summary>Ends the pages that listen to the host. Called once, when the application closes.</summary>
    internal void Shutdown()
    {
        _outputs?.Dispose();
        _phones?.Dispose();
    }
}
