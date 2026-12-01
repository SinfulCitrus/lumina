using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Lumina.Server.Data;
using Lumina.Server.Hubs;
using Lumina.Server.Models;
using Lumina.Server.Services;
using Lumina.Server.Services.Compute;
using Lumina.Server.Services.Downloads;
using Lumina.Server.Services.Storage;
using Lumina.Server.Services.Upscaling;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.IdentityModel.Tokens;

var repoRoot = FindRepoRoot(Directory.GetCurrentDirectory()) ?? FindRepoRoot(AppContext.BaseDirectory);
var isPublishedExe = repoRoot is null;
var appRoot = repoRoot ?? AppContext.BaseDirectory;

var builder = isPublishedExe
    ? WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory,
        WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
    })
    : WebApplication.CreateBuilder(args);

var configuredData = builder.Configuration["Lumina:DataDir"];
var dataDir = string.IsNullOrWhiteSpace(configuredData) ? Path.Combine(appRoot, "data") : configuredData;
Directory.CreateDirectory(dataDir);
var dbPath = Path.Combine(dataDir, "lumina.db");

builder.Services.AddSingleton<SqlitePragmaInterceptor>();
builder.Services.AddDbContextPool<LuminaDbContext>((sp, opt) =>
    opt.UseSqlite(
        $"Data Source={dbPath}",
        sqlite => sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery))
       .AddInterceptors(sp.GetRequiredService<SqlitePragmaInterceptor>()));

builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<FfprobeService>();
builder.Services.AddHttpClient<TmdbService>();
builder.Services.AddHttpClient<SlmMediaClassifier>();
builder.Services.AddSingleton<LibraryScannerService>();

builder.Services.AddSingleton<HlsTranscodeManager>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HlsTranscodeManager>());

builder.Services.AddSingleton<IUpscaleEngine, FfmpegUpscaleEngine>();
builder.Services.AddSingleton<IUpscaleEngine, RealEsrganUpscaleEngine>();
builder.Services.AddSingleton<UpscaleWorkerService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpscaleWorkerService>());

builder.Services.AddHostedService<LanDiscoveryService>();
builder.Services.AddSingleton<LibraryWatcherService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LibraryWatcherService>());

// Downloads Hub (Security & Privacy First)
builder.Services.AddSingleton<DownloadPolicyService>();
builder.Services.AddHttpClient<VpnGuardService>();
builder.Services.AddSingleton<DownloadPostProcessor>();
builder.Services.AddSingleton<MonoTorrentProvider>();
builder.Services.AddSingleton<IDownloadProvider>(sp => sp.GetRequiredService<MonoTorrentProvider>());
builder.Services.AddSingleton<QBittorrentProvider>();
builder.Services.AddSingleton<IDownloadProvider>(sp => sp.GetRequiredService<QBittorrentProvider>());
builder.Services.AddHttpClient<HttpDownloadProvider>();
builder.Services.AddSingleton<IDownloadProvider>(sp => sp.GetRequiredService<HttpDownloadProvider>());
builder.Services.AddHttpClient<YtDlpDownloadProvider>();
builder.Services.AddSingleton<IDownloadProvider>(sp => sp.GetRequiredService<YtDlpDownloadProvider>());
builder.Services.AddSingleton<DownloadManagerService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DownloadManagerService>());
builder.Services.AddHostedService<TorrentWatchFolderService>();

// Distributed GPU Compute Node Registry & Remote Client
builder.Services.AddSingleton<ComputeTokenService>();
builder.Services.AddHttpClient<ComputeNodeRegistry>();
builder.Services.AddSingleton<ComputeNodeRegistry>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    return new ComputeNodeRegistry(
        sp.GetRequiredService<IServiceScopeFactory>(),
        sp.GetRequiredService<SettingsService>(),
        factory.CreateClient(nameof(ComputeNodeRegistry)),
        sp.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>(),
        sp.GetRequiredService<IConfiguration>(),
        sp.GetRequiredService<ILogger<ComputeNodeRegistry>>());
});
builder.Services.AddHostedService(sp => sp.GetRequiredService<ComputeNodeRegistry>());
builder.Services.AddHttpClient<RemoteComputeClient>(c => c.Timeout = Timeout.InfiniteTimeSpan);

// Distributed Storage Node Registry & Unified Access Facade
builder.Services.AddHttpClient<StorageNodeRegistry>();
builder.Services.AddSingleton<StorageNodeRegistry>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    return new StorageNodeRegistry(
        sp.GetRequiredService<IServiceScopeFactory>(),
        sp,
        sp.GetRequiredService<SettingsService>(),
        factory.CreateClient(nameof(StorageNodeRegistry)),
        sp.GetRequiredService<ILogger<StorageNodeRegistry>>());
});
builder.Services.AddHostedService(sp => sp.GetRequiredService<StorageNodeRegistry>());
builder.Services.AddHttpClient<StorageAccessService>(c => c.Timeout = Timeout.InfiniteTimeSpan);

// Bootstrap SQLite (WAL) + persistent JWT signing secret
var jwtSecret = BootstrapDatabaseAndSecret(dbPath, builder.Configuration["Lumina:JwtSecret"]);
builder.Services.AddSingleton(new JwtTokenService(jwtSecret));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = "Lumina.Server",
            ValidAudience = "Lumina.Client",
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret))
        };

        // Allow JWT in query string for SignalR, <video> Direct Play, HLS playlists, and WebVTT tracks
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"].FirstOrDefault()
                                  ?? context.Request.Query["token"].FirstOrDefault();
                if (!string.IsNullOrEmpty(accessToken))
                    context.Token = accessToken;
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddControllers()
    .AddJsonOptions(opt => opt.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddSignalR();
builder.Services.AddOpenApi();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.SetIsOriginAllowed(_ => true)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials());
});

var app = builder.Build();

app.UseCors();
app.MapOpenApi(); // Serves /openapi/v1.json natively in .NET 11

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        if (ctx.Context.Request.Path.StartsWithSegments("/assets"))
            ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
    }
});

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<EventsHub>("/hubs/events");

app.MapFallback(async context =>
{
    if (context.Request.Path.StartsWithSegments("/api") ||
        context.Request.Path.StartsWithSegments("/hubs") ||
        context.Request.Path.StartsWithSegments("/openapi"))
    {
        context.Response.StatusCode = 404;
        return;
    }

    var indexPath = Path.Combine(
        app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot"),
        "index.html");

    if (File.Exists(indexPath))
    {
        context.Response.ContentType = "text/html";
        await context.Response.SendFileAsync(indexPath);
    }
    else
    {
        context.Response.ContentType = "text/plain";
        await context.Response.WriteAsync("Lumina Media Server API (.NET 11) is running. Open /openapi/v1.json.");
    }
});

app.Run();

static string BootstrapDatabaseAndSecret(string dbPath, string? configuredSecret)
{
    var dbOpt = new DbContextOptionsBuilder<LuminaDbContext>()
        .UseSqlite($"Data Source={dbPath}")
        .Options;

    using var db = new LuminaDbContext(dbOpt);
    db.Database.EnsureCreated();
    db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    EnsureV2Schema(db);

    if (!string.IsNullOrWhiteSpace(configuredSecret) && configuredSecret.Length >= 32)
        return configuredSecret;

    if (db.AppSettings.Find("JwtSecret") is { Value.Length: > 0 } existing)
        return existing.Value;

    var generated = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
    db.AppSettings.Add(new AppSetting { Key = "JwtSecret", Value = generated });
    db.SaveChanges();
    return generated;
}

static void EnsureV2Schema(LuminaDbContext db)
{
    try { db.Database.ExecuteSqlRaw("ALTER TABLE MediaVersions ADD COLUMN ChaptersJson TEXT NOT NULL DEFAULT '[]';"); }
    catch { /* column already exists */ }

    db.Database.ExecuteSqlRaw("""
        CREATE TABLE IF NOT EXISTS UserFavorites (
            Id TEXT NOT NULL PRIMARY KEY,
            UserId TEXT NOT NULL,
            MediaItemId TEXT NULL,
            SeriesId TEXT NULL,
            CreatedAt TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS IX_UserFavorites_User ON UserFavorites (UserId, MediaItemId, SeriesId);
        CREATE TABLE IF NOT EXISTS Collections (
            Id TEXT NOT NULL PRIMARY KEY,
            UserId TEXT NOT NULL,
            Name TEXT NOT NULL,
            Description TEXT NULL,
            PinnedToHome INTEGER NOT NULL DEFAULT 0,
            CreatedAt TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS CollectionItems (
            Id TEXT NOT NULL PRIMARY KEY,
            CollectionId TEXT NOT NULL,
            MediaItemId TEXT NULL,
            SeriesId TEXT NULL,
            SortOrder INTEGER NOT NULL DEFAULT 0,
            AddedAt TEXT NOT NULL,
            FOREIGN KEY (CollectionId) REFERENCES Collections (Id) ON DELETE CASCADE
        );
        CREATE TABLE IF NOT EXISTS DownloadJobs (
            Id TEXT NOT NULL PRIMARY KEY,
            Name TEXT NOT NULL,
            Method INTEGER NOT NULL DEFAULT 0,
            SourceUri TEXT NOT NULL DEFAULT '',
            InfoHash TEXT NULL,
            ExternalId TEXT NULL,
            TorrentFilePath TEXT NULL,
            TargetLibraryId TEXT NULL,
            TargetSubfolder TEXT NULL,
            AutoImportOverride INTEGER NULL,
            TransferModeOverride INTEGER NULL,
            AutoScanOverride INTEGER NULL,
            AutoAiClassifyOverride INTEGER NULL,
            AutoUpscalePresetOverride TEXT NULL,
            AutoUpscaleMaxHeightOverride INTEGER NULL,
            MaxSeedRatioOverride REAL NULL,
            MaxSeedMinutesOverride INTEGER NULL,
            SequentialDownload INTEGER NOT NULL DEFAULT 0,
            YtDlpQuality TEXT NULL,
            YtDlpContainer TEXT NULL,
            Status INTEGER NOT NULL DEFAULT 0,
            ProgressPercent REAL NOT NULL DEFAULT 0,
            DownloadedBytes INTEGER NOT NULL DEFAULT 0,
            TotalBytes INTEGER NOT NULL DEFAULT 0,
            UploadedBytes INTEGER NOT NULL DEFAULT 0,
            DownloadSpeedBytesPerSec INTEGER NOT NULL DEFAULT 0,
            UploadSpeedBytesPerSec INTEGER NOT NULL DEFAULT 0,
            Seeders INTEGER NOT NULL DEFAULT 0,
            Leechers INTEGER NOT NULL DEFAULT 0,
            EtaSeconds REAL NULL,
            Ratio REAL NOT NULL DEFAULT 0,
            StagingPath TEXT NOT NULL DEFAULT '',
            ImportedPathsJson TEXT NOT NULL DEFAULT '[]',
            SelectedFilesJson TEXT NOT NULL DEFAULT '[]',
            StatusMessage TEXT NULL,
            ErrorMessage TEXT NULL,
            CreatedAt TEXT NOT NULL,
            StartedAt TEXT NULL,
            DownloadCompletedAt TEXT NULL,
            ImportedAt TEXT NULL,
            CompletedAt TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS IX_DownloadJobs_Status_CreatedAt ON DownloadJobs (Status, CreatedAt);
        CREATE INDEX IF NOT EXISTS IX_DownloadJobs_InfoHash ON DownloadJobs (InfoHash);
        CREATE TABLE IF NOT EXISTS ComputeNodes (
            Id TEXT NOT NULL PRIMARY KEY,
            Name TEXT NOT NULL,
            BaseUrl TEXT NOT NULL,
            EncryptedApiKey TEXT NOT NULL DEFAULT '',
            Priority INTEGER NOT NULL DEFAULT 1,
            IsEnabled INTEGER NOT NULL DEFAULT 1,
            EnableUpscaling INTEGER NOT NULL DEFAULT 1,
            EnableHlsTranscoding INTEGER NOT NULL DEFAULT 1,
            EnableSlm INTEGER NOT NULL DEFAULT 1,
            PathMappingsJson TEXT NOT NULL DEFAULT '[]',
            MacAddress TEXT NULL,
            CreatedAt TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS StorageNodes (
            Id TEXT NOT NULL PRIMARY KEY,
            Name TEXT NOT NULL,
            BaseUrl TEXT NOT NULL,
            EncryptedApiKey TEXT NOT NULL DEFAULT '',
            Priority INTEGER NOT NULL DEFAULT 1,
            IsEnabled INTEGER NOT NULL DEFAULT 1,
            AllowUpscaleOutputs INTEGER NOT NULL DEFAULT 1,
            AllowDownloadImports INTEGER NOT NULL DEFAULT 1,
            MacAddress TEXT NULL,
            CreatedAt TEXT NOT NULL
        );
        """);

    try { db.Database.ExecuteSqlRaw("ALTER TABLE UpscaleJobs ADD COLUMN AssignedNodeName TEXT NULL;"); }
    catch { /* column already exists */ }
    try { db.Database.ExecuteSqlRaw("ALTER TABLE Libraries ADD COLUMN StorageNodeId TEXT NULL;"); }
    catch { /* column already exists */ }
    try { db.Database.ExecuteSqlRaw("ALTER TABLE MediaVersions ADD COLUMN StorageNodeId TEXT NULL;"); }
    catch { /* column already exists */ }
}

static string? FindRepoRoot(string start)
{
    for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "Lumina.sln")))
            return dir.FullName;
    }
    return null;
}

public partial class Program { }
