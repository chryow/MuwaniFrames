using MuwaniFrames.Core.Engine;
using Xunit;

namespace MuwaniFrames.Tests;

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
            OutputPath = "clip_muwani_60fps.mp4",
            TrimStart = TimeSpan.FromSeconds(1.0),
            TrimEnd = TimeSpan.FromSeconds(10.0),
            FluidityMode = FluidityMode.DirectBlend,
            QualityPreset = QualityPreset.VisuallyLosslessCq14,
            Codec = VideoCodec.H264
        };

        var enc = EncoderCommandBuilder.SelectEncoder(new[] { "h264_nvenc" }, VideoCodec.H264, settings.QualityPreset);
        var tmix = WeightCurveGenerator.Generate(8, WeightCurve.Vegas, 1.0);

        var cmd = EncoderCommandBuilder.BuildDirectRenderCommand(
            "ffmpeg.exe", SampleProbe, settings, tmix, enc, bitratePlan: null, settings.OutputPath, decimationFactor: 8);

        string joined = string.Join(" ", cmd.Arguments);
        Assert.Contains("-c:v h264_nvenc", joined);
        Assert.Contains("-preset p7 -tune hq -rc vbr -cq 14 -b:v 0 -pix_fmt yuv420p -movflags +faststart", joined);
        Assert.Contains(tmix.FilterExpression, joined);
        Assert.Contains("select='not(mod(n\\,8))',setpts=N/(60*TB)", joined);
        Assert.Contains("-r 60", joined);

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
    public void TrueLosslessNvenc_EmitsTuneLosslessAndExcludesCqAndRcVbr()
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

        // H.264 NVENC True Lossless
        var h264Nvenc = EncoderCommandBuilder.SelectEncoder(new[] { "h264_nvenc" }, VideoCodec.H264, QualityPreset.TrueLossless);
        var h264Cmd = EncoderCommandBuilder.BuildDirectRenderCommand("ffmpeg.exe", SampleProbe, settings, null, h264Nvenc, null, "master.mp4");
        string h264Args = string.Join(" ", h264Cmd.Arguments);

        Assert.Contains("-c:v h264_nvenc -preset p7 -tune lossless -pix_fmt yuv420p", h264Args);
        Assert.DoesNotContain("-cq", h264Args);
        Assert.DoesNotContain("-rc vbr", h264Args);

        // HEVC NVENC True Lossless
        var hevcNvenc = EncoderCommandBuilder.SelectEncoder(new[] { "hevc_nvenc" }, VideoCodec.Hevc, QualityPreset.TrueLossless);
        var hevcCmd = EncoderCommandBuilder.BuildDirectRenderCommand("ffmpeg.exe", SampleProbe, settings with { Codec = VideoCodec.Hevc }, null, hevcNvenc, null, "master.mp4");
        string hevcArgs = string.Join(" ", hevcCmd.Arguments);

        Assert.Contains("-c:v hevc_nvenc -preset p7 -tune lossless", hevcArgs);
        Assert.DoesNotContain("-cq", hevcArgs);
        Assert.DoesNotContain("-rc vbr", hevcArgs);

        // Software FFV1 fallback
        var ffv1 = EncoderCommandBuilder.SelectEncoder(new[] { "libx264" }, VideoCodec.H264, QualityPreset.TrueLossless);
        Assert.Equal(GpuEncoderKind.Ffv1Lossless, ffv1.Kind);
        Assert.Equal(".mkv", ffv1.ContainerExtension);
        var ffv1Cmd = EncoderCommandBuilder.BuildDirectRenderCommand("ffmpeg.exe", SampleProbe, settings, null, ffv1, null, "master.mkv");
        Assert.Contains("-c:v ffv1", string.Join(" ", ffv1Cmd.Arguments));
    }

    [Fact]
    public void ChunkExtractionRifeEncodeAndSinglePassAudioMux_EmitSeamlessPipelineFlags()
    {
        var settings = new RenderSettings
        {
            InputPath = "clip.mp4",
            OutputPath = "out.mp4",
            TrimStart = TimeSpan.FromSeconds(2.0),
            TrimEnd = TimeSpan.FromSeconds(8.0),
            FluidityMode = FluidityMode.Blend480Fps8x,
            OutputFps = 60,
            UpscaleTo1440p = true
        };

        var plan = ChunkPlanner.Plan(SampleProbe, settings);
        Assert.Equal(2, plan.Segments.Count);
        var firstChunk = plan.Segments[0];
        Assert.True(firstChunk.HasTailOverlap);
        Assert.Equal(180, firstChunk.ExactOutputFrames);

        // 1. Frame extraction: VFR-immune locked CFR + fast PNG compression + 1-frame overlap
        var extractCmd = EncoderCommandBuilder.BuildExtractChunkFramesCommand("ffmpeg.exe", "clip.mp4", firstChunk, "in_dir");
        string extractArgs = string.Join(" ", extractCmd.Arguments);
        Assert.Contains("-vf fps=60 -fps_mode cfr -frames:v 181", extractArgs);
        Assert.DoesNotContain("-vsync", extractArgs);
        Assert.Contains("-c:v png -compression_level 1", extractArgs);
        Assert.Contains($"-t {EncoderCommandBuilder.FormatSeconds(firstChunk.ExtractionDuration.TotalSeconds + 0.25)}", extractArgs);

        // Exact RIFE interval math: (181 - 1) * 8 + 1 = 1441 frames (zero speed stretch)
        Assert.Equal(1441, VideoPipelineEngine.ComputeExactRifeFrameCount(181, 8));
        Assert.Equal(1193, VideoPipelineEngine.ComputeExactRifeFrameCount(150, 8));

        // 2. RIFE re-assembly: -start_number 1, tmix + select + setpts decimation, 2560x1440 Lanczos upscale, -an, -frames:v 180
        var enc = EncoderCommandBuilder.SelectEncoder(new[] { "h264_nvenc" }, VideoCodec.H264, QualityPreset.VisuallyLosslessCq14);
        var tmix = WeightCurveGenerator.Generate(8, WeightCurve.Vegas, 1.0);
        var encodeCmd = EncoderCommandBuilder.BuildEncodeRifeChunkCommand(
            "ffmpeg.exe", "rife_out", 480.0, tmix, settings, enc, null, 1080, "seg_001.mp4",
            decimationFactor: plan.BlendFactor,
            exactOutputFrames: firstChunk.ExactOutputFrames);
        string encodeArgs = string.Join(" ", encodeCmd.Arguments);

        int startNumIdx = encodeCmd.Arguments.ToList().IndexOf("-start_number");
        int inputIdx = encodeCmd.Arguments.ToList().IndexOf("-i");
        Assert.True(startNumIdx >= 0 && startNumIdx < inputIdx, "-start_number 1 must precede -i");
        Assert.Contains("-start_number 1 -framerate 480 -i", encodeArgs);
        Assert.Contains($"{tmix.FilterExpression},select='not(mod(n\\,8))',setpts=N/(60*TB),scale=2560:1440:flags=lanczos", encodeArgs);
        Assert.Contains("-an", encodeArgs);
        Assert.Contains("-r 60", encodeArgs);
        Assert.Contains("-frames:v 180", encodeArgs);

        // 3. Single-pass concat + sample-accurate audio mux trimmed to [trimIn, trimOut]
        var muxCmd = EncoderCommandBuilder.BuildConcatAndMuxCommand(
            "ffmpeg.exe", "chunks.txt", "clip.mp4", SampleProbe, settings, enc, null, "out.mp4");
        string muxArgs = string.Join(" ", muxCmd.Arguments);

        Assert.Contains("-f concat -safe 0 -i chunks.txt", muxArgs);
        Assert.Contains("-ss 2 -to 8 -i clip.mp4", muxArgs);
        Assert.Contains("-map 0:v:0 -map 1:a?", muxArgs);
        Assert.Contains("-c:v copy", muxArgs);
        Assert.Contains("-af asetpts=PTS-STARTPTS -c:a aac -b:a 320k", muxArgs);
        Assert.Contains("-shortest", muxArgs);
    }

    [Fact]
    public void TrimPreviewCommand_PlacesSsBeforeInputAndPipesPng()
    {
        var pipeCmd = EncoderCommandBuilder.BuildThumbnailPipeCommand("ffmpeg.exe", "clip.mp4", TimeSpan.FromSeconds(4.5));
        var args = pipeCmd.Arguments.ToList();

        int ssIdx = args.IndexOf("-ss");
        int iIdx = args.IndexOf("-i");
        Assert.True(ssIdx >= 0 && iIdx >= 0 && ssIdx < iIdx, "Fast seek requires -ss before -i.");

        string joined = string.Join(" ", args);
        Assert.Contains("-frames:v 1", joined);
        Assert.Contains("-f image2pipe -vcodec png -", joined);

        var seekCmd = EncoderCommandBuilder.BuildThumbnailSeekCommand("ffmpeg.exe", "clip.mp4", TimeSpan.FromSeconds(4.5), "thumb.jpg");
        var seekArgs = seekCmd.Arguments.ToList();
        Assert.True(seekArgs.IndexOf("-ss") < seekArgs.IndexOf("-i"));
    }

    [Theory]
    [InlineData("rife-v4.6", true)]
    [InlineData("rife-v4.26", true)]
    [InlineData("C:\\tools\\models\\rife-v4.15", true)]
    [InlineData("rife-v4", true)]
    [InlineData("rife-v3.1", false)]
    [InlineData("rife-v2.3", false)]
    [InlineData("rife-HD", false)]
    [InlineData("rife-anime", false)]
    [InlineData("", false)]
    public void ToolLocator_ValidatesRifeV4OrNewerModels(string modelName, bool expectedValid)
    {
        Assert.Equal(expectedValid, ToolLocator.IsRifeV4OrNewerModel(modelName));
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

        var seg = new ChunkSegment(1, 1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), 180, ExactOutputFrames: 180);
        var enc = EncoderCommandBuilder.SelectEncoder(new[] { "h264_nvenc" }, VideoCodec.H264, QualityPreset.VisuallyLosslessCq14);
        var tmix = WeightCurveGenerator.Generate(8, WeightCurve.Gaussian, 1.0);

        var commands = new[]
        {
            EncoderCommandBuilder.BuildFfprobeCommand("ffprobe.exe", "clip.mp4"),
            EncoderCommandBuilder.BuildThumbnailPipeCommand("ffmpeg.exe", "clip.mp4", TimeSpan.FromSeconds(2)),
            EncoderCommandBuilder.BuildThumbnailSeekCommand("ffmpeg.exe", "clip.mp4", TimeSpan.FromSeconds(2), "thumb.jpg"),
            EncoderCommandBuilder.BuildExtractChunkFramesCommand("ffmpeg.exe", "clip.mp4", seg, "in"),
            EncoderCommandBuilder.BuildRifeChunkCommand("rife-ncnn-vulkan.exe", "models/rife-v4.6", "in", "out", 1440),
            EncoderCommandBuilder.BuildEncodeRifeChunkCommand("ffmpeg.exe", "out", 480.0, tmix, settings, enc, null, 1080, "seg.mp4", 8, 180),
            EncoderCommandBuilder.BuildConcatAndMuxCommand("ffmpeg.exe", "chunks.txt", "clip.mp4", SampleProbe, settings, enc, null, "out.mp4"),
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

        // Verify sharp 2560x1440 Lanczos upscale filter was applied in the RIFE chunk encode command
        Assert.Contains("scale=2560:1440:flags=lanczos", string.Join(" ", commands[5].Arguments));

        // Verify Instant Copy uses -c copy
        Assert.Contains("-c copy", string.Join(" ", commands[7].Arguments));
    }
}
