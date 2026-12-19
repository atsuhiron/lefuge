using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lefuge.Core;

/// <summary>Settings remembered between runs (%APPDATA%\Lefuge\settings.json).</summary>
public sealed class AppSettings
{
    public string? FfmpegPath { get; set; }
    public bool UseNvenc { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<VideoCodec>))]
    public VideoCodec VideoCodec { get; set; }

    public bool PreferSmallSize { get; set; }
    public bool UseSourceIfNotSmaller { get; set; }

    /// <summary>The extra ffmpeg options as the user typed them.</summary>
    public string? ExtraOptions { get; set; }

    public string? LastInputDirectory { get; set; }

    /// <summary>The window opens in folder (batch) mode.</summary>
    public bool IsFolderMode { get; set; }
    public string? LastInputFolder { get; set; }
    public string? LastOutputFolder { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lefuge", "settings.json");

    /// <summary>Loads settings; returns defaults if the file is missing or unreadable.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Fall back to defaults.
        }
        return new AppSettings();
    }

    /// <summary>Saves settings; returns false if the file could not be written.</summary>
    public bool Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
