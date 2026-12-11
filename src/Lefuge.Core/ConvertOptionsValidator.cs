namespace Lefuge.Core;

public static class ConvertOptionsValidator
{
    /// <summary>Returns user-facing (Japanese) error messages; empty when the options can be run.</summary>
    /// <param name="media">Probe result of the input, when available, to check the cut against its length.</param>
    public static IReadOnlyList<string> Validate(ConvertOptions options, MediaInfo? media)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(options.InputPath))
            errors.Add("入力ファイルを選んでください。");

        if (string.IsNullOrWhiteSpace(options.OutputPath))
        {
            errors.Add("出力ファイルを指定してください。");
        }
        else
        {
            if (!string.Equals(Path.GetExtension(options.OutputPath), ".mp4", StringComparison.OrdinalIgnoreCase))
                errors.Add("出力ファイルの拡張子は .mp4 にしてください。");

            if (!string.IsNullOrWhiteSpace(options.InputPath) && PathCompare.SameLocation(options.InputPath, options.OutputPath))
                errors.Add("出力ファイルが入力ファイルと同じです。別の名前にしてください。");
        }

        if (CheckCutOrder(options) is { } cutError)
            errors.Add(cutError);

        if (media?.Duration is { } duration)
        {
            if (options.Start is { } s && s >= duration)
                errors.Add($"開始時刻が動画の長さ（{TimeCode.Format(duration)}）を超えています。");
            if (options.End is { } e && e > duration)
                errors.Add($"終了時刻が動画の長さ（{TimeCode.Format(duration)}）を超えています。");
        }

        return errors;
    }

    /// <summary>The error message when the chosen encoder does not work with this ffmpeg; otherwise null.</summary>
    public static string? CheckEncoder(ConvertOptions options, IReadOnlySet<string> workingEncoders)
    {
        var encoder = FfmpegCommandBuilder.GetVideoEncoder(options.VideoCodec, options.UseNvenc);
        if (workingEncoders.Contains(encoder)) return null;
        return encoder == "libsvtav1"
            ? "この ffmpeg には AV1 の CPU エンコーダー（libsvtav1）が入っていません。H.264 を選ぶか、libsvtav1 入りの ffmpeg を指定してください。"
            : $"この ffmpeg では {encoder} エンコーダーが使えません。別の ffmpeg を指定してください。";
    }

    /// <summary>The error message when the cut ends before it starts; otherwise null.</summary>
    internal static string? CheckCutOrder(ConvertOptions options) =>
        options.Start is { } start && options.End is { } end && start >= end
            ? "終了時刻は開始時刻より後にしてください。"
            : null;
}
