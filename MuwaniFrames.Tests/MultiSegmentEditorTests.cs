using MuwaniFrames.Core.Engine;
using Xunit;

namespace MuwaniFrames.Tests;

public sealed class MultiSegmentEditorTests
{
    private static VideoProbeInfo MakeProbe(double fps = 60.0, double durationSec = 60.0, bool hasAudio = true) => new(
        FilePath: "valorant_round.mp4",
        Width: 1920,
        Height: 1080,
        FrameRate: fps,
        Duration: TimeSpan.FromSeconds(durationSec),
        FileSizeBytes: 120_000_000,
        VideoCodec: "h264",
        HasAudio: hasAudio,
        AudioCodec: hasAudio ? "aac" : null,
        AudioBitrateKbps: hasAudio ? 192 : 0,
        PixelFormat: "yuv420p");

    [Fact]
    public void TimelineEditorState_SplitCutGuardrailMoveBoundaryUndoAndResetWorkCleanly()
    {
        var editor = new TimelineEditorState(60.0);

        // Starts with 1 full-length kept segment
        Assert.Single(editor.Segments);
        Assert.True(editor.Segments[0].IsKept);
        Assert.Equal(TimeSpan.FromSeconds(60.0), editor.TotalKeptDuration);
        Assert.Equal(1, editor.KeptSegmentCount);

        // Guardrail: reject splits that would create a segment shorter than 0.25s
        editor.SetPlayhead(0.20);
        Assert.False(editor.SplitAtPlayhead());
        Assert.False(editor.SplitAt(59.80));
        Assert.Single(editor.Segments);

        // Valid splits at 4.2s, 48.5s, and 55.0s -> 4 contiguous segments
        editor.SetPlayhead(4.2);
        Assert.True(editor.SplitAtPlayhead());
        Assert.True(editor.SplitAt(48.5));
        Assert.True(editor.SplitAt(55.0));
        Assert.Equal(4, editor.Segments.Count);

        // Cut segments #1 (4.2-48.5) and #3 (55.0-60.0) non-destructively
        Assert.True(editor.ToggleCut(1));
        Assert.True(editor.ToggleCut(3));

        var kept = editor.GetKeptSegments();
        Assert.Equal(2, kept.Count);
        Assert.Equal(0.0, kept[0].StartSeconds, precision: 3);
        Assert.Equal(4.2, kept[0].EndSeconds, precision: 3);
        Assert.Equal(48.5, kept[1].StartSeconds, precision: 3);
        Assert.Equal(55.0, kept[1].EndSeconds, precision: 3);
        Assert.Equal(10.7, editor.TotalKeptDuration.TotalSeconds, precision: 3);
        Assert.Equal(2, editor.KeptSegmentCount);

        // Guardrail: cannot cut the last remaining kept segment
        Assert.True(editor.ToggleCut(0)); // Only segment #2 remains kept
        Assert.Equal(1, editor.KeptSegmentCount);
        Assert.False(editor.ToggleCut(2)); // Refused!
        Assert.True(editor.Segments[2].IsKept);

        // Undo restores segment #0 back to KEEP
        Assert.True(editor.Undo());
        Assert.True(editor.Segments[0].IsKept);
        Assert.Equal(2, editor.KeptSegmentCount);

        // Move boundary 0 (between seg 0 [0, 4.2] and seg 1 [4.2, 48.5]) -> clamped to >= 0.25s from start
        Assert.True(editor.MoveBoundary(0, 0.05));
        Assert.Equal(TimelineEditorState.MinSegmentDurationSeconds, editor.Segments[0].EndSeconds, precision: 4);
        Assert.Equal(TimelineEditorState.MinSegmentDurationSeconds, editor.Segments[1].StartSeconds, precision: 4);

        // Undo restores boundary to 4.2s
        Assert.True(editor.Undo());
        Assert.Equal(4.2, editor.Segments[0].EndSeconds, precision: 4);

        // Reset restores single full kept segment (and is itself undoable)
        editor.ResetCuts();
        Assert.Single(editor.Segments);
        Assert.Equal(60.0, editor.TotalKeptDuration.TotalSeconds, precision: 3);
        Assert.True(editor.Undo());
        Assert.Equal(4, editor.Segments.Count);
    }

    [Fact]
    public void MultiSegmentChunkPlanner_IsolatesSegmentsWithZeroOverlapAcrossJumpCuts()
    {
        var probe = MakeProbe(fps: 60.0, durationSec: 60.0);
        var keptSegments = new[]
        {
            TimeRange.FromSeconds(0.0, 4.2),
            TimeRange.FromSeconds(48.5, 55.0)
        };

        var settings = new RenderSettings
        {
            InputPath = probe.FilePath,
            OutputPath = "highlights.mp4",
            KeptSegments = keptSegments,
            FluidityMode = FluidityMode.Blend480Fps8x,
            OutputFps = 60,
            ChunkDurationSeconds = 3.0
        };

        var plan = ChunkPlanner.Plan(probe, settings);

        Assert.True(plan.IsMultiSegment);
        Assert.Equal(2, plan.KeptSegments.Count);
        Assert.Equal(10.7, plan.TotalDuration.TotalSeconds, precision: 3);

        // Segment 1 (0.0-4.2s = 4.2s): 2 chunks (3.0s + 1.2s)
        // Segment 2 (48.5-55.0s = 6.5s): 3 chunks (3.0s + 3.0s + 0.5s)
        Assert.Equal(5, plan.Segments.Count);

        var seg1Chunks = plan.Segments.Where(c => c.SegmentIndex == 1).ToList();
        var seg2Chunks = plan.Segments.Where(c => c.SegmentIndex == 2).ToList();
        Assert.Equal(2, seg1Chunks.Count);
        Assert.Equal(3, seg2Chunks.Count);

        // Internal chunk of Segment 1 HAS 1-frame tail overlap
        Assert.True(seg1Chunks[0].HasTailOverlap);
        Assert.Equal(3.0 + 1.0 / 60.0, seg1Chunks[0].ExtractionDuration.TotalSeconds, precision: 5);

        // CRITICAL: Final chunk of Segment 1 MUST have ZERO tail overlap into cut footage (4.2s..48.5s)
        Assert.False(seg1Chunks[1].HasTailOverlap);
        Assert.Equal(seg1Chunks[1].Duration, seg1Chunks[1].ExtractionDuration);
        Assert.Equal(4.2, seg1Chunks[1].End.TotalSeconds, precision: 4);

        // Internal chunks of Segment 2 HAVE 1-frame tail overlap; final chunk of Segment 2 has ZERO
        Assert.True(seg2Chunks[0].HasTailOverlap);
        Assert.True(seg2Chunks[1].HasTailOverlap);
        Assert.False(seg2Chunks[2].HasTailOverlap);
        Assert.Equal(seg2Chunks[2].Duration, seg2Chunks[2].ExtractionDuration);

        // Total exact output frames across both segments = round(10.7 * 60) = 642
        Assert.Equal(642, plan.Segments.Sum(c => c.ExactOutputFrames));
    }

    [Fact]
    public void MultiSegmentAudioStitcher_EmitsAtrimAsetptsMicroFadeConcatAndHandlesNoAudio()
    {
        var keptSegments = new[]
        {
            TimeRange.FromSeconds(0.0, 4.2),
            TimeRange.FromSeconds(48.5, 55.0)
        };

        string graph = EncoderCommandBuilder.BuildMultiSegmentAudioFilterGraph(keptSegments);

        // Segment 0: only fade-out at internal boundary (dur=4.2 -> st=4.19, d=0.010)
        Assert.Contains("[1:a]atrim=start=0:end=4.2,asetpts=PTS-STARTPTS,afade=t=out:st=4.19:d=0.010[a0]", graph);
        // Segment 1: only fade-in at internal boundary (st=0, d=0.010)
        Assert.Contains("[1:a]atrim=start=48.5:end=55,asetpts=PTS-STARTPTS,afade=t=in:st=0:d=0.010[a1]", graph);
        // Duration-preserving concat (never acrossfade)
        Assert.Contains("[a0][a1]concat=n=2:v=0:a=1[aout]", graph);
        Assert.DoesNotContain("acrossfade", graph);

        // Verify full mux command maps [aout] with 320k AAC and -shortest
        var probeWithAudio = MakeProbe(hasAudio: true);
        var enc = EncoderCommandBuilder.SelectEncoder(new[] { "h264_nvenc" }, VideoCodec.H264, QualityPreset.VisuallyLosslessCq14);
        var settings = new RenderSettings
        {
            InputPath = probeWithAudio.FilePath,
            OutputPath = "stitched.mp4",
            KeptSegments = keptSegments
        };

        var muxWithAudio = EncoderCommandBuilder.BuildConcatAndMuxCommand(
            "ffmpeg.exe", "chunks.txt", probeWithAudio.FilePath, probeWithAudio, settings, enc, null, "stitched.mp4", keptSegments);
        string audioArgs = string.Join(" ", muxWithAudio.Arguments);
        Assert.Contains("-filter_complex", audioArgs);
        Assert.Contains("-map 0:v:0 -map [aout]", audioArgs);
        Assert.Contains("-c:a aac -b:a 320k", audioArgs);
        Assert.Contains("-shortest", audioArgs);

        // Verify silent clip (HasAudio == false) cleanly omits audio mapping and filter_complex
        var silentProbe = MakeProbe(hasAudio: false);
        var muxSilent = EncoderCommandBuilder.BuildConcatAndMuxCommand(
            "ffmpeg.exe", "chunks.txt", silentProbe.FilePath, silentProbe, settings, enc, null, "stitched.mp4", keptSegments);
        string silentArgs = string.Join(" ", muxSilent.Arguments);
        Assert.DoesNotContain("-filter_complex", silentArgs);
        Assert.DoesNotContain("[aout]", silentArgs);
        Assert.Contains("-an", silentArgs);
    }

    [Fact]
    public void MultiSegmentBitrate_UsesCombinedKeptDurationNotFullClipDuration()
    {
        var editor = new TimelineEditorState(60.0);
        editor.SplitAt(4.2);
        editor.SplitAt(48.5);
        editor.SplitAt(55.0);
        editor.ToggleCut(1); // cut 4.2-48.5
        editor.ToggleCut(3); // cut 55.0-60.0

        // Combined kept duration = 10.7s (instead of full 60s!)
        var keptPlan = BitrateCalculator.Calculate(
            BitrateCalculator.DiscordCapMb,
            editor.TotalKeptDuration,
            sourceHeight: 1080,
            hasAudio: true);

        var fullClipPlan = BitrateCalculator.Calculate(
            BitrateCalculator.DiscordCapMb,
            TimeSpan.FromSeconds(60.0),
            sourceHeight: 1080,
            hasAudio: true);

        // At 10.7s for 9.5 MB, video bitrate is > 6.5 Mbps (stays crisp 1080p!),
        // whereas 60s would have fallen below 2.5 Mbps and downscaled to 720p.
        Assert.False(keptPlan.ShouldDownscaleTo720p);
        Assert.True(keptPlan.VideoBitrateKbps > 6500);
        Assert.True(fullClipPlan.ShouldDownscaleTo720p);
        Assert.True(keptPlan.VideoBitrateKbps > fullClipPlan.VideoBitrateKbps * 4);
    }

    [Fact]
    public async Task InstantCopyGuardrail_BlocksMultiSegmentStreamCopyAndAllowsSingleSegment()
    {
        var single = new[] { TimeRange.FromSeconds(1.0, 5.0) };
        var multi = new[] { TimeRange.FromSeconds(0.0, 4.2), TimeRange.FromSeconds(48.5, 55.0) };

        Assert.True(EncoderCommandBuilder.IsInstantCopyAllowed(single));
        Assert.False(EncoderCommandBuilder.IsInstantCopyAllowed(multi));

        // Verify engine also rejects multi-segment Instant Copy with a clear message
        string tempClip = Path.Combine(Path.GetTempPath(), $"muwani_guardrail_{Guid.NewGuid():N}.mp4");
        try
        {
            await File.WriteAllBytesAsync(tempClip, new byte[] { 0x00, 0x01 });
            var probe = MakeProbe() with { FilePath = tempClip };
            var settings = new RenderSettings
            {
                InputPath = tempClip,
                OutputPath = Path.Combine(Path.GetTempPath(), "out.mp4"),
                KeptSegments = multi,
                QualityPreset = QualityPreset.InstantCopy
            };
            var env = new ToolEnvironmentStatus(
                ToolsDirectory: Path.GetTempPath(),
                FfmpegPath: "ffmpeg.exe",
                FfprobePath: "ffprobe.exe",
                RifePath: null,
                RifeModelPath: null,
                RifeModelName: null,
                DetectedH264Encoder: new EncoderSelection(GpuEncoderKind.Nvenc, "h264_nvenc", ".mp4", "NVENC"),
                DetectedHevcEncoder: new EncoderSelection(GpuEncoderKind.Nvenc, "hevc_nvenc", ".mp4", "NVENC"),
                AvailableEncoders: new[] { "h264_nvenc" });

            var engine = new VideoPipelineEngine(new AppLogger(Path.GetTempPath()));
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => engine.RenderAsync(probe, settings, env));

            Assert.Contains("MULTI-CUT REQUIRES RE-ENCODE", ex.Message);
        }
        finally
        {
            if (File.Exists(tempClip)) File.Delete(tempClip);
        }
    }

    [Fact]
    public void MultiSegmentProgressAndReceipt_FormatSegmentContextAccurately()
    {
        var progress = new RenderProgress(
            Percent: 48,
            StageLabel: "RIFE 8X -> TMIX -> NVENC",
            CurrentChunk: 3,
            TotalChunks: 5,
            Eta: TimeSpan.FromSeconds(14),
            CurrentSegment: 2,
            TotalSegments: 2,
            ChunkInSegment: 1,
            ChunksInSegment: 3);

        Assert.Equal("SEG 2/2 · CHUNK 1/3 · RIFE 8X -> TMIX -> NVENC · 48% · ETA 00:14", progress.FormatStatusLine());

        var receipt = new RenderReceipt(
            OutputPath: "ace_muwani_60fps.mp4",
            InputSizeBytes: 120 * 1024 * 1024,
            OutputSizeBytes: 24 * 1024 * 1024,
            ProfileBadge: "CQ14",
            EncoderBadge: "NVENC",
            Elapsed: TimeSpan.FromSeconds(18),
            UsedDirectShortcut: false,
            DownscaledTo720p: false,
            KeptDuration: TimeSpan.FromSeconds(10.7),
            KeptSegmentCount: 2);

        string line = receipt.FormatReceiptLine();
        Assert.Contains("2 CLIPS (00:10.7)", line);
        Assert.Contains("CQ14 NVENC", line);
    }

    [Fact]
    public async Task ConcatListWriter_WritesBomFreeUtf8WithForwardSlashes()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"muwani_concat_test_{Guid.NewGuid():N}.txt");
        try
        {
            await VideoPipelineEngine.WriteConcatListAsync(
                tempFile,
                new[] { @"C:\Users\Wilson\AppData\Local\Temp\seg_001.mp4", @"C:\Users\Wilson\AppData\Local\Temp\seg_002.mp4" });

            byte[] raw = await File.ReadAllBytesAsync(tempFile);
            // Must NOT start with UTF-8 BOM (EF BB BF) which breaks FFmpeg concat demuxer
            Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF, "chunks.txt must not contain a UTF-8 BOM.");
            Assert.Equal((byte)'f', raw[0]);

            string text = System.Text.Encoding.UTF8.GetString(raw);
            Assert.Contains("file 'C:/Users/Wilson/AppData/Local/Temp/seg_001.mp4'\n", text);
            Assert.Contains("file 'C:/Users/Wilson/AppData/Local/Temp/seg_002.mp4'\n", text);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
