namespace Lefuge.Core;

public enum Rotation
{
    None,
    Clockwise90,
    CounterClockwise90,
    Rotate180,
}

/// <summary>Everything the user chose for one conversion. Output is always MP4 (H.264 + AAC).</summary>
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

    public Rotation Rotation { get; init; }

    /// <summary>Encode with h264_nvenc instead of libx264.</summary>
    public bool UseNvenc { get; init; }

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
