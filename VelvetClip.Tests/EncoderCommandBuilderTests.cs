using VelvetClip.Core.Engine;
using Xunit;

namespace VelvetClip.Tests;

public sealed class EncoderCommandBuilderTests
{
    private static VideoProbeInfo SampleProbe => new(
        FilePath: "clip.mp4",
        Width: 1920,
        Height: 1080,
        FrameRate: 60.0,
        Duration: TimeSpan.FromSeconds(18.4),
        FileSizeBytes: 44_600_000,
        VideoCodec: "h264",
        HasAudio: true,
        AudioCodec: "aac",
        AudioBitrateKbps: 192,
        PixelFormat: "yuv420p");

    [Fact]
    public void SelectEncoder_FollowsNvencToAmfToQsvToLibx264FallbackPriority()
    {
        var nvenc = EncoderCommandBuilder.SelectEncoder(
            new[] { "libx264", "h264_qsv", "h264_amf", "h264_nvenc" },
            VideoCodec.H264,
            QualityPreset.VisuallyLosslessCq14);
        Assert.Equal(GpuEncoderKind.Nvenc, nvenc.Kind);
        Assert.Equal("h264_nvenc", nvenc.FfmpegEncoderName);

        var amf = EncoderCommandBuilder.SelectEncoder(
            new[] { "libx264", "h264_qsv", "h264_amf" },
            VideoCodec.H264,
            QualityPreset.VisuallyLosslessCq14);
        Assert.Equal(GpuEncoderKind.Amf, amf.Kind);
        Assert.Equal("h264_amf", amf.FfmpegEncoderName);

        var qsv = EncoderCommandBuilder.SelectEncoder(
            new[] { "libx264", "h264_qsv" },
            VideoCodec.H264,
            QualityPreset.VisuallyLosslessCq14);
        Assert.Equal(GpuEncoderKind.Qsv, qsv.Kind);
        Assert.Equal("h264_qsv", qsv.FfmpegEncoderName);

        var sw = EncoderCommandBuilder.SelectEncoder(
            new[] { "libx264" },
            VideoCodec.H264,
            QualityPreset.VisuallyLosslessCq14);
        Assert.Equal(GpuEncoderKind.Software, sw.Kind);
        Assert.Equal("libx264", sw.FfmpegEncoderName);
    }

    [Fact]
    public void VisuallyLosslessNvenc_EmitsExactHqCq14FlagsAndCreateNoWindow()
    {
        var settings = new RenderSettings
        {
            InputPath = "clip.mp4",
            OutputPath = "clip_velvet_60fps.mp4",
            TrimStart = TimeSpan.FromSeconds(1.0),
            TrimEnd = TimeSpan.FromSeconds(10.0),
            FluidityMode = FluidityMode.DirectBlend,
            QualityPreset = QualityPreset.VisuallyLosslessCq14,
            Codec = VideoCodec.H264
        };

        var enc = EncoderCommandBuilder.SelectEncoder(new[] { "h264_nvenc" }, VideoCodec.H264, settings.QualityPreset);
        var tmix = WeightCurveGenerator.Generate(8, WeightCurve.Vegas, 1.0);

        var cmd = EncoderCommandBuilder.BuildDirectRenderCommand(
            "ffmpeg.exe", SampleProbe, settings, tmix, enc, bitratePlan: null, settings.OutputPath);

        string joined = string.Join(" ", cmd.Arguments);
        Assert.Contains("-c:v h264_nvenc", joined);
        Assert.Contains("-preset p7 -tune hq -rc vbr -cq 14 -b:v 0 -pix_fmt yuv420p -movflags +faststart", joined);
        Assert.Contains(tmix.FilterExpression, joined);

        var psi = cmd.ToProcessStartInfo();
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.CreateNoWindow);
    }

    [Fact]
    public void VisuallyLosslessFallback_EmitsAmfQsvAndLibx264Flags()
    {
        var settings = new RenderSettings
        {
            InputPath = "clip.mp4",
            OutputPath = "out.mp4",
            TrimStart = TimeSpan.Zero,
            TrimEnd = TimeSpan.FromSeconds(5.0),
            FluidityMode = FluidityMode.NoInterpolation,
            QualityPreset = QualityPreset.VisuallyLosslessCq14
        };

        var amfEnc = EncoderCommandBuilder.SelectEncoder(new[] { "h264_amf" }, VideoCodec.H264, settings.QualityPreset);
        var amfCmd = EncoderCommandBuilder.BuildDirectRenderCommand("ffmpeg.exe", SampleProbe, settings, null, amfEnc, null, "out.mp4");
        Assert.Contains("-c:v h264_amf", string.Join(" ", amfCmd.Arguments));
        Assert.Contains("-qp_i 14", string.Join(" ", amfCmd.Arguments));

        var qsvEnc = EncoderCommandBuilder.SelectEncoder(new[] { "h264_qsv" }, VideoCodec.H264, settings.QualityPreset);
        var qsvCmd = EncoderCommandBuilder.BuildDirectRenderCommand("ffmpeg.exe", SampleProbe, settings, null, qsvEnc, null, "out.mp4");
        Assert.Contains("-c:v h264_qsv", string.Join(" ", qsvCmd.Arguments));
        Assert.Contains("-global_quality 14", string.Join(" ", qsvCmd.Arguments));

        var x264Enc = EncoderCommandBuilder.SelectEncoder(new[] { "libx264" }, VideoCodec.H264, settings.QualityPreset);
        var x264Cmd = EncoderCommandBuilder.BuildDirectRenderCommand("ffmpeg.exe", SampleProbe, settings, null, x264Enc, null, "out.mp4");
        Assert.Contains("-c:v libx264", string.Join(" ", x264Cmd.Arguments));
        Assert.Contains("-crf 14", string.Join(" ", x264Cmd.Arguments));
    }

    [Fact]
    public void TrueLossless_UsesNvencTuneLosslessOrFfv1MkvFallback()
    {
        var settings = new RenderSettings
        {
            InputPath = "clip.mp4",
            OutputPath = "master.mp4",
            TrimStart = TimeSpan.Zero,
            TrimEnd = TimeSpan.FromSeconds(5.0),
            FluidityMode = FluidityMode.NoInterpolation,
            QualityPreset = QualityPreset.TrueLossless
        };

        var nvenc = EncoderCommandBuilder.SelectEncoder(new[] { "h264_nvenc" }, VideoCodec.H264, QualityPreset.TrueLossless);
        var nvencCmd = EncoderCommandBuilder.BuildDirectRenderCommand("ffmpeg.exe", SampleProbe, settings, null, nvenc, null, "master.mp4");
        Assert.Contains("-tune lossless", string.Join(" ", nvencCmd.Arguments));
        Assert.Contains("-qp 0", string.Join(" ", nvencCmd.Arguments));

        var ffv1 = EncoderCommandBuilder.SelectEncoder(new[] { "libx264" }, VideoCodec.H264, QualityPreset.TrueLossless);
        Assert.Equal(GpuEncoderKind.Ffv1Lossless, ffv1.Kind);
        Assert.Equal(".mkv", ffv1.ContainerExtension);
        var ffv1Cmd = EncoderCommandBuilder.BuildDirectRenderCommand("ffmpeg.exe", SampleProbe, settings, null, ffv1, null, "master.mkv");
        Assert.Contains("-c:v ffv1", string.Join(" ", ffv1Cmd.Arguments));
    }

    [Fact]
    public void AllCommandBuilders_StrictlyEnforceCreateNoWindowAndDisableShellExecute()
    {
        var settings = new RenderSettings
        {
            InputPath = "clip.mp4",
            OutputPath = "out.mp4",
            TrimStart = TimeSpan.FromSeconds(1),
            TrimEnd = TimeSpan.FromSeconds(4),
            UpscaleTo1440p = true
        };

        var seg = new ChunkSegment(1, 1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), 180);
        var enc = EncoderCommandBuilder.SelectEncoder(new[] { "h264_nvenc" }, VideoCodec.H264, QualityPreset.VisuallyLosslessCq14);
        var tmix = WeightCurveGenerator.Generate(8, WeightCurve.Gaussian, 1.0);

        var commands = new[]
        {
            EncoderCommandBuilder.BuildFfprobeCommand("ffprobe.exe", "clip.mp4"),
            EncoderCommandBuilder.BuildThumbnailSeekCommand("ffmpeg.exe", "clip.mp4", TimeSpan.FromSeconds(2), "thumb.jpg"),
            EncoderCommandBuilder.BuildExtractChunkFramesCommand("ffmpeg.exe", "clip.mp4", seg, "in"),
            EncoderCommandBuilder.BuildRifeChunkCommand("rife-ncnn-vulkan.exe", "models/rife-v4.6", "in", "out", 1440),
            EncoderCommandBuilder.BuildEncodeRifeChunkCommand("ffmpeg.exe", "out", 480.0, tmix, settings, enc, null, 1080, "seg.mp4"),
            EncoderCommandBuilder.BuildInstantCopyTrimCommand("ffmpeg.exe", settings, "trim.mp4")
        };

        foreach (var spec in commands)
        {
            Assert.False(spec.UseShellExecute);
            Assert.True(spec.CreateNoWindow);
            var psi = spec.ToProcessStartInfo();
            Assert.False(psi.UseShellExecute);
            Assert.True(psi.CreateNoWindow);
        }

        // Verify 1440p upscale filter was applied in the RIFE chunk encode command
        Assert.Contains("scale=-2:1440:flags=lanczos", string.Join(" ", commands[4].Arguments));

        // Verify Instant Copy uses -c copy
        Assert.Contains("-c copy", string.Join(" ", commands[5].Arguments));
    }
}
