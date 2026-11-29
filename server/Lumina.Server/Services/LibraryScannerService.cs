using System.Collections.Concurrent;
using System.Text.Json;
using Lumina.Server.Data;
using Lumina.Server.Hubs;
using Lumina.Server.Models;
using Lumina.Server.Services.Storage;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Services;

public class LibraryScannerService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".m4v", ".ts", ".wmv"
    };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly StorageAccessService _storageAccess;
    private readonly FfprobeService _ffprobe;
    private readonly TmdbService _tmdb;
    private readonly SettingsService _settings;
    private readonly SlmMediaClassifier _slm;
    private readonly IHubContext<EventsHub> _hub;
    private readonly ILogger<LibraryScannerService> _logger;
    private readonly ConcurrentDictionary<Guid, bool> _activeScans = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _libraryLocks = new();

    public LibraryScannerService(
        IServiceScopeFactory scopeFactory,
        StorageAccessService storageAccess,
        FfprobeService ffprobe,
        TmdbService tmdb,
        SettingsService settings,
        SlmMediaClassifier slm,
        IHubContext<EventsHub> hub,
        ILogger<LibraryScannerService> logger)
    {
        _scopeFactory = scopeFactory;
        _storageAccess = storageAccess;
        _ffprobe = ffprobe;
        _tmdb = tmdb;
        _settings = settings;
        _slm = slm;
        _hub = hub;
        _logger = logger;
    }

    public bool IsScanning(Guid libraryId) => _activeScans.ContainsKey(libraryId);

    public Task StartScanInBackground(Guid libraryId)
    {
        if (!_activeScans.TryAdd(libraryId, true))
            return Task.CompletedTask;

        _ = Task.Run(async () =>
        {
            try
            {
                await ScanLibraryAsync(libraryId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Library scan failed for {LibraryId}", libraryId);
            }
            finally
            {
                _activeScans.TryRemove(libraryId, out _);
            }
        });

        return Task.CompletedTask;
    }

    public async Task<int> ScanLibraryAsync(Guid libraryId, CancellationToken ct = default)
    {
        var gate = _libraryLocks.GetOrAdd(libraryId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            return await ScanLibraryCoreAsync(libraryId, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<int> ScanLibraryCoreAsync(Guid libraryId, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var library = await db.Libraries.FindAsync([libraryId], ct);
        if (library == null || (!library.StorageNodeId.HasValue && !Directory.Exists(library.Path)))
            return 0;

        var enumerated = await _storageAccess.EnumerateVideoFilesAsync(library.StorageNodeId, library.Path, ct);
        var files = enumerated.Select(f => f.FullPath).ToList();

        var folderCounters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var existingList = await db.MediaVersions
            .Where(v => v.IsOriginal && v.MediaItem.LibraryId == libraryId && v.StorageNodeId == library.StorageNodeId)
            .Select(v => v.FilePath)
            .ToListAsync(ct);
        var existingPaths = new HashSet<string>(existingList, StringComparer.OrdinalIgnoreCase);

        // Optional SLM batch classification for newly discovered files (groups by folder, unloads VRAM right after)
        var slmResults = new Dictionary<string, SlmClassifiedFile>(StringComparer.OrdinalIgnoreCase);
        var newFiles = files.Where(f => !existingPaths.Contains(f)).ToList();
        if (newFiles.Count > 0)
        {
            using var slmSession = await _slm.OpenSessionAsync(ct);
            if (slmSession is not null)
            {
                foreach (var folderGroup in newFiles.GroupBy(f => Path.GetDirectoryName(f) ?? string.Empty))
                {
                    var groupList = folderGroup.ToList();
                    var relFolder = Path.GetRelativePath(library.Path, folderGroup.Key);
                    var label = relFolder == "." ? library.Name : relFolder.Replace('\\', '/');

                    await _hub.Clients.All.SendAsync("ScanProgress", new
                    {
                        libraryId,
                        libraryName = library.Name,
                        current = 0,
                        total = files.Count,
                        file = $"AI classifying {label} ({groupList.Count} files)..."
                    }, ct);

                    var classified = await slmSession.ClassifyFolderAsync(
                        label,
                        library.Type.ToString(),
                        groupList.Select(Path.GetFileName).Cast<string>().ToList(),
                        ct);

                    foreach (var (idx, info) in classified)
                    {
                        if (idx >= 0 && idx < groupList.Count)
                            slmResults[groupList[idx]] = info;
                    }
                }
            }
        }

        int addedCount = 0;
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var filePath = files[i];
            var dirKey = Path.GetDirectoryName(filePath) ?? string.Empty;
            var epIndex = folderCounters.TryGetValue(dirKey, out var cur) ? cur + 1 : 1;
            folderCounters[dirKey] = epIndex;

            await _hub.Clients.All.SendAsync("ScanProgress", new
            {
                libraryId,
                libraryName = library.Name,
                current = i + 1,
                total = files.Count,
                file = Path.GetFileName(filePath)
            }, ct);

            if (existingPaths.Contains(filePath))
                continue;

            var parsed = slmResults.TryGetValue(filePath, out var ai)
                ? ToParsed(ai, epIndex)
                : MediaFilenameParser.Parse(filePath, library.Type == LibraryType.TvShows, library.Path, epIndex);
            var isTvItem = slmResults.TryGetValue(filePath, out var aiKind)
                ? aiKind.Kind.Equals("tv", StringComparison.OrdinalIgnoreCase)
                : library.Type == LibraryType.TvShows;
            var probe = await _storageAccess.ProbeAsync(library.StorageNodeId, filePath, _ffprobe, ct);

            Series? series = null;
            if (isTvItem && !string.IsNullOrWhiteSpace(parsed.SeriesTitle))
            {
                series = await db.Series.FirstOrDefaultAsync(
                    s => s.LibraryId == libraryId && s.Title.ToLower() == parsed.SeriesTitle.ToLower(), ct);

                if (series == null)
                {
                    series = new Series
                    {
                        LibraryId = libraryId,
                        Title = parsed.SeriesTitle
                    };

                    var tmdbSeries = await _tmdb.SearchTvAsync(series.Title, series.Id, ct);
                    if (tmdbSeries != null)
                    {
                        series.TmdbId = tmdbSeries.TmdbId;
                        series.Overview = tmdbSeries.Overview;
                        series.Year = tmdbSeries.Year;
                        series.Rating = tmdbSeries.Rating;
                        series.PosterPath = tmdbSeries.PosterLocalPath;
                        series.BackdropPath = tmdbSeries.BackdropLocalPath;
                        series.GenresJson = JsonSerializer.Serialize(tmdbSeries.Genres);
                    }

                    db.Series.Add(series);
                    await db.SaveChangesAsync(ct);
                }
            }

            var item = new MediaItem
            {
                LibraryId = libraryId,
                SeriesId = series?.Id,
                SeasonNumber = parsed.SeasonNumber,
                EpisodeNumber = parsed.EpisodeNumber,
                Title = parsed.Title,
                Year = parsed.Year,
                DurationSeconds = probe.DurationSeconds
            };

            if (library.Type == LibraryType.Movies)
            {
                var tmdbMovie = await _tmdb.SearchMovieAsync(item.Title, item.Year, item.Id, ct);
                if (tmdbMovie != null)
                {
                    item.TmdbId = tmdbMovie.TmdbId;
                    item.Title = string.IsNullOrWhiteSpace(tmdbMovie.Title) ? item.Title : tmdbMovie.Title;
                    item.Overview = tmdbMovie.Overview;
                    item.Year = tmdbMovie.Year ?? item.Year;
                    item.Rating = tmdbMovie.Rating;
                    item.PosterPath = tmdbMovie.PosterLocalPath;
                    item.BackdropPath = tmdbMovie.BackdropLocalPath;
                    item.GenresJson = JsonSerializer.Serialize(tmdbMovie.Genres);
                }
            }

            // Always ensure a local thumbnail fallback exists if TMDB poster wasn't fetched
            if (string.IsNullOrEmpty(item.PosterPath))
            {
                var thumbPath = Path.Combine(_settings.ImagesDir, $"{item.Id}_thumb.jpg");
                var generated = await _storageAccess.GenerateThumbnailToFileAsync(
                    library.StorageNodeId, filePath, probe.DurationSeconds, thumbPath, _ffprobe, ct);
                item.PosterPath = generated;
                item.BackdropPath ??= generated;

                if (series != null && string.IsNullOrEmpty(series.PosterPath) && generated != null)
                {
                    series.PosterPath = generated;
                    series.BackdropPath ??= generated;
                }
            }

            var resLabel = probe.Height > 0 ? $"Original ({probe.Height}p)" : "Original";
            var version = new MediaVersion
            {
                MediaItem = item,
                Label = resLabel,
                FilePath = filePath,
                StorageNodeId = library.StorageNodeId,
                IsOriginal = true,
                Width = probe.Width,
                Height = probe.Height,
                FrameRate = probe.FrameRate,
                VideoCodec = probe.VideoCodec,
                AudioCodec = probe.AudioCodec,
                Bitrate = probe.Bitrate,
                FileSizeBytes = probe.FileSizeBytes,
                SubtitlesJson = JsonSerializer.Serialize(probe.Subtitles),
                AudioTracksJson = JsonSerializer.Serialize(probe.AudioTracks),
                ChaptersJson = JsonSerializer.Serialize(probe.Chapters)
            };

            db.MediaItems.Add(item);
            db.MediaVersions.Add(version);
            await db.SaveChangesAsync(ct);
            addedCount++;

            // Auto-upscale rule check
            if (library.AutoUpscaleEnabled &&
                !string.IsNullOrWhiteSpace(library.DefaultUpscalePreset) &&
                probe.Height > 0 &&
                probe.Height <= library.AutoUpscaleMaxSourceHeight)
            {
                var preset = Upscaling.UpscalePresetCatalog.GetById(library.DefaultUpscalePreset);
                if (preset != null)
                {
                    var targetHeight = preset.TargetHeight ?? (probe.Height * (preset.ScaleFactor ?? 2));
                    db.UpscaleJobs.Add(new UpscaleJob
                    {
                        MediaItemId = item.Id,
                        SourceVersionId = version.Id,
                        Engine = preset.Engine,
                        PresetId = preset.Id,
                        TargetHeight = targetHeight,
                        Status = UpscaleJobStatus.Queued,
                        CurrentStage = "Queued (Auto-Upscale)"
                    });
                    await db.SaveChangesAsync(ct);
                }
            }
        }

        library.LastScannedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        await _hub.Clients.All.SendAsync("LibraryUpdated", new
        {
            libraryId,
            libraryName = library.Name,
            addedCount,
            totalFiles = files.Count
        }, ct);

        return addedCount;
    }

    /// <summary>
    /// Switches a library between Movies and TV Shows in place, preserving all upscaled versions and watch history.
    /// </summary>
    public async Task ReclassifyLibraryAsync(Guid libraryId, LibraryType newType, CancellationToken ct = default)
    {
        var gate = _libraryLocks.GetOrAdd(libraryId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var library = await db.Libraries.FindAsync([libraryId], ct);
            if (library is null) return;

            library.Type = newType;
            var items = await db.MediaItems
                .Include(m => m.Versions)
                .Where(m => m.LibraryId == libraryId)
                .ToListAsync(ct);

            var ordered = items
                .Select(m => (Item: m, File: (m.Versions.FirstOrDefault(v => v.IsOriginal) ?? m.Versions.FirstOrDefault())?.FilePath ?? m.Title))
                .OrderBy(x => Path.GetDirectoryName(x.File), NaturalStringComparer.Instance)
                .ThenBy(x => Path.GetFileName(x.File), NaturalStringComparer.Instance)
                .ToList();

            var folderCounters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            if (newType == LibraryType.Movies)
            {
                foreach (var (item, file) in ordered)
                {
                    var parsed = MediaFilenameParser.Parse(file, isTvLibrary: false, library.Path);
                    item.SeriesId = null;
                    item.SeasonNumber = null;
                    item.EpisodeNumber = null;
                    item.Title = parsed.Title;
                    item.Year ??= parsed.Year;
                }

                var oldSeries = await db.Series.Where(s => s.LibraryId == libraryId).ToListAsync(ct);
                db.Series.RemoveRange(oldSeries);
            }
            else
            {
                var seriesCache = (await db.Series.Where(s => s.LibraryId == libraryId).ToListAsync(ct))
                    .ToDictionary(s => s.Title, StringComparer.OrdinalIgnoreCase);

                foreach (var (item, file) in ordered)
                {
                    var dirKey = Path.GetDirectoryName(file) ?? string.Empty;
                    var epIndex = folderCounters.TryGetValue(dirKey, out var cur) ? cur + 1 : 1;
                    folderCounters[dirKey] = epIndex;

                    var parsed = MediaFilenameParser.Parse(file, isTvLibrary: true, library.Path, epIndex);
                    var seriesName = string.IsNullOrWhiteSpace(parsed.SeriesTitle) ? library.Name : parsed.SeriesTitle;

                    if (!seriesCache.TryGetValue(seriesName, out var series))
                    {
                        series = new Series
                        {
                            LibraryId = libraryId,
                            Title = seriesName,
                            PosterPath = item.PosterPath,
                            BackdropPath = item.BackdropPath ?? item.PosterPath
                        };
                        db.Series.Add(series);
                        seriesCache[seriesName] = series;
                    }
                    else if (string.IsNullOrEmpty(series.PosterPath) && !string.IsNullOrEmpty(item.PosterPath))
                    {
                        series.PosterPath = item.PosterPath;
                        series.BackdropPath ??= item.BackdropPath ?? item.PosterPath;
                    }

                    item.Series = series;
                    item.SeasonNumber = parsed.SeasonNumber ?? 1;
                    item.EpisodeNumber = parsed.EpisodeNumber ?? epIndex;
                    item.Title = parsed.Title;
                }
            }

            await db.SaveChangesAsync(ct);

            await _hub.Clients.All.SendAsync("LibraryUpdated", new
            {
                libraryId,
                libraryName = library.Name,
                addedCount = 0,
                totalFiles = ordered.Count
            }, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Runs the SLM Smart Classifier across all existing items in a library (grouped by folder),
    /// updating series/season/episode/title metadata in place while preserving watch progress and upscaled versions.
    /// </summary>
    public async Task<int> AiReclassifyLibraryAsync(Guid libraryId, CancellationToken ct = default)
    {
        var gate = _libraryLocks.GetOrAdd(libraryId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            using var slmSession = await _slm.OpenSessionAsync(ct)
                ?? throw new InvalidOperationException("AI Smart Classifier (SLM) is disabled or not installed. Enable it in Settings & LAN (and run setup-slm.cmd or configure an Ollama URL).");

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var library = await db.Libraries.FindAsync([libraryId], ct);
            if (library is null) return 0;

            var items = await db.MediaItems
                .Include(m => m.Versions)
                .Where(m => m.LibraryId == libraryId)
                .ToListAsync(ct);

            var seriesCache = (await db.Series.Where(s => s.LibraryId == libraryId).ToListAsync(ct))
                .ToDictionary(s => s.Title, StringComparer.OrdinalIgnoreCase);

            var ordered = items
                .Select(m => (Item: m, File: (m.Versions.FirstOrDefault(v => v.IsOriginal) ?? m.Versions.FirstOrDefault())?.FilePath ?? m.Title))
                .OrderBy(x => Path.GetDirectoryName(x.File), NaturalStringComparer.Instance)
                .ThenBy(x => Path.GetFileName(x.File), NaturalStringComparer.Instance)
                .ToList();

            int updated = 0;
            foreach (var group in ordered.GroupBy(x => Path.GetDirectoryName(x.File) ?? string.Empty))
            {
                var groupList = group.ToList();
                var relFolder = Path.GetRelativePath(library.Path, group.Key);
                var label = relFolder == "." ? library.Name : relFolder.Replace('\\', '/');

                await _hub.Clients.All.SendAsync("ScanProgress", new
                {
                    libraryId,
                    libraryName = library.Name,
                    current = updated,
                    total = ordered.Count,
                    file = $"AI classifying {label} ({groupList.Count} files)..."
                }, ct);

                var classified = await slmSession.ClassifyFolderAsync(
                    label,
                    library.Type.ToString(),
                    groupList.Select(x => Path.GetFileName(x.File)).ToList(),
                    ct);

                for (int i = 0; i < groupList.Count; i++)
                {
                    if (!classified.TryGetValue(i, out var ai)) continue;
                    var item = groupList[i].Item;
                    var isTv = ai.Kind.Equals("tv", StringComparison.OrdinalIgnoreCase);

                    item.Title = ai.Title;
                    item.Year = ai.Year ?? item.Year;

                    if (isTv && !string.IsNullOrWhiteSpace(ai.SeriesTitle))
                    {
                        if (!seriesCache.TryGetValue(ai.SeriesTitle, out var series))
                        {
                            series = new Series
                            {
                                LibraryId = libraryId,
                                Title = ai.SeriesTitle,
                                PosterPath = item.PosterPath,
                                BackdropPath = item.BackdropPath ?? item.PosterPath
                            };
                            db.Series.Add(series);
                            seriesCache[ai.SeriesTitle] = series;
                        }
                        item.Series = series;
                        item.SeasonNumber = ai.Season ?? 1;
                        item.EpisodeNumber = ai.Episode ?? (i + 1);
                    }
                    else
                    {
                        item.SeriesId = null;
                        item.SeasonNumber = null;
                        item.EpisodeNumber = null;
                    }
                    updated++;
                }
            }

            // Save reassignments first so empty-series check sees the updated episode links
            await db.SaveChangesAsync(ct);

            // Clean up any series with 0 remaining episodes
            var emptySeries = await db.Series
                .Where(s => s.LibraryId == libraryId && !s.Episodes.Any())
                .ToListAsync(ct);
            if (emptySeries.Count > 0)
            {
                db.Series.RemoveRange(emptySeries);
                await db.SaveChangesAsync(ct);
            }

            await _hub.Clients.All.SendAsync("LibraryUpdated", new
            {
                libraryId,
                libraryName = library.Name,
                addedCount = 0,
                totalFiles = ordered.Count
            }, ct);

            return updated;
        }
        finally
        {
            gate.Release();
        }
    }

    private static ParsedMediaFilename ToParsed(SlmClassifiedFile ai, int fallbackEp)
    {
        var isTv = ai.Kind.Equals("tv", StringComparison.OrdinalIgnoreCase);
        return new ParsedMediaFilename(
            Title: ai.Title,
            Year: ai.Year,
            SeriesTitle: isTv ? ai.SeriesTitle : null,
            SeasonNumber: isTv ? (ai.Season ?? 1) : null,
            EpisodeNumber: isTv ? (ai.Episode ?? fallbackEp) : null);
    }
}
