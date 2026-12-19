using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lefuge.Core;

namespace Lefuge.App;

public sealed record SourceDisposalOption(SourceDisposal Value, string Label)
{
    public static IReadOnlyList<SourceDisposalOption> All { get; } =
    [
        new(SourceDisposal.Keep, "残す"),
        new(SourceDisposal.RecycleBin, "ごみ箱に移す（PC 内のドライブ向け）"),
        new(SourceDisposal.MoveToFolder, "指定したフォルダに移す（NAS 向け）"),
        new(SourceDisposal.Delete, "完全に削除する（NAS のごみ箱機能を使う場合など）"),
    ];
}

/// <summary>Folder mode: converts every .mp4 in a folder with the same settings, keeping the file names.</summary>
public sealed partial class MainViewModel
{
    private const string DefaultFolderInfoText = "フォルダを選ぶか、このウィンドウにドラッグ＆ドロップしてください。";
    private const string AutoOutputFolderName = "converted";
    private const string AutoMoveFolderName = "処理済み";

    private ConvertOptions? _batchTemplate;
    private string? _autoOutputFolder;
    private string? _autoMoveFolder;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsFileMode), nameof(IsBatchRunning), nameof(SourceFallbackHint))]
    private bool _isFolderMode;

    /// <summary>The user asked to stop once the file being converted is finished.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StopAfterCurrentLabel))]
    private bool _stopAfterCurrent;

    /// <summary>
    /// What happens to each source once its output is confirmed. Deliberately not saved in the
    /// settings, so sources are only moved or deleted when chosen in this session.
    /// </summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsMoveToFolder), nameof(IsDisposingSources), nameof(DisposalHint), nameof(SourceFallbackHint))]
    private SourceDisposal _selectedDisposal;

    /// <summary>Where <see cref="SourceDisposal.MoveToFolder"/> puts the sources.</summary>
    [ObservableProperty] private string _moveFolder = "";

    public IReadOnlyList<SourceDisposalOption> DisposalOptions => SourceDisposalOption.All;
    public bool IsMoveToFolder => SelectedDisposal == SourceDisposal.MoveToFolder;
    public bool IsDisposingSources => SelectedDisposal != SourceDisposal.Keep;

    public string DisposalHint => SelectedDisposal switch
    {
        SourceDisposal.RecycleBin => "PC 内のドライブで使えます。NAS などネットワーク上のフォルダでは使えません。",
        SourceDisposal.MoveToFolder => "同じ共有フォルダの中なら、大きな動画でも一瞬で移せます。同じ名前があれば「名前 (2).mp4」にします。",
        SourceDisposal.Delete => "Windows のごみ箱には入りません。NAS のごみ箱機能（Synology の「ごみ箱」、QNAP の「ネットワークごみ箱」など）が有効なら、そこから戻せます。",
        _ => "",
    };

    public bool IsBatchRunning => IsRunning && IsFolderMode;

    /// <summary>Reading the input and output folders before a batch starts; slow with many files on a NAS.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIdle), nameof(IsBusy))]
    private bool _isPreparing;

    public string StopAfterCurrentLabel => StopAfterCurrent ? "中止の予約を取り消す" : "今のファイルが終わったら中止";

    [ObservableProperty] private string _inputFolder = "";
    [ObservableProperty] private string _folderInfoText = DefaultFolderInfoText;
    [ObservableProperty] private string _outputFolder = "";

    public ObservableCollection<BatchItem> BatchItems { get; } = [];

    /// <summary>The "ファイルを 1 つ変換" radio button; the inverse of <see cref="IsFolderMode"/>.</summary>
    public bool IsFileMode
    {
        get => !IsFolderMode;
        set => IsFolderMode = !value;
    }

    partial void OnIsFolderModeChanged(bool value)
    {
        CompletedOutputPath = null;
        Refresh();
    }

    partial void OnInputFolderChanged(string value)
    {
        CompletedOutputPath = null;
        LoadBatchFiles();
        SuggestOutputFolder(value.Trim());
        SuggestMoveFolder(value.Trim());
        Refresh();
    }

    partial void OnOutputFolderChanged(string value) => Refresh();
    partial void OnSelectedDisposalChanged(SourceDisposal value) => Refresh();
    partial void OnMoveFolderChanged(string value) => Refresh();

    [RelayCommand]
    private void BrowseMoveFolder()
    {
        var initial = Directory.Exists(MoveFolder) ? MoveFolder : InputFolder;
        if (_ui.PickFolder("元のファイルの移動先フォルダを選ぶ", initial) is { } path) MoveFolder = path;
    }

    /// <summary>Unlike Cancel, the current file is finished and kept; pressing again takes the request back.</summary>
    [RelayCommand]
    private void ToggleStopAfterCurrent()
    {
        if (!IsBatchRunning) return;
        StopAfterCurrent = !StopAfterCurrent;
    }

    [RelayCommand]
    private void BrowseInputFolder()
    {
        var initial = Directory.Exists(InputFolder) ? InputFolder : _settings.LastInputFolder;
        if (_ui.PickFolder("変換する動画が入ったフォルダを選ぶ", initial) is { } path)
        {
            _settings.LastInputFolder = path;
            SetInputFolder(path);
        }
    }

    [RelayCommand]
    private void BrowseOutputFolder()
    {
        var initial = Directory.Exists(OutputFolder) ? OutputFolder : _settings.LastOutputFolder ?? InputFolder;
        if (_ui.PickFolder("出力フォルダを選ぶ", initial) is { } path)
        {
            _settings.LastOutputFolder = path;
            OutputFolder = path;
        }
    }

    /// <summary>Choosing the same folder again re-reads it (files may have been added).</summary>
    private void SetInputFolder(string path)
    {
        if (InputFolder == path) OnInputFolderChanged(path);
        else InputFolder = path;
    }

    private void LoadBatchFiles()
    {
        var folder = InputFolder.Trim();
        if (folder.Length == 0)
        {
            BatchItems.Clear();
            FolderInfoText = DefaultFolderInfoText;
            return;
        }

        try
        {
            ShowBatchFiles(Directory.Exists(folder) ? BatchPlanner.FindInputFiles(folder) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowFolderError(ex);
        }
    }

    /// <summary>Fills the file list; null when the input folder doesn't exist (the validation message says so).</summary>
    private void ShowBatchFiles(IReadOnlyList<string>? files)
    {
        BatchItems.Clear();
        if (files is null)
        {
            FolderInfoText = "";
            return;
        }
        foreach (var file in files) BatchItems.Add(new BatchItem(file));
        FolderInfoText = $".mp4 ファイル {BatchItems.Count} 個（サブフォルダの中は対象外です）";
    }

    private void ShowFolderError(Exception ex)
    {
        BatchItems.Clear();
        FolderInfoText = "フォルダを読めませんでした: " + ex.Message;
    }

    /// <summary>
    /// Re-reads the input folder (files may have been added or removed since it was chosen) and finds
    /// the outputs that already exist. Runs off the UI thread: with many files, especially on a NAS,
    /// it takes long enough that Windows would mark the window as not responding.
    /// Returns null when cancelled or the folder can't be read.
    /// </summary>
    private async Task<(IReadOnlyList<string>? Files, IReadOnlySet<string> ExistingOutputs)?> ScanBatchFoldersAsync(
        string inputFolder, string outputFolder, CancellationToken token)
    {
        IsPreparing = true;
        StatusText = "入力フォルダと出力フォルダを確認しています…";
        try
        {
            return await Task.Run(() => ScanBatchFolders(inputFolder, outputFolder)).WaitAsync(token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "キャンセルしました。";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowFolderError(ex);
            StatusText = "";
            Refresh();
            return null;
        }
        finally
        {
            IsPreparing = false;
        }
    }

    private static (IReadOnlyList<string>? Files, IReadOnlySet<string> ExistingOutputs) ScanBatchFolders(
        string inputFolder, string outputFolder)
    {
        if (!Directory.Exists(inputFolder)) return (null, new HashSet<string>());
        var files = BatchPlanner.FindInputFiles(inputFolder);
        return (files, BatchPlanner.FindExistingOutputs(files, outputFolder));
    }

    /// <summary>Proposes "&lt;input&gt;\converted" unless the user chose their own output folder.</summary>
    private void SuggestOutputFolder(string inputFolder)
    {
        if (OutputFolder.Length > 0 && OutputFolder != _autoOutputFolder) return;
        if (inputFolder.Length == 0) return;
        _autoOutputFolder = Path.Combine(inputFolder, AutoOutputFolderName);
        OutputFolder = _autoOutputFolder;
    }

    /// <summary>Proposes "&lt;input&gt;\処理済み" (same share, so moving is a rename) unless the user chose a folder.</summary>
    private void SuggestMoveFolder(string inputFolder)
    {
        if (MoveFolder.Length > 0 && MoveFolder != _autoMoveFolder) return;
        if (inputFolder.Length == 0) return;
        _autoMoveFolder = Path.Combine(inputFolder, AutoMoveFolderName);
        MoveFolder = _autoMoveFolder;
    }

    private void RefreshFolder(ConvertOptions template, List<string> errors)
    {
        var inputFolder = InputFolder.Trim();
        var outputFolder = OutputFolder.Trim();
        errors.AddRange(BatchPlanner.Validate(inputFolder, outputFolder, template, BatchItems.Count));
        errors.AddRange(BatchPlanner.ValidateDisposal(inputFolder, outputFolder, SelectedDisposal, MoveFolder.Trim()));

        // The command for the first file, as an example of what every file gets.
        CommandPreview = BatchItems.Count > 0 && outputFolder.Length > 0
            ? CommandLineFormatter.Format("ffmpeg", FfmpegCommandBuilder.Build(template with
            {
                InputPath = BatchItems[0].InputPath,
                OutputPath = BatchPlanner.GetOutputPath(BatchItems[0].InputPath, outputFolder),
            }))
            : "";

        var ready = errors.Count == 0 && _ffprobePath is not null && EncodersChecked;
        _batchTemplate = ready ? template : null;

        ValidationMessage = inputFolder.Length == 0 ? "" : string.Join(Environment.NewLine, errors.Distinct());
    }

    private async Task RunBatchAsync(CancellationToken token)
    {
        if (_batchTemplate is not { } template || _ffprobePath is not { } ffprobe) return;
        var outputFolder = Path.GetFullPath(OutputFolder.Trim());

        if (await ScanBatchFoldersAsync(InputFolder.Trim(), outputFolder, token) is not var (files, existingOutputs)) return;
        StatusText = "";
        ShowBatchFiles(files);
        var items = BatchItems.ToList();
        if (items.Count == 0)
        {
            Refresh();
            return;
        }

        var overwrite = true;
        if (existingOutputs.Count > 0)
        {
            var answer = _ui.AskYesNoCancel(
                $"出力フォルダに同じ名前のファイルが {existingOutputs.Count} 個あります。\n\n" +
                "はい: 上書きする\nいいえ: それらは飛ばして、残りを変換する\nキャンセル: 変換しない");
            if (answer is not { } yes) return;
            overwrite = yes;
        }

        // Moving to a folder can be undone by moving back, so only the other two are confirmed.
        var disposal = SelectedDisposal;
        var moveFolder = disposal == SourceDisposal.MoveToFolder ? Path.GetFullPath(MoveFolder.Trim()) : null;
        var targets = $"入力フォルダ: {InputFolder.Trim()}\n対象: .mp4 ファイル {items.Count} 個\n\n";
        var fallbackNote = IsSourceFallbackOn
            ? "ただし、元より小さくならなかったファイルは、元のファイルを出力フォルダに移します。\n"
            : "";
        var confirmation = disposal switch
        {
            SourceDisposal.RecycleBin =>
                "変換に成功したファイルは、元のファイルをごみ箱に移します。\n" + fallbackNote + "\n" + targets +
                "出力ファイルを読み直して長さを確かめてから移します。よろしいですか？",
            SourceDisposal.Delete =>
                "変換に成功したファイルは、元のファイルを完全に削除します。\n" + fallbackNote + "\n" + targets +
                "Windows のごみ箱には入りません。NAS のごみ箱機能が有効でなければ、元に戻せません。\n" +
                "出力ファイルを読み直して長さを確かめてから削除します。よろしいですか？",
            _ => null,
        };
        if (confirmation is not null && !_ui.Confirm(confirmation)) return;

        if (!TryCreateFolder(outputFolder, "出力フォルダ")) return;
        if (moveFolder is not null && !TryCreateFolder(moveFolder, "元のファイルの移動先フォルダ")) return;

        StopAfterCurrent = false;
        IsRunning = true;
        CompletedOutputPath = null;
        ProgressPercent = 0;
        _log.Clear();
        LogText = "";

        var stopwatch = Stopwatch.StartNew();
        var runner = new FfmpegRunner(FfmpegPath);
        var log = new Progress<string>(AppendLog);
        var cancelled = false;
        var stoppedEarly = false;
        BatchItem? current = null;

        try
        {
            for (var i = 0; i < items.Count && !cancelled; i++)
            {
                if (token.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                if (StopAfterCurrent)
                {
                    stoppedEarly = true;
                    break;
                }

                var item = current = items[i];
                var index = i;
                var prefix = $"[{i + 1}/{items.Count}] {item.FileName}";
                var output = BatchPlanner.GetOutputPath(item.InputPath, outputFolder);
                ProgressPercent = i * 100.0 / items.Count;
                StatusText = prefix;

                // From the folder listing taken before the question: checking each file here would
                // freeze the window again when resuming a batch with many files already converted.
                if (!overwrite && existingOutputs.Contains(item.InputPath))
                {
                    item.Set(BatchItemState.Skipped, "スキップ（出力フォルダに同じ名前のファイルがあります）");
                    continue;
                }

                item.Set(BatchItemState.Running, "動画の情報を読み込み中…");
                MediaInfo media;
                try
                {
                    media = await FfmpegTools.ProbeAsync(ffprobe, item.InputPath, token);
                }
                catch (OperationCanceledException)
                {
                    item.Set(BatchItemState.Cancelled, "キャンセル");
                    cancelled = true;
                    break;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or System.Text.Json.JsonException)
                {
                    item.Set(BatchItemState.Failed, "失敗: 動画の情報を読めませんでした");
                    AppendLog($"=== {prefix} ===");
                    AppendLog(ex.Message);
                    continue;
                }

                if (!BatchPlanner.TryCreateOptions(template, item.InputPath, outputFolder, media, out var options, out var skipReason))
                {
                    item.Set(BatchItemState.Skipped, $"スキップ（{skipReason}）");
                    continue;
                }

                AppendLog($"=== {prefix} ===");
                var fileStopwatch = Stopwatch.StartNew();
                string? repeatNote;
                try
                {
                    (options, repeatNote) = await FindRepeatedFramesAsync(options, media, s => item.StatusText = s, token);
                }
                catch (OperationCanceledException)
                {
                    // ffmpeg has not started writing: an existing output file is still the old one.
                    item.Set(BatchItemState.Cancelled, "キャンセル");
                    cancelled = true;
                    break;
                }

                var args = FfmpegCommandBuilder.Build(options);
                AppendLog("> " + CommandLineFormatter.Format("ffmpeg", args));
                item.Set(BatchItemState.Running, "変換中…");

                var expected = options.GetOutputDuration(media.Duration);
                var progress = new Progress<FfmpegProgress>(p => OnBatchProgress(item, index, items.Count, prefix, p, expected));
                var result = await runner.RunAsync(args, progress, log, token);

                if (result.Cancelled)
                {
                    TryDelete(output);
                    item.Set(BatchItemState.Cancelled, "キャンセル");
                    cancelled = true;
                }
                else if (result.Succeeded)
                {
                    var text = $"完了（{FormatElapsed(fileStopwatch.Elapsed)}）";
                    // A source that would be recycled, moved or deleted anyway is moved into the output folder.
                    var fallback = await UseSourceIfNotSmallerAsync(options, output, move: disposal != SourceDisposal.Keep,
                        s => item.StatusText = $"{text} ・ {s}");
                    if (repeatNote is not null && fallback is not { Replaced: true }) text += " ・ " + repeatNote;
                    if (fallback is not null)
                    {
                        text += " ・ " + fallback.Note;
                        item.UsedSource = fallback.Replaced;
                    }
                    else if (disposal != SourceDisposal.Keep)
                    {
                        item.StatusText = text + " ・ 出力を確認中…";
                        text += await DisposeSourceAsync(item, disposal, moveFolder, ffprobe, output, expected);
                    }
                    item.Set(BatchItemState.Done, text);
                    CompletedOutputPath = output;
                }
                else
                {
                    TryDelete(output);
                    item.Set(BatchItemState.Failed, $"失敗: {LastLine(result.ErrorTail) ?? $"終了コード {result.ExitCode}"}");
                }
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // ffmpeg itself could not be started, so the remaining files would fail the same way.
            current?.Set(BatchItemState.Failed, "失敗: ffmpeg を起動できませんでした");
            _ui.ShowError($"ffmpeg を起動できませんでした。\n\n{ex.Message}");
            cancelled = true;
        }
        finally
        {
            foreach (var item in items.Where(x => x.State is BatchItemState.Pending or BatchItemState.Running))
                item.Set(BatchItemState.Cancelled, "未処理");

            var summary = Summarize(items, disposal);
            if (cancelled)
            {
                StatusText = $"中止しました（{summary}）。";
            }
            else if (stoppedEarly)
            {
                StatusText = $"予約どおり中止しました: {summary}（所要時間 {FormatElapsed(stopwatch.Elapsed)}）。" +
                             (disposal != SourceDisposal.Keep
                                 ? "続きは「変換開始」を押すと、入力フォルダに残っているファイルから再開できます。"
                                 : "続きは「変換開始」を押し、上書きの確認で「いいえ」を選ぶと、変換済みのファイルを飛ばして再開できます。");
            }
            else
            {
                ProgressPercent = 100;
                StatusText = $"一括変換が終わりました: {summary}（所要時間 {FormatElapsed(stopwatch.Elapsed)}）。";
            }

            if (items.Any(x => x.State == BatchItemState.Failed))
            {
                StatusText += "失敗したファイルはログを確認してください。";
                IsLogExpanded = true;
            }

            StopAfterCurrent = false;
            IsRunning = false;
            Refresh();
        }
    }

    private void OnBatchProgress(BatchItem item, int index, int count, string prefix, FfmpegProgress p, TimeSpan? expected)
    {
        // Progress reports are posted; ignore ones that arrive after the file finished.
        if (item.State != BatchItemState.Running) return;

        var (fraction, text) = DescribeProgress(p, expected);
        ProgressPercent = (index + (fraction ?? 0)) * 100 / count;
        item.StatusText = fraction is { } f ? $"変換中 {f * 100:0}%" : "変換中…";
        StatusText = $"{prefix} ・ {text}" + (StopAfterCurrent ? " ・ このファイルが終わったら中止します" : "");
    }

    private bool TryCreateFolder(string path, string label)
    {
        try
        {
            Directory.CreateDirectory(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ui.ShowError($"{label}を作れませんでした。\n\n{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Re-reads the output and, only if it looks complete, recycles, moves or deletes the source.
    /// Returns the note appended to the file's status.
    /// </summary>
    private async Task<string> DisposeSourceAsync(
        BatchItem item, SourceDisposal disposal, string? moveFolder, string ffprobe, string output, TimeSpan? expected)
    {
        MediaInfo written;
        try
        {
            written = await FfmpegTools.ProbeAsync(ffprobe, output);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or System.Text.Json.JsonException)
        {
            AppendLog($"出力を確認できませんでした: {ex.Message}");
            return " ・ 元のファイルは残しました（出力を確認できませんでした）";
        }

        if (!BatchPlanner.IsOutputComplete(written, expected))
        {
            AppendLog($"出力の長さが想定と違うため、元のファイルを残しました（出力 {written.Duration}、想定 {expected}）。");
            return " ・ 元のファイルは残しました（出力の長さが想定と違います）";
        }

        var source = item.InputPath;
        string? error;
        string done;
        switch (disposal)
        {
            case SourceDisposal.RecycleBin:
                error = _ui.MoveToRecycleBin(source);
                done = "ごみ箱に移しました";
                break;

            case SourceDisposal.MoveToFolder:
                // Off the UI thread: across drives or shares a move is a full copy.
                var target = BatchPlanner.GetUniquePath(moveFolder!, item.FileName);
                error = await Task.Run(() => TryFileOperation(() => File.Move(source, target)));
                done = $"「{Path.GetFileName(moveFolder)}」に移しました" +
                       (Path.GetFileName(target) != item.FileName ? $"（{Path.GetFileName(target)}）" : "");
                break;

            case SourceDisposal.Delete:
                error = await Task.Run(() => TryFileOperation(() => File.Delete(source)));
                done = "削除しました";
                break;

            default:
                return "";
        }

        if (error is not null)
        {
            AppendLog($"元のファイルを処理できませんでした: {source}（{error}）");
            return $" ・ 元のファイルは残っています（{error}）";
        }

        item.SourceHandled = true;
        AppendLog($"元のファイルを{done}: {source}");
        return $" ・ 元のファイルは{done}";
    }

    private static string? TryFileOperation(Action operation)
    {
        try
        {
            operation();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private static string Summarize(IReadOnlyList<BatchItem> items, SourceDisposal disposal)
    {
        var parts = new List<string> { $"完了 {items.Count(x => x.State == BatchItemState.Done)}" };
        AddCount(BatchItemState.Failed, "失敗");
        AddCount(BatchItemState.Skipped, "スキップ");
        AddCount(BatchItemState.Cancelled, "未処理");
        if (items.Count(x => x.UsedSource) is > 0 and var used)
            parts.Add($"元のファイルを使用 {used}");
        if (items.Count(x => x.SourceHandled) is > 0 and var handled)
        {
            parts.Add(disposal switch
            {
                SourceDisposal.RecycleBin => $"元のファイルをごみ箱へ {handled}",
                SourceDisposal.MoveToFolder => $"元のファイルを移動 {handled}",
                _ => $"元のファイルを削除 {handled}",
            });
        }
        return string.Join(" ・ ", parts);

        void AddCount(BatchItemState state, string label)
        {
            var n = items.Count(x => x.State == state);
            if (n > 0) parts.Add($"{label} {n}");
        }
    }

    private static string? LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
}
