namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Calculates exact target video bitrates for Discord (9.5 MB) and Share (25 MB) size caps,
/// accounting for audio bitrate and container overhead while enforcing 60fps CFR and automatic
/// 1080p -> 720p stepping below 2.5 Mbps to keep motion crisp.
/// </summary>
public static class BitrateCalculator
{
    public const double DiscordCapMb = 9.5;
    public const double ShareCapMb = 25.0;

    /// <summary>
    /// Reserve 4% for MP4 container muxing overhead and VBR encoder overshoot safety.
    /// </summary>
    public const double ContainerSafetyFactor = 0.96;

    /// <summary>
    /// Below 2500 kbps (2.5 Mbps) at 60fps, 1080p high-motion gameplay macroblocks noticeably;
    /// automatically step down to 720p to keep motion razor-sharp.
    /// </summary>
    public const int Fluidity720pThresholdKbps = 2500;

    public const int MinVideoBitrateKbps = 350;
    public const int MaxCapVideoBitrateKbps = 45000;

    public static BitratePlan Calculate(
        double targetSizeMb,
        TimeSpan trimmedDuration,
        int sourceHeight,
        bool hasAudio = true,
        int? sourceWidth = null)
    {
        if (targetSizeMb <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetSizeMb), "Target size must be positive.");
        }

        double durationSec = Math.Max(0.5, trimmedDuration.TotalSeconds);

        // Select sensible audio bitrate scaled to cap & clip length so audio never starves video.
        int audioBitrateKbps = !hasAudio
            ? 0
            : targetSizeMb <= 10.0
                ? (durationSec > 45.0 ? 96 : 128)
                : 192;

        // 1 MiB = 1024 * 1024 bytes; apply safety margin so final output stays safely under target cap.
        long rawTargetBytes = (long)(targetSizeMb * 1024.0 * 1024.0);
        long effectiveTargetBytes = (long)(rawTargetBytes * ContainerSafetyFactor);

        // Total available kilobits per second (using decimal 1000 bits/kb to match FFmpeg -b:v k units).
        double totalKbps = (effectiveTargetBytes * 8.0) / (durationSec * 1000.0);
        int rawVideoKbps = (int)Math.Floor(totalKbps - audioBitrateKbps);
        int videoBitrateKbps = Math.Clamp(rawVideoKbps, MinVideoBitrateKbps, MaxCapVideoBitrateKbps);

        // Tight VBR headroom (+15% maxrate, 1.5s bufsize) prevents size overshoot while keeping peaks smooth.
        int maxRateKbps = (int)Math.Round(videoBitrateKbps * 1.15);
        int bufSizeKbps = (int)Math.Round(videoBitrateKbps * 1.5);

        int shortSide = sourceWidth.HasValue && sourceWidth.Value > 0
            ? Math.Min(sourceWidth.Value, sourceHeight)
            : sourceHeight;

        bool shouldDownscaleTo720p = shortSide > 720 && videoBitrateKbps < Fluidity720pThresholdKbps;
        int? targetHeight = shouldDownscaleTo720p ? 720 : null;

        string resTag = shouldDownscaleTo720p ? "720p AUTO-STEP" : $"{shortSide}p NATIVE";
        string summary = $"{videoBitrateKbps / 1000.0:0.00} Mbps · 60fps CFR · {resTag} (Audio {audioBitrateKbps}k)";

        return new BitratePlan(
            TargetSizeMb: targetSizeMb,
            EffectiveTargetBytes: effectiveTargetBytes,
            DurationSeconds: durationSec,
            VideoBitrateKbps: videoBitrateKbps,
            MaxRateKbps: maxRateKbps,
            BufSizeKbps: bufSizeKbps,
            AudioBitrateKbps: audioBitrateKbps,
            ShouldDownscaleTo720p: shouldDownscaleTo720p,
            TargetHeight: targetHeight,
            EnforcedFps: 60,
            Summary: summary);
    }

    public static double? GetTargetSizeMbForPreset(QualityPreset preset) => preset switch
    {
        QualityPreset.Discord9_5Mb => DiscordCapMb,
        QualityPreset.Share25Mb => ShareCapMb,
        _ => null
    };
}
