using System.Globalization;

namespace Lefuge.Core;

/// <summary>An exact frame rate stored as a reduced fraction (e.g. 30000/1001).</summary>
public readonly record struct FrameRate
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const double MaxValue = 1000;

    public long Numerator { get; }
    public long Denominator { get; }

    public FrameRate(long numerator, long denominator)
    {
        if (numerator <= 0 || denominator <= 0) throw new ArgumentOutOfRangeException(nameof(numerator));
        var g = Gcd(numerator, denominator);
        Numerator = numerator / g;
        Denominator = denominator / g;
    }

    public double Value => (double)Numerator / Denominator;

    /// <summary>"30" or "30000/1001" — the form ffmpeg's fps filter accepts.</summary>
    public string ToFfmpegString() =>
        Denominator == 1 ? Numerator.ToString(Inv) : $"{Numerator.ToString(Inv)}/{Denominator.ToString(Inv)}";

    /// <summary>Human-readable value such as "29.97".</summary>
    public override string ToString() => Value.ToString("0.###", Inv);

    /// <summary>Accepts decimals ("59.94") and fractions ("30000/1001").</summary>
    public static bool TryParse(string? text, out FrameRate rate)
    {
        rate = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();

        long num, den;
        var slash = text.IndexOf('/');
        if (slash >= 0)
        {
            if (!long.TryParse(text[..slash], NumberStyles.None, Inv, out num)) return false;
            if (!long.TryParse(text[(slash + 1)..], NumberStyles.None, Inv, out den)) return false;
        }
        else
        {
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, Inv, out var d)) return false;
            if (d > (decimal)MaxValue) return false;
            den = 1;
            while (decimal.Truncate(d) != d)
            {
                d *= 10;
                den *= 10;
                if (den > 1_000_000) return false;
            }
            num = (long)d;
        }

        if (num <= 0 || den <= 0) return false;
        var candidate = new FrameRate(num, den);
        if (candidate.Value > MaxValue) return false;
        rate = candidate;
        return true;
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }
}
