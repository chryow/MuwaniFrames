using System.Diagnostics;
using System.Text;

namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Orchestrates probing, fast-seek pipe thumbnail preview, segment-isolated chunked RIFE + tmix
/// frame-blending, 240fps+ direct tmix shortcuts, multi-segment frame-accurate audio stitching,
/// Discord/Share bitrate caps, and instant lossless trimming.
/// </summary>
public sealed class VideoPipelineEngine
{
    private readonly AppLogger _logger;

    public VideoPipelineEngine(AppLogger logger)
    {
        _logger = logger;
    }

    private static readonly string[] BlockedProtocolPrefixes =
    {
        "http:", "https:", "ftp:", "file:", "concat:", "pipe:", "subfile:", "crypto:", "data:", "rtmp:", "rtsp:", "tcp:", "udp:"
    };

    public static string ValidateLocalInputPath(string inputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            throw new ArgumentException("Input file path cannot be empty.", nameof(inputPath));
        }

        string trimmed = inputPath.Trim();
        if (trimmed.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0)
        {
            throw new ArgumentException("Input file path contains invalid control characters.", nameof(inputPath));
        }

        if (trimmed.Contains("://", StringComparison.Ordinal) ||
            BlockedProtocolPrefixes.Any(p => trimmed.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Remote URLs and FFmpeg protocol URIs are not permitted; provide a local file path.", nameof(inputPath));
        }

        string fullPath = Path.GetFullPath(trimmed);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Input clip file does not exist.", fullPath);
        }

        return fullPath;
    }

    public async Task<VideoProbeInfo> ProbeAsync(
        string ffprobePath,
        string inputPath,
        CancellationToken cancellationToken = default)
    {
        string safeInput = ValidateLocalInputPath(inputPath);
        var spec = EncoderCommandBuilder.BuildFfprobeCommand(ffprobePath, safeInput);
        _logger.Info($"Probing clip: {spec.ToCommandLineString()}");

        var res = await ProcessRunner.RunBufferedAsync(spec, cancellationToken).ConfigureAwait(false);
        if (res.ExitCode != 0)
        {
            throw new InvalidOperationException($"ffprobe failed (exit {res.ExitCode}): {res.StdErr.Trim()}");
        }

        long? size = File.Exists(safeInput) ? new FileInfo(safeInput).Length : null;
        return FfprobeParser.Parse(res.StdOut, safeInput, size);
    }

    public async Task<byte[]?> ExtractThumbnailBytesAsync(
        string ffmpegPath,
        string inputPath,
        TimeSpan position,
        CancellationToken cancellationToken = default)
    {
        string safeInput = ValidateLocalInputPath(inputPath);
        var spec = EncoderCommandBuilder.BuildThumbnailPipeCommand(ffmpegPath, safeInput, position);
        var res = await ProcessRunner.RunCaptureBinaryAsync(spec, cancellationToken).ConfigureAwait(false);
        return res.ExitCode == 0 && res.StdOutBytes.Length > 0 ? res.StdOutBytes : null;
    }

    public async Task<string?> ExtractThumbnailAsync(
        string ffmpegPath,
        string inputPath,
        TimeSpan position,
        string outputImagePath,
        CancellationToken cancellationToken = default)
    {
        string safeInput = ValidateLocalInputPath(inputPath);
        var spec = EncoderCommandBuilder.BuildThumbnailSeekCommand(ffmpegPath, safeInput, position, outputImagePath);
        var res = await ProcessRunner.RunBufferedAsync(spec, cancellationToken).ConfigureAwait(false);
        return res.ExitCode == 0 && File.Exists(outputImagePath) ? outputImagePath : null;
    }

    public async Task<RenderReceipt> RenderAsync(
        VideoProbeInfo probe,
        RenderSettings settings,
        ToolEnvironmentStatus env,
        IProgress<RenderProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!env.IsFfmpegReady || string.IsNullOrWhiteSpace(env.FfmpegPath))
        {
            throw new InvalidOperationException("FFmpeg is missing. Place ffmpeg.exe and ffprobe.exe in tools/ or run Auto-Setup.");
        }

        string safeInput = ValidateLocalInputPath(settings.InputPath);
        settings = settings with { InputPath = safeInput };

        var stopwatch = Stopwatch.StartNew();
        var plan = ChunkPlanner.Plan(probe, settings);
        var encoder = EncoderCommandBuilder.SelectEncoder(env.AvailableEncoders, settings.Codec, settings.QualityPreset);
        string outputPath = string.IsNullOrWhiteSpace(settings.OutputPath)
            ? EncoderCommandBuilder.BuildDefaultOutputPath(safeInput, settings, encoder)
            : Path.GetFullPath(settings.OutputPath);

        if (outputPath.Equals(safeInput, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Output path cannot overwrite the original source clip.");
        }

        string? outputDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDir))
        {
            Directory.CreateDirectory(outputDir);
        }

        // Mode 3A: Instant Copy Trim (Single kept segment only — multi-cut requires re-encode for frame accuracy)
        if (settings.QualityPreset == QualityPreset.InstantCopy)
        {
            if (!EncoderCommandBuilder.IsInstantCopyAllowed(plan.KeptSegments))
            {
                throw new InvalidOperationException(
                    "MULTI-CUT REQUIRES RE-ENCODE FOR FRAME ACCURACY. Switch preset from INSTANT COPY to VISUALLY LOSSLESS CQ14.");
            }

            _logger.Info($"Starting Instant Copy trim: {settings.InputPath} -> {outputPath}");
            progress?.Report(new RenderProgress(5, "INSTANT STREAM COPY", 0, 0, null));

            var copySpec = EncoderCommandBuilder.BuildInstantCopyTrimCommand(env.FfmpegPath, settings, outputPath);
            await RunFfmpegWithProgressAsync(
                copySpec,
                plan.TotalDuration,
                "INSTANT COPY",
                chunk: null,
                basePercent: 0,
                spanPercent: 100,
                stopwatch,
                progress,
                cancellationToken).ConfigureAwait(false);

            stopwatch.Stop();
            return BuildReceipt(probe, outputPath, "INSTANT COPY", "STREAM", stopwatch.Elapsed, false, false, plan.TotalDuration, plan.KeptSegments.Count);
        }

        // Compute optional Discord/Share bitrate plan using TotalKeptDuration across all kept segments
        double? capMb = BitrateCalculator.GetTargetSizeMbForPreset(settings.QualityPreset);
        BitratePlan? bitratePlan = capMb.HasValue
            ? BitrateCalculator.Calculate(capMb.Value, plan.TotalDuration, probe.Height, probe.HasAudio, probe.Width)
            : null;

        TmixFilterSpec? tmixSpec = settings.FluidityMode == FluidityMode.NoInterpolation
            ? null
            : WeightCurveGenerator.Generate(plan.BlendFactor, settings.WeightCurve, settings.BlurIntensity);

        string profileBadge = settings.QualityPreset switch
        {
            QualityPreset.VisuallyLosslessCq14 => "CQ14",
            QualityPreset.TrueLossless => "LOSSLESS",
            QualityPreset.Discord9_5Mb => bitratePlan?.ShouldDownscaleTo720p == true ? "9.5MB 720P" : "9.5MB",
            QualityPreset.Share25Mb => "25MB",
            _ => "COPY"
        };

        // Fast single-pass FFmpeg path (single kept segment + NoInterpolation, DirectBlend, or >=240fps shortcut)
        if (!plan.RequiresRife && !plan.IsMultiSegment)
        {
            string stage = plan.SkipRifeShortcut
                ? $"DIRECT TMIX ({probe.FrameRate:0}FPS) -> {encoder.DisplayBadge}"
                : tmixSpec is not null
                    ? $"TMIX -> {encoder.DisplayBadge}"
                    : $"TRIM -> {encoder.DisplayBadge}";

            if (plan.SkipRifeShortcut)
            {
                _logger.Info(plan.ShortcutReason!);
            }

            var directSpec = EncoderCommandBuilder.BuildDirectRenderCommand(
                env.FfmpegPath,
                probe,
                settings,
                tmixSpec,
                encoder,
                bitratePlan,
                outputPath,
                decimationFactor: tmixSpec is not null ? plan.DecimationFactor : null);

            _logger.Info($"Direct render command: {directSpec.ToCommandLineString()}");

            await RunFfmpegWithProgressAsync(
                directSpec,
                plan.TotalDuration,
                stage,
                chunk: plan.Segments[0],
                basePercent: 0,
                spanPercent: 100,
                stopwatch,
                progress,
                cancellationToken).ConfigureAwait(false);

            stopwatch.Stop();
            return BuildReceipt(
                probe,
                outputPath,
                profileBadge,
                encoder.DisplayBadge,
                stopwatch.Elapsed,
                plan.SkipRifeShortcut,
                bitratePlan?.ShouldDownscaleTo720p == true,
                plan.TotalDuration,
                plan.KeptSegments.Count);
        }

        // Multi-segment non-RIFE path (DirectBlend, >=240fps shortcut, or NoInterpolation across N kept clips)
        if (!plan.RequiresRife && plan.IsMultiSegment)
        {
            return await RenderMultiSegmentDirectAsync(
                probe, settings, env, plan, tmixSpec, encoder, bitratePlan, profileBadge, outputPath, stopwatch, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        // Mode 1: Segment-Isolated Chunked RIFE + Weighted tmix Frame Blend -> 60/120fps
        if (!env.IsRifeReady || string.IsNullOrWhiteSpace(env.RifePath) || string.IsNullOrWhiteSpace(env.RifeModelPath))
        {
            throw new InvalidOperationException(
                "rife-ncnn-vulkan.exe or RIFE model folder is missing. Run Auto-Setup or switch to Direct Blend / No Interpolation.");
        }

        if (!env.IsRifeV4Model)
        {
            throw new InvalidOperationException(
                $"Detected RIFE model '{env.RifeModelName ?? "unknown"}' is a legacy 2x-only model and does not support arbitrary -n {plan.RifeMultiplier}x interpolation. Install a rife-v4+ model (e.g. rife-v4.6) into tools/models/.");
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), $"muwaniframes_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var renderedChunkPaths = new List<string>();

        try
        {
            int totalChunks = plan.Segments.Count;
            double perChunkSpan = 94.0 / totalChunks; // Reserve final 6% for concat & audio stitch

            for (int i = 0; i < totalChunks; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var seg = plan.Segments[i];
                double chunkBase = i * perChunkSpan;

                string chunkWorkDir = Path.Combine(tempRoot, $"seg_{seg.SegmentIndex:00}_chunk_{seg.ChunkIndexInSegment:000}");
                string rawFramesDir = Path.Combine(chunkWorkDir, "in");
                string rifeFramesDir = Path.Combine(chunkWorkDir, "out");
                Directory.CreateDirectory(rawFramesDir);
                Directory.CreateDirectory(rifeFramesDir);

                string chunkVideoPath = Path.Combine(tempRoot, $"seg_{seg.Index:000}{encoder.ContainerExtension}");

                try
                {
                    // Step A: Extract source PNG frames for this chunk (+1 overlap only on internal chunks of a segment)
                    progress?.Report(MakeChunkProgress(
                        chunkBase,
                        $"EXTRACTING -> RIFE {plan.RifeMultiplier}X",
                        seg,
                        ProgressParser.EstimateEta(chunkBase / 100.0, stopwatch.Elapsed)));

                    var extractSpec = EncoderCommandBuilder.BuildExtractChunkFramesCommand(
                        env.FfmpegPath, settings.InputPath, seg, rawFramesDir);

                    var extractRes = await ProcessRunner.RunBufferedAsync(extractSpec, cancellationToken).ConfigureAwait(false);
                    if (extractRes.ExitCode != 0)
                    {
                        throw new InvalidOperationException($"Frame extraction failed on chunk {seg.Index}: {extractRes.StdErr.Trim()}");
                    }

                    int actualExtracted = Directory.EnumerateFiles(rawFramesDir, "*.png").Count();
                    if (actualExtracted < 2)
                    {
                        throw new InvalidOperationException($"Chunk {seg.Index} produced fewer than 2 frames ({actualExtracted}).");
                    }

                    int targetInterpolatedFrames = ComputeExactRifeFrameCount(actualExtracted, plan.RifeMultiplier);

                    // Step B: Run rife-ncnn-vulkan on chunk (60% of chunk slice)
                    double rifeStartPct = chunkBase + perChunkSpan * 0.12;
                    double rifeSpanPct = perChunkSpan * 0.60;

                    var rifeSpec = EncoderCommandBuilder.BuildRifeChunkCommand(
                        env.RifePath,
                        env.RifeModelPath,
                        rawFramesDir,
                        rifeFramesDir,
                        targetInterpolatedFrames);

                    _logger.Info($"Seg {seg.SegmentIndex}/{seg.TotalSegments} Chunk {seg.ChunkIndexInSegment}/{seg.ChunksInSegment} RIFE: {rifeSpec.ToCommandLineString()}");

                    await RunRifeWithDirectoryPollingAsync(
                        rifeSpec,
                        rifeFramesDir,
                        targetInterpolatedFrames,
                        seg,
                        plan.RifeMultiplier,
                        encoder.DisplayBadge,
                        rifeStartPct,
                        rifeSpanPct,
                        stopwatch,
                        progress,
                        cancellationToken).ConfigureAwait(false);

                    // Wipe source PNGs immediately before FFmpeg encode to keep SSD usage low
                    TryDeleteDirectory(rawFramesDir);

                    // Step C: Blend via FFmpeg tmix + explicit frame decimation and encode video-only chunk capped to ExactOutputFrames
                    double baseFps = seg.ExtractionFps > 0
                        ? seg.ExtractionFps
                        : (probe.FrameRate > 1.0 ? probe.FrameRate : 60.0);
                    double interpolatedFps = baseFps * plan.RifeMultiplier;

                    var encodeSpec = EncoderCommandBuilder.BuildEncodeRifeChunkCommand(
                        env.FfmpegPath,
                        rifeFramesDir,
                        interpolatedFps,
                        tmixSpec!,
                        settings,
                        encoder,
                        bitratePlan,
                        probe.Height,
                        chunkVideoPath,
                        decimationFactor: plan.DecimationFactor,
                        exactOutputFrames: seg.ExactOutputFrames,
                        sourceWidth: probe.Width);

                    _logger.Info($"Seg {seg.SegmentIndex}/{seg.TotalSegments} Chunk {seg.ChunkIndexInSegment}/{seg.ChunksInSegment} Encode: {encodeSpec.ToCommandLineString()}");

                    await RunFfmpegWithProgressAsync(
                        encodeSpec,
                        seg.Duration,
                        $"RIFE {plan.RifeMultiplier}X -> TMIX -> {encoder.DisplayBadge}",
                        seg,
                        chunkBase + perChunkSpan * 0.72,
                        perChunkSpan * 0.28,
                        stopwatch,
                        progress,
                        cancellationToken).ConfigureAwait(false);

                    renderedChunkPaths.Add(chunkVideoPath);
                }
                finally
                {
                    // Immediately delete chunk scratch PNG folders to cap SSD usage under ~1-2 GB
                    TryDeleteDirectory(chunkWorkDir);
                }
            }

            // Step D: Concatenate chunks & stitch synced audio (single-segment or multi-segment -filter_complex)
            await ConcatAndMuxFinalAsync(
                tempRoot, renderedChunkPaths, probe, settings, env.FfmpegPath, plan, encoder, bitratePlan, outputPath, stopwatch, progress, cancellationToken)
                .ConfigureAwait(false);

            stopwatch.Stop();
            return BuildReceipt(
                probe,
                outputPath,
                profileBadge,
                encoder.DisplayBadge,
                stopwatch.Elapsed,
                usedDirectShortcut: false,
                downscaledTo720p: bitratePlan?.ShouldDownscaleTo720p == true,
                keptDuration: plan.TotalDuration,
                keptSegmentCount: plan.KeptSegments.Count);
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    private async Task<RenderReceipt> RenderMultiSegmentDirectAsync(
        VideoProbeInfo probe,
        RenderSettings settings,
        ToolEnvironmentStatus env,
        ChunkPlan plan,
        TmixFilterSpec? tmixSpec,
        EncoderSelection encoder,
        BitratePlan? bitratePlan,
        string profileBadge,
        string outputPath,
        Stopwatch stopwatch,
        IProgress<RenderProgress>? progress,
        CancellationToken cancellationToken)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"muwaniframes_multi_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var renderedSegmentPaths = new List<string>();

        string stage = plan.SkipRifeShortcut
            ? $"DIRECT TMIX ({probe.FrameRate:0}FPS) -> {encoder.DisplayBadge}"
            : tmixSpec is not null
                ? $"TMIX -> {encoder.DisplayBadge}"
                : $"TRIM -> {encoder.DisplayBadge}";

        try
        {
            int total = plan.Segments.Count;
            double perSegSpan = 92.0 / total;

            for (int i = 0; i < total; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var seg = plan.Segments[i];
                string segPath = Path.Combine(tempRoot, $"seg_{seg.Index:000}{encoder.ContainerExtension}");

                var segSpec = EncoderCommandBuilder.BuildDirectVideoOnlySegmentCommand(
                    env.FfmpegPath!,
                    probe,
                    seg,
                    settings,
                    tmixSpec,
                    encoder,
                    bitratePlan,
                    segPath,
                    decimationFactor: tmixSpec is not null ? plan.DecimationFactor : null);

                _logger.Info($"Multi-segment direct render [{seg.SegmentIndex}/{seg.TotalSegments}]: {segSpec.ToCommandLineString()}");

                await RunFfmpegWithProgressAsync(
                    segSpec,
                    seg.Duration,
                    stage,
                    seg,
                    basePercent: i * perSegSpan,
                    spanPercent: perSegSpan,
                    stopwatch,
                    progress,
                    cancellationToken).ConfigureAwait(false);

                renderedSegmentPaths.Add(segPath);
            }

            await ConcatAndMuxFinalAsync(
                tempRoot, renderedSegmentPaths, probe, settings, env.FfmpegPath!, plan, encoder, bitratePlan, outputPath, stopwatch, progress, cancellationToken)
                .ConfigureAwait(false);

            stopwatch.Stop();
            return BuildReceipt(
                probe,
                outputPath,
                profileBadge,
                encoder.DisplayBadge,
                stopwatch.Elapsed,
                usedDirectShortcut: plan.SkipRifeShortcut,
                downscaledTo720p: bitratePlan?.ShouldDownscaleTo720p == true,
                keptDuration: plan.TotalDuration,
                keptSegmentCount: plan.KeptSegments.Count);
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    private async Task ConcatAndMuxFinalAsync(
        string tempRoot,
        List<string> renderedChunkPaths,
        VideoProbeInfo probe,
        RenderSettings settings,
        string ffmpegPath,
        ChunkPlan plan,
        EncoderSelection encoder,
        BitratePlan? bitratePlan,
        string outputPath,
        Stopwatch stopwatch,
        IProgress<RenderProgress>? progress,
        CancellationToken cancellationToken)
    {
        var lastChunk = plan.Segments[^1];
        progress?.Report(MakeChunkProgress(
            95,
            plan.IsMultiSegment ? "STITCHING MULTI-CUT AUDIO & FINALIZING" : "MUXING AUDIO & FINALIZING",
            lastChunk,
            ProgressParser.EstimateEta(0.95, stopwatch.Elapsed)));

        string concatListPath = Path.Combine(tempRoot, "chunks.txt");
        await WriteConcatListAsync(concatListPath, renderedChunkPaths, cancellationToken).ConfigureAwait(false);

        var muxSpec = EncoderCommandBuilder.BuildConcatAndMuxCommand(
            ffmpegPath,
            concatListPath,
            settings.InputPath,
            probe,
            settings,
            encoder,
            bitratePlan,
            outputPath,
            plan.KeptSegments);

        _logger.Info($"Final concat & audio stitch command: {muxSpec.ToCommandLineString()}");
        var muxRes = await ProcessRunner.RunBufferedAsync(muxSpec, cancellationToken).ConfigureAwait(false);
        if (muxRes.ExitCode != 0)
        {
            throw new InvalidOperationException($"Final concat/mux failed: {muxRes.StdErr.Trim()}");
        }

        progress?.Report(MakeChunkProgress(100, "COMPLETE", lastChunk, TimeSpan.Zero));
    }

    public static int ComputeExactRifeFrameCount(int extractedFrames, int rifeMultiplier)
    {
        int k = Math.Max(2, extractedFrames);
        int m = Math.Max(1, rifeMultiplier);
        return (k - 1) * m + 1;
    }

    public static async Task WriteConcatListAsync(
        string concatListPath,
        IEnumerable<string> chunkPaths,
        CancellationToken cancellationToken = default)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var lines = chunkPaths.Select(p => $"file '{p.Replace('\\', '/').Replace("'", "'\\''")}'");
        string content = string.Join("\n", lines) + "\n";
        await File.WriteAllTextAsync(concatListPath, content, utf8NoBom, cancellationToken).ConfigureAwait(false);
    }

    private static RenderProgress MakeChunkProgress(double percent, string stageLabel, ChunkSegment? chunk, TimeSpan? eta) =>
        chunk is null
            ? new RenderProgress(percent, stageLabel, 0, 0, eta)
            : new RenderProgress(
                percent,
                stageLabel,
                chunk.Index,
                chunk.TotalChunks,
                eta,
                CurrentSegment: chunk.SegmentIndex,
                TotalSegments: chunk.TotalSegments,
                ChunkInSegment: chunk.ChunkIndexInSegment,
                ChunksInSegment: chunk.ChunksInSegment);

    private async Task RunRifeWithDirectoryPollingAsync(
        ProcessCommandSpec rifeSpec,
        string outputFramesDir,
        int targetFrameCount,
        ChunkSegment chunk,
        int multiplier,
        string encoderBadge,
        double basePercent,
        double spanPercent,
        Stopwatch stopwatch,
        IProgress<RenderProgress>? progress,
        CancellationToken ct)
    {
        var stderr = new StringBuilder();
        using var pollCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        Task pollTask = Task.Run(async () =>
        {
            while (!pollCts.Token.IsCancellationRequested)
            {
                try
                {
                    int produced = Directory.Exists(outputFramesDir)
                        ? Directory.EnumerateFiles(outputFramesDir, "*.png").Count()
                        : 0;
                    double frac = Math.Clamp(produced / (double)Math.Max(1, targetFrameCount), 0.0, 1.0);
                    double totalPct = basePercent + frac * spanPercent;
                    progress?.Report(MakeChunkProgress(
                        totalPct,
                        $"RIFE {multiplier}X -> TMIX -> {encoderBadge}",
                        chunk,
                        ProgressParser.EstimateEta(totalPct / 100.0, stopwatch.Elapsed)));

                    await Task.Delay(250, pollCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Ignore transient directory enumeration glitches
                }
            }
        }, pollCts.Token);

        int exitCode;
        try
        {
            exitCode = await ProcessRunner.RunStreamingAsync(
                rifeSpec,
                onStdErr: line => stderr.AppendLine(line),
                cancellationToken: ct).ConfigureAwait(false);
        }
        finally
        {
            pollCts.Cancel();
            try { await pollTask.ConfigureAwait(false); } catch { /* ignore */ }
        }

        if (exitCode != 0)
        {
            throw new InvalidOperationException($"rife-ncnn-vulkan exited with code {exitCode}: {stderr.ToString().Trim()}");
        }
    }

    private async Task RunFfmpegWithProgressAsync(
        ProcessCommandSpec spec,
        TimeSpan expectedDuration,
        string stageLabel,
        ChunkSegment? chunk,
        double basePercent,
        double spanPercent,
        Stopwatch stopwatch,
        IProgress<RenderProgress>? progress,
        CancellationToken ct)
    {
        var stderr = new StringBuilder();
        double expectedSec = Math.Max(0.1, expectedDuration.TotalSeconds);

        void HandleLine(string line)
        {
            var outTime = ProgressParser.TryParseFfmpegProgressLine(line);
            if (outTime.HasValue)
            {
                double frac = Math.Clamp(outTime.Value.TotalSeconds / expectedSec, 0.0, 1.0);
                double totalPct = basePercent + frac * spanPercent;
                progress?.Report(MakeChunkProgress(
                    totalPct,
                    stageLabel,
                    chunk,
                    ProgressParser.EstimateEta(totalPct / 100.0, stopwatch.Elapsed)));
            }
        }

        int exitCode = await ProcessRunner.RunStreamingAsync(
            spec,
            onStdOut: HandleLine,
            onStdErr: line =>
            {
                stderr.AppendLine(line);
                HandleLine(line);
            },
            cancellationToken: ct).ConfigureAwait(false);

        if (exitCode != 0)
        {
            throw new InvalidOperationException($"FFmpeg failed (exit {exitCode}): {stderr.ToString().Trim()}");
        }
    }

    private static RenderReceipt BuildReceipt(
        VideoProbeInfo probe,
        string outputPath,
        string profileBadge,
        string encoderBadge,
        TimeSpan elapsed,
        bool usedDirectShortcut,
        bool downscaledTo720p,
        TimeSpan keptDuration,
        int keptSegmentCount)
    {
        long outputSize = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
        return new RenderReceipt(
            OutputPath: outputPath,
            InputSizeBytes: probe.FileSizeBytes,
            OutputSizeBytes: outputSize,
            ProfileBadge: profileBadge,
            EncoderBadge: encoderBadge,
            Elapsed: elapsed,
            UsedDirectShortcut: usedDirectShortcut,
            DownscaledTo720p: downscaledTo720p,
            KeptDuration: keptDuration,
            KeptSegmentCount: keptSegmentCount);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
