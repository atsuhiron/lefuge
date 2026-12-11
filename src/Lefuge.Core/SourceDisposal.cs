namespace Lefuge.Core;

/// <summary>What folder mode does with a source file after it was converted successfully.</summary>
public enum SourceDisposal
{
    /// <summary>Leave it where it is.</summary>
    Keep,

    /// <summary>Windows Recycle Bin; only available on local fixed drives.</summary>
    RecycleBin,

    /// <summary>Move it into a chosen folder (works on NAS shares; a rename within the same share).</summary>
    MoveToFolder,

    /// <summary>Delete it for good (on a NAS, its own recycle bin may still keep it).</summary>
    Delete,
}
