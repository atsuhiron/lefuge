using System.Globalization;

namespace Lefuge.Core;

/// <param name="OutTime">Position in the output written so far.</param>
/// <param name="Speed">Encoding speed relative to real time (1.5 = 1.5x), when known.</param>
/// <param name="IsEnd">True on ffmpeg's final progress block.</param>
public sealed record FfmpegProgress(TimeSpan OutTime, double? Speed, bool IsEnd);

/// <summary>
/// Reads the key=value lines of <c>ffmpeg -progress pipe:1</c>. Each block ends with a
/// "progress=continue|end" line, at which point a <see cref="FfmpegProgress"/> is produced.
/// </summary>
public sealed class FfmpegProgressParser
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private TimeSpan _outTime;
    private double? _speed;

    public FfmpegProgress? Feed(string line)
    {
        var eq = line.IndexOf('=');
        if (eq <= 0) return null;

        var key = line[..eq].Trim();
        var value = line[(eq + 1)..].Trim();

        switch (key)
        {
            case "out_time_us":
                if (long.TryParse(value, NumberStyles.Integer, Inv, out var us))
                    _outTime = TimeSpan.FromTicks(Math.Max(0, us) * 10);
                break;
            case "speed":
                _speed = double.TryParse(value.TrimEnd('x'), NumberStyles.Float, Inv, out var s) ? s : null;
                break;
            case "progress":
                return new FfmpegProgress(_outTime, _speed, value == "end");
        }

        return null;
    }
}
