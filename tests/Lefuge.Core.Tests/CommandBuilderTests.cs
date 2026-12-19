using Lefuge.Core;

namespace Lefuge.Core.Tests;

public class CommandBuilderTests
{
    private static ConvertOptions Options() => new() { InputPath = @"C:\in\動画 1.mov", OutputPath = @"C:\out\result.mp4" };

    private static string Build(ConvertOptions o) => string.Join(" ", FfmpegCommandBuilder.Build(o));

    [Fact]
    public void Default_reencodes_to_h264_aac_mp4()
    {
        var args = FfmpegCommandBuilder.Build(Options());

        Assert.Equal(
            [
                "-hide_banner", "-y",
                "-i", @"C:\in\動画 1.mov",
                "-map", "0:v:0", "-map", "0:a:0?",
                "-c:v", "libx264", "-preset", "medium", "-crf", "23",
                "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "192k",
                "-movflags", "+faststart",
                @"C:\out\result.mp4",
            ],
            args);
    }

    [Fact]
    public void Cut_with_start_and_end_seeks_input_and_limits_duration()
    {
        var cmd = Build(Options() with { Start = TimeSpan.FromSeconds(10.5), End = TimeSpan.FromSeconds(20) });
        Assert.StartsWith(@"-hide_banner -y -ss 10.5 -i C:\in\動画 1.mov -t 9.5 ", cmd);
    }

    [Fact]
    public void Cut_with_end_only_limits_duration_from_zero()
    {
        var cmd = Build(Options() with { End = TimeSpan.FromSeconds(5) });
        Assert.DoesNotContain("-ss", cmd);
        Assert.Contains(@"-i C:\in\動画 1.mov -t 5 ", cmd);
    }

    [Fact]
    public void Cut_with_start_only_has_no_duration_limit()
    {
        var cmd = Build(Options() with { Start = TimeSpan.FromSeconds(3) });
        Assert.Contains("-ss 3 -i", cmd);
        Assert.DoesNotContain("-t ", cmd);
    }

    [Theory]
    [InlineData(Rotation.Clockwise90, "transpose=clock")]
    [InlineData(Rotation.CounterClockwise90, "transpose=cclock")]
    [InlineData(Rotation.Rotate180, "hflip,vflip")]
    public void Rotation_adds_filter(Rotation rotation, string filter) =>
        Assert.Contains($"-vf {filter} ", Build(Options() with { Rotation = rotation }));

    [Fact]
    public void No_filter_when_nothing_changes() =>
        Assert.DoesNotContain("-vf", Build(Options()));

    [Fact]
    public void Fps_comes_before_rotation()
    {
        FrameRate.TryParse("29.97", out var rate);
        var cmd = Build(Options() with { FrameRate = rate, Rotation = Rotation.Clockwise90 });
        Assert.Contains("-vf fps=2997/100,transpose=clock ", cmd);
    }

    [Fact]
    public void Repeated_frames_are_removed_before_rotation()
    {
        var options = Options() with { RemoveRepeatedFrames = true, Rotation = Rotation.Clockwise90 };
        Assert.Contains("-vf transpose=clock ", Build(options)); // nothing found (yet)

        var removal = new RepeatedFrameRemoval(new FrameRate(30, 1), [5]);
        Assert.Contains("-vf fps=30,decimate=cycle=5,transpose=clock ", Build(options with { RepeatedFrames = removal }));
    }

    [Fact]
    public void Nvenc_uses_constant_quality()
    {
        var cmd = Build(Options() with { UseNvenc = true });
        Assert.Contains("-c:v h264_nvenc -preset p5 -rc vbr -cq 23 -b:v 0 -pix_fmt yuv420p ", cmd);
        Assert.DoesNotContain("libx264", cmd);
    }

    [Fact]
    public void Av1_on_cpu_uses_svt_av1()
    {
        var cmd = Build(Options() with { VideoCodec = VideoCodec.Av1 });
        Assert.Contains("-c:v libsvtav1 -preset 8 -crf 32 -pix_fmt yuv420p -c:a aac -b:a 192k -movflags +faststart ", cmd);
        Assert.DoesNotContain("nvenc", cmd);
    }

    [Fact]
    public void Av1_with_nvenc_uses_av1_nvenc()
    {
        var cmd = Build(Options() with { VideoCodec = VideoCodec.Av1, UseNvenc = true });
        Assert.Contains("-c:v av1_nvenc -preset p5 -rc vbr -cq 32 -b:v 0 -pix_fmt yuv420p ", cmd);
        Assert.DoesNotContain("h264_nvenc", cmd);
        Assert.DoesNotContain("libsvtav1", cmd);
    }

    [Theory]
    [InlineData(VideoCodec.Av1, true, "-c:v av1_nvenc -preset p6 -rc vbr -cq 38 -b:v 0 -spatial-aq 1 -temporal-aq 1 -pix_fmt")]
    [InlineData(VideoCodec.H264, true, "-c:v h264_nvenc -preset p6 -rc vbr -cq 28 -b:v 0 -spatial-aq 1 -temporal-aq 1 -pix_fmt")]
    [InlineData(VideoCodec.Av1, false, "-c:v libsvtav1 -preset 6 -crf 38 -pix_fmt")]
    [InlineData(VideoCodec.H264, false, "-c:v libx264 -preset slow -crf 27 -pix_fmt")]
    public void Size_priority_uses_smaller_settings(VideoCodec codec, bool nvenc, string expected) =>
        Assert.Contains(expected, Build(Options() with { VideoCodec = codec, UseNvenc = nvenc, PreferSmallSize = true }));

    [Theory]
    [InlineData(VideoCodec.Av1)]
    [InlineData(VideoCodec.H264)]
    public void Size_priority_skips_slow_multipass(VideoCodec codec) =>
        Assert.DoesNotContain("-multipass", Build(Options() with { VideoCodec = codec, UseNvenc = true, PreferSmallSize = true }));

    [Fact]
    public void Size_priority_is_off_by_default()
    {
        var cmd = Build(Options() with { VideoCodec = VideoCodec.Av1, UseNvenc = true });
        Assert.DoesNotContain("-spatial-aq", cmd);
        Assert.DoesNotContain("-cq 38", cmd);
    }

    [Theory]
    [InlineData(VideoCodec.H264, false, "libx264")]
    [InlineData(VideoCodec.H264, true, "h264_nvenc")]
    [InlineData(VideoCodec.Av1, false, "libsvtav1")]
    [InlineData(VideoCodec.Av1, true, "av1_nvenc")]
    public void Encoder_follows_codec_and_nvenc(VideoCodec codec, bool nvenc, string encoder) =>
        Assert.Equal(encoder, FfmpegCommandBuilder.GetVideoEncoder(codec, nvenc));

    [Fact]
    public void App_checks_all_four_encoders() =>
        Assert.Equal(["libx264", "h264_nvenc", "libsvtav1", "av1_nvenc"], FfmpegTools.AppEncoders);
}

public class ValidatorTests
{
    private static readonly MediaInfo Media = new(TimeSpan.FromSeconds(60), 1920, 1080, null, "h264", "aac", 0);

    private static ConvertOptions Options() => new() { InputPath = @"C:\in\a.mov", OutputPath = @"C:\out\a.mp4" };

    [Fact]
    public void Valid_options_have_no_errors() =>
        Assert.Empty(ConvertOptionsValidator.Validate(Options() with { Start = TimeSpan.FromSeconds(1), End = TimeSpan.FromSeconds(2) }, Media));

    [Fact]
    public void End_before_start_is_an_error() =>
        Assert.Contains(ConvertOptionsValidator.Validate(Options() with { Start = TimeSpan.FromSeconds(5), End = TimeSpan.FromSeconds(5) }, Media),
            e => e.Contains("終了時刻は開始時刻より後"));

    [Fact]
    public void Cut_beyond_duration_is_an_error()
    {
        var errors = ConvertOptionsValidator.Validate(Options() with { Start = TimeSpan.FromSeconds(61), End = TimeSpan.FromSeconds(70) }, Media);
        Assert.Contains(errors, e => e.Contains("開始時刻が動画の長さ"));
        Assert.Contains(errors, e => e.Contains("終了時刻が動画の長さ"));
    }

    [Fact]
    public void Output_must_be_mp4_and_differ_from_input()
    {
        Assert.Contains(ConvertOptionsValidator.Validate(Options() with { OutputPath = @"C:\out\a.mkv" }, null), e => e.Contains(".mp4"));
        Assert.Contains(ConvertOptionsValidator.Validate(new ConvertOptions { InputPath = @"C:\v\A.MP4", OutputPath = @"c:\v\a.mp4" }, null),
            e => e.Contains("入力ファイルと同じ"));
    }

    [Fact]
    public void Missing_paths_are_errors()
    {
        var errors = ConvertOptionsValidator.Validate(new ConvertOptions { InputPath = "", OutputPath = "" }, null);
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Encoder_missing_from_ffmpeg_is_an_error()
    {
        HashSet<string> working = ["libx264", "h264_nvenc"];

        Assert.Null(ConvertOptionsValidator.CheckEncoder(Options(), working));
        Assert.Null(ConvertOptionsValidator.CheckEncoder(Options() with { UseNvenc = true }, working));
        Assert.Contains("libsvtav1", ConvertOptionsValidator.CheckEncoder(Options() with { VideoCodec = VideoCodec.Av1 }, working));
        Assert.Contains("av1_nvenc", ConvertOptionsValidator.CheckEncoder(Options() with { VideoCodec = VideoCodec.Av1, UseNvenc = true }, working));
    }

    [Fact]
    public void Settings_store_codec_by_name()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lefuge-settings-{Guid.NewGuid():N}.json");
        try
        {
            Assert.True(new AppSettings { VideoCodec = VideoCodec.Av1, UseNvenc = true, PreferSmallSize = true }.Save(path));
            Assert.Contains("\"VideoCodec\": \"Av1\"", File.ReadAllText(path));

            var loaded = AppSettings.Load(path);
            Assert.Equal(VideoCodec.Av1, loaded.VideoCodec);
            Assert.True(loaded.UseNvenc);
            Assert.True(loaded.PreferSmallSize);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Old_settings_without_codec_load_as_h264()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lefuge-settings-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{ "FfmpegPath": "C:\\ffmpeg\\ffmpeg.exe", "UseNvenc": true }""");
            Assert.Equal(VideoCodec.H264, AppSettings.Load(path).VideoCodec);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Output_duration_uses_cut_or_source()
    {
        Assert.Equal(TimeSpan.FromSeconds(55), (Options() with { Start = TimeSpan.FromSeconds(5) }).GetOutputDuration(Media.Duration));
        Assert.Equal(TimeSpan.FromSeconds(3), (Options() with { Start = TimeSpan.FromSeconds(2), End = TimeSpan.FromSeconds(5) }).GetOutputDuration(null));
        Assert.Null(Options().GetOutputDuration(null));
    }
}
