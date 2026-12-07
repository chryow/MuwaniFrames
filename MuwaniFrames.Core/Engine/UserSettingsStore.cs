using System.Text.Json;

namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Lightweight local user preferences store (%LocalAppData%\MuwaniFrames\settings.json).
/// Persists the optional custom output directory while gracefully falling back to default
/// (same folder as the source clip) if unset, unreadable, or no longer accessible.
/// </summary>
public static class UserSettingsStore
{
    private sealed record SettingsPayload(string? OutputDirectory);

    public static string GetDefaultSettingsPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string dir = !string.IsNullOrWhiteSpace(localAppData)
            ? Path.Combine(localAppData, "MuwaniFrames")
            : AppContext.BaseDirectory;
        return Path.Combine(dir, "settings.json");
    }

    public static string? LoadOutputDirectory(string? settingsFilePath = null)
    {
        string path = string.IsNullOrWhiteSpace(settingsFilePath)
            ? GetDefaultSettingsPath()
            : settingsFilePath;

        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            string json = File.ReadAllText(path);
            var payload = JsonSerializer.Deserialize<SettingsPayload>(json);
            if (payload is null || string.IsNullOrWhiteSpace(payload.OutputDirectory))
            {
                return null;
            }

            string normalized = Path.GetFullPath(payload.OutputDirectory.Trim());
            return Directory.Exists(normalized) ? normalized : null;
        }
        catch
        {
            return null;
        }
    }

    public static void SaveOutputDirectory(string? outputDirectory, string? settingsFilePath = null)
    {
        string path = string.IsNullOrWhiteSpace(settingsFilePath)
            ? GetDefaultSettingsPath()
            : settingsFilePath;

        string? normalized = null;
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            if (outputDirectory.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0)
            {
                throw new ArgumentException("Output directory contains invalid characters.", nameof(outputDirectory));
            }
            normalized = Path.GetFullPath(outputDirectory.Trim());
        }

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(
            new SettingsPayload(normalized),
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }
}
