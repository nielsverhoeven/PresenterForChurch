// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Services;

namespace Pfc.Central.Tests;

/// <summary>The database providers the tests run on: SQLite always, PostgreSQL when PFC_CENTRAL_TEST_POSTGRES is set.</summary>
public static class Providers
{
    public const string Variable = "PFC_CENTRAL_TEST_POSTGRES";

    public static TheoryData<string> All
    {
        get
        {
            var data = new TheoryData<string> { "sqlite" };
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            {
                data.Add("postgres");
            }

            return data;
        }
    }
}

internal sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = new(2027, 1, 3, 8, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>A server with its own data directory (and, for PostgreSQL, its own database).</summary>
internal sealed partial class CentralFactory : WebApplicationFactory<Program>
{
    public const string AdminEmail = "admin@example.org";
    public const string AdminPassword = "invented-test-password";

    private readonly Dictionary<string, string?> _settings;
    private readonly string _environment;
    private readonly IStartupFilter? _filter;
    private readonly bool _ownsData;

    public CentralFactory(
        string provider = "sqlite", Dictionary<string, string?>? settings = null, string environment = "Development",
        IStartupFilter? filter = null, string? dataDirectory = null)
    {
        _ownsData = dataDirectory is null;
        DataDirectory = dataDirectory ?? Path.Combine(Path.GetTempPath(), "pfc-central-tests", Guid.NewGuid().ToString("N"));
        _environment = environment;
        _filter = filter;
        _settings = new Dictionary<string, string?>
        {
            ["Central:DataDirectory"] = DataDirectory,
            ["Central:AllowInsecureHttp"] = "true",
            ["Central:Bootstrap:AdminEmail"] = AdminEmail,
            ["Central:Bootstrap:AdminPassword"] = AdminPassword,
        };
        if (provider == "postgres")
        {
            var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Providers.Variable))
            {
                Database = "pfc_test_" + Guid.NewGuid().ToString("N"),
                Pooling = false,
            };
            _settings["Central:Database:Provider"] = "postgres";
            _settings["Central:Database:ConnectionString"] = connection.ConnectionString;
        }

        foreach ((string key, string? value) in settings ?? [])
        {
            _settings[key] = value;
        }
    }

    public string DataDirectory { get; }

    public TestClock Clock { get; } = new();

    public ConcurrentQueue<string> Log { get; } = new();

    public T Get<T>()
        where T : notnull => Services.GetRequiredService<T>();

    public HttpClient Browser() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// <summary>A client with the token of a freshly enrolled device.</summary>
    public async Task<(HttpClient Client, EnrolResponse Device)> DeviceAsync(bool canWrite = true, string name = "Test computer")
    {
        NewEnrolmentCode code = await Get<DeviceService>().CreateEnrolmentCodeAsync(canWrite, AdminEmail);
        HttpClient client = CreateClient();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            SyncProtocol.BasePath + "/enrol", new EnrolRequest(code.Code, name, "0.1"), CentralJson.Options);
        response.EnsureSuccessStatusCode();
        EnrolResponse device = (await response.Content.ReadFromJsonAsync<EnrolResponse>(CentralJson.Options))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device.Token);
        return (client, device);
    }

    public async Task<string> StoreBlobAsync(byte[] content, string contentType = "application/octet-stream")
    {
        using var stream = new MemoryStream(content);
        BlobStore blobs = Get<BlobStore>();
        return (await blobs.SaveAsync(stream, null, contentType, blobs.MaxBytes)).Blob.Hash;
    }

    public static string HashOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>Posts a form the way a browser does: with the antiforgery token of the page that shows it.</summary>
    public static async Task<HttpResponseMessage> SubmitAsync(HttpClient browser, string page, string action, Dictionary<string, string> fields)
    {
        string html = await browser.GetStringAsync(page);
        Match token = TokenRegex().Match(html);
        Assert.True(token.Success, "The page has no antiforgery token.");
        var form = new Dictionary<string, string>(fields) { ["__RequestVerificationToken"] = token.Groups[1].Value };
        using var content = new FormUrlEncodedContent(form);
        return await browser.PostAsync(action, content);
    }

    public static Task<HttpResponseMessage> SignInAsync(HttpClient browser, string email = AdminEmail, string password = AdminPassword, string returnUrl = "") =>
        SubmitAsync(browser, "/login", "/account/login", new() { ["email"] = email, ["password"] = password, ["returnUrl"] = returnUrl });

    public static SongPayload Song(string title, params string[] lines) => new()
    {
        Title = title,
        Sections = [new Pfc.Domain.SongSection(Pfc.Domain.SectionKind.Verse, 1, lines.Length > 0 ? lines : ["Placeholder line one"])],
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        foreach ((string key, string? value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(logging => logging.AddProvider(new Capture(Log)));
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            if (_filter is not null)
            {
                services.AddSingleton(_filter);
            }
        });
    }

    public override async ValueTask DisposeAsync()
    {
        if (_settings.ContainsKey("Central:Database:ConnectionString") && _ownsData)
        {
            await using CentralDbContext db = await Get<IDbContextFactory<CentralDbContext>>().CreateDbContextAsync();
            await db.Database.EnsureDeletedAsync();
        }

        await base.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (_ownsData && Directory.Exists(DataDirectory))
        {
            try
            {
                Directory.Delete(DataDirectory, recursive: true);
            }
            catch (IOException)
            {
                // A temporary folder; the system removes it later.
            }
        }
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();

    private sealed class Capture(ConcurrentQueue<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{logLevel}: {formatter(state, exception)}");

        public void Dispose()
        {
        }
    }
}

/// <summary>Pretends that requests come from the given address (the test server has none).</summary>
internal sealed class RemoteAddress(IPAddress address) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, rest) =>
        {
            context.Connection.RemoteIpAddress = address;
            return rest(context);
        });
        next(app);
    };
}
