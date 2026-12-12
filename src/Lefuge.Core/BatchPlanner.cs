using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Lefuge.Core;

/// <summary>
/// Folder mode: every .mp4 directly inside the input folder is converted with the same settings
/// and saved under the same file name in the output folder.
/// </summary>
public static class BatchPlanner
{
    /// <summary>Explorer-like order: "clip2" before "clip10", case ignored.</summary>
    private static readonly StringComparer NameOrder = CreateNameOrder();

    /// <summary>The .mp4 files directly in <paramref name="folder"/> (subfolders are not searched), sorted by name.</summary>
    public static IReadOnlyList<string> FindInputFiles(string folder)
    {
        var options = new EnumerationOptions
        {
            MatchCasing = MatchCasing.CaseInsensitive,
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        return Directory.EnumerateFiles(folder, "*.mp4", options)
            .Where(f => string.Equals(Path.GetExtension(f), ".mp4", StringComparison.OrdinalIgnoreCase))
            .OrderBy(Path.GetFileName, NameOrder)
            .ToList();
    }

    /// <summary>The output keeps the input's file name.</summary>
    public static string GetOutputPath(string inputFile, string outputFolder) =>
        Path.Combine(outputFolder, Path.GetFileName(inputFile));

    /// <summary>
    /// The input files whose output name is already taken by a file in <paramref name="outputFolder"/>.
    /// The folder is listed once instead of checking every name: on a NAS each check is a network round trip.
    /// </summary>
    public static IReadOnlySet<string> FindExistingOutputs(IEnumerable<string> inputFiles, string outputFolder)
    {
        var taken = ListFileNames(outputFolder);
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputFiles)
        {
            var exists = taken is not null
                ? taken.Contains(Path.GetFileName(input))
                : File.Exists(GetOutputPath(input, outputFolder));
            if (exists) existing.Add(input);
        }
        return existing;
    }

    /// <summary>The names of the files in <paramref name="folder"/>: empty when it doesn't exist, null when it can't be listed.</summary>
    private static HashSet<string>? ListFileNames(string folder)
    {
        // IgnoreInaccessible would turn an unreadable folder into an empty list, hiding files that exist.
        var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 };
        try
        {
            return new HashSet<string>(
                Directory.EnumerateFiles(folder, "*", options).Select(f => Path.GetFileName(f)),
                StringComparer.OrdinalIgnoreCase);
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Returns user-facing (Japanese) error messages; empty when the batch can be run.</summary>
    /// <param name="template">Cut, frame rate, rotation and encoder shared by all files; its paths are ignored.</param>
    public static IReadOnlyList<string> Validate(string inputFolder, string outputFolder, ConvertOptions template, int inputFileCount)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(inputFolder))
            errors.Add("入力フォルダを選んでください。");
        else if (!Directory.Exists(inputFolder))
            errors.Add("入力フォルダが見つかりません。");
        else if (inputFileCount == 0)
            errors.Add("入力フォルダに .mp4 ファイルがありません。");

        if (string.IsNullOrWhiteSpace(outputFolder))
            errors.Add("出力フォルダを指定してください。");
        else if (!PathCompare.IsValidFullPath(outputFolder))
            errors.Add(@"出力フォルダはフルパスで指定してください（例: D:\動画\変換後）。");
        else if (!string.IsNullOrWhiteSpace(inputFolder) && PathCompare.SameLocation(inputFolder, outputFolder))
            errors.Add("出力フォルダは入力フォルダと別の場所にしてください（ファイル名をそのまま使うため）。");

        if (ConvertOptionsValidator.CheckCutOrder(template) is { } cutError)
            errors.Add(cutError);

        return errors;
    }

    /// <summary>Checks what happens to the sources after conversion; returns user-facing (Japanese) errors.</summary>
    public static IReadOnlyList<string> ValidateDisposal(
        string inputFolder, string outputFolder, SourceDisposal disposal, string moveFolder)
    {
        var errors = new List<string>();
        switch (disposal)
        {
            case SourceDisposal.RecycleBin when !string.IsNullOrWhiteSpace(inputFolder) && !CanUseRecycleBin(inputFolder):
                errors.Add("入力フォルダがネットワーク上（NAS など）にあるため、ごみ箱は使えません。" +
                           "「指定したフォルダに移す」か「完全に削除する」を選んでください。");
                break;

            case SourceDisposal.MoveToFolder:
                if (string.IsNullOrWhiteSpace(moveFolder))
                    errors.Add("元のファイルの移動先フォルダを指定してください。");
                else if (!PathCompare.IsValidFullPath(moveFolder))
                    errors.Add("移動先フォルダはフルパスで指定してください。");
                else if (!string.IsNullOrWhiteSpace(inputFolder) && PathCompare.SameLocation(inputFolder, moveFolder))
                    errors.Add("移動先フォルダは入力フォルダと別の場所にしてください。");
                else if (!string.IsNullOrWhiteSpace(outputFolder) && PathCompare.SameLocation(outputFolder, moveFolder))
                    errors.Add("移動先フォルダは出力フォルダと別の場所にしてください（同じ名前のファイルがぶつかるため）。");
                break;
        }
        return errors;
    }

    /// <summary>
    /// Windows keeps a Recycle Bin only for local fixed drives; files on network drives, UNC paths
    /// (\\nas\share) and removable drives would be deleted for good.
    /// </summary>
    public static bool CanUseRecycleBin(string folder)
    {
        try
        {
            var fullPath = Path.GetFullPath(folder.Trim());
            if (fullPath.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            var root = Path.GetPathRoot(fullPath);
            return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>"a.mp4", or "a (2).mp4", "a (3).mp4"… when the name is taken in <paramref name="folder"/>.</summary>
    public static string GetUniquePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(folder, $"{name} ({i}){extension}");
        return path;
    }

    /// <summary>
    /// Fills in the paths for one file of the batch. The cut is checked against this file's length:
    /// an end past the file's end converts to the end, and a start past it skips the file.
    /// </summary>
    public static bool TryCreateOptions(
        ConvertOptions template, string inputFile, string outputFolder, MediaInfo media,
        [NotNullWhen(true)] out ConvertOptions? options, [NotNullWhen(false)] out string? skipReason)
    {
        options = null;
        if (!media.HasVideo)
        {
            skipReason = "映像が含まれていません";
            return false;
        }

        var result = template with { InputPath = inputFile, OutputPath = GetOutputPath(inputFile, outputFolder) };
        if (media.Duration is { } duration)
        {
            if (result.Start is { } start && start >= duration)
            {
                skipReason = $"開始時刻が動画の長さ（{TimeCode.Format(duration)}）を超えています";
                return false;
            }
            if (result.End is { } end && end > duration)
                result = result with { End = null };
        }

        options = result;
        skipReason = null;
        return true;
    }

    /// <summary>
    /// Safety check before a source file is removed: the written output has video and about the
    /// expected length (within 1 s + 2%).
    /// </summary>
    public static bool IsOutputComplete(MediaInfo output, TimeSpan? expectedDuration)
    {
        if (!output.HasVideo || output.Duration is not { } actual || actual <= TimeSpan.Zero) return false;
        if (expectedDuration is not { } expected) return true;
        var tolerance = TimeSpan.FromSeconds(1) + expected * 0.02;
        return (actual - expected).Duration() <= tolerance;
    }

    private static StringComparer CreateNameOrder()
    {
        try
        {
            var comparer = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);
            comparer.Compare("a2", "a10"); // throws where ICU is not available
            return comparer;
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or ArgumentException)
        {
            return StringComparer.OrdinalIgnoreCase;
        }
    }
}
