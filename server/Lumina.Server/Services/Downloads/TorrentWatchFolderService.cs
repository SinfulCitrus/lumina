using Lumina.Server.Data;
using Lumina.Server.Models;

namespace Lumina.Server.Services.Downloads;

/// <summary>
/// Monitors an optional .torrent watch folder and auto-queues dropped .torrent files
/// using the global Download Policy (still subject to the fail-closed VPN Kill-Switch).
/// </summary>
public class TorrentWatchFolderService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly DownloadPolicyService _policyService;
    private readonly DownloadManagerService _downloadManager;
    private readonly ILogger<TorrentWatchFolderService> _logger;

    public TorrentWatchFolderService(
        IServiceScopeFactory scopeFactory,
        DownloadPolicyService policyService,
        DownloadManagerService downloadManager,
        ILogger<TorrentWatchFolderService> logger)
    {
        _scopeFactory = scopeFactory;
        _policyService = policyService;
        _downloadManager = downloadManager;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delaySeconds = 60;
            try
            {
                var policy = await _policyService.GetPolicyAsync(stoppingToken);
                var watchConfigured = policy.WatchFolderEnabled && !string.IsNullOrWhiteSpace(policy.WatchFolderPath);
                if (watchConfigured) delaySeconds = 5;

                if (watchConfigured && Directory.Exists(policy.WatchFolderPath))
                {
                    var torrentFiles = Directory.GetFiles(policy.WatchFolderPath, "*.torrent", SearchOption.TopDirectoryOnly);
                    if (torrentFiles.Length > 0)
                    {
                        var processedDir = Path.Combine(policy.WatchFolderPath, "processed");
                        Directory.CreateDirectory(processedDir);

                        foreach (var file in torrentFiles)
                        {
                            try
                            {
                                var bytes = await File.ReadAllBytesAsync(file, stoppingToken);
                                var info = MonoTorrentProvider.InspectTorrentBytes(bytes, policy.BlockDangerousExtensions);
                                var jobId = Guid.NewGuid();
                                var savedMeta = Path.Combine(_policyService.TorrentsMetaDir, $"{jobId:N}.torrent");
                                await File.WriteAllBytesAsync(savedMeta, bytes, stoppingToken);

                                var method = policy.DefaultTorrentBackend.Equals("QBittorrent", StringComparison.OrdinalIgnoreCase)
                                    ? DownloadMethod.TorrentQBittorrent
                                    : DownloadMethod.TorrentBuiltIn;

                                using var scope = _scopeFactory.CreateScope();
                                var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
                                db.DownloadJobs.Add(new DownloadJob
                                {
                                    Id = jobId,
                                    Name = info.Name,
                                    Method = method,
                                    InfoHash = info.InfoHash,
                                    TorrentFilePath = savedMeta,
                                    TargetLibraryId = policy.DefaultTargetLibraryId,
                                    StagingPath = Path.Combine(policy.StagingDir, jobId.ToString("N")),
                                    SequentialDownload = policy.SequentialByDefault,
                                    Status = DownloadStatus.Queued,
                                    StatusMessage = "Added from Watch Folder"
                                });
                                await db.SaveChangesAsync(stoppingToken);
                                _downloadManager.NotifyWork();

                                var dest = Path.Combine(processedDir, Path.GetFileName(file));
                                File.Move(file, dest, overwrite: true);
                                _logger.LogInformation("Watch folder queued torrent: {Name}", info.Name);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning("Watch folder failed on {File}: {Msg}", Path.GetFileName(file), ex.Message);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug("Watch folder tick error: {Msg}", ex.Message);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(delaySeconds), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
