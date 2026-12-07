using MuwaniFrames.Core.Engine;
using Xunit;

namespace MuwaniFrames.Tests;

public sealed class ChunkPlannerTests
{
    private static VideoProbeInfo MakeProbe(double fps, double durationSec = 25.0) => new(
        FilePath: "valorant_ace.mp4",
        Width: 1920,
        Height: 1080,
        FrameRate: fps,
        Duration: TimeSpan.FromSeconds(durationSec),
        FileSizeBytes: 42_000_000,
        VideoCodec: "h264",
        HasAudio: true,
        AudioCodec: "aac",
        AudioBitrateKbps: 192,
        PixelFormat: "yuv420p");

    [Fact]
    public void Plan_Splits15Point5SecondTrimIntoValidNonOverlapping3SecondChunks()
    {
        var probe = MakeProbe(fps: 60.0, durationSec: 25.0);
        var settings = new RenderSettings
        {
            InputPath = probe.FilePath,
            OutputPath = "out.mp4",
            TrimStart = TimeSpan.FromSeconds(2.0),
            TrimEnd = TimeSpan.FromSeconds(17.5), // Exact 15.5s trimmed clip
            FluidityMode = FluidityMode.Blend480Fps8x,
            OutputFps = 60,
            ChunkDurationSeconds = 3.0
        };

        var plan = ChunkPlanner.Plan(probe, settings);

        Assert.False(plan.SkipRifeShortcut);
        Assert.True(plan.RequiresRife);
        Assert.Equal(8, plan.RifeMultiplier);
        Assert.Equal(8, plan.BlendFactor);
        Assert.Equal(6, plan.Segments.Count); // 3 + 3 + 3 + 3 + 3 + 0.5 = 15.5s

        // Verify exact continuity, zero gaps, zero overlaps, bounded duration
        Assert.Equal(TimeSpan.FromSeconds(2.0), plan.Segments[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(17.5), plan.Segments[^1].End);

        double totalSec = 0;
        int totalOutputFrames = 0;
        double oneSourceFrameSec = 1.0 / probe.FrameRate;
        for (int i = 0; i < plan.Segments.Count; i++)
        {
            var seg = plan.Segments[i];
            bool isFinal = i == plan.Segments.Count - 1;
            Assert.Equal(i + 1, seg.Index);
            Assert.Equal(plan.Segments.Count, seg.TotalChunks);
            Assert.True(seg.Duration.TotalSeconds > 0 && seg.Duration.TotalSeconds <= 3.001);
            totalSec += seg.Duration.TotalSeconds;
            totalOutputFrames += seg.ExactOutputFrames;

            if (!isFinal)
            {
                Assert.True(seg.HasTailOverlap);
                Assert.Equal(
                    seg.Duration.TotalSeconds + oneSourceFrameSec,
                    seg.ExtractionDuration.TotalSeconds,
                    precision: 5);
                Assert.Equal(180, seg.ExactOutputFrames); // 3.0s * 60fps
            }
            else
            {
                Assert.False(seg.HasTailOverlap);
                Assert.Equal(seg.Duration, seg.ExtractionDuration);
                Assert.Equal(30, seg.ExactOutputFrames); // 0.5s * 60fps
            }

            if (i > 0)
            {
                Assert.Equal(plan.Segments[i - 1].End, seg.Start);
            }
        }

        Assert.Equal(15.5, totalSec, precision: 4);
        Assert.Equal(930, totalOutputFrames); // 15.5s * 60fps = exact 930 frames
    }

    [Theory]
    [InlineData(240.0, 60, 4)]
    [InlineData(300.0, 60, 5)]
    [InlineData(480.0, 60, 8)]
    [InlineData(480.0, 120, 4)]
    public void Plan_AutomaticallySkipsRifeWhenSourceFpsIs240OrHigher(
        double sourceFps,
        int outputFps,
        int expectedDirectBlendFactor)
    {
        var probe = MakeProbe(fps: sourceFps, durationSec: 18.0);
        var settings = new RenderSettings
        {
            InputPath = probe.FilePath,
            OutputPath = "out.mp4",
            TrimStart = TimeSpan.Zero,
            TrimEnd = TimeSpan.FromSeconds(15.5),
            FluidityMode = FluidityMode.Blend480Fps8x,
            OutputFps = outputFps
        };

        var plan = ChunkPlanner.Plan(probe, settings);

        Assert.True(plan.SkipRifeShortcut);
        Assert.False(plan.RequiresRife);
        Assert.Equal(1, plan.RifeMultiplier);
        Assert.Equal(expectedDirectBlendFactor, plan.BlendFactor);
        Assert.Single(plan.Segments); // Direct single-pass FFmpeg tmix needs no PNG chunking
        Assert.NotNull(plan.ShortcutReason);
    }
}
