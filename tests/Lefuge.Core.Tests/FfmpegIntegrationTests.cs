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

    [Theory]
    [InlineData("24", "30")]
    [InlineData("24", "60")]
    [InlineData("24000/1001", "30000/1001")]
    [InlineData("15", "30")]
    [InlineData("10", "30")]
    public async Task Removes_repeated_frames(string real, string stored)
    {
        if (_ffmpeg is null) return;
        var source = Path.Combine(_dir, "repeats.mp4");
        var created = await new FfmpegRunner(_ffmpeg).RunAsync(
        [
            "-hide_banner", "-y",
            "-f", "lavfi", "-i", $"testsrc2=size=640x360:rate={real}:duration=8,fps={stored}",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=8",
            "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-shortest", source,
        ]);
        Assert.True(created.Succeeded, created.ErrorTail);
        var media = await FfmpegTools.ProbeAsync(Ffprobe, source);
        Assert.Equal(stored, media.FrameRate!.Value.ToFfmpegString());

        var output = Path.Combine(_dir, "out.mp4");
        var options = new ConvertOptions
        {
            InputPath = source, OutputPath = output, RemoveRepeatedFrames = true,
            Start = TimeSpan.FromSeconds(1.1), End = TimeSpan.FromSeconds(7.1),
        };
        var reports = new List<double>();
        var found = await FrameDifferenceReader.FindRepeatedFramesAsync(_ffmpeg, options, media, new SyncProgress<double>(reports.Add));
        Assert.Equal(RepeatedFrameStatus.Found, found.Status);
        Assert.Equal(real, found.Removal!.Rate.ToFfmpegString());
        Assert.NotEmpty(reports);
        Assert.All(reports, r => Assert.InRange(r, 0, 1));

        var result = await new FfmpegRunner(_ffmpeg).RunAsync(
            FfmpegCommandBuilder.Build(options with { RepeatedFrames = found.Removal }));
        Assert.True(result.Succeeded, result.ErrorTail);
        var info = await FfmpegTools.ProbeAsync(Ffprobe, output);
        Assert.Equal(real, info.FrameRate!.Value.ToFfmpegString());
        Assert.InRange(info.Duration!.Value.TotalSeconds, 5.9, 6.15);

        // Nothing is left to remove.
        var again = await FrameDifferenceReader.FindRepeatedFramesAsync(
            _ffmpeg, new ConvertOptions { InputPath = output, OutputPath = "" }, info);
        Assert.Equal(RepeatedFrameStatus.None, again.Status);
    }

    /// <summary>15 fps with one frame off the beat, so that ffmpeg would convert it at 30 fps.</summary>
    [Fact]
    public async Task Finds_the_rate_of_a_variable_frame_rate_video()
    {
        if (_ffmpeg is null) return;
        var source = Path.Combine(_dir, "vfr.mp4");
        var created = await new FfmpegRunner(_ffmpeg).RunAsync(
        [
            "-hide_banner", "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=10,select='not(mod(n,2))+eq(n,41)'",
            "-fps_mode", "vfr", "-c:v", "libx264", "-preset", "ultrafast", source,
        ]);
        Assert.True(created.Succeeded, created.ErrorTail);
        var media = await FfmpegTools.ProbeAsync(Ffprobe, source);
        Assert.Equal("30", media.BaseFrameRate!.Value.ToFfmpegString());
        Assert.InRange(media.FrameRate!.Value.Value, 15, 16);

        var output = Path.Combine(_dir, "out.mp4");
        var options = new ConvertOptions { InputPath = source, OutputPath = output };
        var found = await FrameDifferenceReader.FindRepeatedFramesAsync(_ffmpeg, options, media);
        Assert.Equal("15", found.Removal?.Rate.ToFfmpegString());

        var result = await new FfmpegRunner(_ffmpeg).RunAsync(
            FfmpegCommandBuilder.Build(options with { RepeatedFrames = found.Removal }));
        Assert.True(result.Succeeded, result.ErrorTail);
        var info = await FfmpegTools.ProbeAsync(Ffprobe, output);
        Assert.Equal("15", info.FrameRate!.Value.ToFfmpegString());
        Assert.InRange(info.Duration!.Value.TotalSeconds, 9.9, 10.15);
    }

    [Fact]
    public async Task A_very_slow_fade_does_not_pass_for_a_still_picture()
    {
        if (_ffmpeg is null) return;
        var source = Path.Combine(_dir, "fade.mp4");
        var created = await new FfmpegRunner(_ffmpeg).RunAsync(
        [
            "-hide_banner", "-y", "-f", "lavfi", "-i", "color=c=white:size=640x360:rate=30:duration=10,fade=in:0:600",
            "-c:v", "libx264", "-preset", "ultrafast", source,
        ]);
        Assert.True(created.Succeeded, created.ErrorTail);

        var found = await FrameDifferenceReader.FindRepeatedFramesAsync(
            _ffmpeg, new ConvertOptions { InputPath = source, OutputPath = "" }, await FfmpegTools.ProbeAsync(Ffprobe, source));

        Assert.NotEqual(RepeatedFrameStatus.TooStill, found.Status);
        Assert.True(found.Removal is null || found.Removal.Rate.Value >= 10, $"{found.Removal?.Rate} fps");
    }

    [Fact]
    public async Task Search_for_repeated_frames_can_be_cancelled_and_reports_unreadable_files()
    {
        if (_ffmpeg is null) return;
        var source = await CreateSourceAsync(20);
        var media = await FfmpegTools.ProbeAsync(Ffprobe, source);
        var options = new ConvertOptions { InputPath = source, OutputPath = "" };

        using var cts = new CancellationTokenSource();
        var cancelOnFirstReport = new SyncProgress<double>(_ => cts.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => FrameDifferenceReader.FindRepeatedFramesAsync(_ffmpeg, options, media, cancelOnFirstReport, cts.Token));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => FrameDifferenceReader.FindRepeatedFramesAsync(
                _ffmpeg, options with { InputPath = Path.Combine(_dir, "missing.mp4") }, media));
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

    /// <summary>The user's -vf runs after the app's rotation, and -an leaves the audio out without ffmpeg failing.</summary>
    [Fact]
    public async Task Extra_options_are_applied()
    {
        if (_ffmpeg is null) return;
        var source = await CreateSourceAsync(2);
        var output = Path.Combine(_dir, "追加.mp4");

        Assert.True(ExtraOptions.TrySplit("""-vf "scale=180:-2" -an -tune fastdecode -metadata title="旅行 2024" """, out var extra, out _));
        var options = new ConvertOptions
        {
            InputPath = source, OutputPath = output, Rotation = Rotation.Clockwise90, ExtraArguments = extra,
        };
        Assert.Empty(ExtraOptions.Validate(options));

        var result = await new FfmpegRunner(_ffmpeg).RunAsync(FfmpegCommandBuilder.Build(options));
        Assert.True(result.Succeeded, result.ErrorTail);

        var info = await FfmpegTools.ProbeAsync(Ffprobe, output);
        Assert.False(info.HasAudio);
        Assert.Equal(180, info.Width); // 360 wide after the rotation, then scaled
        Assert.Equal(320, info.Height);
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
