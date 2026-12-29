// SPDX-License-Identifier: GPL-3.0-only
using Pfc.App;

namespace Pfc.App.Tests;

public class LogAndSettingsTests
{
    [Theory]
    [InlineData(null, null, "en")]
    [InlineData(null, "nl", "nl")]
    [InlineData("", "nl", "nl")]
    [InlineData("de", "nl", "de")]
    [InlineData("en", "nl", "en")]
    [InlineData(null, "xx", "en")]
    public void The_own_language_goes_before_the_preferred_language_of_the_church(string? own, string? church, string expected)
    {
        var settings = new Dictionary<string, string>();
        if (own is not null)
        {
            settings[AppSettings.Language] = own;
        }

        if (church is not null)
        {
            settings[Pfc.Sync.SyncSettingKeys.Language] = church;
        }

        Assert.Equal(expected, AppSettings.LanguageIn(settings));
    }

    [Fact]
    public void Every_output_goes_over_ndi_and_to_no_screen_by_default()
    {
        var d = new AppOutputSettings();
        Assert.Equal(new AppOutputRoute("PfC Audience", NdiEnabled: true, ScreenEnabled: false, MonitorIndex: null, MonitorRect: null), d.Audience);
        Assert.Equal(new AppOutputRoute("PfC Stream"), d.Stream);
        Assert.Equal(new AppOutputRoute("PfC Stage"), d.Stage);
    }

    [Theory]
    [InlineData("1920,0,1920,1080", 1920, 0, 1920, 1080)]
    [InlineData("-1280,-200,1280,720", -1280, -200, 1280, 720)]
    public void A_monitor_rectangle_round_trips(string text, int x, int y, int w, int h)
    {
        Pfc.Engine.Client.MonitorRect? r = AppSettings.ParseRect(text);
        Assert.Equal(new Pfc.Engine.Client.MonitorRect(x, y, w, h), r);
        Assert.Equal(text, AppSettings.FormatRect(r!.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1,2,3")]
    [InlineData("a,b,c,d")]
    [InlineData("0,0,0,10")]
    public void A_bad_rectangle_is_ignored(string text) => Assert.Null(AppSettings.ParseRect(text));

    [Fact]
    public void A_stored_rectangle_that_cannot_be_read_means_no_monitor_and_never_the_number()
    {
        Assert.Equal((1, new Pfc.Engine.Client.MonitorRect(1920, 0, 1920, 1080)), AppSettings.ParseMonitor("1", "1920,0,1920,1080"));
        Assert.Equal((0, null), AppSettings.ParseMonitor("0", ""));
        Assert.Equal((null, null), AppSettings.ParseMonitor("0", "1,2,3"));
        Assert.Equal((null, null), AppSettings.ParseMonitor("", ""));
    }

    [Fact]
    public void The_log_keeps_the_last_runs_and_writes_every_line()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pfc-log-" + Guid.NewGuid().ToString("N"));
        try
        {
            var time = new FixedClock(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero));
            for (int run = 0; run < 14; run++)
            {
                time.Advance(TimeSpan.FromMinutes(1));
                using var log = new RollingLog(dir, keep: 10, time);
                log.Write("engine: line " + run);
            }

            IReadOnlyList<string> files = RollingLog.Files(dir);
            Assert.Equal(10, files.Count);
            string newest = File.ReadAllText(files[0]);
            Assert.Contains("engine: line 13", newest, StringComparison.Ordinal);
            Assert.DoesNotContain(files, f => File.ReadAllText(f).Contains("engine: line 0", StringComparison.Ordinal)); // the oldest runs are gone
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void A_log_that_cannot_be_created_does_not_throw()
    {
        string file = Path.Combine(Path.GetTempPath(), "pfc-not-a-folder-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(file, "x");
        try
        {
            using var log = new RollingLog(Path.Combine(file, "logs")); // a folder below a file
            log.Write("still fine");
            Assert.Equal(string.Empty, log.CurrentFile);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private sealed class FixedClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
