using System.Diagnostics;
using System.Text;

namespace MuwaniFrames.Core.Engine;

public sealed record ProcessExecutionResult(int ExitCode, string StdOut, string StdErr);
public sealed record ProcessBinaryResult(int ExitCode, byte[] StdOutBytes, string StdErr);

/// <summary>
/// Launches CLI subprocesses with zero CMD window flashes (UseShellExecute = false, CreateNoWindow = true),
/// live line-by-line progress callbacks, and clean process-tree cancellation.
/// </summary>
public static class ProcessRunner
{
    public static async Task<ProcessBinaryResult> RunCaptureBinaryAsync(
        ProcessCommandSpec spec,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var psi = spec.ToProcessStartInfo(redirectOutput: true, redirectError: true);
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process: {spec.FileName}");
        }

        using var reg = cancellationToken.Register(() => TryKillProcessTree(process));

        using var stdoutMs = new MemoryStream();
        var stderr = new StringBuilder();

        Task copyOutTask = process.StandardOutput.BaseStream.CopyToAsync(stdoutMs, cancellationToken);
        Task stderrTask = PumpStreamAsync(process.StandardError, line => stderr.AppendLine(line));

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await Task.WhenAll(copyOutTask, stderrTask).ConfigureAwait(false);
            return new ProcessBinaryResult(process.ExitCode, stdoutMs.ToArray(), stderr.ToString());
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            try { await Task.WhenAll(copyOutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None).ConfigureAwait(false); }
            catch { /* Ignore stream drain errors after kill */ }
            throw;
        }
    }

    public static async Task<ProcessExecutionResult> RunBufferedAsync(
        ProcessCommandSpec spec,
        CancellationToken cancellationToken = default)
    {
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        int exitCode = await RunStreamingAsync(
            spec,
            onStdOut: line => stdout.AppendLine(line),
            onStdErr: line => stderr.AppendLine(line),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return new ProcessExecutionResult(exitCode, stdout.ToString(), stderr.ToString());
    }

    public static async Task<int> RunStreamingAsync(
        ProcessCommandSpec spec,
        Action<string>? onStdOut = null,
        Action<string>? onStdErr = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var psi = spec.ToProcessStartInfo(redirectOutput: true, redirectError: true);
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process: {spec.FileName}");
        }

        using var reg = cancellationToken.Register(() => TryKillProcessTree(process));

        var stdoutTask = PumpStreamAsync(process.StandardOutput, onStdOut);
        var stderrTask = PumpStreamAsync(process.StandardError, onStdErr);

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            try { await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false); }
            catch { /* Ignore stream drain errors after kill */ }
            throw;
        }
    }

    private static async Task PumpStreamAsync(StreamReader reader, Action<string>? onLine)
    {
        try
        {
            while (true)
            {
                string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }
                onLine?.Invoke(line);
            }
        }
        catch (ObjectDisposedException)
        {
            // Process exited and disposed stream
        }
        catch (IOException)
        {
            // Pipe closed on kill
        }
    }

    public static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Process may have already exited
        }
    }
}
