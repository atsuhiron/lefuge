namespace Lefuge.Core;

/// <summary>Turns <see cref="ConvertOptions"/> into ffmpeg arguments. Pure: no I/O.</summary>
public static class FfmpegCommandBuilder
{
    /// <summary>The ffmpeg encoder used for a codec on the CPU or the GPU.</summary>
    public static string GetVideoEncoder(VideoCodec codec, bool useNvenc) => (codec, useNvenc) switch
    {
        (VideoCodec.Av1, true) => "av1_nvenc",
        (VideoCodec.Av1, false) => "libsvtav1",
        (_, true) => "h264_nvenc",
        _ => "libx264",
    };

    /// <summary>
    /// The app's arguments, then <see cref="ConvertOptions.ExtraArguments"/>, then the output file. A video filter
    /// among the extra options is joined to the end of the app's filters (ffmpeg takes only one -vf), and -an
    /// leaves out the app's audio. Whether the extra options can be used is <see cref="ExtraOptions.Validate"/>'s
    /// business: here they are put in as written.
    /// </summary>
    public static IReadOnlyList<string> Build(ConvertOptions options)
    {
        var extra = ExtraOptions.Parse(options.ExtraArguments);
        // Like ffmpeg, the last -vf counts; writing two different ones is an error anyway.
        var videoFilter = extra.LastOrDefault(o => o.IsVideoFilter);

        var args = BuildOwnArguments(options, videoFilter?.Value, withoutAudio: extra.Any(o => o is { Option: "an" }));
        foreach (var option in extra.Where(o => !o.IsVideoFilter))
            args.AddRange(option.Arguments);
        args.Add(options.OutputPath);
        return args;
    }

    /// <summary>Everything before the output file except the extra options.</summary>
    /// <param name="extraVideoFilter">The user's video filter, applied after the app's.</param>
    /// <param name="withoutAudio">The user asked for no audio (-an).</param>
    internal static List<string> BuildOwnArguments(ConvertOptions options, string? extraVideoFilter = null, bool withoutAudio = false)
    {
        var args = new List<string> { "-hide_banner", "-y" };
        args.AddRange(BuildInput(options));

        // First video stream, and the first audio stream if there is one.
        args.AddRange(["-map", "0:v:0"]);
        if (!withoutAudio) args.AddRange(["-map", "0:a:0?"]);

        var filters = BuildVideoFilters(options);
        if (!string.IsNullOrEmpty(extraVideoFilter)) filters.Add(extraVideoFilter);
        if (filters.Count > 0)
            args.AddRange(["-vf", string.Join(",", filters)]);

        var encoder = GetVideoEncoder(options.VideoCodec, options.UseNvenc);
        args.AddRange(["-c:v", encoder]);
        args.AddRange(GetQualityArgs(encoder, options.PreferSmallSize));
        args.AddRange(["-pix_fmt", "yuv420p"]);
        if (!withoutAudio) args.AddRange(["-c:a", "aac", "-b:a", "192k"]);
        args.AddRange(["-movflags", "+faststart"]);
        return args;
    }

    /// <summary>The input file and the cut.</summary>
    internal static List<string> BuildInput(ConvertOptions options)
    {
        var args = new List<string>();

        // Input seeking (-ss before -i) is fast and frame-accurate because we always decode.
        if (options.Start is { } start && start > TimeSpan.Zero)
            args.AddRange(["-ss", TimeCode.ToFfmpegSeconds(start)]);

        args.AddRange(["-i", options.InputPath]);

        if (options.End is { } end)
            args.AddRange(["-t", TimeCode.ToFfmpegSeconds(end - (options.Start ?? TimeSpan.Zero))]);

        return args;
    }

    /// <summary>
    /// Constant-quality settings. The AV1 levels are higher numbers than H.264's because the scales
    /// differ: AV1 at 32 gives about the quality of libx264 CRF 23 in a smaller file.
    /// <para>
    /// Size priority raises the level (lower quality) and uses a slower preset; on NVENC it also turns on
    /// adaptive quantization, which moves bits to where the eye notices (flat areas, still parts). Files
    /// come out roughly half the size.
    /// </para>
    /// <para>
    /// NVENC's -multipass fullres is left out on purpose: in testing it barely shrank files but slowed
    /// encoding a lot.
    /// </para>
    /// </summary>
    private static string[] GetQualityArgs(string encoder, bool preferSmallSize) => (encoder, preferSmallSize) switch
    {
        ("h264_nvenc", false) => ["-preset", "p5", "-rc", "vbr", "-cq", "23", "-b:v", "0"],
        ("h264_nvenc", true) => ["-preset", "p6", "-rc", "vbr", "-cq", "28", "-b:v", "0", .. NvencSizeTuning],
        ("av1_nvenc", false) => ["-preset", "p5", "-rc", "vbr", "-cq", "32", "-b:v", "0"],
        ("av1_nvenc", true) => ["-preset", "p6", "-rc", "vbr", "-cq", "38", "-b:v", "0", .. NvencSizeTuning],
        ("libsvtav1", false) => ["-preset", "8", "-crf", "32"],
        ("libsvtav1", true) => ["-preset", "6", "-crf", "38"],
        (_, false) => ["-preset", "medium", "-crf", "23"],
        (_, true) => ["-preset", "slow", "-crf", "27"],
    };

    private static readonly string[] NvencSizeTuning = ["-spatial-aq", "1", "-temporal-aq", "1"];

    private static List<string> BuildVideoFilters(ConvertOptions options)
    {
        var filters = new List<string>();

        // fps first so that rotation processes fewer frames when lowering the rate.
        if (options.FrameRate is { } rate)
            filters.Add($"fps={rate.ToFfmpegString()}");
        else if (options.RepeatedFrames is { } repeated)
            filters.AddRange(repeated.Filters);

        switch (options.Rotation)
        {
            case Rotation.Clockwise90:
                filters.Add("transpose=clock");
                break;
            case Rotation.CounterClockwise90:
                filters.Add("transpose=cclock");
                break;
            case Rotation.Rotate180:
                filters.Add("hflip,vflip");
                break;
        }

        return filters;
    }
}
