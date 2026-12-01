using System.Collections.Concurrent;
using Lumina.Storage.Core;
using Lumina.Storage.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace Lumina.Storage.Services;

/// <summary>
/// Watches all configured ShareRoots locally using FileSystemWatcher and records
/// video file events in a monotonic sequence buffer so Lumina.Server can auto-scan remote libraries.
/// Event-driven on ShareRoots changes so idle HDDs aren't polled every 5s.
/// </summary>
public class StorageWatcherService(
    StorageConfigService config,
    IHubContext<StorageHub> hub,
    ILogger<StorageWatcherService> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<StorageFileChangeDto> _events = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private long _seq;

    public long LatestSeq => Interlocked.Read(ref _seq);

    public StorageChangesResponseDto GetChangesSince(long sinceSeq)
    {
        var events = _events
            .Where(e => e.Seq > sinceSeq)
            .OrderBy(e => e.Seq)
            .ToList();
        return new StorageChangesResponseDto(LatestSeq, events);
    }

    public List<StorageFileChangeDto> GetRecentEvents(int max = 25) =>
        _events.OrderByDescending(e => e.Seq).Take(max).ToList();

    private void OnShareRootsChanged()
    {
        try { if (_signal.CurrentCount == 0) _signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        config.ShareRootsChanged += OnShareRootsChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    SyncWatchers();
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Storage watcher sync error");
                }

                try { await _signal.WaitAsync(TimeSpan.FromMinutes(5), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            config.ShareRootsChanged -= OnShareRootsChanged;
        }
    }

    private void SyncWatchers()
    {
        var roots = config.GetShareRootEntries();
        var activeIds = roots.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var stale in _watchers.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            if (_watchers.TryRemove(stale, out var w)) w.Dispose();
        }

        foreach (var (id, path) in roots)
        {
            if (_watchers.ContainsKey(id) || !Directory.Exists(path)) continue;
            try
            {
                var fsw = new FileSystemWatcher(path)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.CreationTime,
                    EnableRaisingEvents = true
                };

                void Record(string fullPath, string eventType)
                {
                    if (!StorageMediaInspector.VideoExtensions.Contains(Path.GetExtension(fullPath)))
                        return;

                    var nextSeq = Interlocked.Increment(ref _seq);
                    var dto = new StorageFileChangeDto(nextSeq, path, fullPath, eventType, DateTime.UtcNow);
                    _events.Enqueue(dto);
                    while (_events.Count > 500 && _events.TryDequeue(out _)) { }
                    _ = hub.Clients.All.SendAsync("StorageEvent", dto);
                }

                fsw.Created += (_, e) => Record(e.FullPath, "Created");
                fsw.Renamed += (_, e) => Record(e.FullPath, "Renamed");
                fsw.Deleted += (_, e) => Record(e.FullPath, "Deleted");
                _watchers[id] = fsw;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not watch share root {Path}", path);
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
