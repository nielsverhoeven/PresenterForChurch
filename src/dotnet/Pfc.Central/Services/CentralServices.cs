// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pfc.Central.Persistence;
using Pfc.Central.Resources;

namespace Pfc.Central.Services;

/// <summary>Registration of the database and the services.</summary>
public static class CentralServices
{
    public static IServiceCollection AddCentralServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<CentralOptions>()
            .Bind(configuration.GetSection(CentralOptions.Section))
            .Validate(o => o.Database.Provider is "sqlite" or "postgres", "Central:Database:Provider is \"sqlite\" or \"postgres\".")
            .Validate(o => o.Database.Provider != "postgres" || !string.IsNullOrWhiteSpace(o.Database.ConnectionString),
                "Central:Database:ConnectionString is required for postgres.")
            .Validate(o => o.MaxBlobMegabytes > 0, "Central:MaxBlobMegabytes must be positive.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.DataDirectory), "Central:DataDirectory is required.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContextFactory<CentralDbContext>((provider, builder) =>
        {
            CentralOptions options = provider.GetRequiredService<IOptions<CentralOptions>>().Value;
            if (options.Database.Provider == "postgres")
            {
                builder.UseNpgsql(options.Database.ConnectionString);
            }
            else
            {
                string file = Path.Combine(DataPaths.Resolve(options, provider.GetRequiredService<IHostEnvironment>()), "central.db");
                builder.UseSqlite(string.IsNullOrWhiteSpace(options.Database.ConnectionString) ? $"Data Source={file}" : options.Database.ConnectionString);
            }
        });

        services.AddSingleton<WriteGate>();
        services.AddSingleton<DatabaseInitializer>();
        services.AddSingleton<AuditLog>();
        services.AddSingleton<BlobStore>();
        services.AddSingleton<LibraryStore>();
        services.AddSingleton<MediaUploadService>();
        services.AddSingleton<SongSelectImportService>();
        services.AddSingleton<BibleFileReader>();
        services.AddSingleton<BibleDownloadService>();
        services.AddSingleton<UserService>();
        services.AddSingleton<DeviceService>();
        services.AddSingleton<LanguageService>();
        services.AddScoped<UiText>();
        services.AddSingleton<ApiKeyService>();
        services.AddSingleton<LibraryApiService>();
        services.AddHostedService<StartupService>();
        services.AddHostedService<BlobCleanupService>();

        // Cookie and antiforgery keys live next to the data, so that sessions survive a new container.
        services.AddDataProtection().SetApplicationName("pfc-central");
        services.AddOptions<KeyManagementOptions>().Configure<IOptions<CentralOptions>, IHostEnvironment, ILoggerFactory>(
            (keys, options, environment, loggers) => keys.XmlRepository = new FileSystemXmlRepository(
                Directory.CreateDirectory(Path.Combine(DataPaths.Resolve(options.Value, environment), "keys")), loggers));
        return services;
    }

    /// <summary>Runs before the server accepts requests: folders, schema, first admin, clean-up.</summary>
    private sealed class StartupService(
        DatabaseInitializer database, UserService users, BlobStore blobs, IOptions<CentralOptions> options, IHostEnvironment environment)
        : IHostedLifecycleService
    {
        public async Task StartingAsync(CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(DataPaths.Resolve(options.Value, environment));
            await database.InitializeAsync(cancellationToken);
            await users.BootstrapAsync(cancellationToken);
            await blobs.DeleteOrphansAsync(BlobCleanupService.Age, cancellationToken);
        }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
