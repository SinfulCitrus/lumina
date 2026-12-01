using Lumina.Server.Models;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Data;

public class LuminaDbContext : DbContext
{
    public LuminaDbContext(DbContextOptions<LuminaDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Library> Libraries => Set<Library>();
    public DbSet<Series> Series => Set<Series>();
    public DbSet<MediaItem> MediaItems => Set<MediaItem>();
    public DbSet<MediaVersion> MediaVersions => Set<MediaVersion>();
    public DbSet<WatchProgress> WatchProgresses => Set<WatchProgress>();
    public DbSet<UpscaleJob> UpscaleJobs => Set<UpscaleJob>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<UserFavorite> UserFavorites => Set<UserFavorite>();
    public DbSet<Collection> Collections => Set<Collection>();
    public DbSet<CollectionItem> CollectionItems => Set<CollectionItem>();
    public DbSet<DownloadJob> DownloadJobs => Set<DownloadJob>();
    public DbSet<ComputeNode> ComputeNodes => Set<ComputeNode>();
    public DbSet<StorageNode> StorageNodes => Set<StorageNode>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>()
            .HasIndex(u => u.Username)
            .IsUnique();

        modelBuilder.Entity<Library>()
            .HasIndex(l => l.Path);

        modelBuilder.Entity<Series>()
            .HasOne(s => s.Library)
            .WithMany(l => l.SeriesList)
            .HasForeignKey(s => s.LibraryId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<MediaItem>()
            .HasOne(m => m.Library)
            .WithMany(l => l.MediaItems)
            .HasForeignKey(m => m.LibraryId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<MediaItem>()
            .HasOne(m => m.Series)
            .WithMany(s => s.Episodes)
            .HasForeignKey(m => m.SeriesId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<MediaVersion>()
            .HasOne(v => v.MediaItem)
            .WithMany(m => m.Versions)
            .HasForeignKey(v => v.MediaItemId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<MediaVersion>()
            .HasIndex(v => v.FilePath);

        modelBuilder.Entity<WatchProgress>()
            .HasIndex(w => new { w.UserId, w.MediaItemId })
            .IsUnique();

        modelBuilder.Entity<UpscaleJob>()
            .HasOne(j => j.MediaItem)
            .WithMany(m => m.UpscaleJobs)
            .HasForeignKey(j => j.MediaItemId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UpscaleJob>()
            .HasIndex(j => new { j.Status, j.CreatedAt });

        modelBuilder.Entity<CollectionItem>()
            .HasOne(ci => ci.Collection)
            .WithMany(c => c.Items)
            .HasForeignKey(ci => ci.CollectionId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserFavorite>()
            .HasIndex(f => new { f.UserId, f.MediaItemId, f.SeriesId });

        modelBuilder.Entity<DownloadJob>()
            .HasIndex(d => new { d.Status, d.CreatedAt });

        modelBuilder.Entity<DownloadJob>()
            .HasIndex(d => d.InfoHash);
    }
}
