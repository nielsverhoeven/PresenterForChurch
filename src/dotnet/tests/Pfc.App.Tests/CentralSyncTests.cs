// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Text;
using Pfc.App;
using Pfc.Central.Contracts;
using Pfc.Domain;

namespace Pfc.App.Tests;

/// <summary>The composition of library sync, with the server faked at HTTP level. No engine needed.</summary>
public class CentralSyncTests
{
    private sealed class FakeHttp : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            object answer = path.EndsWith("/enrol", StringComparison.Ordinal) ? new EnrolResponse("d", "t", "s", "Example server", false)
                : path.EndsWith("/info", StringComparison.Ordinal) ? new ServerInfo("s", "Example server", 1, 1, false, 1000)
                : new ChangesResponse("s",
                    [new SyncItem(new Guid("11111111-1111-1111-1111-111111111111"), ItemKinds.Theme, 1, false, "Central", DateTimeOffset.UnixEpoch,
                        CentralJson.ToElement(ThemePayload.From(Theme.Default with { Name = "Central" })), null)],
                    1, false, 1);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(CentralJson.ToElement(answer).GetRawText(), Encoding.UTF8, "application/json"),
            });
        }
    }

    [Fact]
    public async Task Connecting_and_the_start_up_sync_bring_themes_into_memory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pfc-app-sync-" + Guid.NewGuid().ToString("N"));
        using var http = new FakeHttp();
        var options = new PfcApplicationOptions
        {
            LibraryPath = Path.Combine(dir, "library.db"),
            EnableEngine = false,
            EnableRemote = false,
            SyncHttpHandler = http,
        };
        try
        {
            await using (PfcApplication app = await PfcApplication.StartAsync(options))
            {
                Assert.Equal(CentralSyncPhase.NotConnected, app.Sync.State.Phase);
                await app.Sync.ConnectAsync("https://central.example.org", "code");
                Assert.Equal((CentralSyncPhase.Connected, "Example server"), (app.Sync.State.Phase, app.Sync.State.ServerName));
            }

            await using (PfcApplication app = await PfcApplication.StartAsync(options))
            {
                await app.Sync.StartUpSync;
                Assert.Empty(app.Sync.State.LastReport!.Errors);
                Assert.Contains(await app.Library.Themes.ListAsync(), t => t.Name == "Central");
                long id = (await app.Library.Themes.ListAsync()).Single(t => t.Name == "Central").Id;
                Assert.Equal("Central", app.Themes.Get(id).Name);
                await app.Sync.DisconnectAsync();
                Assert.Equal(CentralSyncPhase.NotConnected, app.Sync.State.Phase);
            }

            await using PfcApplication off = await PfcApplication.StartAsync(options with { EnableSync = false });
            Assert.False(off.Sync.Enabled);
            await Assert.ThrowsAsync<InvalidOperationException>(() => off.Sync.SyncNowAsync());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
