namespace Lefuge.Core;

/// <summary>
/// How to take the repeated frames out of a video: ffmpeg's decimate filter, once per cycle in
/// <paramref name="Cycles"/>. Each pass drops the frame most like the one before it out of every
/// <c>cycle</c> frames, so it follows the repeats even where an edit shifted their pattern. (The fps filter
/// picks frames by the clock and can lose a quarter of the real ones while keeping repeats.)
/// </summary>
/// <param name="StoredRate">The constant rate the video would be converted at otherwise, repeats included.</param>
public sealed record RepeatedFrameRemoval(FrameRate StoredRate, IReadOnlyList<int> Cycles)
{
    /// <summary>The rate once the repeats are gone.</summary>
    public FrameRate Rate => new(
        Cycles.Aggregate(StoredRate.Numerator, (n, cycle) => n * (cycle - 1)),
        Cycles.Aggregate(StoredRate.Denominator, (n, cycle) => n * cycle));

    /// <summary>
    /// fps first, to fill the gaps of a variable frame rate with repeats: decimate counts frames instead of
    /// reading timestamps, so each gap would otherwise shift the picture against the sound from there on.
    /// </summary>
    public IEnumerable<string> Filters => [$"fps={StoredRate.ToFfmpegString()}", .. Cycles.Select(c => $"decimate=cycle={c}")];
}

public enum RepeatedFrameStatus
{
    /// <summary>There are repeats, and they can be removed.</summary>
    Found,

    /// <summary>No lower rate would keep the real frames.</summary>
    None,

    /// <summary>The picture hardly changes, so nothing shows what the real rate is.</summary>
    TooStill,

    /// <summary>The file doesn't give a usual frame rate to work from.</summary>
    UnknownRate,
}

/// <param name="Removal">Set only when <paramref name="Status"/> is <see cref="RepeatedFrameStatus.Found"/>.</param>
public sealed record RepeatedFrameResult(RepeatedFrameStatus Status, RepeatedFrameRemoval? Removal = null);

/// <summary>
/// Finds the real frame rate of a video whose frames were repeated to reach a higher one (24 fps stored as
/// 30 fps), from how much each frame differs from the one before. Pure: no I/O.
/// <para>
/// There is no lower limit on the rate. What protects the video is that every candidate is tried out on the
/// whole clip, and the lowest one that keeps (nearly) every real frame, at (nearly) its original time, wins.
/// Animation drawn at 12 fps with 24 fps camera moves therefore stays at 24.
/// </para>
/// </summary>
public static class RepeatedFrameDetector
{
    /// <summary>Whole-number forms of the rates to try; 30 stands for 29.97 too.</summary>
    private static readonly double[] Rates =
        [1, 2, 3, 4, 5, 6, 7.5, 8, 10, 12, 12.5, 15, 16, 18, 20, 24, 25, 30, 40, 48, 50, 60, 72, 75, 90, 100, 120];

    /// <summary>Differences below this (in 0–255 brightness levels) are compression noise, not a new picture.</summary>
    internal const float Floor = 0.5f;

    /// <summary>A frame is a repeat when it changes less than this share of what its neighbours change.</summary>
    private const float RepeatShare = 0.35f;

    private const int MaxStoredRate = 240;
    private const int MinRealFrames = 10;
    private const double MaxShiftSeconds = 0.1;
    private const double MaxBadShare = 0.02;
    private const int MaxBadPerSecond = 2;

    private const int MaxCycle = 25; // the decimate filter's limit
    private const int MaxPasses = 5;
    private const int MaxOrders = 24;

    /// <summary>
    /// The rate to work from, or null when it isn't a usual one. Not the average: ffmpeg writes MP4 at a constant
    /// rate, so a video with a variable frame rate gets repeats up to this rate when it is converted.
    /// </summary>
    public static FrameRate? GetStoredRate(MediaInfo media) =>
        media.BaseFrameRate is { } rate && GetNominal(rate) is not null ? rate : null;

    /// <param name="differences">How much each frame differs from the one before it (see <see cref="FrameDifferenceReader"/>), starting with the second frame.</param>
    public static RepeatedFrameResult Detect(IReadOnlyList<float> differences, FrameRate storedRate)
    {
        if (GetNominal(storedRate) is not { } stored) return new(RepeatedFrameStatus.UnknownRate);

        var picture = NumberPictures(differences, storedRate.Value);
        var pictures = picture[^1] + 1;
        if (pictures < MinRealFrames) return new(RepeatedFrameStatus.TooStill);

        foreach (var rate in Rates)
        {
            if (rate >= stored) break;
            if (FindCycles(rate, stored, picture, differences, storedRate.Value) is { } cycles)
                return new(RepeatedFrameStatus.Found, new RepeatedFrameRemoval(storedRate, cycles));
        }
        return new(RepeatedFrameStatus.None);
    }

    /// <summary>29.97 → 30; null for rates that aren't a whole number or 1000/1001 of one.</summary>
    private static int? GetNominal(FrameRate rate)
    {
        var nominal = (int)Math.Round(rate.Value);
        return nominal is >= 2 and <= MaxStoredRate && Math.Abs(rate.Value / nominal - 1) <= 0.002 ? nominal : null;
    }

    /// <summary>Gives each frame the number of the picture it shows; a repeat has the number of the frame before.</summary>
    internal static int[] NumberPictures(IReadOnlyList<float> differences, double rate)
    {
        var picture = new int[differences.Count + 1];
        var reach = Math.Max(3, (int)Math.Round(rate / 2));
        for (var i = 0; i < differences.Count; i++)
        {
            // Third largest, so that a scene change or two doesn't make real frames look like repeats.
            float first = 0, second = 0, third = 0;
            for (var j = Math.Max(0, i - reach); j <= Math.Min(differences.Count - 1, i + reach); j++)
            {
                var d = differences[j];
                if (d > first) (first, second, third) = (d, first, second);
                else if (d > second) (second, third) = (d, second);
                else if (d > third) third = d;
            }

            var isReal = differences[i] >= Math.Max(Floor, third * RepeatShare);
            picture[i + 1] = picture[i] + (isReal ? 1 : 0);
        }
        return picture;
    }

    /// <summary>The passes that take the video down to <paramref name="rate"/> with the least damage; null if none is good enough.</summary>
    private static int[]? FindCycles(double rate, int stored, int[] picture, IReadOnlyList<float> differences, double fps)
    {
        int[]? best = null;
        var bestBad = int.MaxValue;
        foreach (var cycles in GetCycleOrders((int)Math.Round(rate * 2), stored * 2))
        {
            if (CountBadFrames(cycles, picture, differences, fps) is not { } bad || bad >= bestBad) continue;
            (best, bestBad) = (cycles, bad);
            if (bad == 0) break;
        }
        return best;
    }

    /// <summary>
    /// Plays the passes through on the numbered pictures and counts those that disappear or move in time.
    /// Null as soon as it is clear there are too many.
    /// </summary>
    internal static int? CountBadFrames(IReadOnlyList<int> cycles, int[] picture, IReadOnlyList<float> differences, double fps)
    {
        var kept = new List<int>(picture.Length);
        for (var i = 0; i < picture.Length; i++) kept.Add(i);
        foreach (var cycle in cycles) kept = Decimate(kept, cycle, picture, differences);

        var step = cycles.Aggregate(1.0, (s, cycle) => s * cycle / (cycle - 1)); // in source frames
        // At least one: the first cycle has nothing to compare its first frame with and may drop a real one.
        var allowed = Math.Max(1, (int)((picture[^1] + 1) * MaxBadShare));
        var recentBad = new Queue<int>();
        var bad = 0;
        var next = 0;

        for (var i = 0; i < picture.Length; i++)
        {
            if (i > 0 && picture[i] == picture[i - 1]) continue; // not the start of a new picture

            while (next < kept.Count && picture[kept[next]] < picture[i]) next++;
            var isGood = next < kept.Count && picture[kept[next]] == picture[i]
                         && Math.Abs(next * step - i) / fps <= MaxShiftSeconds;
            if (isGood) continue;

            bad++;
            recentBad.Enqueue(i);
            while (i - recentBad.Peek() >= fps) recentBad.Dequeue();
            if (bad > allowed || recentBad.Count > MaxBadPerSecond) return null;
        }
        return bad;
    }

    /// <summary>One decimate pass: out of every <paramref name="cycle"/> frames, drops the one most like the frame before it.</summary>
    private static List<int> Decimate(List<int> frames, int cycle, int[] picture, IReadOnlyList<float> differences)
    {
        var result = new List<int>(frames.Count);
        for (var start = 0; start < frames.Count; start += cycle)
        {
            var end = Math.Min(start + cycle, frames.Count);
            var drop = -1;
            if (end - start == cycle)
            {
                var lowest = float.MaxValue;
                for (var k = start; k < end; k++)
                {
                    if (k == 0) continue; // nothing to compare the first frame with
                    var difference = 0f;
                    for (var i = frames[k - 1]; i < frames[k]; i++) difference = Math.Max(difference, differences[i]);
                    if (picture[frames[k]] != picture[frames[k - 1]]) difference += 1000; // any repeat goes before any real frame
                    if (difference < lowest) (lowest, drop) = (difference, k);
                }
            }
            for (var k = start; k < end; k++)
                if (k != drop) result.Add(frames[k]);
        }
        return result;
    }

    /// <summary>The shortest lists of cycles whose passes multiply to numerator/denominator, in every order (up to a limit).</summary>
    internal static IReadOnlyList<int[]> GetCycleOrders(long numerator, long denominator)
    {
        for (var passes = 1; passes <= MaxPasses; passes++)
        {
            var orders = new List<int[]>();
            AddOrders([], numerator, denominator, passes, orders);
            if (orders.Count > 0) return orders;
        }
        return [];
    }

    private static void AddOrders(int[] chosen, long numerator, long denominator, int passes, List<int[]> orders)
    {
        if (passes == 0)
        {
            if (numerator == denominator) orders.Add(chosen);
            return;
        }
        for (var cycle = 2; cycle <= MaxCycle && orders.Count < MaxOrders; cycle++)
        {
            // What is left after this pass: (numerator/denominator) / ((cycle-1)/cycle). Each later pass at least halves.
            var (n, d) = (numerator * cycle, denominator * (cycle - 1));
            if (n > d || d > n << (passes - 1)) continue;
            AddOrders([.. chosen, cycle], n, d, passes - 1, orders);
        }
    }
}
