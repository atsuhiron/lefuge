namespace Lefuge.Core;

public enum Rotation
{
    None,
    Clockwise90,
    CounterClockwise90,
    Rotate180,
}

public enum VideoCodec
{
    H264,
    Av1,
}

/// <summary>Everything the user chose for one conversion. Output is always MP4 (H.264 or AV1 + AAC).</summary>
public sealed record ConvertOptions
{
    public required string InputPath { get; init; }
    public required string OutputPath { get; init; }

    /// <summary>Cut start; null means from the beginning.</summary>
    public TimeSpan? Start { get; init; }

    /// <summary>Cut end; null means to the end.</summary>
    public TimeSpan? End { get; init; }

    /// <summary>Target frame rate; null keeps the source frame rate.</summary>
    public FrameRate? FrameRate { get; init; }

    /// <summary>Look for repeated frames (24 fps stored as 30 fps) before converting, and take them out.</summary>
    public bool RemoveRepeatedFrames { get; init; }

    /// <summary>
    /// What that search found (see <see cref="FrameDifferenceReader"/>); null before it, or when there is
    /// nothing to remove.
    /// </summary>
    public RepeatedFrameRemoval? RepeatedFrames { get; init; }

    public Rotation Rotation { get; init; }

    public VideoCodec VideoCodec { get; init; }

    /// <summary>Encode on the GPU (h264_nvenc / av1_nvenc) instead of the CPU (libx264 / libsvtav1).</summary>
    public bool UseNvenc { get; init; }

    /// <summary>Lower quality a little for files about half the size (slower on the CPU).</summary>
    public bool PreferSmallSize { get; init; }

    /// <summary>
    /// With <see cref="PreferSmallSize"/>: when the output comes out no smaller than the source, the source is
    /// used instead (see <see cref="SourceFallback"/>). Applied after ffmpeg has finished; not an ffmpeg option.
    /// </summary>
    public bool UseSourceIfNotSmaller { get; init; }

    /// <summary>
    /// ffmpeg output options for what the app has no setting for, split into arguments ("-tune", "film").
    /// Checked by <see cref="ExtraOptions.Validate"/>; put just before the output file.
    /// </summary>
    public IReadOnlyList<string> ExtraArguments { get; init; } = [];

    /// <summary>Length of the output, used to turn ffmpeg's position into a percentage.</summary>
    public TimeSpan? GetOutputDuration(TimeSpan? sourceDuration)
    {
        var start = Start ?? TimeSpan.Zero;
        var end = End ?? sourceDuration;
        if (end is null) return null;
        var length = end.Value - start;
        return length > TimeSpan.Zero ? length : null;
    }
}
