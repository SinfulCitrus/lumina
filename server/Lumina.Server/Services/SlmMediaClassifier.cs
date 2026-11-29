using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumina.Compute.Core;
using Lumina.Server.DTOs;
using Lumina.Server.Services.Compute;

namespace Lumina.Server.Services;

public record SlmClassifiedFile(
    int Index,
    string Kind, // "tv" | "movie"
    string? SeriesTitle,
    int? Season,
    int? Episode,
    string Title,
    int? Year);

/// <summary>
/// Batch-classifies media filenames using either a portable llama.cpp server (started on demand
/// and shut down right after scanning so GPU VRAM stays free for upscaling) or an external
/// OpenAI-compatible endpoint (Ollama / LM Studio).
/// </summary>
public sealed class SlmMediaClassifier(
    SettingsService settings,
    ComputeNodeRegistry computeRegistry,
    HttpClient http,
    ILogger<SlmMediaClassifier> logger)
{
    private const int ManagedPort = 18097;

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    private const string SystemPrompt = """
        You classify local media filenames into structured TV episodes or Movies.
        Given a JSON object with "folder", "libraryHint" ("Movies" or "TvShows"), and "files" ([{ "index", "fileName" }]),
        return ONLY a valid JSON object matching:
        {
          "items": [
            {
              "index": 0,
              "kind": "tv" or "movie",
              "seriesTitle": "Clean Series Name (null if movie)",
              "season": 1,
              "episode": 58,
              "title": "Clean Episode or Movie Title",
              "year": 2020 or null
            }
          ]
        }
        Rules:
        - Strip fansub groups ([SubsPlease], [HorribleSubs]), resolutions (1080p, 4K), codecs (x265, HEVC), and file extensions.
        - Group episodes of the same anime/show under the exact same consistent "seriesTitle".
        - For anime or episodic videos without explicit SxxExx, infer "episode" from any episode number in the filename or their natural order.
        - If a folder mixes a TV series with a standalone movie (e.g., "Naruto the Movie"), mark the movie as "kind": "movie" and episodes as "kind": "tv".
        - Return one entry per input index.
        """;

    public async Task<SlmSession?> OpenSessionAsync(CancellationToken ct)
    {
        // Mode 0: Online remote GPU Compute Node with SLM capability
        var remoteNode = await computeRegistry.SelectNodeForWorkloadAsync(ComputeWorkloadType.Slm, ct: ct);
        if (remoteNode is not null)
        {
            logger.LogInformation("Routing AI Smart Classifier (SLM) to GPU node {Node}", remoteNode.Name);
            return new SlmSession(
                this,
                $"{remoteNode.BaseUrl}/api/v1/compute/slm/v1/chat/completions",
                "remote-slm",
                managedProcess: null,
                remoteComputeKey: remoteNode.ApiKey);
        }

        var cfg = await settings.GetSettingsAsync();
        if (!cfg.SlmEnabled) return null;

        // Mode 1: External OpenAI-compatible endpoint (Ollama / LM Studio)
        if (!string.IsNullOrWhiteSpace(cfg.SlmEndpointUrl))
        {
            var baseUrl = cfg.SlmEndpointUrl.TrimEnd('/');
            var endpoint = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
                ? baseUrl
                : $"{baseUrl}/chat/completions";
            var model = string.IsNullOrWhiteSpace(cfg.SlmModelName) ? "qwen2.5:3b" : cfg.SlmModelName;
            return new SlmSession(this, endpoint, model, managedProcess: null);
        }

        // Mode 2: Managed portable llama-server.exe (starts for scan, stops immediately after)
        if (!File.Exists(cfg.SlmServerPath) || !File.Exists(cfg.SlmModelPath))
        {
            logger.LogWarning("SLM enabled but llama-server.exe or GGUF model not found. Run setup-slm.cmd.");
            return null;
        }

        var args = $"-m \"{cfg.SlmModelPath}\" --host 127.0.0.1 --port {ManagedPort} -ngl 99 -c 4096 --log-disable";
        var psi = new ProcessStartInfo
        {
            FileName = cfg.SlmServerPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(cfg.SlmServerPath) ?? string.Empty
        };

        var proc = new Process { StartInfo = psi };
        proc.Start();

        // Drain output streams so llama-server never blocks
        _ = Task.Run(async () => { try { while (!proc.HasExited && await proc.StandardOutput.ReadLineAsync() is not null) { } } catch { } });
        _ = Task.Run(async () => { try { while (!proc.HasExited && await proc.StandardError.ReadLineAsync() is not null) { } } catch { } });

        // Wait up to 45s for llama-server /health to report ready
        var healthUrl = $"http://127.0.0.1:{ManagedPort}/health";
        var deadline = DateTime.UtcNow.AddSeconds(45);
        bool ready = false;
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested && !proc.HasExited)
        {
            try
            {
                using var resp = await http.GetAsync(healthUrl, ct);
                if (resp.IsSuccessStatusCode)
                {
                    ready = true;
                    break;
                }
            }
            catch { }
            await Task.Delay(350, ct);
        }

        if (!ready)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            proc.Dispose();
            logger.LogWarning("llama-server did not become healthy in time; falling back to heuristic parser.");
            return null;
        }

        logger.LogInformation("Managed llama-server started on port {Port} with model {Model}", ManagedPort, Path.GetFileName(cfg.SlmModelPath));
        return new SlmSession(this, $"http://127.0.0.1:{ManagedPort}/v1/chat/completions", "local-slm", proc);
    }

    internal async Task<Dictionary<int, SlmClassifiedFile>> ClassifyBatchInternalAsync(
        string endpointUrl,
        string modelName,
        string folderLabel,
        string libraryHint,
        IReadOnlyList<string> fileNames,
        string? remoteComputeKey,
        CancellationToken ct)
    {
        var result = new Dictionary<int, SlmClassifiedFile>();
        const int batchSize = 25;

        for (int offset = 0; offset < fileNames.Count; offset += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var slice = fileNames
                .Skip(offset)
                .Take(batchSize)
                .Select((name, idx) => new { index = offset + idx, fileName = name })
                .ToList();

            var userPayload = JsonSerializer.Serialize(new
            {
                folder = folderLabel,
                libraryHint,
                files = slice
            });

            var requestBody = new
            {
                model = modelName,
                temperature = 0.0,
                response_format = new { type = "json_object" },
                messages = new object[]
                {
                    new { role = "system", content = SystemPrompt },
                    new { role = "user", content = userPayload }
                }
            };

            try
            {
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(TimeSpan.FromSeconds(60));

                using var msg = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
                {
                    Content = JsonContent.Create(requestBody)
                };
                if (!string.IsNullOrWhiteSpace(remoteComputeKey))
                    msg.Headers.Add("X-Compute-Key", remoteComputeKey);

                using var resp = await http.SendAsync(msg, reqCts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    logger.LogWarning("SLM request failed ({Status})", resp.StatusCode);
                    continue;
                }

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(reqCts.Token));
                var content = doc.RootElement
                    .GetProperty("choices")[0]
                    .GetProperty("message")
                    .GetProperty("content")
                    .GetString();

                if (string.IsNullOrWhiteSpace(content)) continue;

                var parsed = ParseJsonResponse(content);
                foreach (var item in parsed)
                {
                    if (item.Index >= 0 && item.Index < fileNames.Count && !string.IsNullOrWhiteSpace(item.Title))
                    {
                        var cleanTitle = item.Title.Contains(' ') ? item.Title.Trim() : item.Title.Replace('.', ' ').Replace('_', ' ').Trim();
                        result[item.Index] = item with { Title = cleanTitle };
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "SLM batch classification failed for folder {Folder}; falling back to heuristics for this batch.", folderLabel);
            }
        }

        return result;
    }

    public static List<SlmClassifiedFile> ParseJsonResponse(string rawContent)
    {
        var trimmed = rawContent.Trim();
        // Strip markdown code fences if an external model wraps JSON in ```json ... ```
        if (trimmed.StartsWith("```"))
        {
            var firstNewline = trimmed.IndexOf('\n');
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline > 0 && lastFence > firstNewline)
                trimmed = trimmed[(firstNewline + 1)..lastFence].Trim();
        }

        var wrapper = JsonSerializer.Deserialize<SlmResponseWrapper>(trimmed, JsonOpts);
        return wrapper?.Items ?? [];
    }

    private sealed class SlmResponseWrapper
    {
        public List<SlmClassifiedFile> Items { get; set; } = [];
    }

    public sealed class SlmSession(
        SlmMediaClassifier owner,
        string endpointUrl,
        string modelName,
        Process? managedProcess,
        string? remoteComputeKey = null) : IDisposable
    {
        public Task<Dictionary<int, SlmClassifiedFile>> ClassifyFolderAsync(
            string folderLabel,
            string libraryHint,
            IReadOnlyList<string> fileNames,
            CancellationToken ct) =>
            owner.ClassifyBatchInternalAsync(endpointUrl, modelName, folderLabel, libraryHint, fileNames, remoteComputeKey, ct);

        public void Dispose()
        {
            if (managedProcess is not null)
            {
                try
                {
                    if (!managedProcess.HasExited)
                        managedProcess.Kill(entireProcessTree: true);
                }
                catch { }
                managedProcess.Dispose();
            }
        }
    }
}
