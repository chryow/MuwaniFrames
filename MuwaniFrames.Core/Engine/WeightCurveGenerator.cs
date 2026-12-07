using System.Globalization;

namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Generates FFmpeg tmix weighted frame-blending filter specifications for Vegas, Gaussian, and Equal curves.
/// </summary>
public static class WeightCurveGenerator
{
    public const double MinBlurIntensity = 0.5;
    public const double MaxBlurIntensity = 1.5;
    public const int MinFrameWindow = 2;
    public const int MaxFrameWindow = 24;

    /// <summary>
    /// Computes a weighted tmix filter spec for the given interpolation/blend factor and blur intensity.
    /// </summary>
    /// <param name="blendFactor">Nominal ratio of high-FPS frames per output frame (e.g. 4 for 240->60, 8 for 480->60).</param>
    /// <param name="curve">Weight distribution curve.</param>
    /// <param name="blurIntensity">Blur intensity multiplier in [0.5, 1.5] (default 1.0).</param>
    public static TmixFilterSpec Generate(int blendFactor, WeightCurve curve, double blurIntensity = 1.0)
    {
        if (blendFactor < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(blendFactor), "Blend factor must be at least 2.");
        }

        double clampedIntensity = Math.Clamp(blurIntensity, MinBlurIntensity, MaxBlurIntensity);
        int frameCount = Math.Clamp(
            (int)Math.Round(blendFactor * clampedIntensity, MidpointRounding.AwayFromZero),
            MinFrameWindow,
            MaxFrameWindow);

        var rawWeights = ComputeRawWeights(frameCount, curve, clampedIntensity);

        // Normalize so the peak weight is 1.0 (clean, human-readable, and deterministic for FFmpeg tmix).
        double maxWeight = rawWeights.Max();
        var normalized = rawWeights
            .Select(w => Math.Round(Math.Max(0.01, w / maxWeight), 3, MidpointRounding.AwayFromZero))
            .ToArray();

        string weightsString = string.Join(
            " ",
            normalized.Select(w => w.ToString("0.###", CultureInfo.InvariantCulture)));

        string expression = $"tmix=frames={frameCount}:weights='{weightsString}'";

        return new TmixFilterSpec(frameCount, normalized, weightsString, expression);
    }

    private static double[] ComputeRawWeights(int frameCount, WeightCurve curve, double blurIntensity)
    {
        var weights = new double[frameCount];
        double center = (frameCount - 1) / 2.0;

        switch (curve)
        {
            case WeightCurve.Equal:
                for (int i = 0; i < frameCount; i++)
                {
                    weights[i] = 1.0;
                }
                break;

            case WeightCurve.Gaussian:
                {
                    // Wider sigma with higher blurIntensity produces smoother, longer trails;
                    // lower intensity tightens energy around the center frame.
                    double sigma = Math.Max(0.55, (frameCount / 2.0) * (0.42 + 0.14 * blurIntensity));
                    for (int i = 0; i < frameCount; i++)
                    {
                        double dist = (i - center) / sigma;
                        weights[i] = Math.Exp(-0.5 * dist * dist);
                    }
                    break;
                }

            case WeightCurve.Vegas:
                {
                    // Classic Vegas smart-resample triangular/pyramid falloff:
                    // crisp central core with linear tapering tails (e.g., 4 frames -> 0.5 1 1 0.5;
                    // 8 frames -> 0.25 0.5 0.75 1 1 0.75 0.5 0.25).
                    double halfSpan = (frameCount + 1) / 2.0;
                    for (int i = 0; i < frameCount; i++)
                    {
                        double distFromCenter = Math.Abs(i - center);
                        double tent = Math.Max(0.05, 1.0 - (distFromCenter / halfSpan));
                        // Slight power shaping driven by inverse blur intensity keeps low blur crisp
                        // and high blur fuller toward the shoulders.
                        double exponent = Math.Clamp(1.35 - 0.35 * blurIntensity, 0.75, 1.25);
                        weights[i] = Math.Pow(tent, exponent);
                    }
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(curve), curve, "Unsupported weight curve.");
        }

        return weights;
    }
}
