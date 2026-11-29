using System.Net;
using Lumina.Server.DTOs;
using Lumina.Server.Models;

namespace Lumina.Server.Services.Downloads;

public record DownloadProgressSnapshot(
    DownloadStatus Status,
    double ProgressPercent,
    long DownloadedBytes,
    long TotalBytes,
    long UploadedBytes,
    long DownloadSpeedBytesPerSec,
    long UploadSpeedBytesPerSec,
    int Seeders,
    int Leechers,
    double? EtaSeconds,
    double Ratio,
    string? ResolvedName = null,
    string? ResolvedInfoHash = null,
    string? StatusMessage = null,
    string? ErrorMessage = null);

public interface IDownloadProvider
{
    DownloadMethod Method { get; }

    Task StartAsync(DownloadJob job, DownloadPolicyDto policy, IPAddress? vpnBindIp, CancellationToken ct);
    Task PauseAsync(DownloadJob job, CancellationToken ct);
    Task ResumeAsync(DownloadJob job, DownloadPolicyDto policy, IPAddress? vpnBindIp, CancellationToken ct);
    Task CancelAsync(DownloadJob job, bool deleteFiles, CancellationToken ct);
    Task<DownloadProgressSnapshot?> PollProgressAsync(DownloadJob job, CancellationToken ct);
    Task<List<DownloadFileEntryDto>> GetFilesAsync(DownloadJob job, CancellationToken ct);
    Task SetSelectedFilesAsync(DownloadJob job, List<int> selectedIndices, bool blockDangerous, CancellationToken ct);
    Task ApplySpeedLimitsAsync(int maxDownloadKbps, int maxUploadKbps, CancellationToken ct);
}
