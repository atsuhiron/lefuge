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

    public static IReadOnlyList<string> Build(ConvertOptions options)
    {
        var args = new List<string> { "-hide_banner", "-y" };

        // Input seeking (-ss before -i) is fast and frame-accurate because we always re-encode.
        if (options.Start is { } start && start > TimeSpan.Zero)
            args.AddRange(["-ss", TimeCode.ToFfmpegSeconds(start)]);

        args.AddRange(["-i", options.InputPath]);

        if (options.End is { } end)
            args.AddRange(["-t", TimeCode.ToFfmpegSeconds(end - (options.Start ?? TimeSpan.Zero))]);

        // First video stream, and the first audio stream if there is one.
        args.AddRange(["-map", "0:v:0", "-map", "0:a:0?"]);

        var filters = BuildVideoFilters(options);
        if (filters.Count > 0)
            args.AddRange(["-vf", string.Join(",", filters)]);

        var encoder = GetVideoEncoder(options.VideoCodec, options.UseNvenc);
        args.AddRange(["-c:v", encoder]);
        args.AddRange(GetQualityArgs(encoder));
        args.AddRange(["-pix_fmt", "yuv420p"]);
        args.AddRange(["-c:a", "aac", "-b:a", "192k"]);
        args.AddRange(["-movflags", "+faststart"]);
        args.Add(options.OutputPath);
        return args;
    }

    /// <summary>
    /// Constant-quality settings. AV1 levels are set a little lower than H.264's because AV1 keeps more
    /// detail at the same level: they give about the quality of libx264 CRF 23 in a smaller file.
    /// </summary>
    private static string[] GetQualityArgs(string encoder) => encoder switch
    {
        "h264_nvenc" => ["-preset", "p5", "-rc", "vbr", "-cq", "23", "-b:v", "0"],
        "av1_nvenc" => ["-preset", "p5", "-rc", "vbr", "-cq", "32", "-b:v", "0"],
        "libsvtav1" => ["-preset", "8", "-crf", "32"],
        _ => ["-preset", "medium", "-crf", "23"],
    };

    private static List<string> BuildVideoFilters(ConvertOptions options)
    {
        var filters = new List<string>();

        // fps first so that rotation processes fewer frames when lowering the rate.
        if (options.FrameRate is { } rate)
            filters.Add($"fps={rate.ToFfmpegString()}");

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
