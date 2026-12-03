namespace VelvetClip.Core.Engine;

/// <summary>
/// Splits trimmed clips into bounded temporal chunks (~3s) to cap SSD scratch usage and
/// applies the automatic high-FPS (>= 240fps) shortcut to skip RIFE when unneeded.
/// </summary>
public static class ChunkPlanner
{
    public const double DefaultChunkSeconds = 3.0;
    public const double HighFpsShortcutThreshold = 239.0; // Handles 239.76 / 240fps sources cleanly

    public static ChunkPlan Plan(VideoProbeInfo probe, RenderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(settings);

        TimeSpan trimStart = settings.TrimStart < TimeSpan.Zero ? TimeSpan.Zero : settings.TrimStart;
        TimeSpan trimEnd = settings.TrimEnd <= TimeSpan.Zero || settings.TrimEnd > probe.Duration
            ? probe.Duration
            : settings.TrimEnd;

        if (trimEnd <= trimStart)
        {
            throw new ArgumentException("Trim end must be greater than trim start.");
        }

        double sourceFps = probe.FrameRate > 1.0 ? probe.FrameRate : 60.0;
        int outputFps = settings.OutputFps is 60 or 120 ? settings.OutputFps : 60;
        double chunkLenSec = settings.ChunkDurationSeconds > 0.25
            ? settings.ChunkDurationSeconds
            : DefaultChunkSeconds;

        int requestedMultiplier = settings.FluidityMode switch
        {
            FluidityMode.Blend480Fps8x => 8,
            FluidityMode.Blend240Fps4x => 4,
            FluidityMode.DirectBlend => 1,
            FluidityMode.NoInterpolation => 1,
            _ => 1
        };

        bool skipRifeShortcut = false;
        string? shortcutReason = null;
        int effectiveRifeMultiplier = requestedMultiplier;
        double effectiveHighFps = sourceFps * requestedMultiplier;

        // Smart shortcut: if source clip is already 240fps+, skip RIFE automatically and apply direct FFmpeg tmix.
        if (requestedMultiplier > 1 && sourceFps >= HighFpsShortcutThreshold)
        {
            skipRifeShortcut = true;
            effectiveRifeMultiplier = 1;
            effectiveHighFps = sourceFps;
            shortcutReason = $"Source is already {sourceFps:0.#} FPS (>= 240 FPS) — skipping RIFE and applying direct FFmpeg tmix.";
        }
        else if (settings.FluidityMode == FluidityMode.DirectBlend)
        {
            effectiveRifeMultiplier = 1;
            effectiveHighFps = sourceFps;
        }
        else if (settings.FluidityMode == FluidityMode.NoInterpolation)
        {
            effectiveRifeMultiplier = 1;
            effectiveHighFps = sourceFps;
        }

        int blendFactor = settings.FluidityMode == FluidityMode.NoInterpolation
            ? 1
            : Math.Max(2, (int)Math.Round(effectiveHighFps / outputFps, MidpointRounding.AwayFromZero));

        // Build non-overlapping temporal segments covering [trimStart, trimEnd] with exact continuity.
        var totalDuration = trimEnd - trimStart;
        var segments = new List<ChunkSegment>();

        // Only split into temporal chunks when RIFE is actually going to extract PNG scratch frames.
        // Direct blend or no-interpolation runs in a single FFmpeg pass with zero PNG scratch frames.
        if (effectiveRifeMultiplier > 1)
        {
            double totalSec = totalDuration.TotalSeconds;
            int chunkCount = Math.Max(1, (int)Math.Ceiling(totalSec / chunkLenSec));

            // Avoid a tiny sliver final chunk (< 0.35s) by merging it into the previous chunk when there are >= 2 chunks.
            if (chunkCount > 1)
            {
                double remainder = totalSec - ((chunkCount - 1) * chunkLenSec);
                if (remainder > 0 && remainder < 0.35)
                {
                    chunkCount--;
                }
            }

            TimeSpan cursor = trimStart;
            for (int i = 0; i < chunkCount; i++)
            {
                TimeSpan nextEnd = i == chunkCount - 1
                    ? trimEnd
                    : TimeSpan.FromSeconds(Math.Min(trimEnd.TotalSeconds, cursor.TotalSeconds + chunkLenSec));

                TimeSpan segDuration = nextEnd - cursor;
                int estimatedFrames = Math.Max(2, (int)Math.Round(segDuration.TotalSeconds * sourceFps));

                segments.Add(new ChunkSegment(
                    Index: i + 1,
                    TotalChunks: chunkCount,
                    Start: cursor,
                    Duration: segDuration,
                    EstimatedSourceFrames: estimatedFrames));

                cursor = nextEnd;
            }
        }
        else
        {
            int estimatedFrames = Math.Max(1, (int)Math.Round(totalDuration.TotalSeconds * sourceFps));
            segments.Add(new ChunkSegment(
                Index: 1,
                TotalChunks: 1,
                Start: trimStart,
                Duration: totalDuration,
                EstimatedSourceFrames: estimatedFrames));
        }

        return new ChunkPlan(
            Segments: segments,
            TrimStart: trimStart,
            TrimEnd: trimEnd,
            RifeMultiplier: effectiveRifeMultiplier,
            SkipRifeShortcut: skipRifeShortcut,
            EffectiveHighFps: effectiveHighFps,
            BlendFactor: blendFactor,
            ShortcutReason: shortcutReason);
    }
}
