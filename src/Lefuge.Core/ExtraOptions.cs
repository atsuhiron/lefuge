using System.Text;
using System.Text.RegularExpressions;

namespace Lefuge.Core;

/// <summary>Which streams of the output an option reaches. The output has one video stream and at most one audio stream.</summary>
[Flags]
internal enum StreamKinds
{
    None = 0,
    Video = 1,
    Audio = 2,
    Both = Video | Audio,
}

/// <summary>
/// One option of <see cref="ExtraOptions"/>, or a value standing where an option should be
/// (<see cref="Option"/> null: an error).
/// </summary>
/// <param name="Option">As written, without the dash: "c:v".</param>
/// <param name="Value">Null for a flag such as -an, or a value missing at the end.</param>
internal sealed record ExtraOption(string? Option, string? Value, IReadOnlyList<string> Arguments)
{
    /// <summary>The option's own name with aliases resolved: "c" for -c:v, -vcodec and -codec.</summary>
    public string Name { get; } = Option is null ? "" : ExtraOptions.Resolve(Option).Name;

    /// <summary>What follows the name: "v" in -c:v and in -vcodec; null when there is none.</summary>
    public string? Specifier { get; } = Option is null ? null : ExtraOptions.Resolve(Option).Specifier;

    public StreamKinds Streams => ExtraOptions.GetStreams(Name, Specifier);

    /// <summary>The video filter (-vf, -filter:v), which is joined to the app's filters instead of being added.</summary>
    public bool IsVideoFilter => Name == "filter" && Streams == StreamKinds.Video;

    /// <summary>"-preset slow", as the user would write it.</summary>
    public override string ToString() => CommandLineFormatter.Format("-" + Option, Value is null ? [] : [Value]);
}

/// <summary>
/// ffmpeg options the user writes for what the app has no setting for ("-tune film -ac 1"). They are output
/// options, put just before the output file. Anything that clashes with what the app sets, or with another of
/// them, is an error: ffmpeg would quietly use one of the two and drop the other.
/// </summary>
public static partial class ExtraOptions
{
    private const string Prefix = "追加オプション: ";

    // Static fields are set in the order written: InfoOptions is used by Flags and NotAllowed below.

    /// <summary>Print something and exit without converting.</summary>
    private static readonly string[] InfoOptions =
    [
        "h", "help", "?", "version", "buildconf", "formats", "muxers", "demuxers", "devices", "codecs", "decoders",
        "encoders", "bsfs", "protocols", "filters", "pix_fmts", "layouts", "sample_fmts", "dispositions", "colors",
        "sources", "sinks", "hwaccels", "L", "license",
    ];

    /// <summary>Options that take no value. Every other option is followed by its value.</summary>
    private static readonly HashSet<string> Flags =
    [
        "y", "n", "hide_banner", "nostdin", "stdin", "stats", "nostats", "benchmark", "benchmark_all", "copyts",
        "start_at_zero", "debug_ts", "ignore_unknown", "copy_unknown", "xerror", "report", "dump", "hex", "vstats",
        "qphist", "print_graphs", "shortest", "an", "vn", "sn", "dn", "bitexact", "copyinkf", "autoscale",
        "autorotate", "accurate_seek", "re", "fix_sub_duration", "fix_sub_duration_heartbeat", "ignore_chapters",
        "display_hflip", "display_vflip",
        .. InfoOptions,
    ];

    /// <summary>Other names for an option and a stream type: -vcodec is -c:v.</summary>
    private static readonly Dictionary<string, (string Name, string? Specifier)> Aliases = new()
    {
        ["vcodec"] = ("c", "v"), ["acodec"] = ("c", "a"), ["scodec"] = ("c", "s"), ["dcodec"] = ("c", "d"),
        ["codec"] = ("c", null),
        ["vf"] = ("filter", "v"), ["af"] = ("filter", "a"),
        ["ab"] = ("b", "a"), ["aq"] = ("q", "a"), ["qscale"] = ("q", null),
        ["vframes"] = ("frames", "v"), ["aframes"] = ("frames", "a"), ["dframes"] = ("frames", "d"),
        ["vtag"] = ("tag", "v"), ["atag"] = ("tag", "a"),
        ["lavfi"] = ("filter_complex", null), ["channel_layout"] = ("ch_layout", null),
    };

    /// <summary>Options that only ever apply to video, or to audio, when no stream is named.</summary>
    private static readonly HashSet<string> VideoOptions = ["r", "s", "aspect", "pix_fmt", "fpsmax", "force_key_frames"];
    private static readonly HashSet<string> AudioOptions = ["ar", "ac", "sample_fmt", "ch_layout"];

    /// <summary>Options that can't be written here at all, whatever the app's settings, and why.</summary>
    private static readonly Dictionary<string, string> NotAllowed = CreateNotAllowed();

    /// <summary>Rate control: the app always encodes at a constant quality, which these would replace.</summary>
    private static readonly HashSet<string> RateControl = ["crf", "cq", "qp", "rc", "q", "global_quality"];

    /// <summary>Filters that change the frame rate, which the FPS setting already does.</summary>
    private static readonly HashSet<string> RateFilters = ["fps", "framerate", "decimate", "mpdecimate", "minterpolate"];

    private static Dictionary<string, string> CreateNotAllowed()
    {
        var table = new Dictionary<string, string>();
        void Add(string reason, params string[] names)
        {
            foreach (var name in names) table[name] = reason;
        }

        Add("入力ファイルは「入力」で選んでください。", "i");
        Add("上書きするかどうかはアプリが確かめます。", "y", "n");
        Add("切り出す範囲は「カット」で指定してください。", "ss", "sseof", "t", "to");
        Add("FPS は「FPS」で指定してください。", "r", "fpsmax");
        Add("映像のコーデックは「エンコード」で選んでください（音声は AAC です）。", "c");
        Add("使うストリーム（映像 1 本と音声 1 本）はアプリが選びます。", "map");
        Add("フィルターは -vf（映像）か -af（音声）で指定してください。", "filter_complex", "filter_complex_script", "filter_script");
        Add("出力形式は MP4 です。", "f");
        Add("映像を出力しないオプションは使えません。", "vn");
        Add("進み具合の表示とキャンセルにアプリが使っています。", "progress", "stats", "nostats", "stats_period", "nostdin");
        Add("情報を表示して終わるオプションは使えません。", InfoOptions);
        Add("入力用のオプションです。ここに書いたオプションは出力に使われます。",
            "hwaccel", "hwaccel_device", "hwaccel_output_format", "re", "readrate", "readrate_initial_burst",
            "stream_loop", "itsoffset", "itsscale", "accurate_seek", "seek_timestamp", "autorotate",
            "display_rotation", "display_hflip", "display_vflip", "guess_layout_max", "ignore_chapters");
        return table;
    }

    /// <summary>
    /// Splits the text as a command line: spaces separate, "…" and '…' keep spaces in, and inside "…" \" is a
    /// quote. This reads back what <see cref="CommandLineFormatter"/> writes.
    /// </summary>
    /// <param name="error">User-facing (Japanese) message when a quote is left open.</param>
    public static bool TrySplit(string? text, out IReadOnlyList<string> arguments, out string? error)
    {
        var result = new List<string>();
        arguments = result;
        error = null;
        if (string.IsNullOrWhiteSpace(text)) return true;

        var current = new StringBuilder();
        var inArgument = false;
        char? quote = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is { } q)
            {
                if (c == q) quote = null;
                else if (q == '"' && c == '\\' && i + 1 < text.Length && text[i + 1] == '"') current.Append(text[++i]);
                else current.Append(c);
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inArgument) result.Add(current.ToString());
                current.Clear();
                inArgument = false;
            }
            else
            {
                if (c is '"' or '\'') quote = c;
                else current.Append(c);
                inArgument = true;
            }
        }

        if (quote is { } open)
        {
            error = $"{Prefix}引用符（{open}）が閉じていません。";
            arguments = [];
            return false;
        }

        if (inArgument) result.Add(current.ToString());
        return true;
    }

    /// <summary>"-an" is among the arguments: the output gets no audio, so the app leaves out its own.</summary>
    public static bool RemovesAudio(IReadOnlyList<string> arguments) =>
        Parse(arguments).Any(o => o is { Option: "an" });

    /// <summary>
    /// User-facing (Japanese) errors: options that are written wrongly, can't be used here, clash with what the
    /// app sets for <paramref name="options"/>, or with each other. Empty when <see cref="ConvertOptions.ExtraArguments"/>
    /// can be used.
    /// </summary>
    public static IReadOnlyList<string> Validate(ConvertOptions options)
    {
        var errors = new List<string>();
        var extra = Parse(options.ExtraArguments);
        var usable = new List<ExtraOption>();

        foreach (var option in extra)
        {
            if (CheckOne(option) is { } error) errors.Add(Prefix + error);
            else usable.Add(option);
        }

        // Against the app's own options, as they would be with these (-an takes out the app's audio).
        var removesAudio = usable.Any(o => o is { Option: "an" });
        var own = Parse(FfmpegCommandBuilder.BuildOwnArguments(options, withoutAudio: removesAudio))
            .Where(o => o.Option is not null && !NotAllowed.ContainsKey(o.Name))
            .ToList();
        foreach (var option in usable.Where(o => !o.IsVideoFilter))
        {
            if (own.FirstOrDefault(o => Clashes(o, option)) is { } app)
                errors.Add($"{Prefix}{option} はアプリの設定（{app}）と重なります。");
        }

        // Against each other.
        for (var i = 0; i < usable.Count; i++)
        {
            for (var j = i + 1; j < usable.Count; j++)
            {
                var (a, b) = (usable[i], usable[j]);
                if (!Clashes(a, b)) continue;
                errors.Add(a.Option == b.Option
                    ? $"{Prefix}-{a.Option} が 2 回、違う値で指定されています（{a.Value} と {b.Value}）。"
                    : $"{Prefix}{a} と {b} は同じものに違う値を指定しています。");
            }
        }

        if (removesAudio)
        {
            foreach (var option in usable.Where(o => o.Option != "an" && o.Streams == StreamKinds.Audio))
                errors.Add($"{Prefix}-an（音声なし）と {option} は同時に使えません。");
        }

        if (options.FrameRate is not null || options.RemoveRepeatedFrames)
        {
            foreach (var option in usable.Where(o => o.IsVideoFilter))
            {
                if (GetFilterNames(option.Value ?? "").FirstOrDefault(RateFilters.Contains) is { } filter)
                    errors.Add($"{Prefix}-{option.Option} の {filter} フィルターは FPS を変えるため、「FPS」の「指定」や「重複コマを除く」とは同時に使えません。");
            }
        }

        return errors.Distinct().ToList();
    }

    /// <summary>The error for an option on its own, whatever else is written; null when it can be used.</summary>
    private static string? CheckOne(ExtraOption option)
    {
        if (option.Option is null)
            return $"「{option.Value}」の前にオプション名がありません（値だけは書けません）。";
        if (option.Value is null && !IsFlag(option.Option))
            return $"-{option.Option} の値がありません。";
        if (NotAllowed.TryGetValue(option.Name, out var reason) && !(option.Name == "f" && option.Value == "mp4"))
            return $"-{option.Option} は使えません。{reason}";
        if (option.Name == "filter" && option.Streams != StreamKinds.Video && option.Streams != StreamKinds.Audio)
            return $"-{option.Option} は使えません。フィルターは -vf（映像）か -af（音声）で指定してください。";
        if ((option.Name == "b" && option.Streams.HasFlag(StreamKinds.Video)) || RateControl.Contains(option.Name))
            return $"-{option.Option} は使えません。画質（レート制御）はアプリが決めています（映像は「ファイルサイズを優先する」で変えられます）。";
        return null;
    }

    /// <summary>
    /// Both set the same thing for the same stream, to different values. A metadata entry clashes only with the
    /// same key. Writing the same value twice is allowed.
    /// </summary>
    private static bool Clashes(ExtraOption a, ExtraOption b)
    {
        if (a.Name != b.Name || a.Value == b.Value) return false;
        if (a.Name == "metadata")
            return a.Specifier == b.Specifier && MetadataKey(a.Value) == MetadataKey(b.Value);
        return (a.Streams & b.Streams) != StreamKinds.None;
    }

    private static string? MetadataKey(string? entry) => entry?.Split('=', 2)[0];

    /// <summary>Pairs each option with its value. Never fails: what is wrong is left for <see cref="Validate"/>.</summary>
    internal static List<ExtraOption> Parse(IReadOnlyList<string> arguments)
    {
        var result = new List<ExtraOption>();
        for (var i = 0; i < arguments.Count; i++)
        {
            var arg = arguments[i];
            if (!LooksLikeOption(arg))
            {
                result.Add(new(null, arg, [arg]));
                continue;
            }

            var option = arg[1..];
            if (!IsFlag(option) && i + 1 < arguments.Count && !LooksLikeOption(arguments[i + 1]))
            {
                result.Add(new(option, arguments[i + 1], [arg, arguments[i + 1]]));
                i++;
            }
            else
            {
                result.Add(new(option, null, [arg]));
            }
        }
        return result;
    }

    /// <summary>"-crf" is an option; "-1" and "-3dB" are values (negative numbers), and so is a lone "-".</summary>
    private static bool LooksLikeOption(string arg) =>
        arg.Length > 1 && arg[0] == '-' && !char.IsAsciiDigit(arg[1]) && arg[1] != '.';

    /// <summary>A flag, or a flag turned off ("-noautorotate").</summary>
    private static bool IsFlag(string option)
    {
        var name = option.Split(':', 2)[0];
        return Flags.Contains(name) || name.StartsWith("no", StringComparison.Ordinal) && Flags.Contains(name[2..]);
    }

    /// <summary>"c:v" → ("c", "v"); "vcodec" → ("c", "v"); "noautorotate" → ("autorotate", null).</summary>
    internal static (string Name, string? Specifier) Resolve(string option)
    {
        var parts = option.Split(':', 2);
        var name = parts[0];
        var specifier = parts.Length > 1 ? parts[1] : null;
        if (Aliases.TryGetValue(name, out var alias))
            return (alias.Name, alias.Specifier ?? specifier);
        if (name.StartsWith("no", StringComparison.Ordinal) && !Flags.Contains(name) && Flags.Contains(name[2..]))
            return (name[2..], specifier);
        return (name, specifier);
    }

    /// <summary>
    /// The streams a specifier picks out. Output stream 0 is the video and 1 the audio; subtitle and data
    /// streams are never written. Specifiers by program, metadata or id are taken to reach both.
    /// </summary>
    internal static StreamKinds GetStreams(string name, string? specifier)
    {
        if (string.IsNullOrEmpty(specifier))
            return VideoOptions.Contains(name) ? StreamKinds.Video : AudioOptions.Contains(name) ? StreamKinds.Audio : StreamKinds.Both;

        if (char.IsAsciiDigit(specifier[0]))
        {
            return specifier.Split(':')[0] switch
            {
                "0" => StreamKinds.Video,
                "1" => StreamKinds.Audio,
                _ => StreamKinds.None,
            };
        }

        return specifier[0] switch
        {
            'v' or 'V' => StreamKinds.Video,
            'a' => StreamKinds.Audio,
            's' or 'd' or 't' => StreamKinds.None,
            _ => StreamKinds.Both,
        };
    }

    /// <summary>"[in]scale=1280:-2,fps=24" → scale, fps. Commas inside '…' or after \ belong to the filter's options.</summary>
    internal static IEnumerable<string> GetFilterNames(string graph)
    {
        var segments = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < graph.Length; i++)
        {
            var c = graph[i];
            if (c == '\\' && i + 1 < graph.Length)
            {
                current.Append(c).Append(graph[++i]);
                continue;
            }
            if (c == '\'') quoted = !quoted;
            if (!quoted && c is ',' or ';')
            {
                segments.Add(current.ToString());
                current.Clear();
                continue;
            }
            current.Append(c);
        }
        segments.Add(current.ToString());

        foreach (var segment in segments)
        {
            var match = FilterName().Match(segment);
            if (match.Success) yield return match.Groups[1].Value.ToLowerInvariant();
        }
    }

    [GeneratedRegex(@"^\s*(?:\[[^\]]*\]\s*)*([A-Za-z0-9_]+)")]
    private static partial Regex FilterName();
}
