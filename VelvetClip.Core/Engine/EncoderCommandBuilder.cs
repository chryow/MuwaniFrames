using System.Globalization;

namespace VelvetClip.Core.Engine;

/// <summary>
/// Pure command builder and hardware encoder fallback selector for FFmpeg, FFprobe, and RIFE.
/// Every generated ProcessCommandSpec enforces UseShellExecute = false and CreateNoWindow = true.
/// </summary>
public static class EncoderCommandBuilder
{
    public static EncoderSelection SelectEncoder(
        IEnumerable<string> availableEncoders,
        VideoCodec codec,
        QualityPreset preset)
    {
        var set = new HashSet<string>(availableEncoders ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        string nvenc = codec == VideoCodec.Hevc ? "hevc_nvenc" : "h264_nvenc";
        string amf = codec == VideoCodec.Hevc ? "hevc_amf" : "h264_amf";
        string qsv = codec == VideoCodec.Hevc ? "hevc_qsv" : "h264_qsv";
        string sw = codec == VideoCodec.Hevc ? "libx265" : "libx264";

        if (preset == QualityPreset.TrueLossless)
        {
            if (set.Contains(nvenc))
            {
                return new EncoderSelection(GpuEncoderKind.Nvenc, nvenc, ".mp4", "NVENC");
            }

            return new EncoderSelection(GpuEncoderKind.Ffv1Lossless, "ffv1", ".mkv", "FFV1");
        }

        if (set.Contains(nvenc))
        {
            return new EncoderSelection(GpuEncoderKind.Nvenc, nvenc, ".mp4", "NVENC");
        }

        if (set.Contains(amf))
        {
            return new EncoderSelection(GpuEncoderKind.Amf, amf, ".mp4", "AMF");
        }

        if (set.Contains(qsv))
        {
            return new EncoderSelection(GpuEncoderKind.Qsv, qsv, ".mp4", "QSV");
        }

        return new EncoderSelection(
            GpuEncoderKind.Software,
            sw,
            ".mp4",
            codec == VideoCodec.Hevc ? "X265" : "X264");
    }

    public static ProcessCommandSpec BuildFfprobeCommand(string ffprobePath, string inputPath)
    {
        return new ProcessCommandSpec(
            ffprobePath,
            new[]
            {
                "-v", "quiet",
                "-print_format", "json",
                "-show_format",
                "-show_streams",
                inputPath
            });
    }

    public static ProcessCommandSpec BuildListEncodersCommand(string ffmpegPath)
    {
        return new ProcessCommandSpec(
            ffmpegPath,
            new[] { "-hide_banner", "-encoders" });
    }

    /// <summary>
    /// Extracts a single JPEG/PNG thumbnail frame via fast keyframe seek for live timeline scrubbing.
    /// </summary>
    public static ProcessCommandSpec BuildThumbnailSeekCommand(
        string ffmpegPath,
        string inputPath,
        TimeSpan position,
        string outputImagePath,
        int maxWidth = 420)
    {
        string ts = FormatSeconds(Math.Max(0, position.TotalSeconds));
        return new ProcessCommandSpec(
            ffmpegPath,
            new[]
            {
                "-hide_banner",
                "-loglevel", "error",
                "-y",
                "-ss", ts,
                "-i", inputPath,
                "-frames:v", "1",
                "-vf", $"scale='min({maxWidth},iw)':-2:flags=fast_bilinear",
                "-q:v", "4",
                outputImagePath
            });
    }

    /// <summary>
    /// Extracts source frames for a single 3-second chunk into PNG files for RIFE interpolation.
    /// </summary>
    public static ProcessCommandSpec BuildExtractChunkFramesCommand(
        string ffmpegPath,
        string inputPath,
        ChunkSegment segment,
        string framesDir)
    {
        string outPattern = Path.Combine(framesDir, "%08d.png");
        return new ProcessCommandSpec(
            ffmpegPath,
            new[]
            {
                "-hide_banner",
                "-loglevel", "error",
                "-y",
                "-ss", FormatSeconds(segment.Start.TotalSeconds),
                "-t", FormatSeconds(segment.Duration.TotalSeconds),
                "-i", inputPath,
                "-vsync", "0",
                "-compression_level", "1",
                outPattern
            });
    }

    /// <summary>
    /// Runs portable Vulkan RIFE frame interpolation (rife-v4.6+ arbitrary frame count) on extracted chunk PNGs.
    /// </summary>
    public static ProcessCommandSpec BuildRifeChunkCommand(
        string rifePath,
        string modelPath,
        string inputFramesDir,
        string outputFramesDir,
        int targetOutputFrameCount)
    {
        int clampedFrames = Math.Max(2, targetOutputFrameCount);
        return new ProcessCommandSpec(
            rifePath,
            new[]
            {
                "-i", inputFramesDir,
                "-o", outputFramesDir,
                "-m", modelPath,
                "-n", clampedFrames.ToString(CultureInfo.InvariantCulture),
                "-f", "%08d.png"
            });
    }

    /// <summary>
    /// Encodes interpolated RIFE PNG frames through weighted FFmpeg tmix frame-blending into a video chunk.
    /// </summary>
    public static ProcessCommandSpec BuildEncodeRifeChunkCommand(
        string ffmpegPath,
        string interpolatedFramesDir,
        double interpolatedFps,
        TmixFilterSpec tmixSpec,
        RenderSettings settings,
        EncoderSelection encoder,
        BitratePlan? bitratePlan,
        int sourceHeight,
        string outputChunkPath)
    {
        int effectiveOutputFps = bitratePlan?.EnforcedFps ?? settings.OutputFps;
        string inputPattern = Path.Combine(interpolatedFramesDir, "%08d.png");
        string vf = BuildVideoFilterChain(tmixSpec, effectiveOutputFps, settings, bitratePlan, sourceHeight);

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-progress", "pipe:1",
            "-nostats",
            "-y",
            "-framerate", FormatFps(interpolatedFps),
            "-i", inputPattern,
            "-an",
            "-vf", vf,
            "-fps_mode", "cfr",
            "-r", effectiveOutputFps.ToString(CultureInfo.InvariantCulture)
        };

        AppendVideoEncoderArgs(args, encoder, settings.QualityPreset, bitratePlan, includeFaststart: false);

        if (encoder.ContainerExtension.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-video_track_timescale");
            args.Add("90000");
        }

        args.Add(outputChunkPath);
        return new ProcessCommandSpec(ffmpegPath, args);
    }

    /// <summary>
    /// Concatenates rendered video chunks cleanly via FFmpeg concat demuxer and muxes trimmed original audio.
    /// </summary>
    public static ProcessCommandSpec BuildConcatAndMuxCommand(
        string ffmpegPath,
        string concatListPath,
        string originalInputPath,
        VideoProbeInfo probe,
        RenderSettings settings,
        EncoderSelection encoder,
        BitratePlan? bitratePlan,
        string finalOutputPath)
    {
        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-y",
            "-f", "concat",
            "-safe", "0",
            "-i", concatListPath
        };

        if (probe.HasAudio)
        {
            args.Add("-ss");
            args.Add(FormatSeconds(settings.TrimStart.TotalSeconds));
            args.Add("-t");
            args.Add(FormatSeconds(settings.TrimmedDuration.TotalSeconds));
            args.Add("-i");
            args.Add(originalInputPath);
            args.Add("-map");
            args.Add("0:v:0");
            args.Add("-map");
            args.Add("1:a:0?");
        }
        else
        {
            args.Add("-map");
            args.Add("0:v:0");
        }

        args.Add("-c:v");
        args.Add("copy");

        if (probe.HasAudio)
        {
            AppendAudioArgs(args, probe, encoder.ContainerExtension, bitratePlan);
            args.Add("-shortest");
        }
        else
        {
            args.Add("-an");
        }

        if (encoder.ContainerExtension.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-movflags");
            args.Add("+faststart");
        }

        args.Add(finalOutputPath);
        return new ProcessCommandSpec(ffmpegPath, args);
    }

    /// <summary>
    /// Builds a direct single-pass FFmpeg command for:
    /// - 240fps+ high-FPS shortcut / Direct Blend mode (tmix directly on trimmed source)
    /// - Frame-accurate Visually Lossless / True Lossless / Discord Cap trim without RIFE
    /// </summary>
    public static ProcessCommandSpec BuildDirectRenderCommand(
        string ffmpegPath,
        VideoProbeInfo probe,
        RenderSettings settings,
        TmixFilterSpec? tmixSpec,
        EncoderSelection encoder,
        BitratePlan? bitratePlan,
        string outputPath)
    {
        int effectiveOutputFps = bitratePlan?.EnforcedFps ?? settings.OutputFps;
        string? vf = BuildVideoFilterChainOrNull(tmixSpec, effectiveOutputFps, settings, bitratePlan, probe.Height);

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-progress", "pipe:1",
            "-nostats",
            "-y",
            "-ss", FormatSeconds(settings.TrimStart.TotalSeconds),
            "-t", FormatSeconds(settings.TrimmedDuration.TotalSeconds),
            "-i", settings.InputPath,
            "-map", "0:v:0"
        };

        if (probe.HasAudio)
        {
            args.Add("-map");
            args.Add("0:a:0?");
        }

        if (!string.IsNullOrEmpty(vf))
        {
            args.Add("-vf");
            args.Add(vf);
        }

        // Enforce CFR whenever blending or using Discord/Share cap profiles.
        if (tmixSpec is not null || bitratePlan is not null)
        {
            args.Add("-fps_mode");
            args.Add("cfr");
            args.Add("-r");
            args.Add(effectiveOutputFps.ToString(CultureInfo.InvariantCulture));
        }

        bool isMp4 = encoder.ContainerExtension.Equals(".mp4", StringComparison.OrdinalIgnoreCase);
        AppendVideoEncoderArgs(args, encoder, settings.QualityPreset, bitratePlan, includeFaststart: isMp4);

        if (probe.HasAudio)
        {
            AppendAudioArgs(args, probe, encoder.ContainerExtension, bitratePlan);
        }
        else
        {
            args.Add("-an");
        }

        args.Add(outputPath);
        return new ProcessCommandSpec(ffmpegPath, args);
    }

    /// <summary>
    /// Builds an instant zero-reencode stream-copy trim command (-c copy).
    /// </summary>
    public static ProcessCommandSpec BuildInstantCopyTrimCommand(
        string ffmpegPath,
        RenderSettings settings,
        string outputPath)
    {
        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-progress", "pipe:1",
            "-nostats",
            "-y",
            "-ss", FormatSeconds(settings.TrimStart.TotalSeconds),
            "-to", FormatSeconds(settings.TrimEnd.TotalSeconds),
            "-i", settings.InputPath,
            "-map", "0:v:0",
            "-map", "0:a?",
            "-c", "copy",
            "-avoid_negative_ts", "make_zero"
        };

        string ext = Path.GetExtension(outputPath);
        if (ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || ext.Equals(".mov", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-movflags");
            args.Add("+faststart");
        }

        args.Add(outputPath);
        return new ProcessCommandSpec(ffmpegPath, args);
    }

    public static string BuildVideoFilterChain(
        TmixFilterSpec tmixSpec,
        int outputFps,
        RenderSettings settings,
        BitratePlan? bitratePlan,
        int sourceHeight)
    {
        return BuildVideoFilterChainOrNull(tmixSpec, outputFps, settings, bitratePlan, sourceHeight)
               ?? $"fps={outputFps}";
    }

    public static string? BuildVideoFilterChainOrNull(
        TmixFilterSpec? tmixSpec,
        int outputFps,
        RenderSettings settings,
        BitratePlan? bitratePlan,
        int sourceHeight)
    {
        var filters = new List<string>();

        if (tmixSpec is not null)
        {
            filters.Add(tmixSpec.FilterExpression);
            filters.Add($"fps={outputFps}");
        }
        else if (bitratePlan is not null)
        {
            filters.Add($"fps={outputFps}");
        }

        // Apply scaling AFTER fps decimation so scaling only processes 60fps instead of 480fps.
        if (bitratePlan?.ShouldDownscaleTo720p == true)
        {
            filters.Add("scale=-2:720:flags=lanczos");
        }
        else if (settings.UpscaleTo1440p && sourceHeight < 1440 && bitratePlan is null)
        {
            filters.Add("scale=-2:1440:flags=lanczos");
        }

        return filters.Count > 0 ? string.Join(",", filters) : null;
    }

    public static void AppendVideoEncoderArgs(
        List<string> args,
        EncoderSelection encoder,
        QualityPreset preset,
        BitratePlan? bitratePlan,
        bool includeFaststart)
    {
        args.Add("-c:v");
        args.Add(encoder.FfmpegEncoderName);

        if (preset == QualityPreset.TrueLossless)
        {
            if (encoder.Kind == GpuEncoderKind.Nvenc)
            {
                args.AddRange(new[]
                {
                    "-preset", "p7",
                    "-tune", "lossless",
                    "-rc", "constqp",
                    "-qp", "0",
                    "-pix_fmt", "yuv444p"
                });
                if (includeFaststart)
                {
                    args.AddRange(new[] { "-movflags", "+faststart" });
                }
            }
            else
            {
                // True lossless software fallback (FFV1 in MKV)
                args.AddRange(new[]
                {
                    "-level", "3",
                    "-g", "1",
                    "-slicecrc", "1",
                    "-pix_fmt", "yuv420p"
                });
            }

            return;
        }

        if (bitratePlan is not null)
        {
            switch (encoder.Kind)
            {
                case GpuEncoderKind.Nvenc:
                    args.AddRange(new[]
                    {
                        "-preset", "p7",
                        "-tune", "hq",
                        "-rc", "vbr",
                        "-b:v", $"{bitratePlan.VideoBitrateKbps}k",
                        "-maxrate", $"{bitratePlan.MaxRateKbps}k",
                        "-bufsize", $"{bitratePlan.BufSizeKbps}k",
                        "-pix_fmt", "yuv420p"
                    });
                    break;

                case GpuEncoderKind.Amf:
                    args.AddRange(new[]
                    {
                        "-quality", "quality",
                        "-rc", "vbr_peak",
                        "-b:v", $"{bitratePlan.VideoBitrateKbps}k",
                        "-maxrate", $"{bitratePlan.MaxRateKbps}k",
                        "-bufsize", $"{bitratePlan.BufSizeKbps}k",
                        "-pix_fmt", "yuv420p"
                    });
                    break;

                case GpuEncoderKind.Qsv:
                    args.AddRange(new[]
                    {
                        "-preset", "slower",
                        "-b:v", $"{bitratePlan.VideoBitrateKbps}k",
                        "-maxrate", $"{bitratePlan.MaxRateKbps}k",
                        "-bufsize", $"{bitratePlan.BufSizeKbps}k",
                        "-pix_fmt", "yuv420p"
                    });
                    break;

                default:
                    args.AddRange(new[]
                    {
                        "-preset", "slow",
                        "-b:v", $"{bitratePlan.VideoBitrateKbps}k",
                        "-maxrate", $"{bitratePlan.MaxRateKbps}k",
                        "-bufsize", $"{bitratePlan.BufSizeKbps}k",
                        "-pix_fmt", "yuv420p"
                    });
                    break;
            }

            if (includeFaststart)
            {
                args.AddRange(new[] { "-movflags", "+faststart" });
            }

            return;
        }

        // Default: Visually Lossless CQ14
        switch (encoder.Kind)
        {
            case GpuEncoderKind.Nvenc:
                args.AddRange(new[]
                {
                    "-preset", "p7",
                    "-tune", "hq",
                    "-rc", "vbr",
                    "-cq", "14",
                    "-b:v", "0",
                    "-pix_fmt", "yuv420p"
                });
                break;

            case GpuEncoderKind.Amf:
                args.AddRange(new[]
                {
                    "-quality", "quality",
                    "-rc", "cqp",
                    "-qp_i", "14",
                    "-qp_p", "14",
                    "-pix_fmt", "yuv420p"
                });
                break;

            case GpuEncoderKind.Qsv:
                args.AddRange(new[]
                {
                    "-preset", "veryslow",
                    "-global_quality", "14",
                    "-pix_fmt", "yuv420p"
                });
                break;

            default:
                args.AddRange(new[]
                {
                    "-preset", "slow",
                    "-crf", "14",
                    "-pix_fmt", "yuv420p"
                });
                break;
        }

        if (includeFaststart)
        {
            args.AddRange(new[] { "-movflags", "+faststart" });
        }
    }

    private static void AppendAudioArgs(
        List<string> args,
        VideoProbeInfo probe,
        string containerExtension,
        BitratePlan? bitratePlan)
    {
        if (bitratePlan is not null)
        {
            args.AddRange(new[] { "-c:a", "aac", "-b:a", $"{bitratePlan.AudioBitrateKbps}k" });
            return;
        }

        bool canStreamCopyAudio = containerExtension.Equals(".mkv", StringComparison.OrdinalIgnoreCase)
            || string.Equals(probe.AudioCodec, "aac", StringComparison.OrdinalIgnoreCase)
            || string.Equals(probe.AudioCodec, "mp3", StringComparison.OrdinalIgnoreCase);

        if (canStreamCopyAudio)
        {
            args.AddRange(new[] { "-c:a", "copy" });
        }
        else
        {
            args.AddRange(new[] { "-c:a", "aac", "-b:a", "320k" });
        }
    }

    public static string BuildDefaultOutputPath(
        string inputPath,
        RenderSettings settings,
        EncoderSelection encoder)
    {
        string dir = Path.GetDirectoryName(inputPath) ?? Environment.CurrentDirectory;
        string stem = Path.GetFileNameWithoutExtension(inputPath);

        string suffix = settings.QualityPreset switch
        {
            QualityPreset.InstantCopy => "trim",
            QualityPreset.TrueLossless => $"velvet_lossless_{settings.OutputFps}fps",
            QualityPreset.Discord9_5Mb => "velvet_discord_60fps",
            QualityPreset.Share25Mb => "velvet_25mb_60fps",
            _ => settings.FluidityMode == FluidityMode.NoInterpolation
                ? "trim_cq14"
                : $"velvet_{settings.OutputFps}fps"
        };

        string ext = settings.QualityPreset == QualityPreset.InstantCopy
            ? Path.GetExtension(inputPath)
            : encoder.ContainerExtension;

        if (string.IsNullOrWhiteSpace(ext))
        {
            ext = ".mp4";
        }

        return Path.Combine(dir, $"{stem}_{suffix}{ext}");
    }

    public static string FormatSeconds(double seconds) =>
        Math.Max(0, seconds).ToString("0.###", CultureInfo.InvariantCulture);

    public static string FormatFps(double fps) =>
        Math.Max(1.0, fps).ToString("0.###", CultureInfo.InvariantCulture);

    public static IReadOnlyList<string> ParseEncoderListOutput(string ffmpegEncodersStdout)
    {
        var encoders = new List<string>();
        if (string.IsNullOrWhiteSpace(ffmpegEncodersStdout))
        {
            return encoders;
        }

        string[] known =
        {
            "h264_nvenc", "hevc_nvenc",
            "h264_amf", "hevc_amf",
            "h264_qsv", "hevc_qsv",
            "libx264", "libx265", "ffv1", "utvideo"
        };

        using var reader = new StringReader(ffmpegEncodersStdout);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.TrimStart();
            if (trimmed.Length < 8 || !trimmed.StartsWith('V'))
            {
                continue;
            }

            foreach (var enc in known)
            {
                if (trimmed.Contains($" {enc} ", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.EndsWith($" {enc}", StringComparison.OrdinalIgnoreCase))
                {
                    if (!encoders.Contains(enc, StringComparer.OrdinalIgnoreCase))
                    {
                        encoders.Add(enc);
                    }
                }
            }
        }

        return encoders;
    }
}
