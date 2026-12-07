using System.IO.Compression;
using System.Text;
using MuwaniFrames.Core.Engine;
using Xunit;

namespace MuwaniFrames.Tests;

public sealed class PipelineRegressionTests
{
    private static VideoProbeInfo MakeProbe(double fps = 60.0, double durationSec = 15.0) => new(
        FilePath: "gameplay.mp4",
        Width: 1920,
        Height: 1080,
        FrameRate: fps,
        Duration: TimeSpan.FromSeconds(durationSec),
        FileSizeBytes: 30_000_000,
        VideoCodec: "h264",
        HasAudio: true,
        AudioCodec: "aac",
        AudioBitrateKbps: 192,
        PixelFormat: "yuv420p");

    [Fact]
    public void DirectBlendOn60FpsSource_DoesNotDropFramesOrPlayAt2xSpeed()
    {
        var probe = MakeProbe(fps: 60.0);
        var settings = new RenderSettings
        {
            InputPath = probe.FilePath,
            OutputPath = "out.mp4",
            TrimStart = TimeSpan.FromSeconds(1.0),
            TrimEnd = TimeSpan.FromSeconds(6.0),
            FluidityMode = FluidityMode.DirectBlend,
            OutputFps = 60
        };

        var plan = ChunkPlanner.Plan(probe, settings);
        Assert.Equal(1, plan.DecimationFactor);
        Assert.Equal(2, plan.BlendFactor);

        var tmix = WeightCurveGenerator.Generate(plan.BlendFactor, WeightCurve.Vegas, 1.0);
        var enc = EncoderCommandBuilder.SelectEncoder(new[] { "libx264" }, VideoCodec.H264, QualityPreset.VisuallyLosslessCq14);
        var cmd = EncoderCommandBuilder.BuildDirectRenderCommand(
            "ffmpeg", probe, settings, tmix, enc, null, "out.mp4", decimationFactor: plan.DecimationFactor);

        string joined = string.Join(" ", cmd.Arguments);
        Assert.Contains($"fps=60,{tmix.FilterExpression}", joined);
        Assert.DoesNotContain("select='not(mod(", joined);
        Assert.Contains("-af asetpts=PTS-STARTPTS", joined);
    }

    [Fact]
    public void Rife60FpsTo120Fps_ExtractsAt60FpsNot120FpsAndDecimates4x()
    {
        var probe = MakeProbe(fps: 60.0, durationSec: 10.0);
        var settings = new RenderSettings
        {
            InputPath = probe.FilePath,
            OutputPath = "out_120.mp4",
            TrimStart = TimeSpan.Zero,
            TrimEnd = TimeSpan.FromSeconds(6.0),
            FluidityMode = FluidityMode.Blend480Fps8x,
            OutputFps = 120
        };

        var plan = ChunkPlanner.Plan(probe, settings);
        Assert.Equal(60, plan.Segments[0].ExtractionFps);
        Assert.Equal(480.0, plan.EffectiveHighFps, precision: 1);
        Assert.Equal(4, plan.DecimationFactor);
        Assert.Equal(181, plan.Segments[0].ExactExtractionFrames); // 3s * 60fps + 1 overlap
        Assert.Equal(360, plan.Segments[0].ExactOutputFrames);     // 3s * 120fps
    }

    [Fact]
    public async Task RenderAsync_RejectsOverwritingSourceClip()
    {
        string tempClip = Path.Combine(Path.GetTempPath(), $"muwani_overwrite_{Guid.NewGuid():N}.mp4");
        try
        {
            await File.WriteAllBytesAsync(tempClip, new byte[] { 0x00, 0x01 });
            var probe = MakeProbe() with { FilePath = tempClip };
            var settings = new RenderSettings
            {
                InputPath = tempClip,
                OutputPath = tempClip,
                TrimStart = TimeSpan.Zero,
                TrimEnd = TimeSpan.FromSeconds(5.0),
                FluidityMode = FluidityMode.NoInterpolation
            };
            var env = new ToolEnvironmentStatus(
                Path.GetTempPath(), "ffmpeg", "ffprobe", null, null, null,
                new EncoderSelection(GpuEncoderKind.Software, "libx264", ".mp4", "X264"),
                new EncoderSelection(GpuEncoderKind.Software, "libx265", ".mp4", "X265"),
                new[] { "libx264" });

            var engine = new VideoPipelineEngine(new AppLogger(Path.GetTempPath()));
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RenderAsync(probe, settings, env));
            Assert.Contains("cannot overwrite", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(tempClip)) File.Delete(tempClip);
        }
    }

    [Fact]
    public void ExtractFfmpegArchive_ThrowsWhenRequiredBinaryIsMissing()
    {
        string workDir = Path.Combine(Path.GetTempPath(), $"muwani_incomplete_zip_{Guid.NewGuid():N}");
        string zipPath = Path.Combine(workDir, "bad_ffmpeg.zip");
        Directory.CreateDirectory(workDir);
        try
        {
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("ffmpeg/bin/ffmpeg.exe");
                using var w = new StreamWriter(entry.Open(), Encoding.UTF8);
                w.Write("stub");
                // Intentionally omit ffprobe.exe
            }

            Assert.Throws<InvalidDataException>(() => DependencyDownloader.ExtractFfmpegArchive(zipPath, Path.Combine(workDir, "tools")));
        }
        finally
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
        }
    }

    [Fact]
    public async Task LiveEndToEndFfmpeg_SingleDirectBlendAndMultiCutStitch_KeepExactDurationAndAudio()
    {
        string? ffmpeg = ToolLocator.LocateBinary("ffmpeg", Path.GetTempPath());
        string? ffprobe = ToolLocator.LocateBinary("ffprobe", Path.GetTempPath());
        if (string.IsNullOrWhiteSpace(ffmpeg) || string.IsNullOrWhiteSpace(ffprobe))
        {
            // Skip gracefully on environments without ffmpeg installed
            return;
        }

        string workDir = Path.Combine(Path.GetTempPath(), $"muwani_e2e_{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);
        try
        {
            string inputClip = Path.Combine(workDir, "src.mp4");
            var genSpec = new ProcessCommandSpec(ffmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc=size=320x180:rate=60:duration=6",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=6",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k",
                inputClip
            });
            var genRes = await ProcessRunner.RunBufferedAsync(genSpec);
            Assert.Equal(0, genRes.ExitCode);

            var logger = new AppLogger(workDir);
            var engine = new VideoPipelineEngine(logger);
            var probe = await engine.ProbeAsync(ffprobe, inputClip);
            Assert.Equal(320, probe.Width);
            Assert.Equal(180, probe.Height);
            Assert.True(probe.HasAudio);

            // 1. Live fast-seek PNG pipe preview
            byte[]? thumb = await engine.ExtractThumbnailBytesAsync(ffmpeg, inputClip, TimeSpan.FromSeconds(2.0));
            Assert.NotNull(thumb);
            Assert.True(thumb!.Length > 100);
            // Verify PNG signature bytes
            Assert.Equal(0x89, thumb[0]);
            Assert.Equal((byte)'P', thumb[1]);

            var env = new ToolEnvironmentStatus(
                workDir, ffmpeg, ffprobe, null, null, null,
                new EncoderSelection(GpuEncoderKind.Software, "libx264", ".mp4", "X264"),
                new EncoderSelection(GpuEncoderKind.Software, "libx265", ".mp4", "X265"),
                new[] { "libx264" });

            // 2. Single-segment DirectBlend on 60fps clip (must stay 3.0s, NOT 1.5s 2x speed!)
            string directOut = Path.Combine(workDir, "direct_blend.mp4");
            var directSettings = new RenderSettings
            {
                InputPath = inputClip,
                OutputPath = directOut,
                TrimStart = TimeSpan.FromSeconds(1.0),
                TrimEnd = TimeSpan.FromSeconds(4.0),
                FluidityMode = FluidityMode.DirectBlend,
                OutputFps = 60,
                QualityPreset = QualityPreset.VisuallyLosslessCq14
            };
            var directReceipt = await engine.RenderAsync(probe, directSettings, env);
            Assert.True(File.Exists(directReceipt.OutputPath));
            var directProbe = await engine.ProbeAsync(ffprobe, directOut);
            Assert.True(directProbe.HasAudio);
            Assert.InRange(directProbe.Duration.TotalSeconds, 2.85, 3.15);

            // 3. Multi-segment render with BOM-free chunks.txt + 10ms micro-fade audio stitch
            string multiOut = Path.Combine(workDir, "multi_cut.mp4");
            var multiSettings = new RenderSettings
            {
                InputPath = inputClip,
                OutputPath = multiOut,
                KeptSegments = new[] { TimeRange.FromSeconds(0.5, 2.0), TimeRange.FromSeconds(3.5, 5.0) },
                FluidityMode = FluidityMode.NoInterpolation,
                OutputFps = 60,
                QualityPreset = QualityPreset.VisuallyLosslessCq14
            };
            var multiReceipt = await engine.RenderAsync(probe, multiSettings, env);
            Assert.True(File.Exists(multiReceipt.OutputPath));
            Assert.Equal(2, multiReceipt.KeptSegmentCount);
            var multiProbe = await engine.ProbeAsync(ffprobe, multiOut);
            Assert.True(multiProbe.HasAudio);
            Assert.InRange(multiProbe.Duration.TotalSeconds, 2.85, 3.15);
        }
        finally
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
        }
    }

    [Fact]
    public void BuildDefaultOutputPath_UsesCustomFolderWhenSet_AndDefaultsToInputFolderOtherwise()
    {
        string inputDir = Path.Combine(Path.GetTempPath(), "muwani_src_dir");
        string customDir = Path.Combine(Path.GetTempPath(), "muwani_custom_out");
        string inputClip = Path.Combine(inputDir, "clutch.mp4");
        var settings = new RenderSettings
        {
            InputPath = inputClip,
            OutputPath = string.Empty,
            OutputFps = 60,
            FluidityMode = FluidityMode.Blend480Fps8x,
            QualityPreset = QualityPreset.VisuallyLosslessCq14
        };
        var encoder = new EncoderSelection(GpuEncoderKind.Nvenc, "h264_nvenc", ".mp4", "NVENC");

        string defaultPath = EncoderCommandBuilder.BuildDefaultOutputPath(inputClip, settings, encoder, null);
        Assert.Equal(Path.Combine(inputDir, "clutch_muwani_60fps.mp4"), defaultPath);

        string whitespacePath = EncoderCommandBuilder.BuildDefaultOutputPath(inputClip, settings, encoder, "   ");
        Assert.Equal(Path.Combine(inputDir, "clutch_muwani_60fps.mp4"), whitespacePath);

        string customPath = EncoderCommandBuilder.BuildDefaultOutputPath(inputClip, settings, encoder, customDir);
        Assert.Equal(Path.Combine(Path.GetFullPath(customDir), "clutch_muwani_60fps.mp4"), customPath);
    }

    [Fact]
    public void UserSettingsStore_PersistsClearsAndFallsBackWhenDirectoryRemoved()
    {
        string workDir = Path.Combine(Path.GetTempPath(), $"muwani_settings_{Guid.NewGuid():N}");
        string targetDir = Path.Combine(workDir, "renders");
        string settingsFile = Path.Combine(workDir, "settings.json");

        try
        {
            Directory.CreateDirectory(targetDir);

            // Initially unset
            Assert.Null(UserSettingsStore.LoadOutputDirectory(settingsFile));

            // Save & load existing folder
            UserSettingsStore.SaveOutputDirectory(targetDir, settingsFile);
            Assert.Equal(Path.GetFullPath(targetDir), UserSettingsStore.LoadOutputDirectory(settingsFile));

            // Reject invalid control characters
            Assert.Throws<ArgumentException>(() => UserSettingsStore.SaveOutputDirectory(targetDir + "\n", settingsFile));

            // If saved directory disappears, gracefully fall back to null (default)
            Directory.Delete(targetDir);
            Assert.Null(UserSettingsStore.LoadOutputDirectory(settingsFile));

            // Recreate, save, then explicitly clear back to default
            Directory.CreateDirectory(targetDir);
            UserSettingsStore.SaveOutputDirectory(targetDir, settingsFile);
            Assert.Equal(Path.GetFullPath(targetDir), UserSettingsStore.LoadOutputDirectory(settingsFile));

            UserSettingsStore.SaveOutputDirectory(null, settingsFile);
            Assert.Null(UserSettingsStore.LoadOutputDirectory(settingsFile));
        }
        finally
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
        }
    }
}
