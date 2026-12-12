using Lefuge.Core;

namespace Lefuge.Core.Tests;

public sealed class BatchPlannerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("lefuge-batch-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static ConvertOptions Template(TimeSpan? start = null, TimeSpan? end = null) =>
        new() { InputPath = "", OutputPath = "", Start = start, End = end, Rotation = Rotation.Clockwise90, UseNvenc = true };

    private static MediaInfo Media(double seconds, string? videoCodec = "h264") =>
        new(TimeSpan.FromSeconds(seconds), 640, 360, null, videoCodec, "aac", 0);

    private string Touch(string relativePath)
    {
        var path = Path.Combine(_dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void FindInputFiles_returns_top_level_mp4_in_name_order()
    {
        Touch("clip10.mp4");
        Touch("clip2.mp4");
        Touch("B.MP4");
        Touch("a 動画.mp4");
        Touch("other.mov");
        Touch("notes.mp4.txt");
        Touch(@"sub\inner.mp4");

        var names = BatchPlanner.FindInputFiles(_dir).Select(Path.GetFileName);

        Assert.Equal(["a 動画.mp4", "B.MP4", "clip2.mp4", "clip10.mp4"], names);
    }

    [Fact]
    public void FindInputFiles_skips_hidden_files()
    {
        Touch("visible.mp4");
        var hidden = Touch("hidden.mp4");
        File.SetAttributes(hidden, FileAttributes.Hidden);

        Assert.Equal(["visible.mp4"], BatchPlanner.FindInputFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void Output_keeps_the_file_name() =>
        Assert.Equal(@"D:\out\動画 1.mp4", BatchPlanner.GetOutputPath(@"C:\in\動画 1.mp4", @"D:\out"));

    [Fact]
    public void FindExistingOutputs_matches_file_names_ignoring_case()
    {
        var inputs = new[] { "a.mp4", "b.mp4", "c.mp4", "d.mp4" }.Select(n => Touch(@"in\" + n)).ToList();
        Touch(@"out\a.mp4");
        Touch(@"out\B.MP4");
        Directory.CreateDirectory(Path.Combine(_dir, @"out\c.mp4")); // only files count, as with File.Exists
        Touch(@"out\other.mp4");

        var existing = BatchPlanner.FindExistingOutputs(inputs, Path.Combine(_dir, "out"));

        Assert.Equal(["a.mp4", "b.mp4"], existing.Select(Path.GetFileName).Order());
    }

    [Fact]
    public void FindExistingOutputs_finds_none_when_output_folder_is_missing() =>
        Assert.Empty(BatchPlanner.FindExistingOutputs([Touch("a.mp4")], Path.Combine(_dir, "missing")));

    [Fact]
    public void Validate_accepts_separate_folders()
    {
        var output = Path.Combine(_dir, "converted"); // may not exist yet

        Assert.Empty(BatchPlanner.Validate(_dir, output, Template(), 3));
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"\")]
    [InlineData("/")]
    public void Validate_rejects_output_same_as_input(string suffix)
    {
        var errors = BatchPlanner.Validate(_dir, _dir.ToUpperInvariant() + suffix, Template(), 1);

        Assert.Contains(errors, e => e.Contains("別の場所"));
    }

    [Fact]
    public void Validate_reports_missing_folders_and_files()
    {
        Assert.Contains("入力フォルダを選んでください。", BatchPlanner.Validate("", @"D:\out", Template(), 0));
        Assert.Contains("入力フォルダが見つかりません。", BatchPlanner.Validate(Path.Combine(_dir, "nope"), @"D:\out", Template(), 0));
        Assert.Contains("入力フォルダに .mp4 ファイルがありません。", BatchPlanner.Validate(_dir, @"D:\out", Template(), 0));
        Assert.Contains("出力フォルダを指定してください。", BatchPlanner.Validate(_dir, " ", Template(), 1));
    }

    [Theory]
    [InlineData("out")]
    [InlineData(@"out\sub")]
    [InlineData(@"C:\a|b")]
    public void Validate_requires_a_full_output_path(string output)
    {
        var errors = BatchPlanner.Validate(_dir, output, Template(), 1);

        Assert.Contains(errors, e => e.Contains("フルパス"));
    }

    [Fact]
    public void Validate_checks_cut_order()
    {
        var errors = BatchPlanner.Validate(_dir, @"D:\out", Template(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)), 1);

        Assert.Equal(["終了時刻は開始時刻より後にしてください。"], errors);
    }

    [Fact]
    public void TryCreateOptions_fills_paths_and_keeps_settings()
    {
        var template = Template(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));

        Assert.True(BatchPlanner.TryCreateOptions(template, @"C:\in\a.mp4", @"D:\out", Media(10), out var options, out _));

        Assert.Equal(@"C:\in\a.mp4", options.InputPath);
        Assert.Equal(@"D:\out\a.mp4", options.OutputPath);
        Assert.Equal(TimeSpan.FromSeconds(1), options.Start);
        Assert.Equal(TimeSpan.FromSeconds(3), options.End);
        Assert.Equal(Rotation.Clockwise90, options.Rotation);
        Assert.True(options.UseNvenc);
    }

    [Fact]
    public void TryCreateOptions_converts_short_file_to_its_end()
    {
        var template = Template(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));

        Assert.True(BatchPlanner.TryCreateOptions(template, @"C:\in\a.mp4", @"D:\out", Media(2), out var options, out _));

        Assert.Equal(TimeSpan.FromSeconds(1), options.Start);
        Assert.Null(options.End);
        Assert.Equal(TimeSpan.FromSeconds(1), options.GetOutputDuration(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void TryCreateOptions_skips_file_shorter_than_start()
    {
        var template = Template(TimeSpan.FromSeconds(5));

        Assert.False(BatchPlanner.TryCreateOptions(template, @"C:\in\a.mp4", @"D:\out", Media(5), out _, out var reason));
        Assert.Contains("開始時刻", reason);
    }

    [Theory]
    [InlineData(2.0, 2.0, true)]
    [InlineData(1.02, 1.0, true)]       // container rounding
    [InlineData(600.0, 610.0, true)]    // within 1 s + 2%
    [InlineData(580.0, 610.0, false)]
    [InlineData(0.5, 3.0, false)]       // cut short, e.g. a truncated write
    public void IsOutputComplete_compares_length(double actual, double expected, bool complete) =>
        Assert.Equal(complete, BatchPlanner.IsOutputComplete(Media(actual), TimeSpan.FromSeconds(expected)));

    [Fact]
    public void IsOutputComplete_rejects_output_without_video_or_length()
    {
        Assert.False(BatchPlanner.IsOutputComplete(Media(2, videoCodec: null), TimeSpan.FromSeconds(2)));
        Assert.False(BatchPlanner.IsOutputComplete(Media(2) with { Duration = null }, TimeSpan.FromSeconds(2)));
        Assert.True(BatchPlanner.IsOutputComplete(Media(2), expectedDuration: null));
    }

    [Fact]
    public void Recycle_bin_only_on_local_fixed_drives()
    {
        Assert.True(BatchPlanner.CanUseRecycleBin(_dir)); // %TEMP% is on the system drive
        Assert.False(BatchPlanner.CanUseRecycleBin(@"\\nas\video\in"));
        Assert.False(BatchPlanner.CanUseRecycleBin(@"\\localhost\C$\videos"));
    }

    [Fact]
    public void ValidateDisposal_rejects_recycle_bin_on_network_share()
    {
        var errors = BatchPlanner.ValidateDisposal(@"\\nas\video\in", @"\\nas\video\out", SourceDisposal.RecycleBin, "");

        Assert.Contains(errors, e => e.Contains("ごみ箱は使えません"));
        Assert.Empty(BatchPlanner.ValidateDisposal(_dir, @"D:\out", SourceDisposal.RecycleBin, ""));
    }

    [Fact]
    public void ValidateDisposal_checks_move_folder()
    {
        string[] Check(string folder) =>
            [.. BatchPlanner.ValidateDisposal(@"\\nas\video\in", @"\\nas\video\out", SourceDisposal.MoveToFolder, folder)];

        Assert.Empty(Check(@"\\nas\video\in\処理済み"));
        Assert.Contains("元のファイルの移動先フォルダを指定してください。", Check(""));
        Assert.Contains(Check("done"), e => e.Contains("フルパス"));
        Assert.Contains(Check(@"\\NAS\video\in\"), e => e.Contains("入力フォルダと別"));
        Assert.Contains(Check(@"\\nas\video\out"), e => e.Contains("出力フォルダと別"));
    }

    [Theory]
    [InlineData(SourceDisposal.Keep)]
    [InlineData(SourceDisposal.Delete)]
    public void ValidateDisposal_has_nothing_to_check_for_keep_and_delete(SourceDisposal disposal) =>
        Assert.Empty(BatchPlanner.ValidateDisposal(@"\\nas\video\in", @"\\nas\video\out", disposal, ""));

    [Fact]
    public void GetUniquePath_numbers_taken_names()
    {
        Assert.Equal(Path.Combine(_dir, "a 1.mp4"), BatchPlanner.GetUniquePath(_dir, "a 1.mp4"));
        Touch("a 1.mp4");
        Touch("a 1 (2).mp4");

        Assert.Equal(Path.Combine(_dir, "a 1 (3).mp4"), BatchPlanner.GetUniquePath(_dir, "a 1.mp4"));
    }

    [Fact]
    public void TryCreateOptions_skips_file_without_video()
    {
        Assert.False(BatchPlanner.TryCreateOptions(Template(), @"C:\in\a.mp4", @"D:\out", Media(5, videoCodec: null), out _, out var reason));
        Assert.Contains("映像", reason);
    }
}
