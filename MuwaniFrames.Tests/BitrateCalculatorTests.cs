using MuwaniFrames.Core.Engine;
using Xunit;

namespace MuwaniFrames.Tests;

public sealed class BitrateCalculatorTests
{
    [Fact]
    public void Discord9_5MbCap_HitsTargetSizeAccuratelyAndKeeps1080pAboveThreshold()
    {
        // 15s clip -> ~9.5 MiB gives > 4.8 Mbps video bitrate -> stays native 1080p!
        var plan = BitrateCalculator.Calculate(
            targetSizeMb: BitrateCalculator.DiscordCapMb,
            trimmedDuration: TimeSpan.FromSeconds(15.0),
            sourceHeight: 1080,
            hasAudio: true);

        Assert.Equal(60, plan.EnforcedFps);
        Assert.False(plan.ShouldDownscaleTo720p);
        Assert.Null(plan.TargetHeight);
        Assert.True(plan.VideoBitrateKbps >= BitrateCalculator.Fluidity720pThresholdKbps);

        // Verify estimated total file size stays strictly under 9.5 MiB with safety margin
        double estimatedBytes = ((plan.VideoBitrateKbps + plan.AudioBitrateKbps) * 1000.0 / 8.0) * 15.0;
        double capBytes = BitrateCalculator.DiscordCapMb * 1024.0 * 1024.0;
        Assert.True(estimatedBytes <= capBytes, $"Estimated {estimatedBytes} bytes exceeded {capBytes} bytes.");
        Assert.True(estimatedBytes >= capBytes * 0.90, "Bitrate underutilized target cap excessively.");
    }

    [Fact]
    public void Discord9_5MbCap_StepsDown1080pTo720pOnlyWhenBitrateDropsBelow2_5Mbps()
    {
        // 35s clip at 9.5 MB -> ~2.0 Mbps video bitrate (< 2.5 Mbps) -> must step down to 720p
        var lowBitratePlan = BitrateCalculator.Calculate(
            targetSizeMb: BitrateCalculator.DiscordCapMb,
            trimmedDuration: TimeSpan.FromSeconds(35.0),
            sourceHeight: 1080,
            hasAudio: true);

        Assert.True(lowBitratePlan.VideoBitrateKbps < BitrateCalculator.Fluidity720pThresholdKbps);
        Assert.True(lowBitratePlan.ShouldDownscaleTo720p);
        Assert.Equal(720, lowBitratePlan.TargetHeight);
        Assert.Equal(60, lowBitratePlan.EnforcedFps);

        // Same duration on a 720p source does not report downscaling
        var native720Plan = BitrateCalculator.Calculate(
            targetSizeMb: BitrateCalculator.DiscordCapMb,
            trimmedDuration: TimeSpan.FromSeconds(35.0),
            sourceHeight: 720,
            hasAudio: true);

        Assert.False(native720Plan.ShouldDownscaleTo720p);
        Assert.Null(native720Plan.TargetHeight);
    }

    [Fact]
    public void Share25MbCap_AccountsForAudioAndEnforces60fpsCfr()
    {
        var plan = BitrateCalculator.Calculate(
            targetSizeMb: BitrateCalculator.ShareCapMb,
            trimmedDuration: TimeSpan.FromSeconds(45.0),
            sourceHeight: 1080,
            hasAudio: true);

        Assert.Equal(192, plan.AudioBitrateKbps);
        Assert.Equal(60, plan.EnforcedFps);
        Assert.False(plan.ShouldDownscaleTo720p);
        Assert.True(plan.VideoBitrateKbps > 4000);
        Assert.True(plan.MaxRateKbps > plan.VideoBitrateKbps);
        Assert.True(plan.BufSizeKbps > plan.VideoBitrateKbps);
    }
}
