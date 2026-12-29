// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pfc.Desktop.Ai;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>AI tools: the whole way from an MCP client through the bridge and the pipe to the application, and the rules on it.</summary>
public sealed class AiToolsTests
{
    private static readonly string[] TwoSlides = ["Hello", "Again"];

    private static string NewPipe() => (OperatingSystem.IsWindows() ? "pfc-ai-test-" : "/tmp/pfc-ai-test-") + Guid.NewGuid().ToString("N")[..12];

    /// <summary>An AI tool with its bridge, in this process.</summary>
    private sealed class Tool : IAsyncDisposable
    {
        private readonly AiBridge _bridge;
        private readonly McpServer _server;

        private Tool(AiBridge bridge, McpServer server, McpClient client)
        {
            _bridge = bridge;
            _server = server;
            Client = client;
        }

        public McpClient Client { get; }

        public static async Task<Tool> StartAsync(string pipe)
        {
            var toBridge = new Pipe();
            var fromBridge = new Pipe();
            var bridge = new AiBridge(pipe);
            McpServer server = McpServer.Create(new StreamServerTransport(toBridge.Reader.AsStream(), fromBridge.Writer.AsStream()), bridge.ServerOptions());
            _ = server.RunAsync();
            McpClient client = await McpClient.CreateAsync(
                new StreamClientTransport(toBridge.Writer.AsStream(), fromBridge.Reader.AsStream()),
                new McpClientOptions { ClientInfo = new Implementation { Name = "test-tool", Version = "1" } });
            return new Tool(bridge, server, client);
        }

        public async Task<(bool Ok, string Text)> CallAsync(string name, object? arguments = null)
        {
            var args = JsonSerializer.SerializeToElement(arguments ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            CallToolResult result = await Client.CallToolAsync(name, args);
            return (result.IsError != true, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        }

        public async Task<JsonElement> OkAsync(string name, object? arguments = null)
        {
            (bool ok, string text) = await CallAsync(name, arguments);
            Assert.True(ok, name + ": " + text);
            return JsonDocument.Parse(text).RootElement;
        }

        public async Task<string> RefusedAsync(string name, object? arguments = null)
        {
            (bool ok, string text) = await CallAsync(name, arguments);
            Assert.False(ok, name + " was not refused: " + text);
            return text;
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            await _server.DisposeAsync();
            await _bridge.DisposeAsync();
        }
    }

    private static async Task<(TestEnv Env, Tool Tool)> StartAsync(bool live = false)
    {
        TestEnv env = await TestEnv.CreateAsync();
        string pipe = NewPipe();
        env.Main.AiTools.Access.PipeName = pipe;
        env.Prefs.AiLiveControl = live;
        env.Prefs.AiEnabled = true;
        await TestEnv.WaitForAsync(() => env.Main.AiTools.Access.IsRunning);
        return (env, await Tool.StartAsync(pipe));
    }

    [Fact]
    public async Task Both_switches_are_off_until_the_operator_changes_them()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        Assert.False(env.Prefs.AiEnabled);
        Assert.False(env.Prefs.AiLiveControl);
        Assert.False(env.Main.AiTools.Access.IsRunning);
    }

    [Fact]
    public async Task Tools_are_listed_while_the_application_is_closed_and_a_call_says_what_to_do()
    {
        await using Tool tool = await Tool.StartAsync(NewPipe());
        IList<McpClientTool> tools = await tool.Client.ListToolsAsync();
        Assert.Contains(tools, t => t.Name == "desktop_get_status");
        Assert.All(tools, t =>
        {
            Assert.StartsWith("desktop_", t.Name, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(t.ProtocolTool.Title));
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
            Assert.NotNull(t.ProtocolTool.Annotations?.ReadOnlyHint);
        });
        Assert.Equal(AiBridge.NotReachable, await tool.RefusedAsync("desktop_get_status"));
    }

    [Fact]
    public async Task An_ai_tool_prepares_a_service_from_the_library()
    {
        (TestEnv env, Tool tool) = await StartAsync();
        await using TestEnv _ = env;
        await using Tool __ = tool;
        long open = env.Main.Workspace.Current!.Id;

        JsonElement songs = await tool.OkAsync("desktop_search_songs", new { search = "placeholder" });
        Assert.Equal(2, songs.GetArrayLength());
        JsonElement made = await tool.OkAsync("desktop_create_service", new { name = "Prepared", date = "2027-01-03" });
        long id = made.GetProperty("service").GetProperty("serviceId").GetInt64();
        Assert.Equal(open, env.Main.Workspace.Current!.Id);

        await tool.OkAsync("desktop_add_service_item", new { serviceId = id, kind = "song", songId = env.Song1, arrangement = "standard" });
        await tool.OkAsync("desktop_add_service_item", new { serviceId = id, kind = "bible", reference = "John 3:16-17" });
        JsonElement last = await tool.OkAsync("desktop_add_service_item", new { serviceId = id, kind = "text", title = "Welcome", slides = TwoSlides, position = 1 });
        Assert.Equal(["text", "song", "bible"], last.GetProperty("service").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("kind").GetString()));

        Service stored = (await env.Db.Services.GetAsync(id))!;
        Assert.Equal(new DateOnly(2027, 1, 3), stored.Date);
        Assert.Equal("Standard", Assert.IsType<SongItem>(stored.Items[1]).Arrangement);

        string songItem = stored.Items[1].Id;
        await tool.OkAsync("desktop_update_service_item", new { serviceId = id, itemId = songItem, position = 3, arrangement = "" });
        await tool.OkAsync("desktop_remove_service_item", new { serviceId = id, itemId = stored.Items[0].Id });
        stored = (await env.Db.Services.GetAsync(id))!;
        Assert.Equal(2, stored.Items.Count);
        Assert.Null(Assert.IsType<SongItem>(stored.Items[1]).Arrangement);

        JsonElement full = await tool.OkAsync("desktop_get_service", new { serviceId = id, includeSlides = true });
        Assert.Contains("invented verse sixteen", full.ToString(), StringComparison.Ordinal);

        string picture = Path.Combine(Path.GetTempPath(), $"pfc-{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(picture, [1, 2, 3]);
        await tool.OkAsync("desktop_add_service_item", new { serviceId = id, kind = "image", imagePath = picture });
        File.Delete(picture);
        string kept = Assert.IsType<ImageItem>((await env.Db.Services.GetAsync(id))!.Items[^1]).Path;
        Assert.StartsWith(MediaLibrary.FolderOf(env.Db.Path), kept, StringComparison.Ordinal);
        Assert.True(File.Exists(kept));

        await tool.OkAsync("desktop_open_service", new { serviceId = id });
        Assert.Equal(id, env.Main.Workspace.Current!.Id);
        Assert.Null(env.Show.State.Live);
        Assert.Equal("test-tool", env.Main.AiTools.Access.LastActivity!.Client);
    }

    [Fact]
    public async Task Mistakes_get_an_answer_that_helps()
    {
        (TestEnv env, Tool tool) = await StartAsync();
        await using TestEnv _ = env;
        await using Tool __ = tool;
        Assert.Contains("desktop_search_songs", await tool.RefusedAsync("desktop_add_service_item", new { kind = "song", songId = 999 }), StringComparison.Ordinal);
        Assert.Contains("Standard", await tool.RefusedAsync("desktop_add_service_item", new { kind = "song", songId = env.Song1, arrangement = "Nope" }), StringComparison.Ordinal);
        Assert.Contains("John 3:16-21", await tool.RefusedAsync("desktop_read_bible", new { reference = "Foo 1" }), StringComparison.Ordinal);
        Assert.Contains("TST", await tool.RefusedAsync("desktop_read_bible", new { reference = "John 3:16", translationId = "XXX" }), StringComparison.Ordinal);
        Assert.Contains("full path", await tool.RefusedAsync("desktop_add_service_item", new { kind = "image", imagePath = "../secret.txt" }), StringComparison.Ordinal);
        Assert.Contains("no theme", await tool.RefusedAsync("desktop_add_service_item", new { kind = "song", songId = env.Song1, themeId = 999 }), StringComparison.Ordinal);
        Assert.Contains("already", await tool.RefusedAsync("desktop_create_song", new { title = "placeholder song one", lyrics = "Verse 1\nx" }), StringComparison.Ordinal);
        Assert.Contains("song, bible, text, image", await tool.RefusedAsync("desktop_add_service_item", new { kind = "nonsense" }), StringComparison.Ordinal);
        await tool.RefusedAsync("desktop_no_such_tool");
        Assert.Empty(env.Main.Workspace.Current!.Items);
    }

    [Fact]
    public async Task Without_live_control_the_screens_and_the_open_service_are_left_alone()
    {
        (TestEnv env, Tool tool) = await StartAsync();
        await using TestEnv _ = env;
        await using Tool __ = tool;
        (string song, string passage, string text) = await env.BuildServiceAsync();
        env.Main.Execute(new SlideGoto(song, 0));
        ShowState before = env.Show.State;

        foreach ((string name, object args) in new (string, object)[]
        {
            ("desktop_show_next", new { }), ("desktop_show_previous", new { }), ("desktop_show_slide", new { itemId = passage }),
            ("desktop_set_blank", new { on = true }), ("desktop_set_logo", new { on = true }), ("desktop_clear_layer", new { layer = "all" }),
            ("desktop_show_lower_third", new { title = "x" }), ("desktop_show_announcement", new { text = "x" }),
            ("desktop_show_message", new { text = "x" }), ("desktop_set_stage_message", new { text = "x" }),
        })
        {
            Assert.Contains("Allow live control", await tool.RefusedAsync(name, args), StringComparison.Ordinal);
        }

        Assert.Equal(before, env.Show.State);
        long other = await env.Main.Workspace.CreateUnopenedAsync("Other", new DateOnly(2027, 1, 1));
        await tool.RefusedAsync("desktop_open_service", new { serviceId = other });
        await tool.RefusedAsync("desktop_update_service", new { serviceId = env.Main.Workspace.Current!.Id, name = "Changed" });
        await tool.RefusedAsync("desktop_remove_service_item", new { itemId = text });
        await tool.RefusedAsync("desktop_add_service_item", new { kind = "song", songId = env.Song2 });
        await tool.RefusedAsync("desktop_update_song", new { songId = env.Song1, title = "Changed" });
        Assert.Equal(before, env.Show.State);
        await tool.OkAsync("desktop_add_service_item", new { serviceId = other, kind = "song", songId = env.Song2 });
        await tool.OkAsync("desktop_update_song", new { songId = env.Song2, copyright = "Somebody" });

        // Nothing on the screens any more: the open service can be prepared again.
        env.Main.Execute(new OutputClear(ClearLayer.All));
        await tool.OkAsync("desktop_remove_service_item", new { itemId = text });
    }

    [Fact]
    public async Task With_live_control_an_ai_tool_operates_the_screens()
    {
        (TestEnv env, Tool tool) = await StartAsync(live: true);
        await using TestEnv _ = env;
        await using Tool __ = tool;
        (string song, string passage, string _) = await env.BuildServiceAsync();
        JsonElement status = await tool.OkAsync("desktop_show_slide", new { itemId = song, slideNumber = 2 });
        Assert.Equal(2, status.GetProperty("live").GetProperty("slideNumber").GetInt32());
        Assert.Equal((song, 1), (env.Show.State.Live!.ItemId, env.Show.State.Live.Index));
        Assert.Equal(OriginKind.Api, env.Show.State.LastOrigin.Kind);

        long seq = status.GetProperty("seq").GetInt64();
        await tool.OkAsync("desktop_show_next", new { expectedSeq = seq });
        Assert.Contains("somebody else", await tool.RefusedAsync("desktop_show_next", new { expectedSeq = seq }), StringComparison.Ordinal);
        Assert.Equal(2, env.Show.State.Live!.Index);

        await tool.OkAsync("desktop_set_blank", new { on = true });
        Assert.True(env.Show.State.Blank);
        await tool.OkAsync("desktop_show_message", new { text = "Hello" });
        await tool.OkAsync("desktop_clear_layer", new { layer = "all" });
        Assert.Null(env.Show.State.Live);
        Assert.Contains("no such item", await tool.RefusedAsync("desktop_show_slide", new { itemId = passage, slideNumber = 99 }), StringComparison.Ordinal);

        // Taken back while the tool is connected: the next call is refused.
        env.Prefs.AiLiveControl = false;
        await tool.RefusedAsync("desktop_show_next");
    }

    [Fact]
    public async Task Songs_keep_their_arrangements_when_the_lyrics_change()
    {
        (TestEnv env, Tool tool) = await StartAsync();
        await using TestEnv _ = env;
        await using Tool __ = tool;
        string lyrics = (await tool.OkAsync("desktop_get_song", new { songId = env.Song1 })).GetProperty("lyrics").GetString()!;
        await tool.OkAsync("desktop_update_song", new { songId = env.Song1, lyrics });
        Song same = (await env.Db.Songs.GetAsync(env.Song1))!;
        Assert.Equal(JsonSerializer.Serialize(TestEnv.MakeSong("Placeholder Song One", "First line of the slide", "Placeholder", 12) with { Id = env.Song1 }), JsonSerializer.Serialize(same));

        JsonElement changed = await tool.OkAsync("desktop_update_song", new { songId = env.Song1, lyrics = "Verse 1\nnew line\n\nChorus\nnew chorus", copyright = "" });
        Assert.Contains("V2, B", changed.GetProperty("done").GetString(), StringComparison.Ordinal);
        Song edited = (await env.Db.Songs.GetAsync(env.Song1))!;
        Assert.Null(edited.Copyright);
        Assert.Equal(["V1", "R", "R", "R"], edited.Arrangements[0].SectionLabels);

        changed = await tool.OkAsync("desktop_update_song", new { songId = env.Song1, lyrics = "Verse 1\na\n\nChorus\nb\n\nVerse 1\n\nChorus" });
        Assert.DoesNotContain("not shown", changed.GetProperty("done").GetString(), StringComparison.Ordinal);
        changed = await tool.OkAsync("desktop_update_song", new { songId = env.Song1, lyrics = "Verse 1\na\n\nChorus\nb\n\nBridge\nc" });
        Assert.Contains("does not contain B", changed.GetProperty("done").GetString(), StringComparison.Ordinal);

        JsonElement made = await tool.OkAsync("desktop_create_song", new { title = "New song", lyrics = "Verse 1\na\n\nChorus\nb\n\nVerse 2\nc\n\nChorus" });
        Song created = (await env.Db.Songs.GetAsync(made.GetProperty("song").GetProperty("songId").GetInt64()))!;
        Assert.Equal(["V1", "R", "V2", "R"], Assert.Single(created.Arrangements).SectionLabels);
        Assert.Equal(created.Arrangements[0].Name, created.DefaultArrangement);
    }

    [Fact]
    public async Task Switching_off_ends_the_connection_and_switching_on_lets_the_same_tool_back_in()
    {
        (TestEnv env, Tool tool) = await StartAsync();
        await using TestEnv _ = env;
        await using Tool __ = tool;
        await tool.OkAsync("desktop_get_status");
        Assert.Equal(["test-tool"], env.Main.AiTools.Access.Clients);
        Assert.Equal(StatusLevel.Green, env.Main.AiTools.Level);

        env.Prefs.AiEnabled = false;
        await env.Main.AiTools.Access.Listening.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Empty(env.Main.AiTools.Access.Clients);
        await tool.RefusedAsync("desktop_get_status");

        env.Prefs.AiEnabled = true;
        await TestEnv.WaitForAsync(() => env.Main.AiTools.Access.IsRunning);
        await tool.OkAsync("desktop_get_status");
        await env.Prefs.FlushAsync();
        Assert.Equal("1", await env.Db.Settings.GetAsync("ai.enabled"));
    }

    [Fact]
    public async Task Off_and_on_at_once_does_not_look_like_another_copy()
    {
        (TestEnv env, Tool tool) = await StartAsync();
        await using TestEnv _ = env;
        await using Tool __ = tool;
        await tool.OkAsync("desktop_get_status");
        env.Prefs.AiEnabled = false;
        env.Prefs.AiEnabled = true;
        await TestEnv.WaitForAsync(() => env.Main.AiTools.Access.IsRunning || env.Main.AiTools.Access.IsTaken);
        Assert.True(env.Main.AiTools.Access.IsRunning);
    }

    [Fact]
    public async Task A_cancelled_change_leaves_the_open_service_and_the_show_the_same()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        long open = env.Main.Workspace.Current!.Id;
        long other = await env.Main.Workspace.CreateUnopenedAsync("Other", new DateOnly(2027, 1, 1));
        using (var stop = new CancellationTokenSource())
        {
            await env.Main.Workspace.ChangeServiceAsync(open, s =>
            {
                stop.Cancel();
                return s with { Items = [new SongItem(env.Song1)] };
            }, stop.Token);
            Assert.Single(env.Show.State.Service!.Items);
        }

        using (var stop = new CancellationTokenSource())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Main.Workspace.OpenAsync(other, stop.Cancel, stop.Token));
            Assert.Equal((open, open), (env.Main.Workspace.Current!.Id, env.Show.State.Service!.ServiceId));
        }
    }

    [Fact]
    public async Task The_file_of_a_crashed_copy_does_not_keep_the_name_taken()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Pipes are no files on Windows.");
        await using TestEnv env = await TestEnv.CreateAsync();
        string name = NewPipe();
        // .NET removes the socket file of its own sockets; an ordinary file refuses connections just the same.
        await File.WriteAllTextAsync(name, string.Empty);
        env.Main.AiTools.Access.PipeName = name;
        env.Prefs.AiEnabled = true;
        await TestEnv.WaitForAsync(() => env.Main.AiTools.Access.IsRunning || env.Main.AiTools.Access.IsTaken);
        Assert.True(env.Main.AiTools.Access.IsRunning);
        env.Main.AiTools.Dispose();
        Assert.False(File.Exists(name));
    }

    [Fact]
    public async Task A_second_copy_of_the_application_says_that_the_name_is_taken()
    {
        (TestEnv env, Tool tool) = await StartAsync();
        await using TestEnv _ = env;
        await using Tool __ = tool;
        using var second = new AiAccess(new DesktopTools(env.Host, env.Main.Workspace, () => false, () => Task.CompletedTask)) { PipeName = env.Main.AiTools.Access.PipeName };
        second.Start();
        await TestEnv.WaitForAsync(() => second.IsTaken);
        Assert.False(second.IsRunning);
        await tool.OkAsync("desktop_get_status");
    }

    [Fact]
    public async Task The_picture_of_an_output_is_a_png()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        byte[] png = AiPicture.Png(new SolidPreview(), Hosting.PreviewProfile.Stream)!;
        using var bitmap = SkiaSharp.SKBitmap.Decode(png);
        Assert.Equal((8, 4), (bitmap.Width, bitmap.Height));
        // Half transparent white over the grey that stands for "see-through".
        Assert.InRange(bitmap.GetPixel(3, 2).Red, 0xAC, 0xB4);
    }

    private sealed class SolidPreview : Hosting.IPreviewSource
    {
        public bool TryGetSize(Hosting.PreviewProfile profile, out int width, out int height)
        {
            (width, height) = (8, 4);
            return true;
        }

        public bool TryCopyNewest(Hosting.PreviewProfile profile, long afterFrameId, Span<byte> destination, out Hosting.PreviewFrameInfo info)
        {
            // Rows of 8 pixels with 32 bytes of padding.
            info = new Hosting.PreviewFrameInfo(8, 4, 64, 1, true);
            destination[..(64 * 4)].Fill(0x80);
            return true;
        }
    }

    [Fact]
    public async Task The_extension_for_Claude_starts_this_application()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        string? opened = null;
        env.Main.AiTools.Access.PipeName = NewPipe();
        env.Main.AiTools.OpenFile = path =>
        {
            opened = path;
            return false;
        };
        await env.Main.AiTools.ConnectClaudeCommand.ExecuteAsync(null);
        Assert.True(env.Prefs.AiEnabled);
        Assert.Contains(opened!, env.Main.AiTools.ActionText, StringComparison.Ordinal);
        using ZipArchive zip = await ZipFile.OpenReadAsync(opened!);
        using JsonDocument manifest = await JsonDocument.ParseAsync(await zip.GetEntry("manifest.json")!.OpenAsync());
        JsonElement server = manifest.RootElement.GetProperty("server");
        Assert.True(Path.IsPathFullyQualified(server.GetProperty("mcp_config").GetProperty("command").GetString()!));
        Assert.Equal("mcp", server.GetProperty("mcp_config").GetProperty("args").EnumerateArray().Last().GetString());
        Assert.NotNull(zip.GetEntry(server.GetProperty("entry_point").GetString()!));
        Assert.Contains(" -- ", env.Main.AiTools.ClaudeCodeCommand, StringComparison.Ordinal);
        Assert.True(JsonDocument.Parse(env.Main.AiTools.ConfigurationJson).RootElement.GetProperty("mcpServers").TryGetProperty(AiToolCatalog.ServerName, out _));
    }

    /// <summary>The program itself, as an AI tool starts it: on Windows it is a program without a console, which must still talk over its standard input and output.</summary>
    [Fact]
    public async Task The_program_started_with_mcp_talks_over_standard_input_and_output()
    {
        (TestEnv env, Tool tool) = await StartAsync();
        await using TestEnv _ = env;
        await using Tool __ = tool;
        string exe = Path.Join(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "pfc-desktop.exe" : "pfc-desktop");
        Assert.True(File.Exists(exe), exe);
        var start = new ProcessStartInfo(exe, "mcp") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        start.Environment[AiPipe.EnvironmentVariable] = env.Main.AiTools.Access.PipeName;
        using Process program = Process.Start(start)!;
        try
        {
            await using (McpClient client = await McpClient.CreateAsync(new StreamClientTransport(program.StandardInput.BaseStream, program.StandardOutput.BaseStream)))
            {
                CallToolResult result = await client.CallToolAsync("desktop_search_songs", new Dictionary<string, object?> { ["search"] = "hymn" });
                Assert.Contains("Sample Hymn Three", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text, StringComparison.Ordinal);
            }

            // The AI tool closes: the program goes away by itself.
            program.StandardInput.Close();
            await program.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, program.ExitCode);
        }
        finally
        {
            if (!program.HasExited)
            {
                program.Kill();
            }
        }
    }
}
