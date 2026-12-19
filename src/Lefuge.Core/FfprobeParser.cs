using System.Globalization;
using System.Text.Json;

namespace Lefuge.Core;

/// <summary>Parses the output of <c>ffprobe -print_format json -show_format -show_streams</c>.</summary>
public static class FfprobeParser
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static MediaInfo Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        TimeSpan? duration = null;
        if (root.TryGetProperty("format", out var format))
            duration = ReadSeconds(format, "duration");

        int? width = null, height = null, rotation = null;
        FrameRate? frameRate = null, baseFrameRate = null;
        string? videoCodec = null, audioCodec = null;

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var type = ReadString(stream, "codec_type");
                if (type == "video" && videoCodec is null && !IsAttachedPicture(stream))
                {
                    videoCodec = ReadString(stream, "codec_name") ?? "unknown";
                    width = ReadInt(stream, "width");
                    height = ReadInt(stream, "height");
                    baseFrameRate = ReadFrameRate(stream, "r_frame_rate");
                    frameRate = ReadFrameRate(stream, "avg_frame_rate") ?? baseFrameRate;
                    rotation = ReadRotation(stream);
                    duration ??= ReadSeconds(stream, "duration");
                }
                else if (type == "audio" && audioCodec is null)
                {
                    audioCodec = ReadString(stream, "codec_name") ?? "unknown";
                }
            }
        }

        return new MediaInfo(duration, width, height, frameRate, videoCodec, audioCodec, rotation ?? 0)
        {
            BaseFrameRate = baseFrameRate,
        };
    }

    private static bool IsAttachedPicture(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var d)
        && d.TryGetProperty("attached_pic", out var a)
        && a.ValueKind == JsonValueKind.Number
        && a.GetInt32() == 1;

    /// <summary>Clockwise display rotation, normalized to 0/90/180/270.</summary>
    private static int? ReadRotation(JsonElement stream)
    {
        // Newer ffprobe: display matrix side data, "rotation" is counter-clockwise degrees (e.g. -90).
        if (stream.TryGetProperty("side_data_list", out var sideData) && sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in sideData.EnumerateArray())
            {
                if (item.TryGetProperty("rotation", out var r) && r.ValueKind == JsonValueKind.Number)
                    return Normalize(-r.GetDouble());
            }
        }

        // Older files: "rotate" tag, clockwise degrees.
        if (stream.TryGetProperty("tags", out var tags)
            && ReadString(tags, "rotate") is { } tag
            && double.TryParse(tag, NumberStyles.Float, Inv, out var clockwise))
            return Normalize(clockwise);

        return null;
    }

    private static int Normalize(double clockwiseDegrees)
    {
        var quarter = (int)Math.Round(clockwiseDegrees / 90.0);
        return ((quarter % 4) + 4) % 4 * 90;
    }

    private static string? ReadString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? ReadInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static TimeSpan? ReadSeconds(JsonElement e, string name) =>
        ReadString(e, name) is { } s
        && double.TryParse(s, NumberStyles.Float, Inv, out var seconds)
        && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : null;

    private static FrameRate? ReadFrameRate(JsonElement e, string name) =>
        Core.FrameRate.TryParse(ReadString(e, name), out var rate) ? rate : null;
}
