using Lefuge.Core;

namespace Lefuge.Core.Tests;

public class TimeCodeTests
{
    [Theory]
    [InlineData("01:02:03.5", 3723.5)]
    [InlineData("02:03", 123)]
    [InlineData("123.25", 123.25)]
    [InlineData(" 0:00:01.001 ", 1.001)]
    [InlineData("0", 0)]
    public void Parses_valid_input(string text, double expectedSeconds)
    {
        Assert.True(TimeCode.TryParse(text, out var value));
        Assert.Equal(expectedSeconds, value.TotalSeconds, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1:2:3:4")]
    [InlineData("01:60")]
    [InlineData("1:60:00")]
    [InlineData("-5")]
    [InlineData("1:")]
    [InlineData("1,5")]
    public void Rejects_invalid_input(string text) => Assert.False(TimeCode.TryParse(text, out _));

    [Fact]
    public void Formats_for_display_and_ffmpeg()
    {
        var t = TimeSpan.FromSeconds(3723.5);
        Assert.Equal("01:02:03.500", TimeCode.Format(t));
        Assert.Equal("3723.5", TimeCode.ToFfmpegSeconds(t));
    }
}

public class FrameRateTests
{
    [Theory]
    [InlineData("30", "30")]
    [InlineData("59.94", "2997/50")]
    [InlineData("30000/1001", "30000/1001")]
    [InlineData("60/2", "30")]
    [InlineData("23.976", "2997/125")]
    public void Parses_to_exact_fraction(string text, string expected)
    {
        Assert.True(FrameRate.TryParse(text, out var rate));
        Assert.Equal(expected, rate.ToFfmpegString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-30")]
    [InlineData("0/0")]
    [InlineData("30/0")]
    [InlineData("abc")]
    [InlineData("5000")]
    public void Rejects_invalid_input(string text) => Assert.False(FrameRate.TryParse(text, out _));

    [Fact]
    public void Displays_rounded_value() =>
        Assert.Equal("29.97", new FrameRate(30000, 1001).ToString());
}

public class FfmpegProgressParserTests
{
    [Fact]
    public void Emits_progress_at_end_of_each_block()
    {
        var parser = new FfmpegProgressParser();
        Assert.Null(parser.Feed("frame=120"));
        Assert.Null(parser.Feed("out_time_us=4000000"));
        Assert.Null(parser.Feed("speed=2.5x"));
        var p = parser.Feed("progress=continue");

        Assert.NotNull(p);
        Assert.Equal(TimeSpan.FromSeconds(4), p.OutTime);
        Assert.Equal(2.5, p.Speed);
        Assert.False(p.IsEnd);

        Assert.True(parser.Feed("progress=end")!.IsEnd);
    }

    [Fact]
    public void Ignores_unknown_values()
    {
        var parser = new FfmpegProgressParser();
        parser.Feed("out_time_us=N/A");
        parser.Feed("speed=N/A");
        var p = parser.Feed("progress=continue")!;
        Assert.Equal(TimeSpan.Zero, p.OutTime);
        Assert.Null(p.Speed);
    }
}

public class FfprobeParserTests
{
    [Fact]
    public void Reads_video_audio_and_rotation()
    {
        const string json = """
        {
          "streams": [
            { "codec_type": "video", "codec_name": "mjpeg", "width": 300, "height": 300,
              "avg_frame_rate": "0/0", "disposition": { "attached_pic": 1 } },
            { "codec_type": "video", "codec_name": "h264", "width": 1920, "height": 1080,
              "avg_frame_rate": "30000/1001", "r_frame_rate": "30/1",
              "side_data_list": [ { "side_data_type": "Display Matrix", "rotation": -90 } ] },
            { "codec_type": "audio", "codec_name": "aac" }
          ],
          "format": { "duration": "12.345000" }
        }
        """;

        var info = FfprobeParser.Parse(json);

        Assert.Equal("h264", info.VideoCodec);
        Assert.Equal("aac", info.AudioCodec);
        Assert.Equal(12.345, info.Duration!.Value.TotalSeconds, 3);
        Assert.Equal("30000/1001", info.FrameRate!.Value.ToFfmpegString());
        Assert.Equal("30", info.BaseFrameRate!.Value.ToFfmpegString());
        Assert.Equal(90, info.Rotation);
        Assert.Equal(1080, info.DisplayWidth);
        Assert.Equal(1920, info.DisplayHeight);
    }

    [Fact]
    public void Handles_missing_audio_and_old_rotate_tag()
    {
        const string json = """
        {
          "streams": [
            { "codec_type": "video", "codec_name": "hevc", "width": 640, "height": 480,
              "avg_frame_rate": "0/0", "r_frame_rate": "25/1", "duration": "3.0",
              "tags": { "rotate": "270" } }
          ],
          "format": {}
        }
        """;

        var info = FfprobeParser.Parse(json);

        Assert.False(info.HasAudio);
        Assert.Equal("25", info.FrameRate!.Value.ToFfmpegString());
        Assert.Equal(3.0, info.Duration!.Value.TotalSeconds, 3);
        Assert.Equal(270, info.Rotation);
    }
}

public class CommandLineFormatterTests
{
    [Fact]
    public void Quotes_only_when_needed()
    {
        var line = CommandLineFormatter.Format("ffmpeg", ["-i", @"C:\My Videos\a.mp4", "-vf", "fps=30", ""]);
        Assert.Equal(@"ffmpeg -i ""C:\My Videos\a.mp4"" -vf fps=30 """"", line);
    }
}
