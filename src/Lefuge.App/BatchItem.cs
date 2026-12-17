using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Lefuge.App;

public enum BatchItemState
{
    Pending,
    Running,
    Done,
    Failed,
    Skipped,
    Cancelled,
}

/// <summary>One row of the folder-mode file list.</summary>
public sealed partial class BatchItem(string inputPath) : ObservableObject
{
    public string InputPath { get; } = inputPath;
    public string FileName { get; } = Path.GetFileName(inputPath);

    [ObservableProperty] private BatchItemState _state;
    [ObservableProperty] private string _statusText = "待機中";

    /// <summary>The source file was recycled, moved or deleted after a successful conversion.</summary>
    public bool SourceHandled { get; set; }

    /// <summary>The output came out no smaller than the source, so the source was put in its place.</summary>
    public bool UsedSource { get; set; }

    public void Set(BatchItemState state, string text)
    {
        State = state;
        StatusText = text;
    }
}
