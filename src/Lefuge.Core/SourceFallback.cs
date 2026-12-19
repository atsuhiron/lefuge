namespace Lefuge.Core;

/// <summary>
/// Size priority can still give a file no smaller than the source (an already well-compressed video).
/// The source is then the better result: the same picture, without the quality lost to re-encoding.
/// </summary>
public static class SourceFallback
{
    private const string TempSuffix = ".lefuge-tmp";

    /// <summary>
    /// The source can stand in for the output: size priority with <see cref="ConvertOptions.UseSourceIfNotSmaller"/>,
    /// nothing that changes the content (cut, frame rate, rotation, or extra ffmpeg options, which may scale, drop
    /// the audio…), and the same file type as the output.
    /// </summary>
    public static bool CanUseSource(ConvertOptions options) =>
        options is { PreferSmallSize: true, UseSourceIfNotSmaller: true, End: null, FrameRate: null, Rotation: Rotation.None, ExtraArguments.Count: 0 }
        && (options.Start is not { } start || start <= TimeSpan.Zero)
        && string.Equals(Path.GetExtension(options.InputPath), Path.GetExtension(options.OutputPath), StringComparison.OrdinalIgnoreCase);

    /// <summary>A re-encode that saves nothing only loses quality, so a tie also keeps the source.</summary>
    public static bool ShouldUseSource(long outputBytes, long sourceBytes) => outputBytes >= sourceBytes;

    /// <summary>
    /// Puts the source in place of the converted <paramref name="output"/>, copying it or moving it.
    /// On failure the source is always still where it was, and the output is the converted file or a
    /// complete copy of the source.
    /// </summary>
    public static void ReplaceOutputWithSource(string source, string output, bool move)
    {
        if (move && OnSameVolume(source, output))
        {
            // A rename: the output is swapped for the source in one step.
            File.Move(source, output, overwrite: true);
            return;
        }

        // Through a temporary file, so a copy that fails part way (disk full, network dropped)
        // leaves the converted output as it was. Across drives this is also how a move starts.
        var temp = output + TempSuffix;
        try
        {
            File.Copy(source, temp, overwrite: true);
            File.Move(temp, output, overwrite: true);
        }
        catch (Exception)
        {
            TryDelete(temp);
            throw;
        }

        if (move) File.Delete(source);
    }

    /// <summary>Same drive letter or network share, where File.Move is a rename rather than a copy.</summary>
    private static bool OnSameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave the temporary file rather than hide the original error.
        }
    }
}
