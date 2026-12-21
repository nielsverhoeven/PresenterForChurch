// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Pfc.Central.Contracts;
using Pfc.Sync;

namespace Pfc.Sync.Tests;

public class ClientTests
{
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static CentralClient Client(Stub stub, string url = "https://central.example.org/pfc") => new(new HttpClient(stub), new Uri(url), "secret-token");

    [Theory]
    [InlineData("https://central.example.org", "https://central.example.org/")]
    [InlineData(" central.example.org/pfc// ", "https://central.example.org/pfc/")]
    [InlineData("http://localhost:8080", "http://localhost:8080/")]
    [InlineData("http://127.0.0.1", "http://127.0.0.1/")]
    public void Allowed_addresses_are_normalised(string typed, string expected)
    {
        Assert.True(CentralUrl.TryNormalize(typed, out Uri? url));
        Assert.Equal(expected, url.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://central.example.org")]
    [InlineData("ftp://central.example.org")]
    [InlineData("https://user:password@central.example.org")]
    [InlineData("https://central.example.org?x=1")]
    public void Other_addresses_are_refused(string typed) => Assert.False(CentralUrl.TryNormalize(typed, out _));

    [Fact]
    public async Task Calls_carry_the_token_and_go_below_the_base_path()
    {
        var stub = new Stub(_ => Json("""{"serverId":"s","serverName":"n","protocol":1,"latestRevision":3,"canWrite":true,"maxBlobBytes":5}"""));

        ServerInfo info = await Client(stub).GetInfoAsync();

        Assert.Equal(3, info.LatestRevision);
        HttpRequestMessage request = Assert.Single(stub.Requests);
        Assert.Equal("https://central.example.org/pfc/api/sync/v1/info", request.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer secret-token", request.Headers.Authorization!.ToString());
        Assert.StartsWith("pfc-sync/", request.Headers.UserAgent.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Error_answers_become_exceptions_with_their_code()
    {
        var stub = new Stub(_ => Json("""{"code":"rate_limited","message":"Slow down."}""", HttpStatusCode.TooManyRequests));
        CentralApiException ex = await Assert.ThrowsAsync<CentralApiException>(() => Client(stub).GetChangesAsync(4, 10));
        Assert.Equal((ErrorCodes.RateLimited, "Slow down.", (HttpStatusCode?)HttpStatusCode.TooManyRequests), (ex.Code, ex.Message, ex.StatusCode));
        Assert.EndsWith("changes?since=4&limit=10", stub.Requests.Single().RequestUri!.AbsoluteUri, StringComparison.Ordinal);

        var page = new Stub(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("<html/>") });
        ex = await Assert.ThrowsAsync<CentralApiException>(() => Client(page).GetInfoAsync());
        Assert.Equal(ErrorCodes.Unauthorized, ex.Code);

        var down = new Stub(_ => throw new HttpRequestException("refused"));
        ex = await Assert.ThrowsAsync<CentralApiException>(() => Client(down).GetInfoAsync());
        Assert.Equal(CentralApiException.Unreachable, ex.Code);
    }

    [Fact]
    public async Task A_download_is_kept_only_when_the_hash_is_right()
    {
        byte[] content = Encoding.UTF8.GetBytes("placeholder file");
        string hash = Convert.ToHexStringLower(SHA256.HashData(content));
        var stub = new Stub(_ => new HttpResponseMessage { Content = new ByteArrayContent(content) });
        string dir = Path.Combine(Path.GetTempPath(), "pfc-dl-" + Guid.NewGuid().ToString("N"));
        try
        {
            string target = Path.Combine(dir, "file.bin");
            await Client(stub).DownloadBlobAsync(new BlobRef(hash, content.Length, "text/plain"), target);
            Assert.Equal(content, await File.ReadAllBytesAsync(target));

            string wrong = Path.Combine(dir, "wrong.bin");
            foreach (BlobRef bad in (BlobRef[])[new(new string('0', 64), content.Length, "x"), new(hash, content.Length - 1, "x"), new(hash, content.Length + 1, "x"), new("../up", 1, "x")])
            {
                CentralApiException ex = await Assert.ThrowsAsync<CentralApiException>(() => Client(stub).DownloadBlobAsync(bad, wrong));
                Assert.Equal(ErrorCodes.HashMismatch, ex.Code);
            }

            Assert.Equal([target], Directory.GetFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Connecting_needs_a_good_address_and_code()
    {
        var server = new FakeCentralServer();
        await using TestDevice d = await TestDevice.CreateAsync(server, connect: false);

        await Assert.ThrowsAsync<ArgumentException>(() => d.Engine.ConnectAsync("http://central.example.org", "good-code", "x"));
        await Assert.ThrowsAsync<CentralApiException>(() => d.Engine.ConnectAsync("https://central.example.org", "bad", "x"));
        Assert.False((await d.Engine.GetSettingsAsync()).IsConnected);
        SyncReport report = await d.Engine.SyncAsync();
        Assert.Single(report.Errors);

        await d.Engine.ConnectAsync("central.example.org/", "good-code", "x");
        SyncConnectionSettings s = await d.Engine.GetSettingsAsync();
        Assert.Equal(("https://central.example.org", "Example server", true), (s.ServerUrl, s.ServerName, s.SyncOnStart));
        await d.Engine.DisconnectAsync();
        Assert.False((await d.Engine.GetSettingsAsync()).IsConnected);
        Assert.Null(await d.Db.Settings.GetAsync(SyncSettingKeys.Token));
    }
}
