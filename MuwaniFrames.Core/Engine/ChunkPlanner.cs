namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Splits each kept timeline segment independently into bounded temporal chunks (~3s) to cap SSD scratch usage,
/// applies the automatic high-FPS (>= 240fps) shortcut, and guarantees zero tail overlap on the final chunk of
/// every kept segment so RIFE and tmix never morph across a jump cut.
/// </summary>
public static class ChunkPlanner
{
    public const double DefaultChunkSeconds = 3.0;
    public const double HighFpsShortcutThreshold = 239.0; // Handles 239.76 / 240fps sources cleanly

    public static ChunkPlan Plan(VideoProbeInfo probe, RenderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(settings);

        IReadOnlyList<TimeRange> keptSegments = settings.GetEffectiveKeptSegments(probe.Duration);
        if (keptSegments.Count == 0)
        {
            throw new ArgumentException("At least one valid kept segment is required.");
        }

        double sourceFps = probe.FrameRate > 1.0 ? probe.FrameRate : 60.0;
        int outputFps = BitrateCalculator.GetTargetSizeMbForPreset(settings.QualityPreset).HasValue
            ? 60
            : (settings.OutputFps is 60 or 120 ? settings.OutputFps : 60);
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

        // Lock RIFE extraction to the source's natural CFR tier (30 / 60 / 120) so we repair VFR
        // without ever pre-duplicating 60fps frames into 120fps before optical flow interpolation.
        int baseExtractFps = effectiveRifeMultiplier > 1
            ? (sourceFps < 45.0 ? 30 : sourceFps < 95.0 ? 60 : 120)
            : 0;

        if (effectiveRifeMultiplier > 1)
        {
            effectiveHighFps = baseExtractFps * effectiveRifeMultiplier;
        }

        // DecimationFactor is the exact integer frame drop ratio (e.g. 480->60 = 8, 480->120 = 4, 60->60 DirectBlend = 1).
        // BlendFactor is the tmix window baseline (always >= 2 when blending is active, 1 for NoInterpolation).
        int decimationFactor = settings.FluidityMode == FluidityMode.NoInterpolation
            ? 1
            : Math.Max(1, (int)Math.Round(effectiveHighFps / outputFps, MidpointRounding.AwayFromZero));

        int blendFactor = settings.FluidityMode == FluidityMode.NoInterpolation
            ? 1
            : Math.Max(2, decimationFactor);

        // Plan chunks independently per kept segment.
        // Only non-final chunks *within the same kept segment* receive the 1-frame tail overlap.
        // The final chunk of every segment strictly has zero tail overlap to prevent cross-cut morphing.
        var rawChunks = new List<ChunkSegment>();
        double overlapFps = baseExtractFps > 0 ? baseExtractFps : sourceFps;
        TimeSpan oneSourceFrame = TimeSpan.FromSeconds(1.0 / overlapFps);
        int totalKeptSegments = keptSegments.Count;

        for (int segIdx = 0; segIdx < totalKeptSegments; segIdx++)
        {
            var kept = keptSegments[segIdx];
            var segTotalDuration = kept.Duration;

            if (effectiveRifeMultiplier > 1)
            {
                double segSec = segTotalDuration.TotalSeconds;
                int chunkCount = Math.Max(1, (int)Math.Ceiling(segSec / chunkLenSec));

                // Merge tiny trailing slivers (< 0.35s) within the same kept segment
                if (chunkCount > 1)
                {
                    double remainder = segSec - ((chunkCount - 1) * chunkLenSec);
                    if (remainder > 0 && remainder < 0.35)
                    {
                        chunkCount--;
                    }
                }

                TimeSpan cursor = kept.Start;
                for (int c = 0; c < chunkCount; c++)
                {
                    bool isFinalInSegment = c == chunkCount - 1;
                    TimeSpan nextEnd = isFinalInSegment
                        ? kept.End
                        : TimeSpan.FromSeconds(Math.Min(kept.End.TotalSeconds, cursor.TotalSeconds + chunkLenSec));

                    TimeSpan chunkDuration = nextEnd - cursor;
                    bool hasTailOverlap = !isFinalInSegment;
                    TimeSpan extractionDuration = hasTailOverlap ? chunkDuration + oneSourceFrame : chunkDuration;

                    // Never exceed the kept segment's end boundary!
                    if (cursor + extractionDuration > kept.End)
                    {
                        extractionDuration = kept.End - cursor;
                    }

                    int exactOutputFrames = Math.Max(1, (int)Math.Round(chunkDuration.TotalSeconds * outputFps, MidpointRounding.AwayFromZero));
                    int baseChunkFrames = Math.Max(2, (int)Math.Round(chunkDuration.TotalSeconds * baseExtractFps, MidpointRounding.AwayFromZero));
                    int exactExtractionFrames = hasTailOverlap ? baseChunkFrames + 1 : baseChunkFrames;

                    rawChunks.Add(new ChunkSegment(
                        Index: 0,
                        TotalChunks: 0,
                        Start: cursor,
                        Duration: chunkDuration,
                        EstimatedSourceFrames: exactExtractionFrames,
                        ExtractionDurationOverride: extractionDuration,
                        HasTailOverlap: hasTailOverlap,
                        ExactOutputFrames: exactOutputFrames,
                        SegmentIndex: segIdx + 1,
                        TotalSegments: totalKeptSegments,
                        ChunkIndexInSegment: c + 1,
                        ChunksInSegment: chunkCount,
                        ExtractionFps: baseExtractFps,
                        ExactExtractionFrames: exactExtractionFrames));

                    cursor = nextEnd;
                }
            }
            else
            {
                int estimatedFrames = Math.Max(1, (int)Math.Round(segTotalDuration.TotalSeconds * sourceFps));
                int exactOutputFrames = Math.Max(1, (int)Math.Round(segTotalDuration.TotalSeconds * outputFps, MidpointRounding.AwayFromZero));
                rawChunks.Add(new ChunkSegment(
                    Index: 0,
                    TotalChunks: 0,
                    Start: kept.Start,
                    Duration: segTotalDuration,
                    EstimatedSourceFrames: estimatedFrames,
                    ExtractionDurationOverride: segTotalDuration,
                    HasTailOverlap: false,
                    ExactOutputFrames: exactOutputFrames,
                    SegmentIndex: segIdx + 1,
                    TotalSegments: totalKeptSegments,
                    ChunkIndexInSegment: 1,
                    ChunksInSegment: 1));
            }
        }

        // Assign final sequential global chunk indices across all kept segments
        int totalChunks = rawChunks.Count;
        var indexedChunks = new List<ChunkSegment>(totalChunks);
        for (int i = 0; i < totalChunks; i++)
        {
            indexedChunks.Add(rawChunks[i] with { Index = i + 1, TotalChunks = totalChunks });
        }

        return new ChunkPlan(
            Segments: indexedChunks,
            TrimStart: keptSegments[0].Start,
            TrimEnd: keptSegments[^1].End,
            RifeMultiplier: effectiveRifeMultiplier,
            SkipRifeShortcut: skipRifeShortcut,
            EffectiveHighFps: effectiveHighFps,
            BlendFactor: blendFactor,
            ShortcutReason: shortcutReason,
            KeptSegmentsOverride: keptSegments,
            DecimationFactorOverride: decimationFactor);
    }
}
