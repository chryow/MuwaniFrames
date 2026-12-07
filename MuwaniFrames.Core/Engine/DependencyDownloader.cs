using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Automated portable binary download & extraction helper for FFmpeg and rife-ncnn-vulkan into tools/,
/// hardened with pinned immutable release URLs, SHA-256 verification, bounded streaming/extraction limits,
/// file-type allowlisting, and canonical Zip-Slip path containment checks.
/// </summary>
public static partial class DependencyDownloader
{
    public const string FfmpegEssentialsUrl =
        "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip";

    public const string FfmpegExpectedSha256 =
        "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd";

    public const string RifeVulkanReleaseUrl =
        "https://github.com/nihui/rife-ncnn-vulkan/releases/download/20221029/rife-ncnn-vulkan-20221029-windows.zip";

    public const string RifeExpectedSha256 =
        "d8e4d772d26cd8006ef0ad0bc82eb191b53c68677d1ae2f42506d74cbbbea606";

    public const long MaxDownloadBytes = 600L * 1024 * 1024;          // 600 MiB download ceiling
    public const long MaxSingleExtractedBytes = 300L * 1024 * 1024;   // 300 MiB per extracted entry
    public const long MaxTotalExtractedBytes = 1200L * 1024 * 1024;   // 1.2 GiB total extracted ceiling

    [GeneratedRegex(@"^rife-v[0-9a-zA-Z._-]+$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex SafeModelFolderRegex();

    public static string GetManualSetupInstructions(string toolsDirectory) =>
        $"Place portable binaries into:\n{toolsDirectory}\n\n" +
        "1. FFmpeg (ffmpeg.exe + ffprobe.exe):\n" +
        "   https://github.com/GyanD/codexffmpeg/releases\n\n" +
        "2. RIFE Vulkan (rife-ncnn-vulkan.exe + rife-v4.6/ model folder):\n" +
        "   https://github.com/nihui/rife-ncnn-vulkan/releases\n";

    public static async Task InstallMissingToolsAsync(
        ToolEnvironmentStatus currentStatus,
        IProgress<string>? progress,
        AppLogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(currentStatus.ToolsDirectory);
        using var http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MuwaniFrames/1.2");

        if (!currentStatus.IsFfmpegReady)
        {
            await DownloadAndExtractFfmpegAsync(http, currentStatus.ToolsDirectory, progress, logger, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!currentStatus.IsRifeArbitraryFpsReady)
        {
            await DownloadAndExtractRifeAsync(http, currentStatus.ToolsDirectory, progress, logger, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task DownloadAndExtractFfmpegAsync(
        HttpClient http,
        string toolsDir,
        IProgress<string>? progress,
        AppLogger? logger,
        CancellationToken ct)
    {
        string tempZip = Path.Combine(Path.GetTempPath(), $"muwaniframes_ffmpeg_{Guid.NewGuid():N}.zip");
        try
        {
            logger?.Info($"Downloading pinned FFmpeg portable archive from {FfmpegEssentialsUrl}");
            await DownloadFileAsync(http, FfmpegEssentialsUrl, tempZip, "DOWNLOADING FFMPEG", MaxDownloadBytes, progress, ct)
                .ConfigureAwait(false);

            progress?.Report("VERIFYING FFMPEG SHA-256...");
            await VerifyFileSha256Async(tempZip, FfmpegExpectedSha256, ct).ConfigureAwait(false);

            progress?.Report("EXTRACTING FFMPEG + FFPROBE...");
            ExtractFfmpegArchive(tempZip, toolsDir, ct);

            logger?.Info("FFmpeg & FFprobe verified and extracted to tools/ successfully.");
        }
        finally
        {
            TryDeleteFile(tempZip);
        }
    }

    private static async Task DownloadAndExtractRifeAsync(
        HttpClient http,
        string toolsDir,
        IProgress<string>? progress,
        AppLogger? logger,
        CancellationToken ct)
    {
        string tempZip = Path.Combine(Path.GetTempPath(), $"muwaniframes_rife_{Guid.NewGuid():N}.zip");
        try
        {
            logger?.Info($"Downloading pinned rife-ncnn-vulkan from {RifeVulkanReleaseUrl}");
            await DownloadFileAsync(http, RifeVulkanReleaseUrl, tempZip, "DOWNLOADING RIFE-VULKAN", MaxDownloadBytes, progress, ct)
                .ConfigureAwait(false);

            progress?.Report("VERIFYING RIFE SHA-256...");
            await VerifyFileSha256Async(tempZip, RifeExpectedSha256, ct).ConfigureAwait(false);

            progress?.Report("EXTRACTING RIFE + MODELS...");
            ExtractRifeArchive(tempZip, toolsDir, ct);

            logger?.Info("rife-ncnn-vulkan & models verified and extracted to tools/ successfully.");
        }
        finally
        {
            TryDeleteFile(tempZip);
        }
    }

    public static async Task VerifyFileSha256Async(string filePath, string expectedHexSha256, CancellationToken ct = default)
    {
        byte[] expectedBytes = Convert.FromHexString(expectedHexSha256.Trim());
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] actualBytes = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);

        if (!CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes))
        {
            string actualHex = Convert.ToHexString(actualBytes).ToLowerInvariant();
            throw new InvalidDataException(
                $"SHA-256 integrity check failed for {Path.GetFileName(filePath)}. Expected {expectedHexSha256.ToLowerInvariant()}, got {actualHex}.");
        }
    }

    public static void ExtractFfmpegArchive(string zipPath, string toolsDir, CancellationToken ct = default)
    {
        string fullToolsDir = Path.GetFullPath(toolsDir);
        Directory.CreateDirectory(fullToolsDir);

        long totalWritten = 0;
        bool extractedFfmpeg = false;
        bool extractedFfprobe = false;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            string normalized = entry.FullName.Replace('\\', '/');
            string fileName = Path.GetFileName(normalized);
            bool isFfmpeg = fileName.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase);
            bool isFfprobe = fileName.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase);
            if (!isFfmpeg && !isFfprobe)
            {
                continue;
            }

            string destPath = EnsurePathWithinRoot(Path.Combine(fullToolsDir, fileName), fullToolsDir);
            totalWritten += ExtractEntryBounded(entry, destPath, MaxSingleExtractedBytes, MaxTotalExtractedBytes - totalWritten, ct);
            if (isFfmpeg) extractedFfmpeg = true;
            if (isFfprobe) extractedFfprobe = true;
        }

        if (!extractedFfmpeg || !extractedFfprobe)
        {
            throw new InvalidDataException("FFmpeg archive did not contain both ffmpeg.exe and ffprobe.exe.");
        }
    }

    public static void ExtractRifeArchive(string zipPath, string toolsDir, CancellationToken ct = default)
    {
        string fullToolsDir = Path.GetFullPath(toolsDir);
        string fullModelsRoot = Path.GetFullPath(Path.Combine(fullToolsDir, "models"));
        Directory.CreateDirectory(fullToolsDir);
        Directory.CreateDirectory(fullModelsRoot);

        long totalWritten = 0;
        bool extractedExe = false;
        bool extractedModel = false;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            string normalized = entry.FullName.Replace('\\', '/');
            string fileName = Path.GetFileName(normalized);
            if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains(".."))
            {
                continue;
            }

            if (fileName.Equals("rife-ncnn-vulkan.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("vcomp140.dll", StringComparison.OrdinalIgnoreCase))
            {
                string destPath = EnsurePathWithinRoot(Path.Combine(fullToolsDir, fileName), fullToolsDir);
                totalWritten += ExtractEntryBounded(entry, destPath, MaxSingleExtractedBytes, MaxTotalExtractedBytes - totalWritten, ct);
                if (fileName.Equals("rife-ncnn-vulkan.exe", StringComparison.OrdinalIgnoreCase))
                {
                    extractedExe = true;
                }
            }
            else if (normalized.Contains("/rife-v4", StringComparison.OrdinalIgnoreCase))
            {
                // Allowlist only NCNN model weight files (.param and .bin)
                string ext = Path.GetExtension(fileName);
                if (!ext.Equals(".param", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".bin", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
                string? modelFolder = segments.FirstOrDefault(s => SafeModelFolderRegex().IsMatch(s));
                if (string.IsNullOrEmpty(modelFolder) || modelFolder.Contains(".."))
                {
                    continue;
                }

                string destDir = EnsurePathWithinRoot(Path.Combine(fullModelsRoot, modelFolder), fullModelsRoot);
                Directory.CreateDirectory(destDir);

                string destPath = EnsurePathWithinRoot(Path.Combine(destDir, fileName), fullModelsRoot);
                totalWritten += ExtractEntryBounded(entry, destPath, MaxSingleExtractedBytes, MaxTotalExtractedBytes - totalWritten, ct);
                extractedModel = true;
            }
        }

        if (!extractedExe || !extractedModel)
        {
            throw new InvalidDataException("RIFE archive did not contain rife-ncnn-vulkan.exe and rife-v4+ model weights.");
        }
    }

    public static string EnsurePathWithinRoot(string candidatePath, string rootDirectory)
    {
        string fullRoot = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string fullCandidate = Path.GetFullPath(candidatePath);

        if (!fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Blocked path traversal attempt outside {fullRoot}: {candidatePath}");
        }

        return fullCandidate;
    }

    private static long ExtractEntryBounded(
        ZipArchiveEntry entry,
        string destinationPath,
        long maxEntryBytes,
        long remainingTotalBytes,
        CancellationToken ct)
    {
        long limit = Math.Min(maxEntryBytes, Math.Max(0, remainingTotalBytes));
        if (entry.Length > limit)
        {
            throw new InvalidDataException($"Archive entry '{entry.FullName}' exceeds maximum allowed size ({limit} bytes).");
        }

        using var input = entry.Open();
        using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
        var buffer = new byte[81920];
        long written = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int read = input.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }

            written += read;
            if (written > limit)
            {
                output.Dispose();
                TryDeleteFile(destinationPath);
                throw new InvalidDataException($"Archive entry '{entry.FullName}' exceeded decompressed size limit ({limit} bytes).");
            }

            output.Write(buffer, 0, read);
        }

        return written;
    }

    private static async Task DownloadFileAsync(
        HttpClient http,
        string url,
        string destinationPath,
        string label,
        long maxBytes,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Only HTTPS download URLs are permitted.");
        }

        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        if (totalBytes.HasValue && totalBytes.Value > maxBytes)
        {
            throw new InvalidDataException($"Remote archive exceeds maximum permitted download size ({maxBytes / (1024 * 1024)} MB).");
        }

        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long totalRead = 0;
        var lastReport = DateTime.UtcNow;

        while (true)
        {
            int read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxBytes)
            {
                throw new InvalidDataException($"Download exceeded maximum permitted size ({maxBytes / (1024 * 1024)} MB).");
            }

            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

            if ((DateTime.UtcNow - lastReport).TotalMilliseconds >= 150)
            {
                lastReport = DateTime.UtcNow;
                double mb = totalRead / (1024.0 * 1024.0);
                if (totalBytes.HasValue && totalBytes.Value > 0)
                {
                    int pct = (int)Math.Clamp(totalRead * 100.0 / totalBytes.Value, 0, 100);
                    double totalMb = totalBytes.Value / (1024.0 * 1024.0);
                    progress?.Report($"{label} · {pct}% ({mb:0.0}/{totalMb:0.0} MB)");
                }
                else
                {
                    progress?.Report($"{label} · {mb:0.0} MB");
                }
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }
}
