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
    public async Task Batch_converts_each_file_under_the_same_name()
    {
        if (_ffmpeg is null) return;
        var inputFolder = Directory.CreateDirectory(Path.Combine(_dir, "in")).FullName;
        var outputFolder = Path.Combine(_dir, "out");
        Directory.CreateDirectory(outputFolder);
        await CreateSourceAsync(5, @"in\long 動画.mp4");
        await CreateSourceAsync(2, @"in\short.mp4");
        await CreateSourceAsync(1, @"in\tiny.mp4");

        // 1–3 s of every file: the 2 s file is cut to its end and the 1 s file is skipped.
        var template = new ConvertOptions
        {
            InputPath = "", OutputPath = "",
            Start = TimeSpan.FromSeconds(1), End = TimeSpan.FromSeconds(3), Rotation = Rotation.Rotate180,
        };
        var files = BatchPlanner.FindInputFiles(inputFolder);
        Assert.Empty(BatchPlanner.Validate(inputFolder, outputFolder, template, files.Count));

        var skipped = new List<string>();
        foreach (var file in files)
        {
            var media = await FfmpegTools.ProbeAsync(Ffprobe, file);
            if (!BatchPlanner.TryCreateOptions(template, file, outputFolder, media, out var options, out _))
            {
                skipped.Add(Path.GetFileName(file));
                continue;
            }
            var result = await new FfmpegRunner(_ffmpeg).RunAsync(FfmpegCommandBuilder.Build(options));
            Assert.True(result.Succeeded, result.ErrorTail);
        }

        Assert.Equal(["tiny.mp4"], skipped);
        Assert.Equal(["long 動画.mp4", "short.mp4"],
            Directory.GetFiles(outputFolder).Select(Path.GetFileName).Order());
        var longInfo = await FfmpegTools.ProbeAsync(Ffprobe, Path.Combine(outputFolder, "long 動画.mp4"));
        var shortInfo = await FfmpegTools.ProbeAsync(Ffprobe, Path.Combine(outputFolder, "short.mp4"));
        Assert.InRange(longInfo.Duration!.Value.TotalSeconds, 1.9, 2.15);
        Assert.InRange(shortInfo.Duration!.Value.TotalSeconds, 0.9, 1.15);
        Assert.Equal(640, shortInfo.Width);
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

    /// <summary>Each codec on the CPU and the GPU; GPU cases are skipped where this PC can't use them.</summary>
    [Theory]
    [InlineData(VideoCodec.H264, false, false, "h264")]
    [InlineData(VideoCodec.H264, true, false, "h264")]
    [InlineData(VideoCodec.Av1, false, false, "av1")]
    [InlineData(VideoCodec.Av1, true, false, "av1")]
    [InlineData(VideoCodec.H264, false, true, "h264")]
    [InlineData(VideoCodec.H264, true, true, "h264")]
    [InlineData(VideoCodec.Av1, false, true, "av1")]
    [InlineData(VideoCodec.Av1, true, true, "av1")]
    public async Task Encodes_with_the_chosen_encoder(VideoCodec codec, bool nvenc, bool smallSize, string probedCodec)
    {
        if (_ffmpeg is null) return;
        var encoder = FfmpegCommandBuilder.GetVideoEncoder(codec, nvenc);
        if (!await FfmpegTools.CanEncodeAsync(_ffmpeg, encoder))
        {
            Assert.True(nvenc, $"{encoder} should work with this ffmpeg"); // CPU encoders must be present
            return;
        }
        var source = await CreateSourceAsync(2);
        var output = Path.Combine(_dir, $"{encoder}.mp4");
        var log = new List<string>();

        var result = await new FfmpegRunner(_ffmpeg).RunAsync(
            FfmpegCommandBuilder.Build(new ConvertOptions
            {
                InputPath = source, OutputPath = output, VideoCodec = codec, UseNvenc = nvenc, PreferSmallSize = smallSize,
                Rotation = Rotation.Clockwise90,
            }),
            log: new SyncProgress<string>(log.Add));

        Assert.True(result.Succeeded, result.ErrorTail);
        // ffmpeg names the encoder it really used: "Stream #0:0 -> #0:0 (h264 (native) -> av1 (av1_nvenc))".
        Assert.Contains(log, line => line.Contains($"-> {probedCodec} ({encoder})"));
        var info = await FfmpegTools.ProbeAsync(Ffprobe, output);
        Assert.Equal(probedCodec, info.VideoCodec);
        Assert.Equal("aac", info.AudioCodec);
        Assert.Equal(360, info.Width);
        Assert.Equal(640, info.Height);
        Assert.InRange(info.Duration!.Value.TotalSeconds, 1.9, 2.15);
    }

    [Fact]
    public async Task Size_priority_makes_smaller_files()
    {
        if (_ffmpeg is null) return;
        var source = await CreateSourceAsync(3);
        var working = await FfmpegTools.FindWorkingEncodersAsync(_ffmpeg, FfmpegTools.AppEncoders);

        foreach (var codec in Enum.GetValues<VideoCodec>())
        foreach (var nvenc in new[] { false, true })
        {
            if (!working.Contains(FfmpegCommandBuilder.GetVideoEncoder(codec, nvenc))) continue;
            async Task<long> Encode(bool small)
            {
                var output = Path.Combine(_dir, $"{codec}-{nvenc}-{small}.mp4");
                var options = new ConvertOptions
                {
                    InputPath = source, OutputPath = output, VideoCodec = codec, UseNvenc = nvenc, PreferSmallSize = small,
                };
                var result = await new FfmpegRunner(_ffmpeg).RunAsync(FfmpegCommandBuilder.Build(options));
                Assert.True(result.Succeeded, result.ErrorTail);
                return new FileInfo(output).Length;
            }

            var standard = await Encode(false);
            var small = await Encode(true);
            Assert.True(small < standard * 0.9, $"{codec} nvenc={nvenc}: {small} vs {standard} bytes");
        }
    }

    [Fact]
    public async Task Finds_working_encoders()
    {
        if (_ffmpeg is null) return;

        var working = await FfmpegTools.FindWorkingEncodersAsync(_ffmpeg, [.. FfmpegTools.AppEncoders, "no_such_encoder"]);

        Assert.Contains("libx264", working);
        Assert.DoesNotContain("no_such_encoder", working);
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
