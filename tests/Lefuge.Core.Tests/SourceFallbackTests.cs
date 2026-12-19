using Lefuge.Core;

namespace Lefuge.Core.Tests;

public sealed class SourceFallbackTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("lefuge-fallback-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static ConvertOptions Options(string input = @"C:\in\動画.mp4", string output = @"C:\out\動画.mp4") =>
        new() { InputPath = input, OutputPath = output, PreferSmallSize = true, UseSourceIfNotSmaller = true };

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Can_use_source_for_a_plain_size_priority_conversion() =>
        Assert.True(SourceFallback.CanUseSource(Options()));

    [Fact]
    public void Can_use_source_with_a_zero_start_and_extensions_differing_only_in_case() =>
        Assert.True(SourceFallback.CanUseSource(Options(input: @"C:\in\a.MP4") with { Start = TimeSpan.Zero }));

    /// <summary>Taking out repeats doesn't change what the viewer sees.</summary>
    [Fact]
    public void Can_use_source_when_only_repeated_frames_were_removed() =>
        Assert.True(SourceFallback.CanUseSource(Options() with
        {
            RemoveRepeatedFrames = true, RepeatedFrames = new RepeatedFrameRemoval(new FrameRate(30, 1), [5]),
        }));

    [Fact]
    public void Cannot_use_source_without_size_priority_or_the_option()
    {
        Assert.False(SourceFallback.CanUseSource(Options() with { PreferSmallSize = false }));
        Assert.False(SourceFallback.CanUseSource(Options() with { UseSourceIfNotSmaller = false }));
    }

    [Fact]
    public void Cannot_use_source_when_the_content_is_changed()
    {
        FrameRate.TryParse("24", out var fps);
        Assert.False(SourceFallback.CanUseSource(Options() with { Start = TimeSpan.FromSeconds(1) }));
        Assert.False(SourceFallback.CanUseSource(Options() with { End = TimeSpan.FromSeconds(10) }));
        Assert.False(SourceFallback.CanUseSource(Options() with { FrameRate = fps }));
        Assert.False(SourceFallback.CanUseSource(Options() with { Rotation = Rotation.Rotate180 }));
    }

    [Fact]
    public void Cannot_use_source_of_another_file_type() =>
        Assert.False(SourceFallback.CanUseSource(Options(input: @"C:\in\動画.mov")));

    [Theory]
    [InlineData(1001, 1000, true)]
    [InlineData(1000, 1000, true)]
    [InlineData(999, 1000, false)]
    public void Source_is_used_when_the_output_is_not_smaller(long outputBytes, long sourceBytes, bool expected) =>
        Assert.Equal(expected, SourceFallback.ShouldUseSource(outputBytes, sourceBytes));

    [Fact]
    public void Copy_replaces_the_output_and_keeps_the_source()
    {
        var source = Write(@"in\動画 1.mp4", "source");
        var output = Write(@"out\動画 1.mp4", "converted, but larger");

        SourceFallback.ReplaceOutputWithSource(source, output, move: false);

        Assert.Equal("source", File.ReadAllText(output));
        Assert.Equal("source", File.ReadAllText(source));
        Assert.Equal(["動画 1.mp4"], Directory.GetFiles(Path.GetDirectoryName(output)!).Select(Path.GetFileName));
    }

    [Fact]
    public void Move_replaces_the_output_and_removes_the_source()
    {
        var source = Write(@"in\動画 1.mp4", "source");
        var output = Write(@"out\動画 1.mp4", "converted, but larger");

        SourceFallback.ReplaceOutputWithSource(source, output, move: true);

        Assert.Equal("source", File.ReadAllText(output));
        Assert.False(File.Exists(source));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_failed_replacement_leaves_the_converted_output(bool move)
    {
        var missingSource = Path.Combine(_dir, @"in\gone.mp4");
        var output = Write(@"out\gone.mp4", "converted");

        Assert.ThrowsAny<IOException>(() => SourceFallback.ReplaceOutputWithSource(missingSource, output, move));

        Assert.Equal("converted", File.ReadAllText(output));
        Assert.Equal(["gone.mp4"], Directory.GetFiles(Path.GetDirectoryName(output)!).Select(Path.GetFileName));
    }
}
