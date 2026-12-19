using Lefuge.Core;

namespace Lefuge.Core.Tests;

public class ExtraOptionsTests
{
    private static ConvertOptions Options(string extra = "")
    {
        Assert.True(ExtraOptions.TrySplit(extra, out var arguments, out var error), error);
        return new() { InputPath = @"C:\in\a.mov", OutputPath = @"C:\out\result.mp4", ExtraArguments = arguments };
    }

    private static IReadOnlyList<string> Errors(string extra) => ExtraOptions.Validate(Options(extra));

    private static IReadOnlyList<string> Errors(ConvertOptions options) => ExtraOptions.Validate(options);

    private static string Build(ConvertOptions options) => string.Join(" ", FfmpegCommandBuilder.Build(options));

    // ---- splitting ----

    [Fact]
    public void Splits_on_spaces_and_keeps_quoted_spaces()
    {
        Assert.True(ExtraOptions.TrySplit("""  -tune film   -metadata title="旅行 2024" -x 'a b'c "" """, out var args, out _));
        Assert.Equal(["-tune", "film", "-metadata", "title=旅行 2024", "-x", "a bc", ""], args);
    }

    [Fact]
    public void Escaped_quote_inside_double_quotes()
    {
        Assert.True(ExtraOptions.TrySplit("""-metadata "comment=say \"hi\"" -vf "drawtext=text='a b'" """, out var args, out _));
        Assert.Equal(["-metadata", "comment=say \"hi\"", "-vf", "drawtext=text='a b'"], args);
    }

    [Fact]
    public void Reads_back_what_the_command_preview_writes()
    {
        string[] original = ["-metadata", "title=a \"b\" c", "-vf", "scale=1280:-2", "-x", "it's"];
        var line = CommandLineFormatter.Format("ffmpeg", original);
        Assert.True(ExtraOptions.TrySplit(line, out var args, out _));
        Assert.Equal(["ffmpeg", .. original], args);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Blank_is_no_options(string? text)
    {
        Assert.True(ExtraOptions.TrySplit(text, out var args, out var error));
        Assert.Empty(args);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("""-metadata "title=a""", "\"")]
    [InlineData("-metadata 'title=a", "'")]
    public void Open_quote_is_an_error(string text, string quote)
    {
        Assert.False(ExtraOptions.TrySplit(text, out var args, out var error));
        Assert.Empty(args);
        Assert.Contains($"引用符（{quote}）が閉じていません", error);
    }

    // ---- what is allowed ----

    [Fact]
    public void Options_the_app_has_no_setting_for_are_fine() =>
        Assert.Empty(Errors("-tune film -profile:v high -level 4.1 -g 120 -x264-params keyint=60 -ac 1 -ar 48000 " +
                            "-af volume=-3dB -s 1280x720 -metadata title=x -map_metadata -1 -threads 4 -f mp4"));

    [Fact]
    public void No_options_no_errors() => Assert.Empty(Errors(""));

    [Fact]
    public void The_same_value_as_the_app_is_not_a_clash()
    {
        Assert.Empty(Errors("-pix_fmt yuv420p -movflags +faststart -hide_banner"));
        Assert.Empty(Errors(Options("-preset slow") with { PreferSmallSize = true }));
    }

    [Fact]
    public void Negative_numbers_are_values_not_options() =>
        Assert.Empty(Errors("-map_metadata -1 -af volume=-0.5"));

    // ---- written wrongly ----

    [Fact]
    public void Option_without_its_value()
    {
        Assert.Equal(["追加オプション: -tune の値がありません。"], Errors("-tune"));
        Assert.Equal(["追加オプション: -tune の値がありません。"], Errors("-tune -ac 1"));
    }

    [Fact]
    public void Value_without_an_option() =>
        Assert.Equal(["追加オプション: 「film」の前にオプション名がありません（値だけは書けません）。"], Errors("film -ac 1"));

    // ---- can't be used here ----

    [Theory]
    [InlineData("-i other.mp4", "-i", "「入力」")]
    [InlineData("-y", "-y", "上書き")]
    [InlineData("-n", "-n", "上書き")]
    [InlineData("-ss 5", "-ss", "「カット」")]
    [InlineData("-t 3", "-t", "「カット」")]
    [InlineData("-to 00:01:00", "-to", "「カット」")]
    [InlineData("-r 24", "-r", "「FPS」")]
    [InlineData("-c:v libx265", "-c:v", "「エンコード」")]
    [InlineData("-vcodec h264", "-vcodec", "「エンコード」")]
    [InlineData("-codec copy", "-codec", "「エンコード」")]
    [InlineData("-c:a libopus", "-c:a", "AAC")]
    [InlineData("-map 0", "-map", "ストリーム")]
    [InlineData("-filter_complex [0:v]scale=1:1", "-filter_complex", "-vf")]
    [InlineData("-filter scale=1:1", "-filter", "-vf")]
    [InlineData("-f mov", "-f", "MP4")]
    [InlineData("-vn", "-vn", "映像")]
    [InlineData("-progress pipe:2", "-progress", "キャンセル")]
    [InlineData("-nostdin", "-nostdin", "キャンセル")]
    [InlineData("-version", "-version", "情報")]
    [InlineData("-hwaccel cuda", "-hwaccel", "入力用")]
    [InlineData("-noautorotate", "-noautorotate", "入力用")]
    [InlineData("-crf 20", "-crf", "画質")]
    [InlineData("-cq 30", "-cq", "画質")]
    [InlineData("-qscale:v 2", "-qscale:v", "画質")]
    [InlineData("-b:v 2M", "-b:v", "画質")]
    [InlineData("-b 2M", "-b", "画質")]
    public void Options_for_what_the_app_does_itself_are_errors(string extra, string option, string reason)
    {
        var error = Assert.Single(Errors(extra));
        Assert.StartsWith($"追加オプション: {option} は使えません。", error);
        Assert.Contains(reason, error);
    }

    // ---- clashes with the app's settings ----

    [Theory]
    [InlineData("-preset slow", "-preset medium")]
    [InlineData("-preset:v veryfast", "-preset medium")]
    [InlineData("-pix_fmt yuv420p10le", "-pix_fmt yuv420p")]
    [InlineData("-movflags +frag_keyframe", "-movflags +faststart")]
    [InlineData("-b:a 128k", "-b:a 192k")]
    [InlineData("-ab 128k", "-b:a 192k")]
    public void Different_value_for_an_option_the_app_sets(string extra, string app) =>
        Assert.Equal([$"追加オプション: {extra} はアプリの設定（{app}）と重なります。"], Errors(extra));

    [Fact]
    public void Clashes_follow_the_settings()
    {
        // NVENC sets adaptive quantization only for size priority.
        var nvenc = Options("-spatial-aq 0") with { UseNvenc = true };
        Assert.Empty(Errors(nvenc));
        Assert.Equal(["追加オプション: -spatial-aq 0 はアプリの設定（-spatial-aq 1）と重なります。"], Errors(nvenc with { PreferSmallSize = true }));
    }

    // ---- contradicting each other ----

    [Theory]
    [InlineData("-ac 1 -ac 2", "追加オプション: -ac が 2 回、違う値で指定されています（1 と 2）。")]
    [InlineData("-vf scale=640:-2 -vf scale=320:-2", "追加オプション: -vf が 2 回、違う値で指定されています（scale=640:-2 と scale=320:-2）。")]
    [InlineData("-vf scale=640:-2 -filter:v crop=100:100", "追加オプション: -vf scale=640:-2 と -filter:v crop=100:100 は同じものに違う値を指定しています。")]
    [InlineData("-profile high -profile:v main", "追加オプション: -profile high と -profile:v main は同じものに違う値を指定しています。")]
    [InlineData("-metadata title=a -metadata title=b", "追加オプション: -metadata が 2 回、違う値で指定されています（title=a と title=b）。")]
    public void Same_thing_twice_with_different_values(string extra, string error) =>
        Assert.Equal([error], Errors(extra));

    [Theory]
    [InlineData("-ac 1 -ac 1")]
    [InlineData("-profile:v high -profile:a aac_low")]
    [InlineData("-metadata title=a -metadata artist=b")]
    [InlineData("-metadata:s:v:0 title=a -metadata title=b")]
    [InlineData("-af volume=2 -vf scale=640:-2")]
    public void Different_streams_keys_or_equal_values_are_fine(string extra) =>
        Assert.Empty(Errors(extra));

    // ---- no audio ----

    [Fact]
    public void No_audio_takes_out_the_apps_audio()
    {
        var options = Options("-an -metadata title=x");
        Assert.Empty(Errors(options));
        Assert.True(ExtraOptions.RemovesAudio(options.ExtraArguments));

        var cmd = Build(options);
        Assert.DoesNotContain("0:a", cmd);
        Assert.DoesNotContain("-c:a", cmd);
        Assert.DoesNotContain("-b:a", cmd);
        Assert.EndsWith(@"-movflags +faststart -an -metadata title=x C:\out\result.mp4", cmd);
    }

    [Theory]
    [InlineData("-an -ac 1", "-ac 1")]
    [InlineData("-an -af volume=2", "-af volume=2")]
    [InlineData("-ar 44100 -an", "-ar 44100")]
    [InlineData("-an -b:a 128k", "-b:a 128k")]
    [InlineData("-an -profile:a aac_low", "-profile:a aac_low")]
    public void No_audio_and_an_audio_option_contradict(string extra, string audio) =>
        Assert.Equal([$"追加オプション: -an（音声なし）と {audio} は同時に使えません。"], Errors(extra));

    [Fact]
    public void Audio_stays_without_an() => Assert.False(ExtraOptions.RemovesAudio(Options("-ac 1").ExtraArguments));

    // ---- video filters ----

    [Fact]
    public void Extra_options_go_just_before_the_output()
    {
        var cmd = Build(Options("-tune film -ac 1"));
        Assert.EndsWith(@"-c:a aac -b:a 192k -movflags +faststart -tune film -ac 1 C:\out\result.mp4", cmd);
    }

    [Fact]
    public void Video_filter_alone()
    {
        var cmd = Build(Options("-vf scale=1280:-2"));
        Assert.Contains("-map 0:a:0? -vf scale=1280:-2 -c:v libx264 ", cmd);
        Assert.Single(FfmpegCommandBuilder.Build(Options("-vf scale=1280:-2")), a => a == "-vf");
    }

    [Fact]
    public void Video_filter_comes_after_the_apps_filters()
    {
        var rotated = Options("-filter:v:0 scale=1280:-2") with { Rotation = Rotation.Clockwise90 };
        Assert.Empty(Errors(rotated));
        Assert.Contains("-vf transpose=clock,scale=1280:-2 ", Build(rotated));

        var removal = new RepeatedFrameRemoval(new FrameRate(30, 1), [5]);
        var repeats = Options("-vf scale=1280:-2") with { RemoveRepeatedFrames = true, RepeatedFrames = removal };
        Assert.Empty(Errors(repeats));
        Assert.Contains("-vf fps=30,decimate=cycle=5,scale=1280:-2 ", Build(repeats));
        Assert.Single(FfmpegCommandBuilder.Build(repeats), a => a == "-vf");
    }

    [Theory]
    [InlineData("-vf fps=24", "fps")]
    [InlineData("-vf scale=1280:-2,fps=24", "fps")]
    [InlineData("-vf [in]minterpolate=fps=60[out]", "minterpolate")]
    [InlineData("-filter:v mpdecimate", "mpdecimate")]
    public void Frame_rate_filters_contradict_the_fps_setting(string extra, string filter)
    {
        FrameRate.TryParse("30", out var rate);
        Assert.Empty(Errors(extra));

        var error = Assert.Single(Errors(Options(extra) with { FrameRate = rate }));
        Assert.Contains($"の {filter} フィルターは FPS を変えるため", error);
        Assert.Single(Errors(Options(extra) with { RemoveRepeatedFrames = true }));
    }

    [Fact]
    public void Filter_names_skip_quoted_and_escaped_commas()
    {
        Assert.Equal(["drawtext", "scale"], ExtraOptions.GetFilterNames("drawtext=text='a,fps=3',scale=1:1"));
        Assert.Equal(["select", "scale"], ExtraOptions.GetFilterNames(@"select=eq(n\,fps),scale=1:1"));
        Assert.Equal(["crop", "fps"], ExtraOptions.GetFilterNames("[in] crop=10:10 ; [a]fps=24"));
    }

    [Fact]
    public void Source_is_not_used_in_place_of_an_output_with_extra_options()
    {
        var options = Options() with { PreferSmallSize = true, UseSourceIfNotSmaller = true, InputPath = @"C:\in\a.mp4" };
        Assert.True(SourceFallback.CanUseSource(options));
        Assert.False(SourceFallback.CanUseSource(options with { ExtraArguments = ["-an"] }));
    }
}
