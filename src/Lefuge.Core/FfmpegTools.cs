using System.Diagnostics;
using System.Text;

namespace Lefuge.Core;

/// <summary>Locating ffmpeg/ffprobe, probing input files and checking NVENC.</summary>
public static class FfmpegTools
{
    public static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry.
            }
        }
        return null;
    }

    /// <summary>ffprobe.exe next to the given ffmpeg.exe, else the one on PATH.</summary>
    public static string? ResolveFfprobe(string ffmpegPath)
    {
        var dir = Path.GetDirectoryName(ffmpegPath);
        if (dir is not null)
        {
            var sibling = Path.Combine(dir, "ffprobe.exe");
            if (File.Exists(sibling)) return sibling;
        }
        return FindOnPath("ffprobe.exe");
    }

    public static async Task<MediaInfo> ProbeAsync(string ffprobePath, string inputPath, CancellationToken cancellationToken = default)
    {
        var (exitCode, stdout, stderr) = await RunCaptureAsync(
            ffprobePath,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", inputPath],
            cancellationToken);

        if (exitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? $"ffprobe が終了コード {exitCode} で失敗しました。" : stderr.Trim());

        return FfprobeParser.Parse(stdout);
    }

    /// <summary>True when this PC can actually encode with h264_nvenc (driver + GPU present).</summary>
    public static async Task<bool> IsNvencAvailableAsync(string ffmpegPath, CancellationToken cancellationToken = default)
    {
        try
        {
            var (exitCode, _, _) = await RunCaptureAsync(
                ffmpegPath,
                ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=black:s=256x256:r=30:d=0.2",
                 "-c:v", "h264_nvenc", "-f", "null", "-"],
                cancellationToken);
            return exitCode == 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCaptureAsync(
        string executable, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        process.Start();
        process.StandardInput.Close();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }
}
