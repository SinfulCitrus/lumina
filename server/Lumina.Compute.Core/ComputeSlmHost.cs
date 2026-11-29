using System.Diagnostics;
using System.Text;

namespace Lumina.Compute.Core;

/// <summary>
/// Hosts portable llama-server.exe on demand for AI media classification,
/// auto-unloading after idle timeout or immediately when GpuVramCoordinator requests VRAM.
/// </summary>
public sealed class ComputeSlmHost : IAsyncDisposable
{
    private readonly int _port;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(2) };
    private readonly SemaphoreSlim _lock = new(1, 1);

    private Process? _proc;
    private string? _loadedModel;
    private DateTime _lastUsedUtc = DateTime.MinValue;

    public ComputeSlmHost(int port = 18098)
    {
        _port = port;
    }

    public async Task<string> ChatCompletionsAsync(ComputeToolsConfig tools, string rawRequestJson, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            await EnsureStartedAsync(tools, ct);
            _lastUsedUtc = DateTime.UtcNow;

            using var content = new StringContent(rawRequestJson, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync($"http://127.0.0.1:{_port}/v1/chat/completions", content, ct);
            resp.EnsureSuccessStatusCode();
            _lastUsedUtc = DateTime.UtcNow;
            return await resp.Content.ReadAsStringAsync(ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task UnloadIfIdleAsync(TimeSpan maxIdle)
    {
        if (_proc is null || _proc.HasExited) return;
        if (DateTime.UtcNow - _lastUsedUtc < maxIdle) return;
        await UnloadNowAsync();
    }

    public async Task UnloadNowAsync()
    {
        await _lock.WaitAsync();
        try
        {
            StopProcess();
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task EnsureStartedAsync(ComputeToolsConfig tools, CancellationToken ct)
    {
        if (_proc is { HasExited: false } && _loadedModel == tools.SlmModelPath)
            return;

        StopProcess();

        if (!File.Exists(tools.SlmServerPath) || !File.Exists(tools.SlmModelPath))
            throw new InvalidOperationException("llama-server.exe or GGUF model not found on compute node.");

        var psi = new ProcessStartInfo
        {
            FileName = tools.SlmServerPath,
            Arguments = $"-m \"{tools.SlmModelPath}\" --host 127.0.0.1 --port {_port} -ngl 99 -c 4096 --log-disable",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(tools.SlmServerPath) ?? string.Empty
        };

        var proc = new Process { StartInfo = psi };
        proc.Start();
        _ = Task.Run(async () => { try { while (!proc.HasExited && await proc.StandardOutput.ReadLineAsync() is not null) { } } catch { } });
        _ = Task.Run(async () => { try { while (!proc.HasExited && await proc.StandardError.ReadLineAsync() is not null) { } } catch { } });

        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested && !proc.HasExited)
        {
            try
            {
                using var resp = await _http.GetAsync($"http://127.0.0.1:{_port}/health", ct);
                if (resp.IsSuccessStatusCode)
                {
                    _proc = proc;
                    _loadedModel = tools.SlmModelPath;
                    return;
                }
            }
            catch { }
            await Task.Delay(350, ct);
        }

        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        proc.Dispose();
        throw new InvalidOperationException("llama-server failed to start in time.");
    }

    private void StopProcess()
    {
        if (_proc is null) return;
        try
        {
            if (!_proc.HasExited) _proc.Kill(entireProcessTree: true);
        }
        catch { }
        _proc.Dispose();
        _proc = null;
        _loadedModel = null;
    }

    public ValueTask DisposeAsync()
    {
        StopProcess();
        _http.Dispose();
        _lock.Dispose();
        return ValueTask.CompletedTask;
    }
}
