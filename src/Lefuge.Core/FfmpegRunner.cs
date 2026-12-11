using System.Diagnostics;
using System.Text;

namespace Lefuge.Core;

/// <param name="ErrorTail">The last lines ffmpeg wrote to stderr, for error messages.</param>
public sealed record FfmpegResult(int ExitCode, bool Cancelled, string ErrorTail)
{
    public bool Succeeded => !Cancelled && ExitCode == 0;
}

/// <summary>Runs ffmpeg, reporting progress and log lines, with graceful cancellation.</summary>
public sealed class FfmpegRunner(string ffmpegPath)
{
    private const int ErrorTailLines = 20;
    private static readonly TimeSpan GracefulStopTimeout = TimeSpan.FromSeconds(5);

    public async Task<FfmpegResult> RunAsync(
        IReadOnlyList<string> arguments,
        IProgress<FfmpegProgress>? progress = null,
        IProgress<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // Machine-readable progress on stdout; human log (without the stats line) on stderr.
        psi.ArgumentList.Add("-progress");
        psi.ArgumentList.Add("pipe:1");
        psi.ArgumentList.Add("-nostats");
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        process.Start();

        var parser = new FfmpegProgressParser();
        var errorTail = new Queue<string>();

        var stdoutTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (parser.Feed(line) is { } p) progress?.Report(p);
            }
        });

        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                if (line.Length == 0) continue;
                log?.Report(line);
                lock (errorTail)
                {
                    errorTail.Enqueue(line);
                    if (errorTail.Count > ErrorTailLines) errorTail.Dequeue();
                }
            }
        });

        var cancelled = false;
        await using (cancellationToken.Register(() =>
                     {
                         cancelled = true;
                         _ = StopAsync(process);
                     }))
        {
            await process.WaitForExitAsync(CancellationToken.None);
        }

        await Task.WhenAll(stdoutTask, stderrTask);

        string tail;
        lock (errorTail) tail = string.Join(Environment.NewLine, errorTail);
        return new FfmpegResult(process.ExitCode, cancelled, tail);
    }

    /// <summary>Asks ffmpeg to quit ("q" on stdin); kills it if it does not stop in time.</summary>
    private static async Task StopAsync(Process process)
    {
        try
        {
            await process.StandardInput.WriteAsync('q');
            await process.StandardInput.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // stdin already closed: fall through to the kill.
        }

        try
        {
            var exited = process.WaitForExitAsync();
            if (await Task.WhenAny(exited, Task.Delay(GracefulStopTimeout)) != exited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.ComponentModel.Win32Exception)
        {
            // Process already exited or was disposed.
        }
    }
}
