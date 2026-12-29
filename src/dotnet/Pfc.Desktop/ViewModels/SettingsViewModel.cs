// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Import;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>
/// The settings window: one window with a side list of pages (<see cref="SettingsPage"/>), a search field and the pages
/// General, Slides, Outputs, Phones, Import, CCLI and Logs. This file holds the settings themselves, the imports and the
/// CCLI report; <c>SettingsViewModel.Pages.cs</c> holds the pages, the search and the section colours.
/// <para>
/// The main view model keeps one instance for as long as the application runs (<see cref="MainViewModel.Settings"/>), so an
/// import goes on when the window is closed and its result is still there when the window opens again. That is why this
/// class is not disposable: the window that shows it must not end it. <see cref="Shutdown"/> ends it.
/// </para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The window that shows a disposable view model disposes it on close; this one outlives its window and is ended by Shutdown.")]
public sealed partial class SettingsViewModel : ObservableObject, IScreenViewModel
{
    private readonly MainViewModel _main;
    private readonly IFilePicker _picker;

    [ObservableProperty]
    private Choice<string> _language;

    [ObservableProperty]
    private Choice<string> _transition;

    [ObservableProperty]
    private Choice<string> _gridSize;

    [ObservableProperty]
    private decimal _transitionMs;

    [ObservableProperty]
    private string _legacyFolder = string.Empty;

    [ObservableProperty]
    private bool _importSchedules;

    [ObservableProperty]
    private bool _importBusy;

    [ObservableProperty]
    private string _importSummary = string.Empty;

    [ObservableProperty]
    private string _bibleFile = string.Empty;

    [ObservableProperty]
    private string _bibleId = string.Empty;

    [ObservableProperty]
    private string _bibleName = string.Empty;

    [ObservableProperty]
    private string _bibleLanguage = Loc.Language;

    [ObservableProperty]
    private string _bibleStatus = string.Empty;

    [ObservableProperty]
    private DateTime? _reportFrom = DateTime.Today.AddYears(-1);

    [ObservableProperty]
    private DateTime? _reportTo = DateTime.Today;

    [ObservableProperty]
    private string _reportStatus = string.Empty;

    [ObservableProperty]
    private string _logStatus = string.Empty;

    /// <summary>Creates the screen.</summary>
    public SettingsViewModel(MainViewModel main, IFilePicker picker)
    {
        _main = main;
        _picker = picker;
        Prefs = main.Prefs;
        _language = LanguageOptions.First(o => o.Value == Prefs.Language);
        _transition = TransitionOptions.First(o => o.Value == Prefs.DefaultTransition);
        _gridSize = GridSizeOptions.First(o => o.Value == Prefs.GridSize);
        _transitionMs = Prefs.TransitionMilliseconds;
        CreatePages();
        Central.PropertyChanged += OnCentralChanged;

        // The sync at the start may have been here before this view model.
        if (Central.PreferredLanguage is not null)
        {
            Prefs.PreferredLanguage = UiLanguages.Normalize(Central.PreferredLanguage);
        }
    }

    /// <summary>
    /// Never raised: the window closes with Esc or its own button. Nothing is kept of a subscription, so that a window that
    /// was closed is not held by this view model, which lives on.
    /// </summary>
    public event Action? CloseRequested
    {
        add { }
        remove { }
    }

    /// <summary>
    /// True while the settings window shows this view model (set by the view). An import that ends while it is false
    /// reports its result in the main window.
    /// </summary>
    public bool IsOpen { get; set; }

    /// <summary>The preferences (changes are saved immediately).</summary>
    public UiPreferences Prefs { get; }

    /// <summary>The "Central library" page.</summary>
    public CentralSyncViewModel Central => _main.CentralSync;

    /// <summary>The AI tools page.</summary>
    public AiToolsViewModel Ai => _main.AiTools;

    /// <summary>Languages.</summary>
    public IReadOnlyList<Choice<string>> LanguageOptions { get; } = Options.Languages();

    /// <summary>Transitions.</summary>
    public IReadOnlyList<Choice<string>> TransitionOptions { get; } = Options.Transitions();

    /// <summary>Grid sizes.</summary>
    public IReadOnlyList<Choice<string>> GridSizeOptions { get; } = Options.GridSizes();

    /// <summary>True when the chosen language differs from the running one.</summary>
    public bool NeedsRestart => Prefs.EffectiveLanguage != Loc.Language;

    // A sync brought another preferred language of the church, or the server is forgotten.
    private void OnCentralChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CentralSyncViewModel.PreferredLanguage))
        {
            Prefs.PreferredLanguage = UiLanguages.Normalize(Central.PreferredLanguage);
            OnPropertyChanged(nameof(NeedsRestart));
        }
    }

    partial void OnLanguageChanged(Choice<string> value)
    {
        if (_reading)
        {
            return;
        }

        Prefs.Language = value.Value;
        OnPropertyChanged(nameof(NeedsRestart));
    }

    partial void OnTransitionChanged(Choice<string> value)
    {
        if (_reading)
        {
            return;
        }

        Prefs.DefaultTransition = value.Value;
        ApplySlideSettings();
    }

    partial void OnTransitionMsChanged(decimal value)
    {
        if (_reading)
        {
            return;
        }

        Prefs.TransitionMilliseconds = (int)Math.Clamp(value, 50, 5000);
        ApplySlideSettings();
    }

    /// <summary>Waits until the settings that apply at once (transition, logo) reached the host.</summary>
    public Task SlideSettingsAppliedAsync() => Outputs.HostWorkDoneAsync();

    /// <summary>
    /// Hands the transition and the logo to the host at once. Output edits that still wait for Apply on the Outputs page
    /// stay out of it (<see cref="OutputsViewModel.SettingsWithoutPendingEdits"/>).
    /// </summary>
    private void ApplySlideSettings()
    {
        if (!_reading)
        {
            _ = Outputs.ApplyAtOnceAsync();
        }
    }

    // True while the fields are filled from the preferences: that is not the operator changing a setting.
    private bool _reading;

    /// <summary>Fills the choices from the preferences again: they can have changed in the main window since the window was last open.</summary>
    private void ReadPreferences()
    {
        _reading = true;
        try
        {
            Language = LanguageOptions.First(o => o.Value == Prefs.Language);
            Transition = TransitionOptions.First(o => o.Value == Prefs.DefaultTransition);
            GridSize = GridSizeOptions.First(o => o.Value == Prefs.GridSize);
            TransitionMs = Prefs.TransitionMilliseconds;
            OnPropertyChanged(nameof(HasLogo));
            OnPropertyChanged(nameof(LogoHelp));
            foreach (SectionColorRowViewModel row in SectionColorRows)
            {
                row.Refresh();
            }
        }
        finally
        {
            _reading = false;
        }
    }

    /// <summary>True when a logo image is set.</summary>
    public bool HasLogo => !string.IsNullOrWhiteSpace(Prefs.LogoImagePath);

    /// <summary>The explanation under "Logo image": the file, or what the Logo button shows without one.</summary>
    public string LogoHelp => HasLogo ? Prefs.LogoImagePath : Loc.Get("Outputs.NoLogo");

    private void SetLogo(string path)
    {
        Prefs.LogoImagePath = path;
        OnPropertyChanged(nameof(HasLogo));
        OnPropertyChanged(nameof(LogoHelp));
        ApplySlideSettings();
    }

    /// <summary>Removes the logo image: the Logo button shows the plain background again.</summary>
    [RelayCommand]
    private void RemoveLogo() => SetLogo(string.Empty);

    partial void OnGridSizeChanged(Choice<string> value)
    {
        if (!_reading)
        {
            Prefs.GridSize = value.Value;
        }
    }

    /// <summary>Picks the logo image.</summary>
    [RelayCommand]
    private async Task PickLogoAsync()
    {
        string? path = await _picker.PickFileAsync(Loc.Get("Settings.PickLogo"), ["*.png", "*.jpg", "*.jpeg"]);
        if (!string.IsNullOrEmpty(path))
        {
            SetLogo(path);
        }
    }

    /// <summary>Picks the folder of the legacy system's data.</summary>
    [RelayCommand]
    private async Task PickLegacyFolderAsync()
    {
        string? folder = await _picker.PickFolderAsync(Loc.Get("Settings.PickLegacyFolder"));
        if (!string.IsNullOrEmpty(folder))
        {
            LegacyFolder = folder;
        }
    }

    /// <summary>Imports the legacy song library and, when chosen, the schedules below the same folder; the report is saved next to the library.</summary>
    [RelayCommand]
    private async Task ImportLegacyAsync()
    {
        if (string.IsNullOrWhiteSpace(LegacyFolder) || ImportBusy)
        {
            return;
        }

        ImportBusy = true;
        ImportSummary = Loc.Get("Settings.ImportRunning");
        try
        {
            string library = _main.Host.Library.Path;
            string dir = Path.GetDirectoryName(Path.GetFullPath(library)) ?? ".";
            string report = Path.Combine(dir, "import-report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".md");
            string folder = LegacyFolder;
            string? schedules = ImportSchedules ? folder : null;
            ImportResult result = await Task.Run(() => ImportService.RunAsync(new ImportOptions(folder, library, report, Schedules: schedules, Language: Loc.Language))).ConfigureAwait(false);
            string summary = Loc.Format("Settings.ImportDone", result.Total, result.Created, result.Updated, result.NotImported.Count, report);
            if (result.Schedules is { } s)
            {
                summary += " " + Loc.Format("Settings.ImportServicesDone", s.Files, s.Services.Count(x => x.Created), s.Services.Count(x => !x.Created), s.ItemsSkipped);
            }

            ImportSummary = summary;
            if (result.Schedules is not null)
            {
                // Imported text slides can bring background themes along.
                await _main.NotifyThemesChangedAsync().ConfigureAwait(false);
            }

            await _main.Library.SearchNowAsync(string.Empty).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or StorageException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        {
            ImportSummary = Loc.Format("Settings.ImportFailed", ex.Message);
        }
        finally
        {
            ImportBusy = false;
            ReportWhenClosed(SettingsPage.Import, ImportSummary);
        }
    }

    /// <summary>The result of work that ended while the window was closed goes to the main window, with a way back to the page.</summary>
    private void ReportWhenClosed(SettingsPage page, string result)
    {
        // Asked on the UI thread, where the window opens and closes.
        _main.Ui.Post(() =>
        {
            if (!IsOpen && result.Length > 0)
            {
                _main.ShowSettingsNotice(page, result);
            }
        });
    }

    /// <summary>Picks a Zefania XML file.</summary>
    [RelayCommand]
    private async Task PickBibleFileAsync()
    {
        string? file = await _picker.PickFileAsync(Loc.Get("Settings.PickBible"), ["*.xml"]);
        if (!string.IsNullOrEmpty(file))
        {
            BibleFile = file;
            if (BibleId.Length == 0)
            {
                BibleId = new string(Path.GetFileNameWithoutExtension(file).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            }
        }
    }

    /// <summary>Imports the Zefania Bible.</summary>
    [RelayCommand]
    private async Task ImportBibleAsync()
    {
        if (string.IsNullOrWhiteSpace(BibleFile) || string.IsNullOrWhiteSpace(BibleId))
        {
            BibleStatus = Loc.Get("Settings.BibleNeedsFileAndId");
            return;
        }

        BibleStatus = Loc.Get("Settings.ImportRunning");
        try
        {
            await using FileStream xml = File.OpenRead(BibleFile);
            Pfc.Domain.Bible bible = await _main.Host.Library.Bibles.ImportZefaniaAsync(
                xml,
                BibleId.Trim(),
                string.IsNullOrWhiteSpace(BibleName) ? null : BibleName.Trim(),
                string.IsNullOrWhiteSpace(BibleLanguage) ? null : BibleLanguage.Trim().ToLowerInvariant()).ConfigureAwait(false);
            BibleStatus = Loc.Format("Settings.BibleDone", bible.Name);
            await _main.Library.RefreshBiblesAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or StorageException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        {
            BibleStatus = Loc.Format("Settings.ImportFailed", ex.Message);
        }

        ReportWhenClosed(SettingsPage.Import, BibleStatus);
    }

    /// <summary>Opens the screen that imports songs from SongSelect.</summary>
    [RelayCommand]
    private Task OpenSongSelectAsync() => _main.OpenSongSelectCommand.ExecuteAsync(null);

    /// <summary>
    /// The CSV separator: Dutch, German and French (the app's own language choice, which does not depend on the OS culture
    /// data; English is the only UI language with a decimal point) and every OS UI culture with a decimal comma use <c>;</c>.
    /// </summary>
    internal static char CsvSeparator => Loc.Language != UiLanguages.Default ? ';' : UsageRepository.SeparatorFor(CultureInfo.CurrentUICulture);

    /// <summary>Tells which separator the export will use (it follows the UI culture), shown under the export button.</summary>
#pragma warning disable CA1822 // bound from XAML: must be instance members
    public string CsvNote => Loc.Get(CsvSeparator == ';' ? "Settings.CsvSemicolon" : "Settings.CsvComma");

    /// <summary>
    /// Midnight at the start of the calendar day of <paramref name="day"/> in <paramref name="zone"/>, whatever the
    /// <see cref="DateTime.Kind"/> of the value the date picker handed over.
    /// </summary>
    internal static DateTimeOffset StartOfDay(DateTime day, TimeZoneInfo zone)
    {
        DateTime midnight = DateTime.SpecifyKind(day.Date, DateTimeKind.Unspecified);
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
    }

    /// <summary>Exports the CCLI usage report of the period as CSV.</summary>
    [RelayCommand]
    private async Task ExportReportAsync()
    {
        if (ReportFrom is not { } from || ReportTo is not { } to)
        {
            return;
        }

        string? path = await _picker.PickSaveFileAsync(Loc.Get("Settings.SaveReport"), "ccli-report-" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv", "csv");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            // The period is whole calendar days on this computer: from the start of the first day up to the start of
            // the day after the last one.
            DateTimeOffset start = StartOfDay(from, TimeZoneInfo.Local);
            DateTimeOffset end = StartOfDay(to.Date.AddDays(1), TimeZoneInfo.Local);
            // A spreadsheet in a decimal-comma culture splits on ';' and needs the BOM to read UTF-8; elsewhere ',' without BOM.
            char separator = CsvSeparator;
            await using var writer = new StreamWriter(path, false, new System.Text.UTF8Encoding(separator == ';'));
            await _main.Host.Library.Usage.WriteCsvAsync(start, end, writer, separator).ConfigureAwait(false);
            ReportStatus = Loc.Format("Settings.ReportSaved", path) + " " + Loc.Get(separator == ';' ? "Settings.CsvSemicolon" : "Settings.CsvComma");
        }
        catch (Exception ex) when (ex is IOException or StorageException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        {
            ReportStatus = Loc.Format("Settings.ImportFailed", ex.Message);
        }
    }

    /// <summary>The folder with the log files (shown in Settings; send the newest file when something went wrong).</summary>
    public string LogFolder => AppLog.Directory;
#pragma warning restore CA1822

    /// <summary>Opens the log folder in the file manager.</summary>
    [RelayCommand]
    private void OpenLogFolder()
    {
        LogStatus = AppLog.OpenFolder() ? string.Empty : Loc.Format("Settings.LogFolderFailed", LogFolder);
    }

}
