using System.Runtime.InteropServices;

namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Resolves portable CLI binaries (ffmpeg, ffprobe, rife-ncnn-vulkan) and RIFE model folders
/// from ./tools/ next to the executable, with fallback to PATH.
/// </summary>
public static class ToolLocator
{
    public static string GetDefaultToolsDirectory(string? appBaseDirectory = null)
    {
        var baseDir = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? AppContext.BaseDirectory
            : appBaseDirectory;
        return Path.Combine(baseDir, "tools");
    }

    private static readonly string[] AllowedToolSubdirs =
    {
        "",
        "bin",
        "ffmpeg",
        Path.Combine("ffmpeg", "bin"),
        "rife",
        "rife-ncnn-vulkan"
    };

    public static string? LocateBinary(string binaryBaseName, string toolsDirectory)
    {
        bool isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        string fileName = isWindows && !binaryBaseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? binaryBaseName + ".exe"
            : binaryBaseName;

        // 1. Direct or known subdirectories inside local portable tools/ directory
        if (Directory.Exists(toolsDirectory))
        {
            string fullToolsRoot = Path.GetFullPath(toolsDirectory);
            foreach (var sub in AllowedToolSubdirs)
            {
                string candidate = Path.GetFullPath(
                    string.IsNullOrEmpty(sub)
                        ? Path.Combine(fullToolsRoot, fileName)
                        : Path.Combine(fullToolsRoot, sub, fileName));

                if (candidate.StartsWith(fullToolsRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        // 2. Fallback to system PATH
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    string candidate = Path.Combine(segment, fileName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Skip malformed PATH segments
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Locates the best available RIFE model folder (preferring rife-v4.6 or newer rife-v4.*).
    /// </summary>
    public static (string? ModelPath, string? ModelName) LocateRifeModel(string toolsDirectory, string? rifeBinaryPath)
    {
        var searchRoots = new List<string>();

        if (!string.IsNullOrWhiteSpace(rifeBinaryPath))
        {
            string? rifeDir = Path.GetDirectoryName(rifeBinaryPath);
            if (!string.IsNullOrWhiteSpace(rifeDir))
            {
                searchRoots.Add(Path.Combine(rifeDir, "models"));
                searchRoots.Add(rifeDir);
            }
        }

        searchRoots.Add(Path.Combine(toolsDirectory, "models"));
        searchRoots.Add(toolsDirectory);

        var candidates = new List<string>();
        foreach (var root in searchRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                // Bounded top-level scan under known model roots only
                foreach (var dir in Directory.EnumerateDirectories(root, "rife*", SearchOption.TopDirectoryOnly))
                {
                    if (ContainsModelWeights(dir))
                    {
                        candidates.Add(dir);
                    }
                }

                // Also allow a flat models/ folder containing flownet.param directly
                if (ContainsModelWeights(root))
                {
                    candidates.Add(root);
                }
            }
            catch
            {
                // Ignore directory traversal errors
            }
        }

        if (candidates.Count == 0)
        {
            return (null, null);
        }

        // Rank models: prefer rife-v4.6+, then highest version string
        string best = candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(ScoreModelDirectory)
            .ThenByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .First();

        return (best, Path.GetFileName(best));
    }

    private static bool ContainsModelWeights(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.param", SearchOption.TopDirectoryOnly).Any() &&
                   Directory.EnumerateFiles(directory, "*.bin", SearchOption.TopDirectoryOnly).Any();
        }
        catch
        {
            return false;
        }
    }

    public static bool IsRifeV4OrNewerModel(string? modelNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(modelNameOrPath))
        {
            return false;
        }

        string name = Path.GetFileName(
            modelNameOrPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name))
        {
            name = modelNameOrPath;
        }

        // Matches rife-v4, rife-v4.6, rife-v4.15, rife-v4.26, rife-v5+, etc.
        // Rejects legacy 2x-only models such as rife-v2.3, rife-v3.1, rife-HD, rife-UHD, rife-anime.
        var match = System.Text.RegularExpressions.Regex.Match(
            name,
            @"rife[-_]?v(\d+)(?:\.(\d+))?",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        return match.Success &&
               int.TryParse(match.Groups[1].Value, out int major) &&
               major >= 4;
    }

    private static int ScoreModelDirectory(string dir)
    {
        string name = Path.GetFileName(dir).ToLowerInvariant();
        if (name.Contains("v4.26") || name.Contains("v4.25") || name.Contains("v4.22") || name.Contains("v4.20"))
            return 100;
        if (name.Contains("v4.18") || name.Contains("v4.16") || name.Contains("v4.15"))
            return 90;
        if (name.Contains("v4.6"))
            return 80;
        if (IsRifeV4OrNewerModel(name))
            return 70;
        return 50;
    }

    public static async Task<ToolEnvironmentStatus> InspectEnvironmentAsync(
        string? appBaseDirectory = null,
        CancellationToken cancellationToken = default)
    {
        string toolsDir = GetDefaultToolsDirectory(appBaseDirectory);
        string? ffmpeg = LocateBinary("ffmpeg", toolsDir);
        string? ffprobe = LocateBinary("ffprobe", toolsDir);
        string? rife = LocateBinary("rife-ncnn-vulkan", toolsDir);
        var (modelPath, modelName) = LocateRifeModel(toolsDir, rife);

        IReadOnlyList<string> availableEncoders = Array.Empty<string>();
        if (!string.IsNullOrWhiteSpace(ffmpeg))
        {
            try
            {
                var spec = EncoderCommandBuilder.BuildListEncodersCommand(ffmpeg);
                var result = await ProcessRunner.RunBufferedAsync(spec, cancellationToken).ConfigureAwait(false);
                if (result.ExitCode == 0)
                {
                    var listed = EncoderCommandBuilder.ParseEncoderListOutput(result.StdOut);
                    // Probe hardware encoders with a 1-frame nullsrc sanity check so we only report
                    // NVENC/AMF/QSV READY when the user's GPU driver actually supports it.
                    availableEncoders = await FilterWorkingHardwareEncodersAsync(ffmpeg, listed, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch
            {
                availableEncoders = Array.Empty<string>();
            }
        }

        var h264Enc = EncoderCommandBuilder.SelectEncoder(availableEncoders, VideoCodec.H264, QualityPreset.VisuallyLosslessCq14);
        var hevcEnc = EncoderCommandBuilder.SelectEncoder(availableEncoders, VideoCodec.Hevc, QualityPreset.VisuallyLosslessCq14);

        return new ToolEnvironmentStatus(
            ToolsDirectory: toolsDir,
            FfmpegPath: ffmpeg,
            FfprobePath: ffprobe,
            RifePath: rife,
            RifeModelPath: modelPath,
            RifeModelName: modelName,
            DetectedH264Encoder: h264Enc,
            DetectedHevcEncoder: hevcEnc,
            AvailableEncoders: availableEncoders);
    }

    private static async Task<IReadOnlyList<string>> FilterWorkingHardwareEncodersAsync(
        string ffmpegPath,
        IReadOnlyList<string> listed,
        CancellationToken cancellationToken)
    {
        var working = new List<string>();
        string[] hwCandidates = { "h264_nvenc", "hevc_nvenc", "h264_amf", "hevc_amf", "h264_qsv", "hevc_qsv" };

        foreach (var enc in listed)
        {
            if (!hwCandidates.Contains(enc, StringComparer.OrdinalIgnoreCase))
            {
                working.Add(enc);
                continue;
            }

            var probeSpec = new ProcessCommandSpec(
                ffmpegPath,
                new[]
                {
                    "-hide_banner",
                    "-loglevel", "error",
                    "-f", "lavfi",
                    "-i", "color=c=black:s=256x256:d=0.04",
                    "-frames:v", "1",
                    "-pix_fmt", "yuv420p",
                    "-c:v", enc,
                    "-f", "null",
                    "-"
                });

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));
                var res = await ProcessRunner.RunBufferedAsync(probeSpec, timeoutCts.Token).ConfigureAwait(false);
                if (res.ExitCode == 0)
                {
                    working.Add(enc);
                }
            }
            catch
            {
                // Hardware encoder unavailable on this GPU/driver — fall through cleanly
            }
        }

        return working;
    }
}
