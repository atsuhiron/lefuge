using System.Diagnostics;
using System.Text;

namespace Lefuge.Core;

/// <summary>
/// Decodes a video with ffmpeg and measures how much each frame differs from the one before it. Where that is
/// next to nothing the frame is also compared with the last one that did change, so that a very slow pan or
/// fade adds up to a difference instead of passing for a still picture.
/// </summary>
public static class FrameDifferenceReader
{
    // Small enough to be quick, large enough for a mouse pointer to show up.
    private const int Width = 640;
    private const int Height = 360;
    private const int Block = 20;
    private const int FrameSize = Width * Height;

    /// <summary>Looks for repeated frames in the part of the video that will be converted.</summary>
    /// <param name="progress">How far along, from 0 to 1; only reported when the length is known.</param>
    /// <exception cref="InvalidOperationException">ffmpeg could not read the video.</exception>
    public static async Task<RepeatedFrameResult> FindRepeatedFramesAsync(
        string ffmpegPath, ConvertOptions options, MediaInfo media,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (RepeatedFrameDetector.GetStoredRate(media) is not { } rate)
            return new(RepeatedFrameStatus.UnknownRate);

        var expectedFrames = options.GetOutputDuration(media.Duration)?.TotalSeconds * rate.Value;
        return await Task.Run(async () =>
        {
            var differences = await ReadAsync(ffmpegPath, BuildArguments(options, rate), expectedFrames, progress, cancellationToken);
            return RepeatedFrameDetector.Detect(differences, rate);
        }, cancellationToken);
    }

    /// <summary>The same cut and fps filter as the conversion, so both see the same frames.</summary>
    private static List<string> BuildArguments(ConvertOptions options, FrameRate rate) =>
    [
        "-hide_banner", "-nostdin", "-loglevel", "error",
        .. FfmpegCommandBuilder.BuildInput(options),
        "-map", "0:v:0",
        "-vf", $"fps={rate.ToFfmpegString()},scale={Width}:{Height}:flags=area,format=gray",
        "-f", "rawvideo", "pipe:1",
    ];

    private static async Task<List<float>> ReadAsync(
        string ffmpegPath, IEnumerable<string> arguments, double? expectedFrames,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        process.Start();
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        var differences = new List<float>();
        try
        {
            var stream = process.StandardOutput.BaseStream;
            byte[] previous = new byte[FrameSize], current = new byte[FrameSize], lastChanged = new byte[FrameSize];
            var blocks = new int[Width / Block];
            for (var count = 0; ; count++)
            {
                var read = await stream.ReadAtLeastAsync(current, FrameSize, throwOnEndOfStream: false, cancellationToken);
                if (read < FrameSize) break;

                var difference = count > 0 ? Compare(previous, current, blocks) : float.MaxValue;
                if (difference < RepeatedFrameDetector.Floor)
                    difference = Math.Max(difference, Compare(lastChanged, current, blocks));
                if (difference >= RepeatedFrameDetector.Floor) current.CopyTo(lastChanged, 0);
                if (count > 0) differences.Add(difference);

                (previous, current) = (current, previous);
                if (count % 50 == 0 && expectedFrames is > 0 and var total) progress?.Report(Math.Min(1, count / total));
            }
            await process.WaitForExitAsync(cancellationToken);
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }

        var stderr = (await stderrTask).Trim();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(stderr.Length > 0 ? stderr : $"ffmpeg が終了コード {process.ExitCode} で失敗しました。");
        return differences;
    }

    /// <summary>
    /// The average brightness change in the block that changed most. An average over the whole picture would
    /// miss a small thing moving in front of a still background.
    /// </summary>
    internal static float Compare(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, int[] blocks)
    {
        var highest = 0;
        for (var top = 0; top < Height; top += Block)
        {
            Array.Clear(blocks);
            for (var y = top; y < top + Block; y++)
            {
                var a = previous.Slice(y * Width, Width);
                var b = current.Slice(y * Width, Width);
                for (var x = 0; x < a.Length; x++) blocks[x / Block] += Math.Abs(a[x] - b[x]);
            }
            foreach (var sum in blocks) highest = Math.Max(highest, sum);
        }
        return (float)highest / (Block * Block);
    }
}
