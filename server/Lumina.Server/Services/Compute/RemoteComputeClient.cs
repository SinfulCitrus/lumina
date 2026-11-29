using System.Net.Http.Json;
using Lumina.Compute.Core;

namespace Lumina.Server.Services.Compute;

public sealed class ComputeNodeOfflineException(string message) : Exception(message);

public class RemoteComputeClient(
    ComputeNodeRegistry registry,
    ComputeTokenService tokens,
    HttpClient http,
    ILogger<RemoteComputeClient> logger)
{
    public async Task<string> RunRemoteUpscaleAsync(
        ResolvedRemoteNode node,
        Guid jobId,
        Guid sourceVersionId,
        string sourceFilePath,
        string presetId,
        string expectedOutputPath,
        double durationSeconds,
        int sourceWidth,
        int sourceHeight,
        double frameRate,
        Action<ComputeUpscaleProgressDto> onProgress,
        CancellationToken ct,
        string? directSourceUrl = null,
        string? directPushUrl = null)
    {
        var serverBase = await registry.ResolveServerUrlForNodeAsync(node.BaseUrl);
        var pullToken = tokens.CreateToken(sourceVersionId, "pull", TimeSpan.FromHours(6));
        var pushToken = tokens.CreateToken(jobId, "push", TimeSpan.FromHours(6));
        var progToken = tokens.CreateToken(jobId, "progress", TimeSpan.FromHours(6));

        var mappedSource = directSourceUrl is null
            ? ComputeScheduleHelper.ResolveMappedPath(sourceFilePath, node.PathMappings)
            : null;
        var mappedOutput = directPushUrl is null
            ? ComputeScheduleHelper.ResolveMappedPath(expectedOutputPath, node.PathMappings)
            : null;

        var effectiveSourceUrl = directSourceUrl
            ?? $"{serverBase}/api/v1/compute/transfer/pull/{sourceVersionId}?token={Uri.EscapeDataString(pullToken)}";
        var effectivePushUrl = directPushUrl
            ?? (mappedOutput is null
                ? $"{serverBase}/api/v1/compute/transfer/push/{jobId}?token={Uri.EscapeDataString(pushToken)}"
                : null);

        var req = new ComputeUpscaleJobRequest(
            JobId: jobId,
            PresetId: presetId,
            SourceUrl: effectiveSourceUrl,
            SourceMappedPath: mappedSource,
            UploadResultUrl: effectivePushUrl,
            MappedOutputPath: mappedOutput,
            DurationSeconds: durationSeconds,
            SourceWidth: sourceWidth,
            SourceHeight: sourceHeight,
            FrameRate: frameRate,
            ProgressCallbackUrl: $"{serverBase}/api/v1/compute/transfer/progress/{jobId}?token={Uri.EscapeDataString(progToken)}");

        var pushWaiter = directPushUrl is null ? registry.RegisterPushWaiter(jobId) : null;
        registry.RegisterProgressCallback(jobId, onProgress);

        try
        {
            using var startReq = new HttpRequestMessage(HttpMethod.Post, $"{node.BaseUrl}/api/v1/compute/jobs/upscale")
            {
                Content = JsonContent.Create(req)
            };
            startReq.Headers.Add("X-Compute-Key", node.ApiKey);

            using var startResp = await http.SendAsync(startReq, ct);
            if (!startResp.IsSuccessStatusCode)
            {
                var err = await startResp.Content.ReadAsStringAsync(ct);
                throw new ComputeNodeOfflineException($"Compute node '{node.Name}' rejected job ({startResp.StatusCode}): {err}");
            }

            int consecutivePollFailures = 0;
            while (!ct.IsCancellationRequested)
            {
                if (pushWaiter is not null && pushWaiter.Task.IsCompletedSuccessfully)
                {
                    var pushed = await pushWaiter.Task;
                    return pushed.FilePath;
                }

                try
                {
                    using var pollReq = new HttpRequestMessage(HttpMethod.Get, $"{node.BaseUrl}/api/v1/compute/jobs/{jobId}");
                    pollReq.Headers.Add("X-Compute-Key", node.ApiKey);
                    using var pollResp = await http.SendAsync(pollReq, ct);

                    if (pollResp.IsSuccessStatusCode)
                    {
                        consecutivePollFailures = 0;
                        var status = await pollResp.Content.ReadFromJsonAsync<ComputeUpscaleProgressDto>(ct);
                        if (status is not null)
                        {
                            onProgress(status);
                            if (status.Status == "Completed")
                            {
                                if (directPushUrl is not null)
                                    return expectedOutputPath;
                                if (mappedOutput is not null && File.Exists(expectedOutputPath))
                                    return expectedOutputPath;
                                if (pushWaiter is not null && pushWaiter.Task.IsCompletedSuccessfully)
                                    return (await pushWaiter.Task).FilePath;

                                // Wait briefly for push upload stream to finish writing
                                if (pushWaiter is not null)
                                {
                                    var waitDone = await Task.WhenAny(pushWaiter.Task, Task.Delay(TimeSpan.FromSeconds(15), ct));
                                    if (waitDone == pushWaiter.Task && pushWaiter.Task.IsCompletedSuccessfully)
                                        return (await pushWaiter.Task).FilePath;
                                }
                            }
                            else if (status.Status == "Failed")
                            {
                                throw new InvalidOperationException(status.ErrorMessage ?? "Remote compute job failed.");
                            }
                            else if (status.Status == "Cancelled")
                            {
                                throw new OperationCanceledException();
                            }
                        }
                    }
                    else
                    {
                        consecutivePollFailures++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not InvalidOperationException)
                {
                    consecutivePollFailures++;
                    logger.LogDebug("Poll heartbeat miss #{Count} on node {Node}: {Msg}", consecutivePollFailures, node.Name, ex.Message);
                }

                if (consecutivePollFailures >= 15) // 30s offline -> re-queue cleanly
                    throw new ComputeNodeOfflineException($"Lost connection to GPU node '{node.Name}'. Re-queuing job.");

                await Task.Delay(2000, ct);
            }

            ct.ThrowIfCancellationRequested();
            throw new OperationCanceledException();
        }
        finally
        {
            if (ct.IsCancellationRequested)
            {
                try
                {
                    using var cancelReq = new HttpRequestMessage(HttpMethod.Delete, $"{node.BaseUrl}/api/v1/compute/jobs/{jobId}");
                    cancelReq.Headers.Add("X-Compute-Key", node.ApiKey);
                    await http.SendAsync(cancelReq, CancellationToken.None);
                }
                catch { }
            }
            if (pushWaiter is not null)
                registry.UnregisterPushWaiter(jobId);
            registry.UnregisterProgressCallback(jobId);
        }
    }

    public async Task<byte[]> GenerateRemotePreviewAsync(
        ResolvedRemoteNode node,
        Guid sourceVersionId,
        string sourceFilePath,
        string presetId,
        double startSeconds,
        double durationSeconds,
        int width,
        int height,
        double fps,
        string? requestBaseUrl,
        CancellationToken ct,
        string? directSourceUrl = null)
    {
        var serverBase = await registry.ResolveServerUrlForNodeAsync(node.BaseUrl, requestBaseUrl);
        var pullToken = tokens.CreateToken(sourceVersionId, "pull", TimeSpan.FromMinutes(15));
        var mapped = directSourceUrl is null
            ? ComputeScheduleHelper.ResolveMappedPath(sourceFilePath, node.PathMappings)
            : null;

        var body = new ComputePreviewRequest(
            PresetId: presetId,
            SourceUrl: directSourceUrl ?? $"{serverBase}/api/v1/compute/transfer/pull/{sourceVersionId}?token={Uri.EscapeDataString(pullToken)}",
            SourceMappedPath: mapped,
            StartSeconds: startSeconds,
            DurationSeconds: durationSeconds,
            SourceWidth: width,
            SourceHeight: height,
            FrameRate: fps);

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{node.BaseUrl}/api/v1/compute/preview")
        {
            Content = JsonContent.Create(body)
        };
        req.Headers.Add("X-Compute-Key", node.ApiKey);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(5));
        using var resp = await http.SendAsync(req, timeoutCts.Token);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token);
    }

    public async Task<ComputeHlsStartResponse> StartRemoteHlsAsync(
        ResolvedRemoteNode node,
        string sessionId,
        Guid sourceVersionId,
        string sourceFilePath,
        string quality,
        int audioTrackIndex,
        string? requestBaseUrl,
        CancellationToken ct,
        string? directSourceUrl = null)
    {
        var serverBase = await registry.ResolveServerUrlForNodeAsync(node.BaseUrl, requestBaseUrl);
        var pullToken = tokens.CreateToken(sourceVersionId, "pull", TimeSpan.FromHours(6));
        var mapped = directSourceUrl is null
            ? ComputeScheduleHelper.ResolveMappedPath(sourceFilePath, node.PathMappings)
            : null;

        var body = new ComputeHlsStartRequest(
            SessionId: sessionId,
            SourceUrl: directSourceUrl ?? $"{serverBase}/api/v1/compute/transfer/pull/{sourceVersionId}?token={Uri.EscapeDataString(pullToken)}",
            SourceMappedPath: mapped,
            Quality: quality,
            AudioTrackIndex: audioTrackIndex);

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{node.BaseUrl}/api/v1/compute/hls/sessions")
        {
            Content = JsonContent.Create(body)
        };
        req.Headers.Add("X-Compute-Key", node.ApiKey);
        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<ComputeHlsStartResponse>(ct))!;
    }

    public async Task<(bool Found, byte[] Bytes, string ContentType)> FetchRemoteHlsFileAsync(
        string nodeBaseUrl,
        string apiKey,
        string sessionId,
        string fileName,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(
            HttpMethod.Get,
            $"{nodeBaseUrl.TrimEnd('/')}/api/v1/compute/hls/{Uri.EscapeDataString(sessionId)}/{Uri.EscapeDataString(Path.GetFileName(fileName))}");
        req.Headers.Add("X-Compute-Key", apiKey);
        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
            return (false, [], string.Empty);

        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        var mime = fileName.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
            ? "application/vnd.apple.mpegurl"
            : "video/mp2t";
        return (true, bytes, mime);
    }

    public async Task StopRemoteHlsAsync(string nodeBaseUrl, string apiKey, string sessionId)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, $"{nodeBaseUrl.TrimEnd('/')}/api/v1/compute/hls/{Uri.EscapeDataString(sessionId)}");
            req.Headers.Add("X-Compute-Key", apiKey);
            await http.SendAsync(req);
        }
        catch { }
    }
}
