using System.Globalization;
using System.Text.Json;

namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Parses ffprobe JSON output into strongly typed VideoProbeInfo records.
/// </summary>
public static class FfprobeParser
{
    public static VideoProbeInfo Parse(string json, string filePath, long? fallbackFileSizeBytes = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("ffprobe returned empty output.");
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("ffprobe JSON does not contain a streams array.");
        }

        JsonElement? videoStream = null;
        JsonElement? audioStream = null;

        foreach (var stream in streams.EnumerateArray())
        {
            string? codecType = GetString(stream, "codec_type");
            if (videoStream is null && string.Equals(codecType, "video", StringComparison.OrdinalIgnoreCase))
            {
                videoStream = stream;
            }
            else if (audioStream is null && string.Equals(codecType, "audio", StringComparison.OrdinalIgnoreCase))
            {
                audioStream = stream;
            }
        }

        if (videoStream is null)
        {
            throw new FormatException("No video stream found in media file.");
        }

        var vs = videoStream.Value;
        int width = GetInt(vs, "width");
        int height = GetInt(vs, "height");
        if (width <= 0 || height <= 0)
        {
            throw new FormatException("Video stream has invalid dimensions.");
        }

        int rotation = GetRotationDegrees(vs);
        int normalizedRot = ((rotation % 360) + 360) % 360;
        if (normalizedRot is 90 or 270)
        {
            (width, height) = (height, width);
        }

        double fps = ParseFrameRate(GetString(vs, "avg_frame_rate"));
        if (fps <= 0.1 || fps > 2000.0)
        {
            fps = ParseFrameRate(GetString(vs, "r_frame_rate"));
        }
        if (fps <= 0.1)
        {
            fps = 60.0;
        }

        double durationSec = 0;
        if (root.TryGetProperty("format", out var format))
        {
            durationSec = ParseDouble(GetString(format, "duration"));
        }
        if (durationSec <= 0)
        {
            durationSec = ParseDouble(GetString(vs, "duration"));
        }

        long fileSize = 0;
        if (root.TryGetProperty("format", out var fmt))
        {
            fileSize = ParseLong(GetString(fmt, "size"));
        }
        if (fileSize <= 0 && fallbackFileSizeBytes.HasValue)
        {
            fileSize = fallbackFileSizeBytes.Value;
        }

        string videoCodec = GetString(vs, "codec_name") ?? "unknown";
        string pixelFormat = GetString(vs, "pix_fmt") ?? "yuv420p";

        bool hasAudio = audioStream.HasValue;
        string? audioCodec = hasAudio ? GetString(audioStream!.Value, "codec_name") : null;
        int audioBitrateKbps = 0;
        if (hasAudio)
        {
            long rawAudioBps = ParseLong(GetString(audioStream!.Value, "bit_rate"));
            audioBitrateKbps = rawAudioBps > 0 ? (int)Math.Round(rawAudioBps / 1000.0) : 192;
        }

        return new VideoProbeInfo(
            FilePath: filePath,
            Width: width,
            Height: height,
            FrameRate: Math.Round(fps, 3),
            Duration: TimeSpan.FromSeconds(Math.Max(0, durationSec)),
            FileSizeBytes: fileSize,
            VideoCodec: videoCodec,
            HasAudio: hasAudio,
            AudioCodec: audioCodec,
            AudioBitrateKbps: audioBitrateKbps,
            PixelFormat: pixelFormat);
    }

    public static double ParseFrameRate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0;
        }

        if (raw.Contains('/'))
        {
            var parts = raw.Split('/', 2, StringSplitOptions.TrimEntries);
            if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double num) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double den) &&
                den > 0)
            {
                return num / den;
            }
            return 0;
        }

        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double direct)
            ? direct
            : 0;
    }

    private static string? GetString(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var val))
        {
            return val.ValueKind == JsonValueKind.String ? val.GetString() : val.ToString();
        }
        return null;
    }

    private static int GetInt(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var val))
        {
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int n))
                return n;
            if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s))
                return s;
        }
        return 0;
    }

    private static int GetRotationDegrees(JsonElement stream)
    {
        if (stream.TryGetProperty("side_data_list", out var sideData) && sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in sideData.EnumerateArray())
            {
                if (entry.TryGetProperty("rotation", out var rot))
                {
                    if (rot.ValueKind == JsonValueKind.Number && rot.TryGetDouble(out double deg))
                    {
                        return (int)Math.Round(deg);
                    }
                    if (rot.ValueKind == JsonValueKind.String &&
                        double.TryParse(rot.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sDeg))
                    {
                        return (int)Math.Round(sDeg);
                    }
                }
            }
        }

        if (stream.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
        {
            string? rotateTag = GetString(tags, "rotate");
            if (!string.IsNullOrWhiteSpace(rotateTag) &&
                double.TryParse(rotateTag, NumberStyles.Float, CultureInfo.InvariantCulture, out double tagDeg))
            {
                return (int)Math.Round(tagDeg);
            }
        }

        return 0;
    }

    private static double ParseDouble(string? raw) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;

    private static long ParseLong(string? raw) =>
        long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l) ? l : 0;
}
