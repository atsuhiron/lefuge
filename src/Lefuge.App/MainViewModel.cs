using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lefuge.Core;

namespace Lefuge.App;

public sealed record RotationOption(Rotation Value, string Label)
{
    public static IReadOnlyList<RotationOption> All { get; } =
    [
        new(Rotation.None, "なし"),
        new(Rotation.Clockwise90, "右に 90°（時計回り）"),
        new(Rotation.CounterClockwise90, "左に 90°（反時計回り）"),
        new(Rotation.Rotate180, "180°"),
    ];
}

public enum FrameRateMode
{
    Keep,
    Custom,
    RemoveRepeats,
}

public sealed partial class MainViewModel : ObservableObject
{
    private const string DefaultMediaInfoText = "動画ファイルを選ぶか、このウィンドウにドラッグ＆ドロップしてください。";
    private const int MaxLogLength = 400_000;
    private static readonly TimeSpan LogUpdateInterval = TimeSpan.FromMilliseconds(200);

    private readonly IUiService _ui;
    private readonly AppSettings _settings;
    private readonly string _settingsPath;
    private readonly StringBuilder _log = new();
    private bool _isLogUpdatePending;

    private MediaInfo? _media;
    private string? _ffprobePath;
    private string? _autoOutputPath;
    private ConvertOptions? _runnableOptions;
    private CancellationTokenSource? _probeCts;
    private int _ffmpegCheckId;

    /// <summary>Encoders that test-encoded successfully with the current ffmpeg; null until checked.</summary>
    private IReadOnlySet<string>? _workingEncoders;

    public MainViewModel(IUiService ui, AppSettings settings, string settingsPath)
    {
        _ui = ui;
        _settings = settings;
        _settingsPath = settingsPath;
        _useNvenc = settings.UseNvenc;
        _selectedCodec = Enum.IsDefined(settings.VideoCodec) ? settings.VideoCodec : VideoCodec.H264;
        _preferSmallSize = settings.PreferSmallSize;
        _useSourceIfNotSmaller = settings.UseSourceIfNotSmaller;
        _extraOptionsText = settings.ExtraOptions ?? "";
        _isFolderMode = settings.IsFolderMode;
    }

    public IReadOnlyList<RotationOption> RotationOptions => RotationOption.All;

    [ObservableProperty] private string _inputPath = "";
    [ObservableProperty] private string _mediaInfoText = DefaultMediaInfoText;
    [ObservableProperty] private string _startText = "";
    [ObservableProperty] private string _endText = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(KeepFrameRate), nameof(UseCustomFrameRate), nameof(RemoveRepeatedFrames))]
    private FrameRateMode _selectedFrameRateMode;

    [ObservableProperty] private string _frameRateText = "30";
    [ObservableProperty] private string _sourceFrameRateText = "";
    [ObservableProperty] private Rotation _selectedRotation;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsH264), nameof(IsAv1), nameof(CodecHint))]
    private VideoCodec _selectedCodec;

    [ObservableProperty] private bool _useNvenc;
    [ObservableProperty] private bool _isNvencAvailable;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSourceFallbackOn))]
    private bool _preferSmallSize;

    /// <summary>Only takes effect with size priority; see <see cref="SourceFallback"/>.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSourceFallbackOn))]
    private bool _useSourceIfNotSmaller;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNvencStatus))]
    private string _nvencStatusText = "";

    /// <summary>ffmpeg options for what the app has no setting for; see <see cref="ExtraOptions"/>.</summary>
    [ObservableProperty] private string _extraOptionsText;

    /// <summary>"出力形式: MP4（映像 AV1 / 音声 AAC）・エンコーダー: av1_nvenc（GPU）"</summary>
    [ObservableProperty] private string _outputFormatText = "";
    [ObservableProperty] private string _outputPath = "";
    [ObservableProperty] private string _ffmpegPath = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFfmpegStatus))]
    private string _ffmpegStatusText = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasValidationMessage))]
    private string _validationMessage = "";

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CopyCommandCommand))]
    private string _commandPreview = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIdle), nameof(IsBusy), nameof(IsBatchRunning))]
    private bool _isRunning;

    [ObservableProperty] private bool _isProbing;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ClearLogCommand))]
    private string _logText = "";

    [ObservableProperty] private bool _isLogExpanded;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ShowInFolderCommand))]
    private string? _completedOutputPath;

    public bool IsIdle => !IsBusy;

    /// <summary>Converting, or reading the folders before a batch (shows the Cancel button).</summary>
    public bool IsBusy => IsRunning || IsPreparing;
    public bool HasValidationMessage => ValidationMessage.Length > 0;
    public bool HasFfmpegStatus => FfmpegStatusText.Length > 0;
    public bool HasNvencStatus => NvencStatusText.Length > 0;

    /// <summary>The codec radio buttons.</summary>
    public bool IsH264
    {
        get => SelectedCodec == VideoCodec.H264;
        set { if (value) SelectedCodec = VideoCodec.H264; }
    }

    public bool IsAv1
    {
        get => SelectedCodec == VideoCodec.Av1;
        set { if (value) SelectedCodec = VideoCodec.Av1; }
    }

    public string CodecHint => SelectedCodec == VideoCodec.Av1
        ? "H.264 より小さいファイルになります。再生には AV1 に対応した機器やアプリが必要です（Windows では「AV1 Video Extension」）。CPU でのエンコードは H.264 より時間がかかります。"
        : "ほとんどの機器やアプリで再生できます。";

    public bool IsSourceFallbackOn => PreferSmallSize && UseSourceIfNotSmaller;

    /// <summary>What happens to the converted file and the source when the source is used instead.</summary>
    public string SourceFallbackHint
    {
        get
        {
            var action = !IsFolderMode ? "元のファイルを出力先にコピーします"
                : SelectedDisposal switch
                {
                    SourceDisposal.RecycleBin => "元のファイルを出力フォルダに移します（ごみ箱には入れません）",
                    SourceDisposal.MoveToFolder => "元のファイルを出力フォルダに移します（移動先フォルダには移しません）",
                    SourceDisposal.Delete => "元のファイルを出力フォルダに移します（削除はしません）",
                    _ => "元のファイルを出力フォルダにコピーします",
                };
            return $"変換後のファイルを削除して、{action}。映像の形式も元のファイルのままになります。" +
                   $"カット・FPS・回転・追加の ffmpeg オプションを指定したとき{(IsFolderMode ? "" : "や、元のファイルが .mp4 でないとき")}は使いません。";
        }
    }

    /// <summary>The FPS radio buttons.</summary>
    public bool KeepFrameRate
    {
        get => SelectedFrameRateMode == FrameRateMode.Keep;
        set { if (value) SelectedFrameRateMode = FrameRateMode.Keep; }
    }

    public bool UseCustomFrameRate
    {
        get => SelectedFrameRateMode == FrameRateMode.Custom;
        set { if (value) SelectedFrameRateMode = FrameRateMode.Custom; }
    }

    public bool RemoveRepeatedFrames
    {
        get => SelectedFrameRateMode == FrameRateMode.RemoveRepeats;
        set { if (value) SelectedFrameRateMode = FrameRateMode.RemoveRepeats; }
    }

    /// <summary>Called once the window is shown.</summary>
    public void Initialize()
    {
        var path = _settings.FfmpegPath is { } saved && File.Exists(saved)
            ? saved
            : FfmpegTools.FindOnPath("ffmpeg.exe") ?? "";
        if (path == FfmpegPath) _ = CheckFfmpegAsync();
        else FfmpegPath = path; // triggers CheckFfmpegAsync
    }

    /// <summary>Opens a video file, or a folder in folder mode (command line or drag &amp; drop).</summary>
    public void OpenPath(string path)
    {
        if (Directory.Exists(path))
        {
            IsFolderMode = true;
            SetInputFolder(path);
        }
        else
        {
            IsFolderMode = false;
            InputPath = path;
        }
    }

    public void SaveSettings()
    {
        _settings.UseNvenc = UseNvenc;
        _settings.VideoCodec = SelectedCodec;
        _settings.PreferSmallSize = PreferSmallSize;
        _settings.UseSourceIfNotSmaller = UseSourceIfNotSmaller;
        _settings.ExtraOptions = ExtraOptionsText;
        _settings.IsFolderMode = IsFolderMode;
        if (File.Exists(FfmpegPath)) _settings.FfmpegPath = FfmpegPath;
        _settings.Save(_settingsPath);
    }

    // ---- property change hooks ----

    partial void OnInputPathChanged(string value)
    {
        CompletedOutputPath = null;
        SuggestOutputPath(value.Trim());
        _ = ProbeAsync();
    }

    partial void OnStartTextChanged(string value) => Refresh();
    partial void OnEndTextChanged(string value) => Refresh();
    partial void OnSelectedFrameRateModeChanged(FrameRateMode value) => Refresh();
    partial void OnFrameRateTextChanged(string value) => Refresh();
    partial void OnSelectedRotationChanged(Rotation value) => Refresh();
    partial void OnUseNvencChanged(bool value) => Refresh();
    partial void OnPreferSmallSizeChanged(bool value) => Refresh();
    partial void OnUseSourceIfNotSmallerChanged(bool value) => Refresh();
    partial void OnExtraOptionsTextChanged(string value) => Refresh();

    partial void OnSelectedCodecChanged(VideoCodec value)
    {
        UpdateNvencStatus();
        Refresh();
    }
    partial void OnOutputPathChanged(string value) => Refresh();
    partial void OnFfmpegPathChanged(string value) => _ = CheckFfmpegAsync();

    // ---- commands ----

    [RelayCommand]
    private void BrowseInput()
    {
        var dir = File.Exists(InputPath) ? Path.GetDirectoryName(InputPath) : _settings.LastInputDirectory;
        if (_ui.PickInputFile(dir) is { } path)
        {
            _settings.LastInputDirectory = Path.GetDirectoryName(path);
            InputPath = path;
        }
    }

    [RelayCommand]
    private void BrowseOutput()
    {
        if (_ui.PickOutputFile(OutputPath) is { } path) OutputPath = path;
    }

    [RelayCommand]
    private void ChangeFfmpeg()
    {
        if (_ui.PickFfmpegExe(FfmpegPath) is { } path) FfmpegPath = path;
    }

    [RelayCommand(CanExecute = nameof(HasCommandPreview))]
    private void CopyCommand() => _ui.CopyToClipboard(CommandPreview);

    private bool HasCommandPreview() => CommandPreview.Length > 0;

    /// <summary>Also available while converting; lines that arrive later go into the emptied log.</summary>
    [RelayCommand(CanExecute = nameof(HasLog))]
    private void ClearLog()
    {
        _log.Clear();
        LogText = "";
    }

    private bool HasLog() => LogText.Length > 0;

    [RelayCommand(CanExecute = nameof(HasCompletedOutput))]
    private void ShowInFolder()
    {
        if (CompletedOutputPath is { } path) _ui.RevealInExplorer(path);
    }

    private bool HasCompletedOutput() => CompletedOutputPath is not null;

    private bool CanRun() => !IsRunning && (IsFolderMode ? _batchTemplate is not null : _runnableOptions is not null);

    [RelayCommand(CanExecute = nameof(CanRun), IncludeCancelCommand = true)]
    private Task RunAsync(CancellationToken token) => IsFolderMode ? RunBatchAsync(token) : RunFileAsync(token);

    private async Task RunFileAsync(CancellationToken token)
    {
        if (_runnableOptions is not { } options || _media is not { } media) return;

        var output = Path.GetFullPath(options.OutputPath);
        if (File.Exists(output) && !_ui.Confirm($"次のファイルは既にあります。上書きしますか？\n\n{output}"))
            return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ui.ShowError($"出力先のフォルダを作れませんでした。\n\n{ex.Message}");
            return;
        }

        IsRunning = true;
        CompletedOutputPath = null;
        ProgressPercent = 0;
        StatusText = "変換を開始しています…";
        ClearLog();

        var expected = options.GetOutputDuration(media.Duration);
        var stopwatch = Stopwatch.StartNew();
        var progress = new Progress<FfmpegProgress>(p => OnProgress(p, expected));
        var log = new Progress<string>(AppendLog);

        try
        {
            string? repeatNote;
            try
            {
                (options, repeatNote) = await FindRepeatedFramesAsync(options, media, s => StatusText = s, token);
            }
            catch (OperationCanceledException)
            {
                // ffmpeg has not started writing: an existing output file is still the old one.
                StatusText = "キャンセルしました。";
                return;
            }

            var args = FfmpegCommandBuilder.Build(options);
            AppendLog("> " + CommandLineFormatter.Format("ffmpeg", args));
            var result = await new FfmpegRunner(FfmpegPath).RunAsync(args, progress, log, token);

            if (result.Cancelled)
            {
                TryDelete(output);
                ProgressPercent = 0;
                StatusText = "キャンセルしました。";
            }
            else if (result.Succeeded)
            {
                ProgressPercent = 100;
                var done = $"完了しました（所要時間 {FormatElapsed(stopwatch.Elapsed)}）。";
                var fallback = await UseSourceIfNotSmallerAsync(options, output, move: false, s => StatusText = done + s);
                if (repeatNote is not null && fallback is not { Replaced: true }) done += repeatNote + "。";
                if (fallback is not null) done += fallback.Note + "。";
                StatusText = done;
                CompletedOutputPath = output;
            }
            else
            {
                TryDelete(output);
                ProgressPercent = 0;
                StatusText = $"失敗しました（終了コード {result.ExitCode}）。ログを確認してください。";
                IsLogExpanded = true;
                _ui.ShowError($"変換に失敗しました。\n\n{result.ErrorTail}");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            StatusText = "ffmpeg を起動できませんでした。";
            _ui.ShowError($"ffmpeg を起動できませんでした。\n\n{ex.Message}");
        }
        finally
        {
            IsRunning = false;
            Refresh();
        }
    }

    // ---- helpers ----

    private async Task CheckFfmpegAsync()
    {
        var id = ++_ffmpegCheckId;
        _workingEncoders = null;
        UpdateNvencStatus();

        if (!File.Exists(FfmpegPath))
        {
            _ffprobePath = null;
            FfmpegStatusText = "ffmpeg.exe が見つかりません。「変更…」から指定してください。";
            _ = ProbeAsync();
            return;
        }

        _ffprobePath = FfmpegTools.ResolveFfprobe(FfmpegPath);
        FfmpegStatusText = _ffprobePath is null ? "ffprobe.exe が見つかりません。ffmpeg.exe と同じフォルダに置いてください。" : "";
        _ = ProbeAsync();

        var working = await FfmpegTools.FindWorkingEncodersAsync(FfmpegPath, FfmpegTools.AppEncoders);
        if (id != _ffmpegCheckId) return;

        _workingEncoders = working;
        UpdateNvencStatus();
        Refresh();
    }

    /// <summary>Enables the NVENC check box when the GPU can encode the selected codec.</summary>
    private void UpdateNvencStatus()
    {
        if (_workingEncoders is not { } working)
        {
            IsNvencAvailable = false;
            NvencStatusText = File.Exists(FfmpegPath) ? "使えるエンコーダーを確認中…" : "";
            return;
        }

        IsNvencAvailable = working.Contains(FfmpegCommandBuilder.GetVideoEncoder(SelectedCodec, useNvenc: true));
        if (IsNvencAvailable)
            NvencStatusText = "";
        else if (SelectedCodec == VideoCodec.Av1 && working.Contains(FfmpegCommandBuilder.GetVideoEncoder(VideoCodec.H264, useNvenc: true)))
            NvencStatusText = "この GPU は AV1 の NVENC に対応していないため、CPU でエンコードします（GeForce RTX 40 シリーズ以降が必要です）。";
        else
            NvencStatusText = "このPCでは NVENC を使えないため、CPU でエンコードします。";
    }

    private async Task ProbeAsync()
    {
        _probeCts?.Cancel();
        var cts = _probeCts = new CancellationTokenSource();

        _media = null;
        SourceFrameRateText = "";
        var path = InputPath.Trim();

        string? message = null;
        if (path.Length == 0) message = DefaultMediaInfoText;
        else if (!File.Exists(path)) message = "ファイルが見つかりません。";
        else if (_ffprobePath is null) message = "ffprobe が見つからないため、動画の情報を読めません。";

        if (message is not null)
        {
            MediaInfoText = message;
            IsProbing = false;
            Refresh();
            return;
        }

        IsProbing = true;
        MediaInfoText = "動画の情報を読み込み中…";
        Refresh();

        try
        {
            var info = await FfmpegTools.ProbeAsync(_ffprobePath!, path, cts.Token);
            if (cts.IsCancellationRequested) return;

            if (!info.HasVideo)
            {
                MediaInfoText = "映像が含まれていないファイルです。";
            }
            else
            {
                _media = info;
                MediaInfoText = Describe(info);
                SourceFrameRateText = info.FrameRate is { } rate ? $"（{rate} fps）" : "";
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or System.Text.Json.JsonException)
        {
            if (cts.IsCancellationRequested) return;
            MediaInfoText = "動画の情報を読めませんでした: " + ex.Message.Split('\n')[0].Trim();
        }

        IsProbing = false;
        Refresh();
    }

    /// <summary>
    /// ffmpeg exists and its encoders have been tested. Until then Run stays disabled, so a run never
    /// starts on the CPU while the NVENC check is still going.
    /// </summary>
    private bool EncodersChecked => _workingEncoders is not null && File.Exists(FfmpegPath);

    /// <summary>Re-validates the form, updates the command preview and whether Run is enabled.</summary>
    private void Refresh()
    {
        var errors = new List<string>();
        var template = BuildTemplate(errors);
        if (IsFolderMode) RefreshFolder(template, errors);
        else RefreshFile(template, errors);
        RunCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The settings shared by both modes (cut, FPS, rotation, encoder), without paths.</summary>
    private ConvertOptions BuildTemplate(List<string> errors)
    {
        var start = ParseTime(StartText, "開始時刻", errors);
        var end = ParseTime(EndText, "終了時刻", errors);

        FrameRate? frameRate = null;
        if (SelectedFrameRateMode == FrameRateMode.Custom)
        {
            if (FrameRate.TryParse(FrameRateText, out var rate)) frameRate = rate;
            else errors.Add("FPS には 0 より大きい数（例: 30、59.94、30000/1001）を入れてください。");
        }

        if (!ExtraOptions.TrySplit(ExtraOptionsText, out var extraArguments, out var splitError))
            errors.Add(splitError!);

        var template = new ConvertOptions
        {
            InputPath = "",
            OutputPath = "",
            Start = start,
            End = end,
            FrameRate = frameRate,
            RemoveRepeatedFrames = SelectedFrameRateMode == FrameRateMode.RemoveRepeats,
            Rotation = SelectedRotation,
            VideoCodec = SelectedCodec,
            UseNvenc = UseNvenc && IsNvencAvailable,
            PreferSmallSize = PreferSmallSize,
            UseSourceIfNotSmaller = UseSourceIfNotSmaller,
            ExtraArguments = extraArguments,
        };
        errors.AddRange(ExtraOptions.Validate(template));

        var codecName = SelectedCodec == VideoCodec.Av1 ? "AV1" : "H.264";
        var audioText = ExtraOptions.RemovesAudio(extraArguments) ? "音声なし" : "音声 AAC";
        var encoderText = "";
        if (_workingEncoders is { } working)
        {
            if (ConvertOptionsValidator.CheckEncoder(template, working) is { } encoderError) errors.Add(encoderError);
            var encoder = FfmpegCommandBuilder.GetVideoEncoder(template.VideoCodec, template.UseNvenc);
            encoderText = $"・エンコーダー: {encoder}（{(template.UseNvenc ? "GPU" : "CPU")}{(template.PreferSmallSize ? "・サイズ優先" : "")}）";
        }
        OutputFormatText = $"出力形式: MP4（映像 {codecName} / {audioText}）{encoderText}";

        return template;
    }

    private void RefreshFile(ConvertOptions template, List<string> errors)
    {
        var options = template with { InputPath = InputPath.Trim(), OutputPath = OutputPath.Trim() };
        errors.AddRange(ConvertOptionsValidator.Validate(options, _media));

        CommandPreview = options.InputPath.Length > 0 && options.OutputPath.Length > 0
            ? CommandLineFormatter.Format("ffmpeg", FfmpegCommandBuilder.Build(options))
            : "";

        var ready = errors.Count == 0 && _media is not null && !IsProbing && EncodersChecked;
        _runnableOptions = ready ? options : null;

        // Before a file is chosen the info line already says what to do; don't show errors yet.
        ValidationMessage = options.InputPath.Length == 0 ? "" : string.Join(Environment.NewLine, errors.Distinct());
    }

    private static TimeSpan? ParseTime(string text, string label, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (TimeCode.TryParse(text, out var value)) return value;
        errors.Add($"{label}の形式が正しくありません（例: 00:01:23.500 または 83.5）。");
        return null;
    }

    /// <summary>Proposes "&lt;name&gt;_converted.mp4" next to the input unless the user typed their own output.</summary>
    private void SuggestOutputPath(string input)
    {
        if (OutputPath.Length > 0 && OutputPath != _autoOutputPath) return;
        if (input.Length == 0) return;

        string? suggestion = null;
        try
        {
            var dir = Path.GetDirectoryName(input) ?? "";
            var name = Path.GetFileNameWithoutExtension(input) + "_converted";
            suggestion = Path.Combine(dir, name + ".mp4");
            for (var i = 2; File.Exists(suggestion) && i < 1000; i++)
                suggestion = Path.Combine(dir, $"{name}_{i}.mp4");
        }
        catch (ArgumentException)
        {
            // Not a valid path; leave the output alone.
        }

        if (suggestion is null) return;
        _autoOutputPath = suggestion;
        OutputPath = suggestion;
    }

    /// <summary>
    /// When the user asked for it, looks for repeated frames and returns the options that take them out, with a
    /// note on the result for the status. A video that can't be checked is converted at its own frame rate.
    /// </summary>
    /// <exception cref="OperationCanceledException">Cancelled; nothing has been written.</exception>
    private async Task<(ConvertOptions Options, string? Note)> FindRepeatedFramesAsync(
        ConvertOptions options, MediaInfo media, Action<string> showProgress, CancellationToken token)
    {
        if (!options.RemoveRepeatedFrames) return (options, null);

        const string doing = "重複コマを調べています…";
        showProgress(doing);
        var isSearching = true;
        var progress = new Progress<double>(f =>
        {
            // Progress reports are posted; ignore ones that arrive after the search.
            if (isSearching) showProgress($"{doing} {f * 100:0}%");
        });

        RepeatedFrameResult result;
        try
        {
            result = await FrameDifferenceReader.FindRepeatedFramesAsync(FfmpegPath, options, media, progress, token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            AppendLog($"重複コマを調べられませんでした: {ex.Message}");
            return (options, "重複コマを調べられなかったため、FPS は元のままです");
        }
        finally
        {
            isSearching = false;
        }

        var note = result switch
        {
            { Removal: { } removal } when media.FrameRate is { } average && Math.Abs(average.Value / removal.StoredRate.Value - 1) > 0.01 =>
                $"コマの間隔が一定でない動画を {removal.Rate} fps にそろえました",
            { Removal: { } removal } => $"重複コマを除きました（{removal.StoredRate} → {removal.Rate} fps）",
            { Status: RepeatedFrameStatus.TooStill } => "動きが少なく判定できないため、FPS は元のままです",
            { Status: RepeatedFrameStatus.UnknownRate } => "フレームレートを読み取れないため、FPS は変えていません",
            _ => "除ける重複コマがないため、FPS は元のままです",
        };
        return (options with { RepeatedFrames = result.Removal }, note);
    }

    /// <summary>
    /// <paramref name="Replaced"/>: the source now stands in place of the output. Otherwise replacing failed
    /// and the source was left where it was.
    /// </summary>
    private sealed record SourceFallbackResult(bool Replaced, string Note);

    /// <summary>
    /// Size priority: when the output came out no smaller than the source, puts the source in its place,
    /// copied, or moved when a batch would recycle, move or delete it anyway.
    /// Null when the converted output stays (the normal case).
    /// </summary>
    private async Task<SourceFallbackResult?> UseSourceIfNotSmallerAsync(
        ConvertOptions options, string output, bool move, Action<string> showProgress)
    {
        if (!SourceFallback.CanUseSource(options)) return null;
        var source = options.InputPath;

        long outputBytes, sourceBytes;
        try
        {
            // Off the UI thread: on a NAS each call is a network round trip.
            (outputBytes, sourceBytes) = await Task.Run(() => (new FileInfo(output).Length, new FileInfo(source).Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLog($"変換後のファイルと元のファイルの大きさを比べられませんでした: {ex.Message}");
            return null;
        }

        if (!SourceFallback.ShouldUseSource(outputBytes, sourceBytes)) return null;

        var sizes = $"元 {FormatSize(sourceBytes)} → 変換後 {FormatSize(outputBytes)}";
        var (doing, done, failed) = move
            ? ("出力フォルダに移しています…", "出力フォルダに移しました", "出力フォルダに移せませんでした")
            : ("コピーしています…", "コピーしました", "コピーできませんでした");
        showProgress($"元より小さくならなかったため、元のファイルを{doing}");

        var error = await Task.Run(() => TryFileOperation(() => SourceFallback.ReplaceOutputWithSource(source, output, move)));
        if (error is not null)
        {
            AppendLog($"変換後のファイルが元より小さくならなかったため（{sizes}）元のファイルを使おうとしましたが、{failed}: {source}（{error}）");
            return new(false, $"元より小さくならなかったものの、元のファイルを{failed}（{error}）。元のファイルはそのまま残っています");
        }

        AppendLog($"変換後のファイルが元より小さくならなかったため（{sizes}）、元のファイルを{done}: {source} → {output}");
        return new(true, $"元より小さくならなかったため、元のファイルを{done}（{sizes}）");
    }

    private void OnProgress(FfmpegProgress p, TimeSpan? expected)
    {
        if (!IsRunning) return;

        var (fraction, text) = DescribeProgress(p, expected);
        if (fraction is { } f) ProgressPercent = f * 100;
        StatusText = "変換中… " + text;
    }

    /// <summary>"45% ・ 残り約 0:12 ・ 2.1x", plus how far along (0–1) when the output length is known.</summary>
    private static (double? Fraction, string Text) DescribeProgress(FfmpegProgress p, TimeSpan? expected)
    {
        var text = new StringBuilder();
        double? fraction = null;
        if (expected is { } total)
        {
            var f = Math.Clamp(p.OutTime / total, 0, 1);
            fraction = f;
            text.Append($"{f * 100:0}%");
            if (p.Speed is > 0 and var speed)
            {
                var remaining = (total - p.OutTime) / speed;
                if (remaining > TimeSpan.Zero) text.Append($" ・ 残り約 {FormatElapsed(remaining)}");
            }
        }
        else
        {
            text.Append(TimeCode.Format(p.OutTime));
        }

        if (p.Speed is > 0 and var s) text.Append($" ・ {s:0.##}x");
        return (fraction, text.ToString());
    }

    private void AppendLog(string line)
    {
        _log.AppendLine(line);
        if (_log.Length > MaxLogLength) _log.Remove(0, _log.Length - MaxLogLength);
        if (!_isLogUpdatePending) _ = UpdateLogTextAsync();
    }

    /// <summary>
    /// Shows the log after a short wait, together with the lines that arrive meanwhile. Showing it again for
    /// every line would keep the window from responding when ffmpeg writes a lot of them.
    /// </summary>
    private async Task UpdateLogTextAsync()
    {
        _isLogUpdatePending = true;
        await Task.Delay(LogUpdateInterval);
        _isLogUpdatePending = false;
        LogText = _log.ToString();
    }

    private static string Describe(MediaInfo info)
    {
        var parts = new List<string>();
        if (info.Duration is { } d) parts.Add($"長さ {TimeCode.Format(d)}");
        if (info.DisplayWidth is { } w && info.DisplayHeight is { } h)
            parts.Add(info.Rotation != 0 ? $"{w}×{h}（回転情報 {info.Rotation}°）" : $"{w}×{h}");
        if (info.FrameRate is { } rate) parts.Add($"{rate} fps");
        parts.Add($"映像 {info.VideoCodec}");
        parts.Add(info.HasAudio ? $"音声 {info.AudioCodec}" : "音声なし");
        return string.Join(" ・ ", parts);
    }

    private static string FormatElapsed(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    /// <summary>"850 KB", "12.3 MB", "1.25 GB" (1 KB = 1024 bytes, as in Explorer).</summary>
    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        _ => $"{Math.Ceiling(bytes / 1024.0):0} KB",
    };

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave a partial file rather than crash.
        }
    }
}
