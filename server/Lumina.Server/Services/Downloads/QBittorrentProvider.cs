using System.Net;
using System.Text.Json;
using Lumina.Server.DTOs;
using Lumina.Server.Models;

namespace Lumina.Server.Services.Downloads;

/// <summary>
/// Optional qBittorrent WebUI API v2 bridge — ideal when running qBittorrent bound
/// at the OS socket level to a VPN adapter (e.g., NordLynx, Mullvad, Proton, WireGuard)
/// or a VPN SOCKS5 proxy with Anonymous Mode enabled.
/// </summary>
public class QBittorrentProvider : IDownloadProvider
{
    private readonly DownloadPolicyService _policyService;
    private readonly ILogger<QBittorrentProvider> _logger;
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _http;
    private string? _authenticatedUrl;

    public DownloadMethod Method => DownloadMethod.TorrentQBittorrent;

    public QBittorrentProvider(DownloadPolicyService policyService, ILogger<QBittorrentProvider> logger)
    {
        _policyService = policyService;
        _logger = logger;
        var handler = new HttpClientHandler { CookieContainer = _cookies, UseCookies = true };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
    }

    private async Task<string> EnsureLoggedInAsync(DownloadPolicyDto policy, CancellationToken ct)
    {
        var baseUrl = policy.QBittorrentUrl.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException("qBittorrent WebUI URL is not configured.");

        var password = await _policyService.GetQBittorrentPasswordAsync(ct);
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = policy.QBittorrentUsername,
            ["password"] = password
        });

        using var resp = await _http.PostAsync($"{baseUrl}/api/v2/auth/login", form, ct);
        var body = (await resp.Content.ReadAsStringAsync(ct)).Trim();
        if (!resp.IsSuccessStatusCode || !body.Equals("Ok.", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("qBittorrent WebUI login failed. Verify URL, username, and password.");

        _authenticatedUrl = baseUrl;
        return baseUrl;
    }

    private async Task<string> GetBaseUrlAsync(CancellationToken ct)
    {
        var policy = await _policyService.GetPolicyAsync(ct);
        if (_authenticatedUrl != policy.QBittorrentUrl.TrimEnd('/'))
            return await EnsureLoggedInAsync(policy, ct);
        return _authenticatedUrl;
    }

    public async Task<QBittorrentTestResultDto> TestConnectionAsync(CancellationToken ct = default)
    {
        try
        {
            var policy = await _policyService.GetPolicyAsync(ct);
            var baseUrl = await EnsureLoggedInAsync(policy, ct);

            var version = (await _http.GetStringAsync($"{baseUrl}/api/v2/app/version", ct)).Trim();
            var prefsJson = await _http.GetStringAsync($"{baseUrl}/api/v2/app/preferences", ct);
            using var doc = JsonDocument.Parse(prefsJson);
            var root = doc.RootElement;

            var boundIface = root.TryGetProperty("current_network_interface", out var ni) ? ni.GetString() : null;
            var anonMode = root.TryGetProperty("anonymous_mode", out var am) && am.ValueKind == JsonValueKind.True;
            var proxyType = root.TryGetProperty("proxy_type", out var pt) ? pt.ToString() : "0";
            var proxyEnabled = proxyType is not "0" and not "None" and not "";

            var msg = string.IsNullOrWhiteSpace(boundIface)
                ? $"Connected to qBittorrent {version}. Tip: bind qBittorrent's Network Interface to your VPN adapter for OS-level zero-leak isolation."
                : $"Connected to qBittorrent {version} (bound to '{boundIface}', Anonymous Mode: {(anonMode ? "ON" : "OFF")}).";

            return new QBittorrentTestResultDto(true, version, boundIface, anonMode, proxyEnabled, msg);
        }
        catch (Exception ex)
        {
            return new QBittorrentTestResultDto(false, null, null, false, false, ex.Message);
        }
    }

    public async Task StartAsync(DownloadJob job, DownloadPolicyDto policy, IPAddress? vpnBindIp, CancellationToken ct)
    {
        var baseUrl = await EnsureLoggedInAsync(policy, ct);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(job.StagingPath), "savepath");
        if (!string.IsNullOrWhiteSpace(policy.QBittorrentCategory))
            form.Add(new StringContent(policy.QBittorrentCategory), "category");
        if (job.SequentialDownload)
            form.Add(new StringContent("true"), "sequentialDownload");

        if (!string.IsNullOrWhiteSpace(job.TorrentFilePath) && File.Exists(job.TorrentFilePath))
        {
            var bytes = await File.ReadAllBytesAsync(job.TorrentFilePath, ct);
            form.Add(new ByteArrayContent(bytes), "torrents", Path.GetFileName(job.TorrentFilePath));
        }
        else if (!string.IsNullOrWhiteSpace(job.SourceUri))
        {
            form.Add(new StringContent(job.SourceUri), "urls");
        }
        else
        {
            throw new InvalidOperationException("No magnet link or .torrent file provided for qBittorrent.");
        }

        using var resp = await _http.PostAsync($"{baseUrl}/api/v2/torrents/add", form, ct);
        resp.EnsureSuccessStatusCode();
        job.ExternalId = job.InfoHash?.ToLowerInvariant();
    }

    public async Task PauseAsync(DownloadJob job, CancellationToken ct)
    {
        var hash = job.ExternalId ?? job.InfoHash;
        if (string.IsNullOrWhiteSpace(hash)) return;
        var baseUrl = await GetBaseUrlAsync(ct);
        var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("hashes", hash.ToLowerInvariant())]);
        // qBittorrent 5.0 renamed pause->stop, support both cleanly
        var res = await _http.PostAsync($"{baseUrl}/api/v2/torrents/stop", content, ct);
        if (!res.IsSuccessStatusCode)
            await _http.PostAsync($"{baseUrl}/api/v2/torrents/pause", content, ct);
    }

    public async Task ResumeAsync(DownloadJob job, DownloadPolicyDto policy, IPAddress? vpnBindIp, CancellationToken ct)
    {
        var hash = job.ExternalId ?? job.InfoHash;
        if (string.IsNullOrWhiteSpace(hash)) return;
        var baseUrl = await EnsureLoggedInAsync(policy, ct);
        var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("hashes", hash.ToLowerInvariant())]);
        var res = await _http.PostAsync($"{baseUrl}/api/v2/torrents/start", content, ct);
        if (!res.IsSuccessStatusCode)
            await _http.PostAsync($"{baseUrl}/api/v2/torrents/resume", content, ct);
    }

    public async Task CancelAsync(DownloadJob job, bool deleteFiles, CancellationToken ct)
    {
        var hash = job.ExternalId ?? job.InfoHash;
        if (string.IsNullOrWhiteSpace(hash)) return;
        try
        {
            var baseUrl = await GetBaseUrlAsync(ct);
            var content = new FormUrlEncodedContent([
                new KeyValuePair<string, string>("hashes", hash.ToLowerInvariant()),
                new KeyValuePair<string, string>("deleteFiles", deleteFiles ? "true" : "false")
            ]);
            await _http.PostAsync($"{baseUrl}/api/v2/torrents/delete", content, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug("qBittorrent delete failed: {Msg}", ex.Message);
        }
    }

    public async Task<DownloadProgressSnapshot?> PollProgressAsync(DownloadJob job, CancellationToken ct)
    {
        var hash = (job.ExternalId ?? job.InfoHash)?.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(hash)) return null;

        try
        {
            var baseUrl = await GetBaseUrlAsync(ct);
            var json = await _http.GetStringAsync($"{baseUrl}/api/v2/torrents/info?hashes={Uri.EscapeDataString(hash)}", ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return null;

            var t = doc.RootElement[0];
            var qState = t.GetProperty("state").GetString() ?? "";
            var progress = t.GetProperty("progress").GetDouble() * 100.0;
            var size = t.GetProperty("total_size").GetInt64();
            var downloaded = t.GetProperty("completed").GetInt64();
            var uploaded = t.GetProperty("uploaded").GetInt64();
            var dlSpeed = t.GetProperty("dlspeed").GetInt64();
            var ulSpeed = t.GetProperty("upspeed").GetInt64();
            var seeds = t.GetProperty("num_seeds").GetInt32();
            var leechs = t.GetProperty("num_leechs").GetInt32();
            var etaRaw = t.GetProperty("eta").GetInt64();
            var ratio = t.GetProperty("ratio").GetDouble();
            var name = t.GetProperty("name").GetString();

            var status = qState switch
            {
                "metaDL" or "forcedMetaDL" => DownloadStatus.ResolvingMetadata,
                "uploading" or "stalledUP" or "queuedUP" or "forcedUP" => DownloadStatus.Seeding,
                "pausedDL" or "stoppedDL" or "pausedUP" or "stoppedUP" => progress >= 99.9 ? DownloadStatus.Seeding : DownloadStatus.Paused,
                "error" or "missingFiles" => DownloadStatus.Failed,
                _ => DownloadStatus.Downloading
            };

            return new DownloadProgressSnapshot(
                Status: status,
                ProgressPercent: Math.Round(progress, 2),
                DownloadedBytes: downloaded,
                TotalBytes: size,
                UploadedBytes: uploaded,
                DownloadSpeedBytesPerSec: dlSpeed,
                UploadSpeedBytesPerSec: ulSpeed,
                Seeders: seeds,
                Leechers: leechs,
                EtaSeconds: etaRaw is > 0 and < 8640000 ? etaRaw : null,
                Ratio: Math.Round(ratio, 3),
                ResolvedName: name,
                ResolvedInfoHash: hash);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug("qBittorrent poll error: {Msg}", ex.Message);
            return null;
        }
    }

    public async Task<List<DownloadFileEntryDto>> GetFilesAsync(DownloadJob job, CancellationToken ct)
    {
        var hash = (job.ExternalId ?? job.InfoHash)?.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(hash)) return [];

        var baseUrl = await GetBaseUrlAsync(ct);
        var json = await _http.GetStringAsync($"{baseUrl}/api/v2/torrents/files?hash={Uri.EscapeDataString(hash)}", ct);
        using var doc = JsonDocument.Parse(json);
        var result = new List<DownloadFileEntryDto>();
        int idx = 0;
        foreach (var f in doc.RootElement.EnumerateArray())
        {
            var path = f.GetProperty("name").GetString() ?? $"file_{idx}";
            var size = f.GetProperty("size").GetInt64();
            var prog = f.GetProperty("progress").GetDouble() * 100.0;
            var prio = f.GetProperty("priority").GetInt32();
            result.Add(new DownloadFileEntryDto(
                Index: idx++,
                Path: path,
                SizeBytes: size,
                ProgressPercent: Math.Round(prog, 1),
                Selected: prio > 0,
                IsBlockedDangerous: DownloadSecurityValidator.IsBlockedDangerousFile(path),
                IsMediaOrSubtitle: DownloadSecurityValidator.IsAllowedMediaOrSubtitle(path)));
        }
        return result;
    }

    public async Task SetSelectedFilesAsync(DownloadJob job, List<int> selectedIndices, bool blockDangerous, CancellationToken ct)
    {
        var hash = (job.ExternalId ?? job.InfoHash)?.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(hash)) return;

        var files = await GetFilesAsync(job, ct);
        var set = selectedIndices.ToHashSet();
        var enableIds = new List<int>();
        var disableIds = new List<int>();

        foreach (var f in files)
        {
            var allow = set.Contains(f.Index) && (!blockDangerous || !f.IsBlockedDangerous);
            if (allow) enableIds.Add(f.Index);
            else disableIds.Add(f.Index);
        }

        var baseUrl = await GetBaseUrlAsync(ct);
        if (enableIds.Count > 0)
        {
            await _http.PostAsync($"{baseUrl}/api/v2/torrents/filePrio", new FormUrlEncodedContent([
                new KeyValuePair<string, string>("hash", hash),
                new KeyValuePair<string, string>("id", string.Join('|', enableIds)),
                new KeyValuePair<string, string>("priority", "1")
            ]), ct);
        }
        if (disableIds.Count > 0)
        {
            await _http.PostAsync($"{baseUrl}/api/v2/torrents/filePrio", new FormUrlEncodedContent([
                new KeyValuePair<string, string>("hash", hash),
                new KeyValuePair<string, string>("id", string.Join('|', disableIds)),
                new KeyValuePair<string, string>("priority", "0")
            ]), ct);
        }
    }

    public async Task ApplySpeedLimitsAsync(int maxDownloadKbps, int maxUploadKbps, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_authenticatedUrl)) return;
        try
        {
            await _http.PostAsync($"{_authenticatedUrl}/api/v2/transfer/setDownloadLimit",
                new FormUrlEncodedContent([new KeyValuePair<string, string>("limit", (Math.Max(0, maxDownloadKbps) * 1024).ToString())]), ct);
            await _http.PostAsync($"{_authenticatedUrl}/api/v2/transfer/setUploadLimit",
                new FormUrlEncodedContent([new KeyValuePair<string, string>("limit", (Math.Max(0, maxUploadKbps) * 1024).ToString())]), ct);
        }
        catch { /* ignore if qBittorrent isn't running */ }
    }
}
