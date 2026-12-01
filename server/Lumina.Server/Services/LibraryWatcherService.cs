using System.Collections.Concurrent;
using Lumina.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Services;

/// <summary>
/// Watches all configured media library folders for newly added video files and triggers
/// a debounced background scan automatically. Event-driven on library CRUD & file changes.
/// </summary>
public sealed class LibraryWatcherService(
    IServiceScopeFactory scopeFactory,
    LibraryScannerService scanner,
    ILogger<LibraryWatcherService> logger) : BackgroundService
{
    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".m4v", ".ts", ".wmv"
    };

    private readonly ConcurrentDictionary<Guid, FileSystemWatcher> _watchers = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _pendingScans = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private volatile bool _syncNeeded = true;

    public void NotifyLibrariesChanged()
    {
        _syncNeeded = true;
        Wake();
    }

    private void Wake()
    {
        try { if (_signal.CurrentCount == 0) _signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_syncNeeded)
                {
                    _syncNeeded = false;
                    await SyncWatchersAsync(stoppingToken);
                }
                FlushDebouncedScans();
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Library watcher sync iteration failed");
            }

            try
            {
                var delay = _pendingScans.IsEmpty ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(1);
                await _signal.WaitAsync(delay, stoppingToken);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task SyncWatchersAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var libs = await db.Libraries.AsNoTracking().ToListAsync(ct);
        var activeIds = libs.Select(l => l.Id).ToHashSet();

        foreach (var staleId in _watchers.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            if (_watchers.TryRemove(staleId, out var w)) w.Dispose();
        }

        foreach (var lib in libs)
        {
            if (lib.StorageNodeId.HasValue) continue;
            if (_watchers.ContainsKey(lib.Id) || !Directory.Exists(lib.Path)) continue;
            try
            {
                var fsw = new FileSystemWatcher(lib.Path)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.CreationTime,
                    EnableRaisingEvents = true
                };

                void OnChanged(object sender, FileSystemEventArgs e)
                {
                    if (VideoExts.Contains(Path.GetExtension(e.FullPath)))
                    {
                        _pendingScans[lib.Id] = DateTime.UtcNow.AddSeconds(5);
                        Wake();
                    }
                }

                fsw.Created += OnChanged;
                fsw.Renamed += (s, e) => OnChanged(s, e);
                _watchers[lib.Id] = fsw;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not watch library path {Path}", lib.Path);
            }
        }
    }

    private void FlushDebouncedScans()
    {
        var now = DateTime.UtcNow;
        foreach (var (libId, dueAt) in _pendingScans.ToList())
        {
            if (dueAt <= now && _pendingScans.TryRemove(libId, out _))
            {
                logger.LogInformation("Live folder watcher detected new video(s) in library {LibraryId}; triggering scan.", libId);
                _ = scanner.StartScanInBackground(libId);
            }
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var w in _watchers.Values) w.Dispose();
        _watchers.Clear();
        return base.StopAsync(cancellationToken);
    }
}
