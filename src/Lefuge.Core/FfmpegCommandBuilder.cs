namespace Lefuge.Core;

/// <summary>Turns <see cref="ConvertOptions"/> into ffmpeg arguments. Pure: no I/O.</summary>
public static class FfmpegCommandBuilder
{
    // Fixed encode settings: MP4 / H.264 / AAC.
    private const string Crf = "23";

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

        if (options.UseNvenc)
            args.AddRange(["-c:v", "h264_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", Crf, "-b:v", "0"]);
        else
            args.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", Crf]);

        args.AddRange(["-pix_fmt", "yuv420p"]);
        args.AddRange(["-c:a", "aac", "-b:a", "192k"]);
        args.AddRange(["-movflags", "+faststart"]);
        args.Add(options.OutputPath);
        return args;
    }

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
