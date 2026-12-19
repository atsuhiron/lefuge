using Lefuge.Core;

namespace Lefuge.Core.Tests;

public class RepeatedFrameDetectorTests
{
    private const float Real = 14f;
    private const float Repeat = 0.3f;

    private static FrameRate Rate(string text) => FrameRate.TryParse(text, out var r) ? r : throw new ArgumentException(text);

    /// <summary>The picture number shown in each stored frame when <paramref name="real"/> fps is stored as <paramref name="stored"/> fps.</summary>
    private static List<int> Pictures(double real, double stored, double seconds, int skip = 0) =>
        [.. Enumerable.Range(skip, (int)(seconds * stored)).Select(i => (int)Math.Floor(i * real / stored + 0.5))];

    private static List<float> Differences(IReadOnlyList<int> pictures) =>
        [.. pictures.Zip(pictures.Skip(1), (a, b) => a == b ? Repeat : Real)];

    [Theory]
    [InlineData("24", "30", "24")]
    [InlineData("24", "30000/1001", "24000/1001")]
    [InlineData("25", "30", "25")]
    [InlineData("24", "25", "24")]
    [InlineData("24", "60", "24")]
    [InlineData("30", "60", "30")]
    [InlineData("15", "30", "15")]
    [InlineData("15", "60000/1001", "15000/1001")]
    [InlineData("12.5", "25", "12.5")]
    [InlineData("12", "24", "12")]
    [InlineData("10", "30", "10")]
    [InlineData("8", "24", "8")]
    [InlineData("7.5", "30", "7.5")]
    [InlineData("5", "30", "5")]
    public void Finds_the_real_rate(string real, string stored, string expected)
    {
        var storedRate = Rate(stored);
        var result = RepeatedFrameDetector.Detect(
            Differences(Pictures(Rate(real).Value, Math.Round(storedRate.Value), 20)), storedRate);

        Assert.Equal(RepeatedFrameStatus.Found, result.Status);
        Assert.Equal(Rate(expected), result.Removal!.Rate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void A_cut_may_start_anywhere_in_the_pattern(int skip)
    {
        foreach (var (real, stored) in new[] { (24, 30), (24, 60), (15, 30) })
        {
            var result = RepeatedFrameDetector.Detect(Differences(Pictures(real, stored, 10, skip)), new FrameRate(stored, 1));
            Assert.Equal(new FrameRate(real, 1), result.Removal?.Rate);
        }
    }

    [Fact]
    public void An_edit_may_break_the_pattern()
    {
        List<int> pictures = [.. Pictures(24, 30, 4.1), .. Pictures(24, 30, 8, skip: 602)];
        Assert.Equal(new FrameRate(24, 1), RepeatedFrameDetector.Detect(Differences(pictures), new FrameRate(30, 1)).Removal?.Rate);
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(4)]
    [InlineData(12.5)] // once took 25 → 2 fps: a long chain of cycles left no part of a short clip to check
    public void Short_clips_do_not_go_too_low(double seconds)
    {
        Assert.Equal(new FrameRate(24, 1),
            RepeatedFrameDetector.Detect(Differences(Pictures(24, 25, seconds)), new FrameRate(25, 1)).Removal?.Rate ?? new FrameRate(24, 1));
        Assert.Equal(RepeatedFrameStatus.None,
            RepeatedFrameDetector.Detect(Differences(Pictures(30, 30, seconds)), new FrameRate(30, 1)).Status);
    }

    [Fact]
    public void Keeps_the_rate_when_every_frame_is_real() =>
        Assert.Equal(new(RepeatedFrameStatus.None),
            RepeatedFrameDetector.Detect(Differences(Pictures(30, 30, 10)), new FrameRate(30, 1)));

    [Fact]
    public void Keeps_the_rate_of_the_fastest_part()
    {
        // Two minutes of animation drawn at 12 fps, with a 2 s camera move at 24.
        List<int> pictures = [.. Pictures(12, 24, 60)];
        pictures.AddRange(Pictures(24, 24, 2).Select(p => p + 10_000));
        pictures.AddRange(Pictures(12, 24, 60).Select(p => p + 20_000));

        Assert.Equal(RepeatedFrameStatus.None, RepeatedFrameDetector.Detect(Differences(pictures), new FrameRate(24, 1)).Status);
    }

    [Fact]
    public void Still_stretches_do_not_count_against_the_rate()
    {
        List<int> pictures = [.. Pictures(24, 30, 5), .. Enumerable.Repeat(1000, 300), .. Pictures(24, 30, 5).Select(p => p + 2000)];
        Assert.Equal(new FrameRate(24, 1), RepeatedFrameDetector.Detect(Differences(pictures), new FrameRate(30, 1)).Removal?.Rate);
    }

    [Fact]
    public void Scene_changes_do_not_make_real_frames_look_repeated()
    {
        var differences = Differences(Pictures(30, 30, 20));
        for (var i = 20; i < differences.Count; i += 45) differences[i] = 160;
        Assert.Equal(RepeatedFrameStatus.None, RepeatedFrameDetector.Detect(differences, new FrameRate(30, 1)).Status);
    }

    [Fact]
    public void Pictures_stay_within_a_tenth_of_a_second_of_their_time()
    {
        // Slides every 2.37 s: 1 fps would keep them all, but show some nearly a second late.
        var pictures = Enumerable.Range(0, 3000).Select(i => (int)(i / 71.1)).ToList();
        var differences = Differences(pictures);
        var removal = RepeatedFrameDetector.Detect(differences, new FrameRate(30, 1)).Removal;

        Assert.NotNull(removal);
        Assert.True(removal.Rate.Value >= 5, $"{removal.Rate} fps");
    }

    [Fact]
    public void Says_so_when_there_is_too_little_to_go_on()
    {
        Assert.Equal(RepeatedFrameStatus.TooStill, RepeatedFrameDetector.Detect([], new FrameRate(30, 1)).Status);
        Assert.Equal(RepeatedFrameStatus.TooStill,
            RepeatedFrameDetector.Detect(Enumerable.Repeat(0.1f, 600).ToList(), new FrameRate(30, 1)).Status);
    }

    [Fact]
    public void Removal_gives_the_exact_rate_and_filters()
    {
        var removal = new RepeatedFrameRemoval(new FrameRate(60000, 1001), [2, 5]);
        Assert.Equal("24000/1001", removal.Rate.ToFfmpegString());
        Assert.Equal(["fps=60000/1001", "decimate=cycle=2", "decimate=cycle=5"], removal.Filters);
    }

    [Theory]
    [InlineData("30", "30", "30")]
    [InlineData("2997/100", "30000/1001", "30000/1001")]
    [InlineData("18.4", "30", "30")] // variable frame rate: converted at 30 fps, with repeats
    [InlineData("27.5", "27.5", null)]
    [InlineData("30", "1000", null)]
    [InlineData("30", null, null)]
    public void Works_from_the_rate_ffmpeg_converts_at(string? average, string? nominal, string? expected)
    {
        var media = new MediaInfo(null, 640, 360, average is null ? null : Rate(average), "h264", null, 0)
        {
            BaseFrameRate = nominal is null ? null : Rate(nominal),
        };
        Assert.Equal(expected, RepeatedFrameDetector.GetStoredRate(media)?.ToFfmpegString());
    }

    [Fact]
    public void Cycle_orders_multiply_to_the_ratio()
    {
        Assert.Equal([[5]], RepeatedFrameDetector.GetCycleOrders(24, 30));
        Assert.Contains(RepeatedFrameDetector.GetCycleOrders(24, 60), c => c is [2, 5]);
        Assert.Contains(RepeatedFrameDetector.GetCycleOrders(24, 60), c => c is [5, 2]);
        Assert.Equal([[2, 2]], RepeatedFrameDetector.GetCycleOrders(15, 60).Where(c => c.Distinct().Count() == 1));
    }
}
