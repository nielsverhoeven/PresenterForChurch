// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Pfc.Central.Persistence;

/// <summary>The database of the server. The model is provider neutral (SQLite and PostgreSQL).</summary>
public sealed class CentralDbContext(DbContextOptions<CentralDbContext> options) : DbContext(options)
{
    public DbSet<LibraryItem> Items => Set<LibraryItem>();
    public DbSet<BlobRecord> Blobs => Set<BlobRecord>();
    public DbSet<User> Users => Set<User>();
    public DbSet<UserPhoto> UserPhotos => Set<UserPhoto>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<EnrolmentCode> EnrolmentCodes => Set<EnrolmentCode>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<ServerState> State => Set<ServerState>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);

        // Stored as UTC ticks, so that ordering and comparing work the same on every provider.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<LibraryItem>(e =>
        {
            e.ToTable("items");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Revision).IsUnique();
            e.HasIndex(x => new { x.Kind, x.Deleted });
            e.HasIndex(x => x.BlobHash);
        });
        modelBuilder.Entity<BlobRecord>(e =>
        {
            e.ToTable("blobs");
            e.HasKey(x => x.Hash);
        });
        modelBuilder.Entity<User>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => new { x.ExternalIssuer, x.ExternalSubject }).IsUnique();
        });
        modelBuilder.Entity<UserPhoto>(e =>
        {
            e.ToTable("user_photos");
            e.HasKey(x => x.UserId);
            e.HasOne<User>().WithOne().HasForeignKey<UserPhoto>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<Device>(e =>
        {
            e.ToTable("devices");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TokenHash).IsUnique();
        });
        modelBuilder.Entity<EnrolmentCode>(e =>
        {
            e.ToTable("enrolment_codes");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CodeHash);
        });
        modelBuilder.Entity<ApiKey>(e =>
        {
            e.ToTable("api_keys");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.KeyHash).IsUnique();
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AuditEntry>(e =>
        {
            e.ToTable("audit");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.At);
        });
        modelBuilder.Entity<ServerState>(e =>
        {
            e.ToTable("server_state");
            e.HasKey(x => x.Key);
        });
    }

    private sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
        v => v.UtcTicks,
        v => new DateTimeOffset(v, TimeSpan.Zero));
}
