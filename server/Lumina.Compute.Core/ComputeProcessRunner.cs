using System.Diagnostics;
using System.Text;

namespace Lumina.Compute.Core;

public record ProcessRunResult(int ExitCode, string StdOut, string StdErr);

public static class ComputeProcessRunner
{
    public static async Task<ProcessRunResult> RunCaptureAsync(
        string fileName,
        string arguments,
        TimeSpan? timeout = null,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        using var cts = timeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        if (timeout.HasValue) cts!.CancelAfter(timeout.Value);
        var token = cts?.Token ?? cancellationToken;

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        var exitCode = await RunStreamingAsync(
            fileName,
            arguments,
            onStdOut: line => stdout.AppendLine(line),
            onStdErr: line => stderr.AppendLine(line),
            workingDirectory: workingDirectory,
            cancellationToken: token);

        return new ProcessRunResult(exitCode, stdout.ToString(), stderr.ToString());
    }

    public static async Task<int> RunStreamingAsync(
        string fileName,
        string arguments,
        Action<string>? onStdOut = null,
        Action<string>? onStdErr = null,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? string.Empty
        };

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.Start();

        var stdoutTask = ReadStreamAsync(process.StandardOutput, onStdOut, cancellationToken);
        var stderrTask = ReadStreamAsync(process.StandardError, onStdErr, cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(stdoutTask, stderrTask);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch { /* best effort */ }
            throw;
        }
    }

    private static async Task ReadStreamAsync(StreamReader reader, Action<string>? callback, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                callback?.Invoke(line);
            }
        }
        catch (OperationCanceledException) { }
    }
}
