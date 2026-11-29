namespace Lumina.Compute.Core;

/// <summary>
/// Coordinates heavy GPU workloads so on-demand LLM (llama-server) automatically
/// releases VRAM before Real-ESRGAN NCNN Vulkan runs on 8 GB GPUs.
/// </summary>
public class GpuVramCoordinator
{
    private readonly SemaphoreSlim _heavyGpuLock = new(1, 1);
    private Func<Task>? _unloadSlmCallback;

    public void RegisterSlmUnloader(Func<Task> unloadSlm)
    {
        _unloadSlmCallback = unloadSlm;
    }

    public async Task<IAsyncDisposable> AcquireHeavyGpuAsync(CancellationToken ct = default)
    {
        await _heavyGpuLock.WaitAsync(ct);
        try
        {
            if (_unloadSlmCallback is not null)
                await _unloadSlmCallback();
        }
        catch
        {
            _heavyGpuLock.Release();
            throw;
        }
        return new Releaser(_heavyGpuLock);
    }

    private sealed class Releaser(SemaphoreSlim sem) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            sem.Release();
            return ValueTask.CompletedTask;
        }
    }
}
