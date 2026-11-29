using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services.Storage;
using Lumina.Server.Services.Upscaling;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Services.Downloads;

public record PostProcessResult(bool Success, List<string> ImportedPaths, string Message, bool ThreatDetected = false);

public class DownloadPostProcessor
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly LibraryScannerService _scanner;
    private readonly UpscaleWorkerService _upscaleWorker;
    private readonly StorageAccessService _storageAccess;
    private readonly ILogger<DownloadPostProcessor> _logger;

    private const long MaxZipExtractBytes = 100L * 1024 * 1024 * 1024; // 100 GB zip-bomb guard

    public DownloadPostProcessor(
        IServiceScopeFactory scopeFactory,
        LibraryScannerService scanner,
        UpscaleWorkerService upscaleWorker,
        StorageAccessService storageAccess,
        ILogger<DownloadPostProcessor> logger)
    {
        _scopeFactory = scopeFactory;
        _scanner = scanner;
        _upscaleWorker = upscaleWorker;
        _storageAccess = storageAccess;
        _logger = logger;
    }

    public async Task<PostProcessResult> ProcessAsync(
        DownloadJob job,
        DownloadPolicyDto policy,
        bool isStillSeeding,
        CancellationToken ct = default)
    {
        var stagingDir = ResolveEffectiveStagingPath(job, policy);
        if (string.IsNullOrWhiteSpace(stagingDir) || !Directory.Exists(stagingDir))
            return new PostProcessResult(false, [], "Staging directory not found.");

        // 1. Optional Windows Defender pre-import scan
        if (policy.ScanWithDefenderBeforeImport)
        {
            var (clean, defMsg) = await DownloadSecurityValidator.ScanWithWindowsDefenderAsync(stagingDir, ct);
            if (!clean)
            {
                _logger.LogWarning("Defender blocked import for job {Id}: {Msg}", job.Id, defMsg);
                return new PostProcessResult(false, [], defMsg, ThreatDetected: true);
            }
        }

        // 2. Delete dangerous executables from staging if blocked & not seeding
        if (policy.BlockDangerousExtensions && !isStillSeeding)
        {
            foreach (var file in Directory.GetFiles(stagingDir, "*", SearchOption.AllDirectories))
            {
                if (DownloadSecurityValidator.IsBlockedDangerousFile(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }

        // 3. Optional safe .zip extraction (Zip-Slip & size guarded)
        if (policy.ExtractZipArchives)
        {
            foreach (var zipFile in Directory.GetFiles(stagingDir, "*.zip", SearchOption.AllDirectories))
            {
                ExtractZipSafely(zipFile, Path.GetDirectoryName(zipFile)!, policy.BlockDangerousExtensions);
            }
        }

        // 4. Resolve target library
        var targetLibraryId = job.TargetLibraryId ?? policy.DefaultTargetLibraryId;
        Library? library = null;
        if (targetLibraryId.HasValue)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            library = await db.Libraries.FindAsync([targetLibraryId.Value], ct);
        }

        if (library is null)
            return new PostProcessResult(false, [], "No target Lumina Library selected for import.");

        // 5. Collect eligible media & subtitle files (strict allowlist)
        var allFiles = Directory.GetFiles(stagingDir, "*", SearchOption.AllDirectories);
        var videoCandidates = allFiles.Where(DownloadSecurityValidator.IsAllowedVideo).ToList();
        var selectedVideos = policy.FilterJunkFiles
            ? videoCandidates.Where(f => !DownloadSecurityValidator.IsLikelySampleOrJunk(f, new FileInfo(f).Length, policy.MinVideoSizeMb)).ToList()
            : videoCandidates;

        // If every video was smaller than MinVideoSizeMb (e.g. short clip), keep all valid videos
        if (selectedVideos.Count == 0 && videoCandidates.Count > 0)
            selectedVideos = videoCandidates;

        var filesToImport = new List<string>(selectedVideos);
        if (policy.KeepSubtitles)
        {
            filesToImport.AddRange(allFiles.Where(DownloadSecurityValidator.IsAllowedSubtitle));
        }

        if (filesToImport.Count == 0)
            return new PostProcessResult(false, [], "No valid video or subtitle files found in download.");

        // 6. Compute destination folder inside library (traversal-safe)
        var subFolder = !string.IsNullOrWhiteSpace(job.TargetSubfolder)
            ? job.TargetSubfolder
            : (policy.CreateSubfolderPerDownload ? DownloadSecurityValidator.SanitizeFileName(job.Name) : string.Empty);

        var effectiveMode = job.TransferModeOverride ?? policy.TransferMode;
        if (isStillSeeding && effectiveMode == DownloadTransferMode.Move)
            effectiveMode = DownloadTransferMode.Hardlink; // Never break active seeding!

        var importedPaths = new List<string>();
        if (library.StorageNodeId.HasValue)
        {
            var sep = library.Path.Contains('\\') ? '\\' : '/';
            var safeSub = string.IsNullOrWhiteSpace(subFolder)
                ? string.Empty
                : string.Join(sep, subFolder.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
                    .Where(seg => seg is not "." and not "..")
                    .Select(DownloadSecurityValidator.SanitizeFileName));
            var remoteDestRoot = string.IsNullOrWhiteSpace(safeSub)
                ? library.Path.TrimEnd('\\', '/')
                : $"{library.Path.TrimEnd('\\', '/')}{sep}{safeSub}";

            foreach (var srcFile in filesToImport)
            {
                ct.ThrowIfCancellationRequested();
                if (policy.BlockDangerousExtensions && DownloadSecurityValidator.IsBlockedDangerousFile(srcFile))
                    continue;

                var rel = filesToImport.Count == 1
                    ? Path.GetFileName(srcFile)
                    : string.Join(sep, Path.GetRelativePath(stagingDir, srcFile)
                        .Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
                        .Where(seg => seg is not "." and not ".."));

                var remoteDest = $"{remoteDestRoot}{sep}{rel}";
                await _storageAccess.UploadFileToNodeAsync(library.StorageNodeId.Value, remoteDest, srcFile, ct);
                importedPaths.Add(remoteDest);

                if (effectiveMode == DownloadTransferMode.Move && !isStillSeeding)
                {
                    try { File.Delete(srcFile); } catch { }
                }
            }
        }
        else
        {
            var destRoot = string.IsNullOrWhiteSpace(subFolder)
                ? library.Path
                : DownloadSecurityValidator.ValidateSafeChildPath(library.Path, subFolder);
            Directory.CreateDirectory(destRoot);

            foreach (var srcFile in filesToImport)
            {
                ct.ThrowIfCancellationRequested();
                if (policy.BlockDangerousExtensions && DownloadSecurityValidator.IsBlockedDangerousFile(srcFile))
                    continue;

                var rel = Path.GetRelativePath(stagingDir, srcFile);
                var safeDest = filesToImport.Count == 1
                    ? DownloadSecurityValidator.ValidateSafeChildPath(destRoot, Path.GetFileName(srcFile))
                    : DownloadSecurityValidator.ValidateSafeChildPath(destRoot, rel);

                Directory.CreateDirectory(Path.GetDirectoryName(safeDest)!);
                safeDest = EnsureUniquePath(safeDest);

                TransferFile(srcFile, safeDest, effectiveMode);
                importedPaths.Add(safeDest);
            }
        }

        // 8. Clean up empty staging dirs if moved
        if (policy.CleanEmptyStagingDirs && effectiveMode == DownloadTransferMode.Move && !isStillSeeding)
        {
            TryCleanEmptyDirs(stagingDir);
        }

        // 9. Trigger Library Scan (+ optional AI Classify)
        var autoScan = job.AutoScanOverride ?? policy.AutoScanLibrary;
        if (autoScan)
        {
            try
            {
                await _scanner.ScanLibraryAsync(library.Id, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Post-download library scan failed: {Msg}", ex.Message);
            }

            var autoAi = job.AutoAiClassifyOverride ?? policy.AutoAiClassify;
            if (autoAi && library.Type == LibraryType.TvShows)
            {
                try
                {
                    await _scanner.AiReclassifyLibraryAsync(library.Id, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Post-download AI classify failed: {Msg}", ex.Message);
                }
            }
        }

        // 10. Optional Auto-Upscale Hook
        var upscalePresetId = !string.IsNullOrWhiteSpace(job.AutoUpscalePresetOverride)
            ? job.AutoUpscalePresetOverride
            : (policy.AutoUpscaleEnabled ? policy.AutoUpscalePresetId : null);

        if (!string.IsNullOrWhiteSpace(upscalePresetId))
        {
            var preset = UpscalePresetCatalog.GetById(upscalePresetId);
            if (preset is not null)
            {
                var maxH = job.AutoUpscaleMaxHeightOverride ?? policy.AutoUpscaleMaxSourceHeight;
                await EnqueueAutoUpscalesAsync(importedPaths, preset, maxH, ct);
            }
        }

        return new PostProcessResult(true, importedPaths, $"Imported {importedPaths.Count} file(s) into {library.Name}.");
    }

    private async Task EnqueueAutoUpscalesAsync(
        List<string> importedPaths,
        UpscalePresetDefinition preset,
        int maxSourceHeight,
        CancellationToken ct)
    {
        var videoPaths = importedPaths.Where(DownloadSecurityValidator.IsAllowedVideo).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (videoPaths.Count == 0) return;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var versions = await db.MediaVersions
            .Where(v => v.IsOriginal && videoPaths.Contains(v.FilePath))
            .ToListAsync(ct);

        int queued = 0;
        foreach (var v in versions)
        {
            if (v.Height > 0 && v.Height > maxSourceHeight) continue;
            var targetH = preset.TargetHeight ?? Math.Min(2160, Math.Max(480, v.Height) * (preset.ScaleFactor ?? 2));
            db.UpscaleJobs.Add(new UpscaleJob
            {
                MediaItemId = v.MediaItemId,
                SourceVersionId = v.Id,
                Engine = preset.Engine,
                PresetId = preset.Id,
                TargetHeight = targetH,
                Status = UpscaleJobStatus.Queued,
                CurrentStage = "Queued (Auto-Upscale from Download)"
            });
            queued++;
        }

        if (queued > 0)
        {
            await db.SaveChangesAsync(ct);
            _upscaleWorker.NotifyNewJob();
        }
    }

    private static string ResolveEffectiveStagingPath(DownloadJob job, DownloadPolicyDto policy)
    {
        var path = job.StagingPath;
        if (job.Method == DownloadMethod.TorrentQBittorrent &&
            !string.IsNullOrWhiteSpace(policy.QBittorrentPathMappingFrom) &&
            !string.IsNullOrWhiteSpace(policy.QBittorrentPathMappingTo) &&
            path.StartsWith(policy.QBittorrentPathMappingFrom, StringComparison.OrdinalIgnoreCase))
        {
            path = policy.QBittorrentPathMappingTo + path[policy.QBittorrentPathMappingFrom.Length..];
        }
        return path;
    }

    private static void ExtractZipSafely(string zipPath, string destDir, bool blockDangerous)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        long totalUncompressed = 0;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            if (blockDangerous && DownloadSecurityValidator.IsBlockedDangerousFile(entry.FullName))
                continue;
            if (!DownloadSecurityValidator.IsAllowedMediaOrSubtitle(entry.FullName))
                continue;

            totalUncompressed += entry.Length;
            if (totalUncompressed > MaxZipExtractBytes)
                throw new InvalidOperationException("Archive exceeds maximum safe uncompressed size (Zip-Bomb guard).");

            var safeTarget = DownloadSecurityValidator.ValidateSafeChildPath(destDir, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(safeTarget)!);
            entry.ExtractToFile(safeTarget, overwrite: true);
        }
    }

    private static void TransferFile(string src, string dst, DownloadTransferMode mode)
    {
        switch (mode)
        {
            case DownloadTransferMode.Move:
                File.Move(src, dst, overwrite: false);
                break;
            case DownloadTransferMode.Hardlink:
                if (!OperatingSystem.IsWindows() || !CreateHardLink(dst, src, IntPtr.Zero))
                {
                    // Fallback to copy when crossing drives/volumes
                    File.Copy(src, dst, overwrite: false);
                }
                break;
            case DownloadTransferMode.Copy:
            default:
                File.Copy(src, dst, overwrite: false);
                break;
        }
    }

    private static string EnsureUniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; i < 1000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{name}_{Guid.NewGuid():N}{ext}");
    }

    private static void TryCleanEmptyDirs(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var dir in Directory.GetDirectories(root))
                TryCleanEmptyDirs(dir);
            if (!Directory.EnumerateFileSystemEntries(root).Any())
                Directory.Delete(root);
        }
        catch { }
    }

    [DllImport("Kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}
