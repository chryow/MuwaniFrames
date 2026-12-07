using System.Diagnostics;

namespace MuwaniFrames.Core.Engine;

public enum FluidityMode
{
    Blend480Fps8x,
    Blend240Fps4x,
    DirectBlend,
    NoInterpolation
}

public enum WeightCurve
{
    Vegas,
    Gaussian,
    Equal
}

public enum QualityPreset
{
    VisuallyLosslessCq14,
    TrueLossless,
    Discord9_5Mb,
    Share25Mb,
    InstantCopy
}

public enum VideoCodec
{
    H264,
    Hevc
}

public enum GpuEncoderKind
{
    Nvenc,
    Amf,
    Qsv,
    Software,
    Ffv1Lossless
}

public readonly record struct TimeRange(TimeSpan Start, TimeSpan End)
{
    public TimeSpan Duration => End > Start ? End - Start : TimeSpan.Zero;
    public double StartSeconds => Start.TotalSeconds;
    public double EndSeconds => End.TotalSeconds;
    public double DurationSeconds => Duration.TotalSeconds;

    public static TimeRange FromSeconds(double startSeconds, double endSeconds) =>
        new(TimeSpan.FromSeconds(Math.Max(0, startSeconds)), TimeSpan.FromSeconds(Math.Max(0, endSeconds)));
}

public sealed record TimelineSegment(double StartSeconds, double EndSeconds, bool IsKept)
{
    public double DurationSeconds => Math.Max(0, EndSeconds - StartSeconds);
    public TimeRange ToTimeRange() => TimeRange.FromSeconds(StartSeconds, EndSeconds);
}

public sealed record VideoProbeInfo(
    string FilePath,
    int Width,
    int Height,
    double FrameRate,
    TimeSpan Duration,
    long FileSizeBytes,
    string VideoCodec,
    bool HasAudio,
    string? AudioCodec,
    int AudioBitrateKbps,
    string PixelFormat)
{
    public bool IsHighFpsSource => FrameRate >= 239.0;

    public string FormatMetadataStrip()
    {
        var sizeMb = FileSizeBytes / (1024.0 * 1024.0);
        return $"{Width}x{Height} · {FrameRate:0.0} FPS · {FormatTimecodeShort(Duration)} · {sizeMb:0.0} MB";
    }

    public static string FormatTimecodeShort(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        int totalMinutes = (int)ts.TotalMinutes;
        return $"{totalMinutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 100:0}";
    }

    public static string FormatTimecodeCenti(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        int totalMinutes = (int)ts.TotalMinutes;
        return $"{totalMinutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}";
    }

    public static string FormatTimecodePrecise(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        int totalMinutes = (int)ts.TotalMinutes;
        return $"{totalMinutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}";
    }
}

public sealed record RenderSettings
{
    public required string InputPath { get; init; }
    public required string OutputPath { get; init; }
    public TimeSpan TrimStart { get; init; } = TimeSpan.Zero;
    public TimeSpan TrimEnd { get; init; } = TimeSpan.Zero;
    public IReadOnlyList<TimeRange>? KeptSegments { get; init; }
    public FluidityMode FluidityMode { get; init; } = FluidityMode.Blend480Fps8x;
    public WeightCurve WeightCurve { get; init; } = WeightCurve.Vegas;
    public double BlurIntensity { get; init; } = 1.0;
    public int OutputFps { get; init; } = 60;
    public QualityPreset QualityPreset { get; init; } = QualityPreset.VisuallyLosslessCq14;
    public VideoCodec Codec { get; init; } = VideoCodec.H264;
    public bool UpscaleTo1440p { get; init; }
    public double ChunkDurationSeconds { get; init; } = 3.0;

    public TimeSpan TrimmedDuration
    {
        get
        {
            if (KeptSegments is { Count: > 0 })
            {
                return TimeSpan.FromSeconds(KeptSegments.Sum(s => s.DurationSeconds));
            }

            return TrimEnd > TrimStart ? TrimEnd - TrimStart : TimeSpan.Zero;
        }
    }

    public IReadOnlyList<TimeRange> GetEffectiveKeptSegments(TimeSpan clipDuration)
    {
        if (KeptSegments is { Count: > 0 })
        {
            var normalized = new List<TimeRange>(KeptSegments.Count);
            foreach (var seg in KeptSegments)
            {
                TimeSpan start = seg.Start < TimeSpan.Zero ? TimeSpan.Zero : seg.Start;
                TimeSpan end = clipDuration > TimeSpan.Zero && seg.End > clipDuration ? clipDuration : seg.End;
                if (end > start)
                {
                    normalized.Add(new TimeRange(start, end));
                }
            }

            if (normalized.Count > 0)
            {
                return normalized;
            }
        }

        TimeSpan singleStart = TrimStart < TimeSpan.Zero ? TimeSpan.Zero : TrimStart;
        TimeSpan singleEnd = TrimEnd <= TimeSpan.Zero || (clipDuration > TimeSpan.Zero && TrimEnd > clipDuration)
            ? clipDuration
            : TrimEnd;

        if (singleEnd <= singleStart)
        {
            throw new ArgumentException("Trim end must be greater than trim start.");
        }

        return new[] { new TimeRange(singleStart, singleEnd) };
    }
}

public sealed record TmixFilterSpec(
    int FrameCount,
    IReadOnlyList<double> Weights,
    string WeightsString,
    string FilterExpression);

public sealed record ChunkSegment(
    int Index,
    int TotalChunks,
    TimeSpan Start,
    TimeSpan Duration,
    int EstimatedSourceFrames,
    TimeSpan? ExtractionDurationOverride = null,
    bool HasTailOverlap = false,
    int ExactOutputFrames = 0,
    int SegmentIndex = 1,
    int TotalSegments = 1,
    int ChunkIndexInSegment = 1,
    int ChunksInSegment = 1,
    int ExtractionFps = 0,
    int ExactExtractionFrames = 0)
{
    public TimeSpan End => Start + Duration;
    public TimeSpan ExtractionDuration => ExtractionDurationOverride ?? Duration;
}

public sealed record ChunkPlan(
    IReadOnlyList<ChunkSegment> Segments,
    TimeSpan TrimStart,
    TimeSpan TrimEnd,
    int RifeMultiplier,
    bool SkipRifeShortcut,
    double EffectiveHighFps,
    int BlendFactor,
    string? ShortcutReason,
    IReadOnlyList<TimeRange>? KeptSegmentsOverride = null,
    int? DecimationFactorOverride = null)
{
    public IReadOnlyList<TimeRange> KeptSegments =>
        KeptSegmentsOverride ?? new[] { new TimeRange(TrimStart, TrimEnd) };

    public int DecimationFactor => DecimationFactorOverride ?? BlendFactor;

    public TimeSpan TotalDuration =>
        TimeSpan.FromSeconds(KeptSegments.Sum(s => s.DurationSeconds));

    public bool RequiresRife => RifeMultiplier > 1 && !SkipRifeShortcut;
    public bool IsMultiSegment => KeptSegments.Count > 1;
}

public sealed record BitratePlan(
    double TargetSizeMb,
    long EffectiveTargetBytes,
    double DurationSeconds,
    int VideoBitrateKbps,
    int MaxRateKbps,
    int BufSizeKbps,
    int AudioBitrateKbps,
    bool ShouldDownscaleTo720p,
    int? TargetHeight,
    int EnforcedFps,
    string Summary);

public sealed record EncoderSelection(
    GpuEncoderKind Kind,
    string FfmpegEncoderName,
    string ContainerExtension,
    string DisplayBadge);

public sealed record ProcessCommandSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null)
{
    public bool UseShellExecute => false;
    public bool CreateNoWindow => true;

    public ProcessStartInfo ToProcessStartInfo(bool redirectOutput = true, bool redirectError = true)
    {
        var psi = new ProcessStartInfo
        {
            FileName = FileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = redirectOutput,
            RedirectStandardError = redirectError,
            RedirectStandardInput = false
        };

        if (!string.IsNullOrWhiteSpace(WorkingDirectory))
        {
            psi.WorkingDirectory = WorkingDirectory;
        }

        foreach (var arg in Arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        return psi;
    }

    public string ToCommandLineString()
    {
        static string Quote(string s) =>
            s.Contains(' ') || s.Contains('"') || s.Contains('\'') || s.Length == 0
                ? $"\"{s.Replace("\"", "\\\"")}\""
                : s;

        return $"{Quote(FileName)} {string.Join(" ", Arguments.Select(Quote))}";
    }
}

public sealed record ToolEnvironmentStatus(
    string ToolsDirectory,
    string? FfmpegPath,
    string? FfprobePath,
    string? RifePath,
    string? RifeModelPath,
    string? RifeModelName,
    EncoderSelection DetectedH264Encoder,
    EncoderSelection DetectedHevcEncoder,
    IReadOnlyList<string> AvailableEncoders)
{
    public bool HasFfmpeg => !string.IsNullOrWhiteSpace(FfmpegPath);
    public bool HasFfprobe => !string.IsNullOrWhiteSpace(FfprobePath);
    public bool HasRife => !string.IsNullOrWhiteSpace(RifePath);
    public bool HasRifeModel => !string.IsNullOrWhiteSpace(RifeModelPath);
    public bool IsRifeV4Model => ToolLocator.IsRifeV4OrNewerModel(RifeModelName ?? RifeModelPath);

    public bool IsFfmpegReady => HasFfmpeg && HasFfprobe;
    public bool IsRifeReady => HasRife && HasRifeModel;
    public bool IsRifeArbitraryFpsReady => IsRifeReady && IsRifeV4Model;

    public string FormatHardwareBadge()
    {
        string encLabel = DetectedH264Encoder.Kind switch
        {
            GpuEncoderKind.Nvenc => "NVENC READY",
            GpuEncoderKind.Amf => "AMF READY",
            GpuEncoderKind.Qsv => "QSV READY",
            _ => IsFfmpegReady ? "CPU X264" : "FFMPEG MISSING"
        };

        string rifeLabel = IsRifeArbitraryFpsReady
            ? "RIFE READY"
            : IsRifeReady
                ? "RIFE LEGACY (2X ONLY)"
                : "RIFE MISSING";
        return $"[ ● {encLabel} · {rifeLabel} ]";
    }
}

public sealed record RenderProgress(
    double Percent,
    string StageLabel,
    int CurrentChunk,
    int TotalChunks,
    TimeSpan? Eta,
    string Detail = "",
    int CurrentSegment = 0,
    int TotalSegments = 0,
    int ChunkInSegment = 0,
    int ChunksInSegment = 0)
{
    public string FormatStatusLine()
    {
        var pct = Math.Clamp((int)Math.Round(Percent), 0, 100);
        string prefix;
        if (TotalSegments > 1 && CurrentSegment > 0)
        {
            string chunkPart = ChunksInSegment > 0 ? $" · CHUNK {ChunkInSegment}/{ChunksInSegment}" : string.Empty;
            prefix = $"SEG {CurrentSegment}/{TotalSegments}{chunkPart} · ";
        }
        else if (TotalChunks > 0)
        {
            prefix = $"CHUNK {CurrentChunk}/{TotalChunks} · ";
        }
        else
        {
            prefix = string.Empty;
        }

        var etaText = Eta.HasValue
            ? $" · ETA {(int)Eta.Value.TotalMinutes:00}:{Eta.Value.Seconds:00}"
            : string.Empty;
        return $"{prefix}{StageLabel} · {pct}%{etaText}";
    }
}

public sealed record RenderReceipt(
    string OutputPath,
    long InputSizeBytes,
    long OutputSizeBytes,
    string ProfileBadge,
    string EncoderBadge,
    TimeSpan Elapsed,
    bool UsedDirectShortcut,
    bool DownscaledTo720p,
    TimeSpan KeptDuration = default,
    int KeptSegmentCount = 1)
{
    public string OutputFileName => Path.GetFileName(OutputPath);

    public string FormatReceiptLine()
    {
        double inMb = InputSizeBytes / (1024.0 * 1024.0);
        double outMb = OutputSizeBytes / (1024.0 * 1024.0);
        string segTag = KeptSegmentCount > 1
            ? $" | {KeptSegmentCount} CLIPS ({VideoProbeInfo.FormatTimecodeShort(KeptDuration)})"
            : KeptDuration > TimeSpan.Zero
                ? $" | {VideoProbeInfo.FormatTimecodeShort(KeptDuration)}"
                : string.Empty;
        return $"{OutputFileName} | {inMb:0.0} MB -> {outMb:0.0} MB{segTag} | {ProfileBadge} {EncoderBadge}";
    }
}
