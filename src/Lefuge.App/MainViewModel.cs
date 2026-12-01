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

public sealed partial class MainViewModel : ObservableObject
{
    private const string DefaultMediaInfoText = "動画ファイルを選ぶか、このウィンドウにドラッグ＆ドロップしてください。";
    private const int MaxLogLength = 200_000;

    private readonly IUiService _ui;
    private readonly AppSettings _settings;
    private readonly string _settingsPath;
    private readonly StringBuilder _log = new();

    private MediaInfo? _media;
    private string? _ffprobePath;
    private string? _autoOutputPath;
    private ConvertOptions? _runnableOptions;
    private CancellationTokenSource? _probeCts;
    private int _ffmpegCheckId;

    public MainViewModel(IUiService ui, AppSettings settings, string settingsPath)
    {
        _ui = ui;
        _settings = settings;
        _settingsPath = settingsPath;
        _useNvenc = settings.UseNvenc;
    }

    public IReadOnlyList<RotationOption> RotationOptions => RotationOption.All;

    [ObservableProperty] private string _inputPath = "";
    [ObservableProperty] private string _mediaInfoText = DefaultMediaInfoText;
    [ObservableProperty] private string _startText = "";
    [ObservableProperty] private string _endText = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(KeepFrameRate))]
    private bool _useCustomFrameRate;

    [ObservableProperty] private string _frameRateText = "30";
    [ObservableProperty] private string _sourceFrameRateText = "";
    [ObservableProperty] private Rotation _selectedRotation;
    [ObservableProperty] private bool _useNvenc;
    [ObservableProperty] private bool _isNvencAvailable;
    [ObservableProperty] private string _nvencStatusText = "";
    [ObservableProperty] private string _outputPath = "";
    [ObservableProperty] private string _ffmpegPath = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFfmpegStatus))]
    private string _ffmpegStatusText = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasValidationMessage))]
    private string _validationMessage = "";

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CopyCommandCommand))]
    private string _commandPreview = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isRunning;

    [ObservableProperty] private bool _isProbing;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _logText = "";
    [ObservableProperty] private bool _isLogExpanded;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ShowInFolderCommand))]
    private string? _completedOutputPath;

    public bool IsIdle => !IsRunning;
    public bool HasValidationMessage => ValidationMessage.Length > 0;
    public bool HasFfmpegStatus => FfmpegStatusText.Length > 0;

    /// <summary>The "元のまま" radio button; the inverse of <see cref="UseCustomFrameRate"/>.</summary>
    public bool KeepFrameRate
    {
        get => !UseCustomFrameRate;
        set => UseCustomFrameRate = !value;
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

    public void OpenFile(string path) => InputPath = path;

    public void SaveSettings()
    {
        _settings.UseNvenc = UseNvenc;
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
    partial void OnUseCustomFrameRateChanged(bool value) => Refresh();
    partial void OnFrameRateTextChanged(string value) => Refresh();
    partial void OnSelectedRotationChanged(Rotation value) => Refresh();
    partial void OnUseNvencChanged(bool value) => Refresh();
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

    [RelayCommand(CanExecute = nameof(HasCompletedOutput))]
    private void ShowInFolder()
    {
        if (CompletedOutputPath is { } path) _ui.RevealInExplorer(path);
    }

    private bool HasCompletedOutput() => CompletedOutputPath is not null;

    private bool CanRun() => _runnableOptions is not null && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanRun), IncludeCancelCommand = true)]
    private async Task RunAsync(CancellationToken token)
    {
        if (_runnableOptions is not { } options) return;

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
        _log.Clear();
        LogText = "";
        AppendLog("> " + CommandPreview);

        var expected = options.GetOutputDuration(_media?.Duration);
        var stopwatch = Stopwatch.StartNew();
        var progress = new Progress<FfmpegProgress>(p => OnProgress(p, expected));
        var log = new Progress<string>(AppendLog);

        try
        {
            var result = await new FfmpegRunner(FfmpegPath)
                .RunAsync(FfmpegCommandBuilder.Build(options), progress, log, token);

            if (result.Cancelled)
            {
                TryDelete(output);
                ProgressPercent = 0;
                StatusText = "キャンセルしました。";
            }
            else if (result.Succeeded)
            {
                ProgressPercent = 100;
                StatusText = $"完了しました（所要時間 {FormatElapsed(stopwatch.Elapsed)}）。";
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
        IsNvencAvailable = false;

        if (!File.Exists(FfmpegPath))
        {
            _ffprobePath = null;
            FfmpegStatusText = "ffmpeg.exe が見つかりません。「変更…」から指定してください。";
            NvencStatusText = "";
            _ = ProbeAsync();
            return;
        }

        _ffprobePath = FfmpegTools.ResolveFfprobe(FfmpegPath);
        FfmpegStatusText = _ffprobePath is null ? "ffprobe.exe が見つかりません。ffmpeg.exe と同じフォルダに置いてください。" : "";
        NvencStatusText = "NVENC が使えるか確認中…";
        _ = ProbeAsync();

        var available = await FfmpegTools.IsNvencAvailableAsync(FfmpegPath);
        if (id != _ffmpegCheckId) return;

        IsNvencAvailable = available;
        NvencStatusText = available ? "" : "このPCでは NVENC を使えません。";
        Refresh();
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

    /// <summary>Re-validates the form, updates the command preview and whether Run is enabled.</summary>
    private void Refresh()
    {
        var errors = new List<string>();
        var start = ParseTime(StartText, "開始時刻", errors);
        var end = ParseTime(EndText, "終了時刻", errors);

        FrameRate? frameRate = null;
        if (UseCustomFrameRate)
        {
            if (FrameRate.TryParse(FrameRateText, out var rate)) frameRate = rate;
            else errors.Add("FPS には 0 より大きい数（例: 30、59.94、30000/1001）を入れてください。");
        }

        var options = new ConvertOptions
        {
            InputPath = InputPath.Trim(),
            OutputPath = OutputPath.Trim(),
            Start = start,
            End = end,
            FrameRate = frameRate,
            Rotation = SelectedRotation,
            UseNvenc = UseNvenc && IsNvencAvailable,
        };
        errors.AddRange(ConvertOptionsValidator.Validate(options, _media));

        CommandPreview = options.InputPath.Length > 0 && options.OutputPath.Length > 0
            ? CommandLineFormatter.Format("ffmpeg", FfmpegCommandBuilder.Build(options))
            : "";

        var ready = errors.Count == 0 && _media is not null && !IsProbing && File.Exists(FfmpegPath);
        _runnableOptions = ready ? options : null;

        // Before a file is chosen the info line already says what to do; don't show errors yet.
        ValidationMessage = options.InputPath.Length == 0 ? "" : string.Join(Environment.NewLine, errors.Distinct());
        RunCommand.NotifyCanExecuteChanged();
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

    private void OnProgress(FfmpegProgress p, TimeSpan? expected)
    {
        if (!IsRunning) return;

        var text = new StringBuilder("変換中… ");
        if (expected is { } total)
        {
            var percent = Math.Clamp(p.OutTime / total * 100, 0, 100);
            ProgressPercent = percent;
            text.Append($"{percent:0}%");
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
        StatusText = text.ToString();
    }

    private void AppendLog(string line)
    {
        _log.AppendLine(line);
        if (_log.Length > MaxLogLength) _log.Remove(0, _log.Length - MaxLogLength);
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
