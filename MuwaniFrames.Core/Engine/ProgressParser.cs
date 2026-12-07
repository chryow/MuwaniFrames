using System.Globalization;
using System.Text.RegularExpressions;

namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Parses FFmpeg -progress pipe:1 output and stderr stats into normalized progress and ETA.
/// </summary>
public static partial class ProgressParser
{
    [GeneratedRegex(@"time=(\d{2}):(\d{2}):(\d{2})\.(\d{1,3})", RegexOptions.Compiled)]
    private static partial Regex TimeStatRegex();

    public static TimeSpan? TryParseFfmpegProgressLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        var trimmed = line.Trim();
        if (trimmed.StartsWith("out_time_us=", StringComparison.OrdinalIgnoreCase))
        {
            var raw = trimmed["out_time_us=".Length..];
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long us) && us >= 0)
            {
                return TimeSpan.FromMilliseconds(us / 1000.0);
            }
        }
        else if (trimmed.StartsWith("out_time_ms=", StringComparison.OrdinalIgnoreCase))
        {
            var raw = trimmed["out_time_ms=".Length..];
            // Note: FFmpeg's out_time_ms is actually microseconds in many builds; handle safely if out_time_us wasn't emitted.
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long us) && us >= 0)
            {
                return TimeSpan.FromMilliseconds(us / 1000.0);
            }
        }

        var match = TimeStatRegex().Match(trimmed);
        if (match.Success)
        {
            int h = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int m = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            int s = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            string frac = match.Groups[4].Value.PadRight(3, '0');
            int ms = int.Parse(frac, CultureInfo.InvariantCulture);
            return new TimeSpan(0, h, m, s, ms);
        }

        return null;
    }

    public static TimeSpan? EstimateEta(double progressFraction, TimeSpan elapsed)
    {
        if (progressFraction <= 0.015 || progressFraction >= 0.999 || elapsed.TotalSeconds < 0.5)
        {
            return null;
        }

        double totalEstSec = elapsed.TotalSeconds / progressFraction;
        double remaining = Math.Max(0, totalEstSec - elapsed.TotalSeconds);
        return TimeSpan.FromSeconds(remaining);
    }

    public static bool TryParseTimecodeInput(string? text, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var clean = text.Trim();

        // Allow raw seconds like "12.5"
        if (!clean.Contains(':') &&
            double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out double rawSec) &&
            rawSec >= 0)
        {
            result = TimeSpan.FromSeconds(rawSec);
            return true;
        }

        var parts = clean.Split(':');
        if (parts.Length == 2)
        {
            if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mins) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double secs) &&
                mins >= 0 && secs >= 0 && secs < 60)
            {
                result = TimeSpan.FromSeconds(mins * 60.0 + secs);
                return true;
            }
        }
        else if (parts.Length == 3)
        {
            if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hrs) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mins) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double secs) &&
                hrs >= 0 && mins >= 0 && mins < 60 && secs >= 0 && secs < 60)
            {
                result = TimeSpan.FromSeconds(hrs * 3600.0 + mins * 60.0 + secs);
                return true;
            }
        }

        return false;
    }
}
