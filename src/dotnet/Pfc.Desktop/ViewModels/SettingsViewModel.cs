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

/// <summary>The "Settings" screen: preferences, import and the CCLI report.</summary>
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
    }

    /// <inheritdoc />
    public event Action? CloseRequested;

    /// <summary>The preferences (changes are saved immediately).</summary>
    public UiPreferences Prefs { get; }

    /// <summary>The "Central library" group.</summary>
    public CentralSyncViewModel Central => _main.CentralSync;

    /// <summary>Languages.</summary>
    public IReadOnlyList<Choice<string>> LanguageOptions { get; } = Options.Languages();

    /// <summary>Transitions.</summary>
    public IReadOnlyList<Choice<string>> TransitionOptions { get; } = Options.Transitions();

    /// <summary>Grid sizes.</summary>
    public IReadOnlyList<Choice<string>> GridSizeOptions { get; } = Options.GridSizes();

    /// <summary>True when the chosen language differs from the running one.</summary>
    public bool NeedsRestart => Prefs.Language != Loc.Language;

    partial void OnLanguageChanged(Choice<string> value)
    {
        Prefs.Language = value.Value;
        OnPropertyChanged(nameof(NeedsRestart));
    }

    partial void OnTransitionChanged(Choice<string> value) => Prefs.DefaultTransition = value.Value;

    partial void OnTransitionMsChanged(decimal value) => Prefs.TransitionMilliseconds = (int)Math.Clamp(value, 50, 5000);

    partial void OnGridSizeChanged(Choice<string> value) => Prefs.GridSize = value.Value;

    /// <summary>Picks the logo image.</summary>
    [RelayCommand]
    private async Task PickLogoAsync()
    {
        string? path = await _picker.PickFileAsync(Loc.Get("Settings.PickLogo"), ["*.png", "*.jpg", "*.jpeg"]);
        if (!string.IsNullOrEmpty(path))
        {
            Prefs.LogoImagePath = path;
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
            ImportResult result = await Task.Run(() => ImportService.RunAsync(new ImportOptions(folder, library, report, Schedules: schedules))).ConfigureAwait(false);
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
        }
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
    }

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
        if (!AppLog.OpenFolder())
        {
            ReportStatus = Loc.Format("Settings.LogFolderFailed", LogFolder);
        }
    }

    /// <summary>Closes the screen.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}
