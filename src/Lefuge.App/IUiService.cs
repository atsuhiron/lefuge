using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace Lefuge.App;

/// <summary>Dialogs and shell actions the view model needs, kept out of it for clarity.</summary>
public interface IUiService
{
    string? PickInputFile(string? initialDirectory);
    string? PickOutputFile(string? initialPath);
    string? PickFfmpegExe(string? initialPath);
    string? PickFolder(string title, string? initialDirectory);
    bool Confirm(string message);

    /// <summary>はい → true, いいえ → false, キャンセル → null.</summary>
    bool? AskYesNoCancel(string message);
    void ShowError(string message);
    void CopyToClipboard(string text);
    void RevealInExplorer(string path);

    /// <summary>Returns null on success, otherwise a short reason.</summary>
    string? MoveToRecycleBin(string path);
}

public sealed class WpfUiService(Window owner) : IUiService
{
    private const string Title = "Lefuge";

    public string? PickInputFile(string? initialDirectory)
    {
        var dialog = new OpenFileDialog
        {
            Title = "変換する動画を選ぶ",
            Filter = "動画ファイル|*.mp4;*.mov;*.mkv;*.avi;*.wmv;*.webm;*.m4v;*.mts;*.m2ts;*.ts;*.flv;*.3gp|すべてのファイル|*.*",
        };
        if (Directory.Exists(initialDirectory)) dialog.InitialDirectory = initialDirectory;
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public string? PickOutputFile(string? initialPath)
    {
        var dialog = new SaveFileDialog
        {
            Title = "出力ファイル",
            Filter = "MP4 動画|*.mp4",
            DefaultExt = ".mp4",
            AddExtension = true,
            // Overwrite is confirmed when the conversion starts, so don't ask twice.
            OverwritePrompt = false,
        };
        if (!string.IsNullOrWhiteSpace(initialPath))
        {
            var dir = Path.GetDirectoryName(initialPath);
            if (Directory.Exists(dir)) dialog.InitialDirectory = dir;
            dialog.FileName = Path.GetFileName(initialPath);
        }
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public string? PickFfmpegExe(string? initialPath)
    {
        var dialog = new OpenFileDialog
        {
            Title = "ffmpeg.exe を選ぶ",
            Filter = "ffmpeg.exe|ffmpeg.exe|実行ファイル|*.exe",
        };
        var dir = string.IsNullOrWhiteSpace(initialPath) ? null : Path.GetDirectoryName(initialPath);
        if (Directory.Exists(dir)) dialog.InitialDirectory = dir;
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public string? PickFolder(string title, string? initialDirectory)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (Directory.Exists(initialDirectory)) dialog.InitialDirectory = initialDirectory;
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    public bool Confirm(string message) =>
        MessageBox.Show(owner, message, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    public bool? AskYesNoCancel(string message) =>
        MessageBox.Show(owner, message, Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) switch
        {
            MessageBoxResult.Yes => true,
            MessageBoxResult.No => false,
            _ => null,
        };

    public void ShowError(string message) =>
        MessageBox.Show(owner, message, Title, MessageBoxButton.OK, MessageBoxImage.Error);

    public void CopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (COMException)
        {
            ShowError("クリップボードにコピーできませんでした。もう一度試してください。");
        }
    }

    public void RevealInExplorer(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });

    public string? MoveToRecycleBin(string path) =>
        RecycleBin.MoveToRecycleBin(path, new System.Windows.Interop.WindowInteropHelper(owner).Handle);
}
