// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Storage;
using Pfc.Sync;
using Pfc.Sync.Cli;

namespace Pfc.Sync.Tests;

public class CliTests
{
    private static string? NoEnvironment(string name) => null;

    private static CliOptions? Parse(out string error, params string[] args) => CliOptions.Parse(args, NoEnvironment, out error);

    [Fact]
    public void Parses_connect_and_sync()
    {
        CliOptions connect = Parse(out _, "connect", "--library", "a.db", "--server", "https://central.example.org", "--code", "c-1", "--name", "Test computer", "--create")!;
        Assert.Equal(
            (CliCommand.Connect, "a.db", "https://central.example.org", "c-1", "Test computer", true),
            (connect.Command, connect.Library, connect.Server, connect.Code, connect.DeviceName, connect.Create));

        CliOptions sync = Parse(out _, "sync", "--library", "a.db", "--no-push", "--json")!;
        Assert.Equal((CliCommand.Sync, (bool?)false, true), (sync.Command, sync.Push, sync.Json));
        Assert.Null(Parse(out _, "sync", "--library", "a.db")!.Push);
    }

    [Fact]
    public void Takes_library_and_code_from_the_environment()
    {
        static string? Env(string name) => name == "PFC_LIBRARY" ? "env.db" : name == "PFC_SYNC_CODE" ? "env-code" : null;

        CliOptions o = CliOptions.Parse(["connect", "--server", "central.example.org"], Env, out _)!;
        Assert.Equal(("env.db", "env-code"), (o.Library, o.Code));
        CliOptions given = CliOptions.Parse(["connect", "--server", "x", "--code", "given", "--library", "a.db"], Env, out _)!;
        Assert.Equal(("a.db", "given"), (given.Library, given.Code));
    }

    [Theory]
    [InlineData("")]
    [InlineData("secret")]
    [InlineData("status")]
    [InlineData("status --library")]
    [InlineData("connect --library a.db")]
    [InlineData("sync --library a.db --push --no-push")]
    [InlineData("status --library a.db --json")]
    [InlineData("sync --library a.db --code=secret")]
    [InlineData("connect --library a.db --server x secret")]
    public void Refuses_wrong_usage_without_repeating_values(string line)
    {
        Assert.Null(Parse(out string error, line.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        Assert.NotEmpty(error);
        Assert.DoesNotContain("secret", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_and_version_need_no_library()
    {
        Assert.Equal(CliCommand.Help, Parse(out _, "sync", "--help")!.Command);
        Assert.Equal(CliCommand.Version, Parse(out _, "--version")!.Command);
    }

    [Fact]
    public void Formats_a_report_and_picks_the_exit_code()
    {
        var clean = new SyncReport { Completed = true };
        Assert.Contains("No changes.", ReportText.Report(clean), StringComparison.Ordinal);
        Assert.Equal(0, ReportText.ExitCode(clean));

        SyncReport mixed = clean with
        {
            Kinds = new Dictionary<string, SyncCounts> { [ItemKinds.Song] = new(1, 2, 3, 4) },
            Conflicts = [new SyncConflict(ItemKinds.Song, "Placeholder", "Placeholder (local copy)", "Changed on both sides.")],
            Skipped = [new SyncIssue(ItemKinds.Media, "picture\u001b[2J.png", "The file does not exist.")],
        };
        string text = ReportText.Report(mixed);
        Assert.Contains("song: 1 pulled, 2 updated, 3 deleted, 4 pushed", text, StringComparison.Ordinal);
        Assert.Contains("song \"Placeholder\": Changed on both sides.", text, StringComparison.Ordinal);
        Assert.Contains("media \"picture [2J.png\": The file does not exist.", text, StringComparison.Ordinal);
        Assert.Equal(2, ReportText.ExitCode(mixed));
        Assert.Equal(1, ReportText.ExitCode(mixed with { Errors = ["Something failed."] }));
        Assert.Equal(1, ReportText.ExitCode(new SyncReport()));
        Assert.Contains("\"completed\": true", ReportText.Json(mixed), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_of_a_fresh_library_says_not_connected()
    {
        string dir = Directory.CreateTempSubdirectory("pfc-sync-cli-").FullName;
        try
        {
            string library = Path.Combine(dir, "library.db");
            (await LibraryDatabase.OpenAsync(library)).Dispose();
            using var output = new StringWriter();
            using var error = new StringWriter();
            var cli = new SyncCli(output, error, (_, _) => throw new InvalidOperationException("no server call expected"), NoEnvironment);

            Assert.Equal(0, await cli.RunAsync(["status", "--library", library]));
            Assert.Equal("Connected: no" + Environment.NewLine, output.ToString());
            Assert.Empty(error.ToString());
            Assert.Equal(1, await cli.RunAsync(["status", "--library", Path.Combine(dir, "missing.db")]));
            Assert.False(File.Exists(Path.Combine(dir, "missing.db")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Connects_syncs_and_disconnects_without_printing_the_code_or_token()
    {
        string dir = Directory.CreateTempSubdirectory("pfc-sync-cli-").FullName;
        try
        {
            string library = Path.Combine(dir, "library.db");
            var server = new FakeCentralServer();
            server.Put(ItemKinds.Song, "Placeholder song", TestDevice.Song("Placeholder song"));
            using var output = new StringWriter();
            var cli = new SyncCli(output, output, (_, _) => server, NoEnvironment, _ => Task.FromResult<string?>("good-code"));

            Assert.Equal(0, await cli.RunAsync(["connect", "--library", library, "--server", "https://central.example.org", "--create"]));
            Assert.Equal(0, await cli.RunAsync(["sync", "--library", library]));
            Assert.Equal(0, await cli.RunAsync(["status", "--library", library]));
            using (LibraryDatabase db = await LibraryDatabase.OpenAsync(library))
            {
                string token = (await db.Settings.GetAllAsync())[SyncSettingKeys.Token];
                Assert.DoesNotContain(token, output.ToString(), StringComparison.Ordinal);
            }

            Assert.Equal(0, await cli.RunAsync(["disconnect", "--library", library]));
            Assert.Equal(1, await cli.RunAsync(["sync", "--library", library]));
            string text = output.ToString();
            Assert.Contains("song: 1 pulled", text, StringComparison.Ordinal);
            Assert.Contains("Last result: completed: 1 pulled", text, StringComparison.Ordinal);
            Assert.Contains("Not connected to a central server.", text, StringComparison.Ordinal);
            Assert.DoesNotContain("good-code", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
