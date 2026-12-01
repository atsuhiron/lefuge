using System.Diagnostics;
using Lefuge.Core;

namespace Lefuge.Core.Tests;

/// <summary>
/// Runs the real ffmpeg/ffprobe from PATH. When ffmpeg is not installed these tests return
/// without asserting anything.
/// </summary>
[Trait("Category", "Integration")]
public sealed class FfmpegIntegrationTests : IDisposable
{
    private readonly string? _ffmpeg = FfmpegTools.FindOnPath("ffmpeg.exe");
    private readonly string _dir = Directory.CreateTempSubdirectory("lefuge-test-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Ffprobe => FfmpegTools.ResolveFfprobe(_ffmpeg!)!;

    /// <summary>A 640x360, 30 fps clip with a sine-wave audio track; file name has a space and Japanese.</summary>
    private async Task<string> CreateSourceAsync(double seconds, string name = "元 動画.mov")
    {
        var path = Path.Combine(_dir, name);
        var result = await new FfmpegRunner(_ffmpeg!).RunAsync(
        [
            "-hide_banner", "-y",
            "-f", "lavfi", "-i", $"testsrc2=size=640x360:rate=30:duration={seconds}",
            "-f", "lavfi", "-i", $"sine=frequency=440:duration={seconds}",
            "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-shortest", path,
        ]);
        Assert.True(result.Succeeded, result.ErrorTail);
        return path;
    }

    [Fact]
    public async Task Cut_fps_and_rotation_produce_expected_output()
    {
        if (_ffmpeg is null) return;
        var source = await CreateSourceAsync(5);
        var output = Path.Combine(_dir, "出力 1.mp4");
        FrameRate.TryParse("24", out var fps);

        var options = new ConvertOptions
        {
            InputPath = source,
            OutputPath = output,
            Start = TimeSpan.FromSeconds(1),
            End = TimeSpan.FromSeconds(3),
            FrameRate = fps,
            Rotation = Rotation.Clockwise90,
        };

        var reports = new List<FfmpegProgress>();
        var result = await new FfmpegRunner(_ffmpeg).RunAsync(
            FfmpegCommandBuilder.Build(options), new SyncProgress<FfmpegProgress>(reports.Add));

        Assert.True(result.Succeeded, result.ErrorTail);
        Assert.Contains(reports, r => r.IsEnd);

        var info = await FfmpegTools.ProbeAsync(Ffprobe, output);
        Assert.Equal("h264", info.VideoCodec);
        Assert.Equal("aac", info.AudioCodec);
        Assert.Equal(360, info.Width);
        Assert.Equal(640, info.Height);
        Assert.Equal("24", info.FrameRate!.Value.ToFfmpegString());
        Assert.InRange(info.Duration!.Value.TotalSeconds, 1.9, 2.15);
    }

    [Fact]
    public async Task Probe_reads_source()
    {
        if (_ffmpeg is null) return;
        var source = await CreateSourceAsync(2);

        var info = await FfmpegTools.ProbeAsync(Ffprobe, source);

        Assert.Equal(640, info.Width);
        Assert.Equal(360, info.Height);
        Assert.Equal("30", info.FrameRate!.Value.ToFfmpegString());
        Assert.True(info.HasAudio);
    }

    [Fact]
    public async Task Nvenc_encodes_when_available()
    {
        if (_ffmpeg is null || !await FfmpegTools.IsNvencAvailableAsync(_ffmpeg)) return;
        var source = await CreateSourceAsync(2);
        var output = Path.Combine(_dir, "nvenc.mp4");

        var result = await new FfmpegRunner(_ffmpeg).RunAsync(
            FfmpegCommandBuilder.Build(new ConvertOptions { InputPath = source, OutputPath = output, UseNvenc = true }));

        Assert.True(result.Succeeded, result.ErrorTail);
        Assert.Equal("h264", (await FfmpegTools.ProbeAsync(Ffprobe, output)).VideoCodec);
    }

    [Fact]
    public async Task Cancel_stops_ffmpeg()
    {
        if (_ffmpeg is null) return;
        var output = Path.Combine(_dir, "cancel.mp4");
        // A long synthetic source encoded slowly, so it is still running when we cancel.
        string[] args =
        [
            "-hide_banner", "-y", "-re",
            "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30:duration=600",
            "-c:v", "libx264", output,
        ];

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        var sw = Stopwatch.StartNew();
        var result = await new FfmpegRunner(_ffmpeg).RunAsync(args, cancellationToken: cts.Token);

        Assert.True(result.Cancelled);
        Assert.False(result.Succeeded);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task Failure_reports_error_tail()
    {
        if (_ffmpeg is null) return;
        var result = await new FfmpegRunner(_ffmpeg).RunAsync(
            FfmpegCommandBuilder.Build(new ConvertOptions
            {
                InputPath = Path.Combine(_dir, "does-not-exist.mov"),
                OutputPath = Path.Combine(_dir, "x.mp4"),
            }));

        Assert.False(result.Succeeded);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("does-not-exist", result.ErrorTail);
    }

    /// <summary>IProgress that reports synchronously (Progress&lt;T&gt; would post to the thread pool).</summary>
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        private readonly object _lock = new();
        public void Report(T value) { lock (_lock) handler(value); }
    }
}
