using System.Globalization;

namespace MuwaniFrames.Core.Engine;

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
    /// Extracts a single PNG preview frame to stdout via fast keyframe seek (-ss before -i)
    /// for zero-disk-I/O timeline scrubbing.
    /// </summary>
    public static ProcessCommandSpec BuildThumbnailPipeCommand(
        string ffmpegPath,
        string inputPath,
        TimeSpan position,
        int maxWidth = 420)
    {
        string ts = FormatSeconds(Math.Max(0, position.TotalSeconds));
        return new ProcessCommandSpec(
            ffmpegPath,
            new[]
            {
                "-hide_banner",
                "-loglevel", "error",
                "-ss", ts,
                "-i", inputPath,
                "-frames:v", "1",
                "-vf", $"scale='min({maxWidth},iw)':-2:flags=fast_bilinear",
                "-f", "image2pipe",
                "-vcodec", "png",
                "-"
            });
    }

    /// <summary>
    /// Extracts a single JPEG/PNG thumbnail frame to disk via fast keyframe seek (-ss before -i).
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
    /// Extracts source frames for a single 3-second chunk (plus 1-frame tail overlap for non-final chunks)
    /// using fast low-compression PNG encoding (-c:v png -compression_level 1).
    /// </summary>
    public static ProcessCommandSpec BuildExtractChunkFramesCommand(
        string ffmpegPath,
        string inputPath,
        ChunkSegment segment,
        string framesDir)
    {
        string outPattern = Path.Combine(framesDir, "%08d.png");
        double durationLimit = segment.ExtractionFps > 0 && segment.ExactExtractionFrames > 0
            ? segment.ExtractionDuration.TotalSeconds + 0.25
            : segment.ExtractionDuration.TotalSeconds;

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-y",
            "-ss", FormatSeconds(segment.Start.TotalSeconds),
            "-i", inputPath,
            "-t", FormatSeconds(durationLimit)
        };

        if (segment.ExtractionFps > 0)
        {
            // Lock VFR / 59.94fps / dropped-frame sources to exact wall-clock CFR before RIFE
            // so every chunk's video duration stays 100% locked to the original audio timeline.
            args.Add("-vf");
            args.Add($"fps={segment.ExtractionFps}");
            args.Add("-fps_mode");
            args.Add("cfr");
            if (segment.ExactExtractionFrames > 0)
            {
                args.Add("-frames:v");
                args.Add(segment.ExactExtractionFrames.ToString(CultureInfo.InvariantCulture));
            }
        }
        else
        {
            args.Add("-fps_mode");
            args.Add("passthrough");
        }

        args.AddRange(new[]
        {
            "-c:v", "png",
            "-compression_level", "1",
            outPattern
        });

        return new ProcessCommandSpec(ffmpegPath, args);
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
            },
            WorkingDirectory: Path.GetDirectoryName(rifePath));
    }

    /// <summary>
    /// Encodes 1-indexed interpolated RIFE PNG frames through weighted FFmpeg tmix + explicit frame decimation
    /// into a video-only (-an) chunk, capped to ExactOutputFrames to trim the trailing overlap seamlessly.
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
        string outputChunkPath,
        int? decimationFactor = null,
        int? exactOutputFrames = null,
        int? sourceWidth = null)
    {
        int effectiveOutputFps = bitratePlan?.EnforcedFps ?? settings.OutputFps;
        int factor = decimationFactor ?? Math.Max(1, (int)Math.Round(interpolatedFps / Math.Max(1, effectiveOutputFps), MidpointRounding.AwayFromZero));
        string inputPattern = Path.Combine(interpolatedFramesDir, "%08d.png");
        string vf = BuildVideoFilterChain(tmixSpec, factor, effectiveOutputFps, settings, bitratePlan, sourceHeight, sourceWidth);

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-progress", "pipe:1",
            "-nostats",
            "-y",
            "-start_number", "1",
            "-framerate", FormatFps(interpolatedFps),
            "-i", inputPattern,
            "-an",
            "-vf", vf,
            "-fps_mode", "cfr",
            "-r", effectiveOutputFps.ToString(CultureInfo.InvariantCulture)
        };

        if (exactOutputFrames.HasValue && exactOutputFrames.Value > 0)
        {
            args.Add("-frames:v");
            args.Add(exactOutputFrames.Value.ToString(CultureInfo.InvariantCulture));
        }

        AppendVideoEncoderArgs(args, encoder, settings.QualityPreset, bitratePlan, includeFaststart: false);

        if (encoder.ContainerExtension.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-video_track_timescale");
            args.Add("90000");
        }

        args.Add(outputChunkPath);
        return new ProcessCommandSpec(ffmpegPath, args);
    }

    public static bool IsInstantCopyAllowed(IReadOnlyList<TimeRange> keptSegments) =>
        keptSegments.Count <= 1;

    /// <summary>
    /// Builds a frame-accurate FFmpeg -filter_complex audio graph for multi-segment cuts.
    /// Applies 0.010s (10ms) micro-fades only on internal cut boundaries (skipped if segment duration &lt; 0.05s)
    /// and joins segments with concat=n=K:v=0:a=1 (never acrossfade) so A/V sync never drifts.
    /// </summary>
    public static string BuildMultiSegmentAudioFilterGraph(IReadOnlyList<TimeRange> keptSegments)
    {
        if (keptSegments is null || keptSegments.Count == 0)
        {
            throw new ArgumentException("At least one kept segment is required for audio stitching.", nameof(keptSegments));
        }

        const double MicroFadeSeconds = 0.010;
        const double MinFadeSegmentSeconds = 0.050;

        var chains = new List<string>(keptSegments.Count + 1);
        var concatInputs = new List<string>(keptSegments.Count);

        for (int i = 0; i < keptSegments.Count; i++)
        {
            var seg = keptSegments[i];
            double s = Math.Max(0, seg.StartSeconds);
            double e = Math.Max(s, seg.EndSeconds);
            double dur = e - s;

            var fadeClauses = new List<string>();
            if (dur >= MinFadeSegmentSeconds)
            {
                if (i > 0)
                {
                    fadeClauses.Add(",afade=t=in:st=0:d=0.010");
                }

                if (i < keptSegments.Count - 1)
                {
                    double fadeOutStart = Math.Max(0, dur - MicroFadeSeconds);
                    fadeClauses.Add($",afade=t=out:st={FormatSeconds(fadeOutStart)}:d=0.010");
                }
            }

            string fades = string.Concat(fadeClauses);
            chains.Add($"[1:a]atrim=start={FormatSeconds(s)}:end={FormatSeconds(e)},asetpts=PTS-STARTPTS{fades}[a{i}]");
            concatInputs.Add($"[a{i}]");
        }

        chains.Add($"{string.Concat(concatInputs)}concat=n={keptSegments.Count}:v=0:a=1[aout]");
        return string.Join(";", chains);
    }

    /// <summary>
    /// Concatenates rendered video-only chunks via FFmpeg concat demuxer and muxes original audio
    /// in a single final pass (single-segment trim or multi-segment -filter_complex stitcher with 10ms micro-fades).
    /// Skips audio cleanly when probe.HasAudio is false.
    /// </summary>
    public static ProcessCommandSpec BuildConcatAndMuxCommand(
        string ffmpegPath,
        string concatListPath,
        string originalInputPath,
        VideoProbeInfo probe,
        RenderSettings settings,
        EncoderSelection encoder,
        BitratePlan? bitratePlan,
        string finalOutputPath,
        IReadOnlyList<TimeRange>? keptSegments = null)
    {
        var effectiveSegments = keptSegments is { Count: > 0 }
            ? keptSegments
            : settings.GetEffectiveKeptSegments(probe.Duration);

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-y",
            "-f", "concat",
            "-safe", "0",
            "-i", concatListPath
        };

        if (!probe.HasAudio)
        {
            args.AddRange(new[] { "-map", "0:v:0", "-c:v", "copy", "-an" });
        }
        else if (effectiveSegments.Count == 1)
        {
            var single = effectiveSegments[0];
            int audioKbps = bitratePlan?.AudioBitrateKbps ?? 320;
            args.Add("-ss");
            args.Add(FormatSeconds(single.StartSeconds));
            args.Add("-to");
            args.Add(FormatSeconds(single.EndSeconds));
            args.Add("-i");
            args.Add(originalInputPath);
            args.Add("-map");
            args.Add("0:v:0");
            args.Add("-map");
            args.Add("1:a?");
            args.Add("-c:v");
            args.Add("copy");
            args.Add("-af");
            args.Add("asetpts=PTS-STARTPTS");
            args.Add("-c:a");
            args.Add("aac");
            args.Add("-b:a");
            args.Add($"{audioKbps}k");
            args.Add("-shortest");
        }
        else
        {
            string audioGraph = BuildMultiSegmentAudioFilterGraph(effectiveSegments);
            int audioKbps = bitratePlan?.AudioBitrateKbps ?? 320;

            args.Add("-i");
            args.Add(originalInputPath);
            args.Add("-filter_complex");
            args.Add(audioGraph);
            args.Add("-map");
            args.Add("0:v:0");
            args.Add("-map");
            args.Add("[aout]");
            args.Add("-c:v");
            args.Add("copy");
            args.Add("-c:a");
            args.Add("aac");
            args.Add("-b:a");
            args.Add($"{audioKbps}k");
            args.Add("-shortest");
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
    /// Renders a single kept segment to a video-only (-an) intermediate file for multi-segment
    /// DirectBlend, 240fps+ shortcut, or NoInterpolation pipelines before concat + audio stitch.
    /// </summary>
    public static ProcessCommandSpec BuildDirectVideoOnlySegmentCommand(
        string ffmpegPath,
        VideoProbeInfo probe,
        ChunkSegment segment,
        RenderSettings settings,
        TmixFilterSpec? tmixSpec,
        EncoderSelection encoder,
        BitratePlan? bitratePlan,
        string outputSegmentPath,
        int? decimationFactor = null)
    {
        int effectiveOutputFps = bitratePlan?.EnforcedFps ?? settings.OutputFps;
        int? factor = tmixSpec is not null
            ? (decimationFactor ?? Math.Max(1, (int)Math.Round(probe.FrameRate / Math.Max(1, effectiveOutputFps), MidpointRounding.AwayFromZero)))
            : null;
        string? vf = BuildVideoFilterChainOrNull(tmixSpec, factor, effectiveOutputFps, settings, bitratePlan, probe.Height, probe.Width);

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-progress", "pipe:1",
            "-nostats",
            "-y",
            "-ss", FormatSeconds(segment.Start.TotalSeconds),
            "-t", FormatSeconds(segment.Duration.TotalSeconds),
            "-i", settings.InputPath,
            "-an",
            "-map", "0:v:0"
        };

        if (!string.IsNullOrEmpty(vf))
        {
            args.Add("-vf");
            args.Add(vf);
        }

        args.Add("-fps_mode");
        args.Add("cfr");
        args.Add("-r");
        args.Add(effectiveOutputFps.ToString(CultureInfo.InvariantCulture));

        if (segment.ExactOutputFrames > 0)
        {
            args.Add("-frames:v");
            args.Add(segment.ExactOutputFrames.ToString(CultureInfo.InvariantCulture));
        }

        AppendVideoEncoderArgs(args, encoder, settings.QualityPreset, bitratePlan, includeFaststart: false);

        if (encoder.ContainerExtension.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-video_track_timescale");
            args.Add("90000");
        }

        args.Add(outputSegmentPath);
        return new ProcessCommandSpec(ffmpegPath, args);
    }

    /// <summary>
    /// Builds a direct single-pass FFmpeg command for:
    /// - 240fps+ high-FPS shortcut / Direct Blend mode (tmix + explicit decimation directly on trimmed source)
    /// - Frame-accurate Visually Lossless / True Lossless / Discord Cap trim without RIFE
    /// </summary>
    public static ProcessCommandSpec BuildDirectRenderCommand(
        string ffmpegPath,
        VideoProbeInfo probe,
        RenderSettings settings,
        TmixFilterSpec? tmixSpec,
        EncoderSelection encoder,
        BitratePlan? bitratePlan,
        string outputPath,
        int? decimationFactor = null)
    {
        int effectiveOutputFps = bitratePlan?.EnforcedFps ?? settings.OutputFps;
        int? factor = tmixSpec is not null
            ? (decimationFactor ?? Math.Max(1, (int)Math.Round(probe.FrameRate / Math.Max(1, effectiveOutputFps), MidpointRounding.AwayFromZero)))
            : null;
        string? vf = BuildVideoFilterChainOrNull(tmixSpec, factor, effectiveOutputFps, settings, bitratePlan, probe.Height, probe.Width);

        var single = settings.GetEffectiveKeptSegments(probe.Duration)[0];

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-progress", "pipe:1",
            "-nostats",
            "-y",
            "-ss", FormatSeconds(single.StartSeconds),
            "-t", FormatSeconds(single.DurationSeconds),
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
            if (single.StartSeconds > 0.001 || bitratePlan is not null)
            {
                int audioKbps = bitratePlan?.AudioBitrateKbps ?? 320;
                args.AddRange(new[] { "-af", "asetpts=PTS-STARTPTS", "-c:a", "aac", "-b:a", $"{audioKbps}k" });
            }
            else
            {
                AppendAudioArgs(args, probe, encoder.ContainerExtension, bitratePlan);
            }
        }
        else
        {
            args.Add("-an");
        }

        args.Add(outputPath);
        return new ProcessCommandSpec(ffmpegPath, args);
    }

    /// <summary>
    /// Builds an instant zero-reencode stream-copy trim command (-c copy) for a single kept segment.
    /// </summary>
    public static ProcessCommandSpec BuildInstantCopyTrimCommand(
        string ffmpegPath,
        RenderSettings settings,
        string outputPath)
    {
        var single = settings.KeptSegments is { Count: > 0 }
            ? settings.KeptSegments[0]
            : new TimeRange(settings.TrimStart, settings.TrimEnd);

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-progress", "pipe:1",
            "-nostats",
            "-y",
            "-ss", FormatSeconds(single.StartSeconds),
            "-to", FormatSeconds(single.EndSeconds),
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
        int decimationFactor,
        int outputFps,
        RenderSettings settings,
        BitratePlan? bitratePlan,
        int sourceHeight,
        int? sourceWidth = null)
    {
        return BuildVideoFilterChainOrNull(tmixSpec, decimationFactor, outputFps, settings, bitratePlan, sourceHeight, sourceWidth)
               ?? $"fps={outputFps}";
    }

    public static string? BuildVideoFilterChainOrNull(
        TmixFilterSpec? tmixSpec,
        int? decimationFactor,
        int outputFps,
        RenderSettings settings,
        BitratePlan? bitratePlan,
        int sourceHeight,
        int? sourceWidth = null)
    {
        var filters = new List<string>();

        if (tmixSpec is not null)
        {
            int factor = Math.Max(1, decimationFactor ?? tmixSpec.FrameCount);
            if (factor > 1)
            {
                filters.Add(tmixSpec.FilterExpression);
                filters.Add($"select='not(mod(n\\,{factor}))'");
                filters.Add($"setpts=N/({outputFps}*TB)");
            }
            else
            {
                // Direct Blend on a same-FPS source (e.g. 60fps -> 60fps): lock CFR and blend WITHOUT dropping frames
                filters.Add($"fps={outputFps}");
                filters.Add(tmixSpec.FilterExpression);
            }
        }
        else if (bitratePlan is not null)
        {
            filters.Add($"fps={outputFps}");
        }

        // Apply orientation-aware scaling AFTER frame decimation so portrait videos never get stretched to landscape.
        bool isPortrait = sourceWidth.HasValue && sourceWidth.Value > 0 && sourceHeight > sourceWidth.Value;
        if (bitratePlan?.ShouldDownscaleTo720p == true)
        {
            filters.Add(isPortrait ? "scale=720:-2:flags=lanczos" : "scale=-2:720:flags=lanczos");
        }
        else if (settings.UpscaleTo1440p && bitratePlan is null)
        {
            filters.Add(isPortrait ? "scale=1440:-2:flags=lanczos" : "scale=-2:1440:flags=lanczos");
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
                // NVENC rejects -tune lossless combined with -cq or -rc vbr; keep True Lossless flags clean.
                args.AddRange(new[]
                {
                    "-preset", "p7",
                    "-tune", "lossless",
                    "-pix_fmt", "yuv420p"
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
        EncoderSelection encoder,
        string? customOutputDirectory = null)
    {
        string dir = !string.IsNullOrWhiteSpace(customOutputDirectory)
            ? Path.GetFullPath(customOutputDirectory.Trim())
            : Path.GetDirectoryName(inputPath) ?? Environment.CurrentDirectory;
        string stem = Path.GetFileNameWithoutExtension(inputPath);

        string suffix = settings.QualityPreset switch
        {
            QualityPreset.InstantCopy => "trim",
            QualityPreset.TrueLossless => $"muwani_lossless_{settings.OutputFps}fps",
            QualityPreset.Discord9_5Mb => "muwani_discord_60fps",
            QualityPreset.Share25Mb => "muwani_25mb_60fps",
            _ => settings.FluidityMode == FluidityMode.NoInterpolation
                ? "trim_cq14"
                : $"muwani_{settings.OutputFps}fps"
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
