using MuwaniFrames.Core.Engine;
using Xunit;

namespace MuwaniFrames.Tests;

public sealed class WeightCurveGeneratorTests
{
    [Theory]
    [InlineData(4, 0.5, 2)]
    [InlineData(4, 1.0, 4)]
    [InlineData(4, 1.5, 6)]
    [InlineData(8, 0.5, 4)]
    [InlineData(8, 1.0, 8)]
    [InlineData(8, 1.5, 12)]
    public void Generate_ComputesExpectedFrameWindowFor4xAnd8xAcrossBlurIntensities(
        int factor,
        double blurIntensity,
        int expectedFrames)
    {
        var spec = WeightCurveGenerator.Generate(factor, WeightCurve.Vegas, blurIntensity);

        Assert.Equal(expectedFrames, spec.FrameCount);
        Assert.Equal(expectedFrames, spec.Weights.Count);
        Assert.StartsWith($"tmix=frames={expectedFrames}:weights='", spec.FilterExpression);
        Assert.EndsWith("'", spec.FilterExpression);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void EqualCurve_ProducesUniformFlatWeights(int factor)
    {
        var spec = WeightCurveGenerator.Generate(factor, WeightCurve.Equal, 1.0);

        Assert.Equal(factor, spec.FrameCount);
        Assert.All(spec.Weights, w => Assert.Equal(1.0, w));
        Assert.Equal(string.Join(" ", Enumerable.Repeat("1", factor)), spec.WeightsString);
    }

    [Theory]
    [InlineData(WeightCurve.Vegas, 4, 1.0)]
    [InlineData(WeightCurve.Vegas, 8, 1.0)]
    [InlineData(WeightCurve.Vegas, 8, 1.5)]
    [InlineData(WeightCurve.Gaussian, 4, 1.0)]
    [InlineData(WeightCurve.Gaussian, 8, 1.0)]
    [InlineData(WeightCurve.Gaussian, 8, 0.5)]
    public void VegasAndGaussian_AreSymmetricPeakAtCenterAndStrictlyPositive(
        WeightCurve curve,
        int factor,
        double blurIntensity)
    {
        var spec = WeightCurveGenerator.Generate(factor, curve, blurIntensity);

        Assert.All(spec.Weights, w => Assert.True(w > 0 && w <= 1.0));
        Assert.Contains(1.0, spec.Weights);

        // Verify mirror symmetry
        int n = spec.Weights.Count;
        for (int i = 0; i < n / 2; i++)
        {
            Assert.Equal(spec.Weights[i], spec.Weights[n - 1 - i], precision: 3);
        }

        // Verify monotonically non-decreasing up to center peak
        for (int i = 1; i < n / 2; i++)
        {
            Assert.True(spec.Weights[i] >= spec.Weights[i - 1],
                $"Expected monotonic rise toward center at index {i} for {curve}.");
        }
    }

    [Fact]
    public void VegasGaussianAndEqual_ProduceDistinctWeightProfilesAt8x()
    {
        var vegas = WeightCurveGenerator.Generate(8, WeightCurve.Vegas, 1.0);
        var gaussian = WeightCurveGenerator.Generate(8, WeightCurve.Gaussian, 1.0);
        var equal = WeightCurveGenerator.Generate(8, WeightCurve.Equal, 1.0);

        Assert.NotEqual(vegas.WeightsString, equal.WeightsString);
        Assert.NotEqual(gaussian.WeightsString, equal.WeightsString);
        Assert.NotEqual(vegas.WeightsString, gaussian.WeightsString);

        // Edge weight of Vegas / Gaussian must be strictly below center weight
        Assert.True(vegas.Weights[0] < vegas.Weights[3]);
        Assert.True(gaussian.Weights[0] < gaussian.Weights[3]);
    }
}
