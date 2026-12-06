using System.IO;
using System.Runtime.InteropServices;

namespace Lefuge.App;

/// <summary>Moves files to the Recycle Bin through the Windows shell, so they can be restored.</summary>
internal static class RecycleBin
{
    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    // Where the file cannot be recycled (network drive, too large, Recycle Bin turned off) the shell
    // would delete it for good; this flag makes it ask the user first instead.
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>Returns null on success, otherwise a short (Japanese) reason.</summary>
    public static string? MoveToRecycleBin(string path, IntPtr owner)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) return "ファイルが見つかりません";

        var op = new SHFILEOPSTRUCT
        {
            hwnd = owner,
            wFunc = FO_DELETE,
            pFrom = fullPath + "\0", // the list ends with two NULs; the marshaller adds the second
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
        };
        var result = SHFileOperation(ref op);

        if (op.fAnyOperationsAborted) return "取り消されました";
        if (result != 0) return $"エラー 0x{result:X}";
        return File.Exists(fullPath) ? "ファイルが残っています" : null;
    }

    // Natural alignment on 64-bit (shellapi.h packs this struct to 1 byte only on 32-bit Windows).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
