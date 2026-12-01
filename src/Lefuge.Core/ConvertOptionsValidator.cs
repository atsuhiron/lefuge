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

            if (!string.IsNullOrWhiteSpace(options.InputPath) && SamePath(options.InputPath, options.OutputPath))
                errors.Add("出力ファイルが入力ファイルと同じです。別の名前にしてください。");
        }

        if (options.Start is { } start && options.End is { } end && start >= end)
            errors.Add("終了時刻は開始時刻より後にしてください。");

        if (media?.Duration is { } duration)
        {
            if (options.Start is { } s && s >= duration)
                errors.Add($"開始時刻が動画の長さ（{TimeCode.Format(duration)}）を超えています。");
            if (options.End is { } e && e > duration)
                errors.Add($"終了時刻が動画の長さ（{TimeCode.Format(duration)}）を超えています。");
        }

        return errors;
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
