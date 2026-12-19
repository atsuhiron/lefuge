namespace Lefuge.Core;

/// <summary>What ffprobe told us about the input file.</summary>
/// <param name="Rotation">Display rotation in clockwise degrees (0, 90, 180 or 270) from the file's metadata.</param>
public sealed record MediaInfo(
    TimeSpan? Duration,
    int? Width,
    int? Height,
    FrameRate? FrameRate,
    string? VideoCodec,
    string? AudioCodec,
    int Rotation)
{
    /// <summary>ffprobe's r_frame_rate: the rate the timestamps are laid out for. <see cref="FrameRate"/> is the average.</summary>
    public FrameRate? BaseFrameRate { get; init; }

    public bool HasVideo => VideoCodec is not null;
    public bool HasAudio => AudioCodec is not null;

    /// <summary>Width as the video is displayed (after its rotation metadata).</summary>
    public int? DisplayWidth => Rotation is 90 or 270 ? Height : Width;

    /// <summary>Height as the video is displayed (after its rotation metadata).</summary>
    public int? DisplayHeight => Rotation is 90 or 270 ? Width : Height;
}
