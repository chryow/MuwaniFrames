using System.IO.Compression;

namespace VelvetClip.Core.Engine;

/// <summary>
/// Automated portable binary download & extraction helper for FFmpeg and rife-ncnn-vulkan into tools/.
/// </summary>
public static class DependencyDownloader
{
    public const string FfmpegEssentialsUrl =
        "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    public const string RifeVulkanReleaseUrl =
        "https://github.com/nihui/rife-ncnn-vulkan/releases/download/20221029/rife-ncnn-vulkan-20221029-windows.zip";

    public static string GetManualSetupInstructions(string toolsDirectory) =>
        $"Place portable binaries into:\n{toolsDirectory}\n\n" +
        "1. FFmpeg (ffmpeg.exe + ffprobe.exe):\n" +
        "   https://www.gyan.dev/ffmpeg/builds/ (release-essentials.zip)\n\n" +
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
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VelvetClip/1.0");

        if (!currentStatus.IsFfmpegReady)
        {
            await DownloadAndExtractFfmpegAsync(http, currentStatus.ToolsDirectory, progress, logger, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!currentStatus.IsRifeReady)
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
        string tempZip = Path.Combine(Path.GetTempPath(), $"velvetclip_ffmpeg_{Guid.NewGuid():N}.zip");
        try
        {
            logger?.Info($"Downloading FFmpeg portable archive from {FfmpegEssentialsUrl}");
            await DownloadFileAsync(http, FfmpegEssentialsUrl, tempZip, "DOWNLOADING FFMPEG", progress, ct)
                .ConfigureAwait(false);

            progress?.Report("EXTRACTING FFMPEG + FFPROBE...");
            using var archive = ZipFile.OpenRead(tempZip);
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                string name = Path.GetFileName(entry.FullName);
                if (name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                {
                    string dest = Path.Combine(toolsDir, name);
                    entry.ExtractToFile(dest, overwrite: true);
                }
            }

            logger?.Info("FFmpeg & FFprobe extracted to tools/ successfully.");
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
        string tempZip = Path.Combine(Path.GetTempPath(), $"velvetclip_rife_{Guid.NewGuid():N}.zip");
        try
        {
            logger?.Info($"Downloading rife-ncnn-vulkan from {RifeVulkanReleaseUrl}");
            await DownloadFileAsync(http, RifeVulkanReleaseUrl, tempZip, "DOWNLOADING RIFE-VULKAN", progress, ct)
                .ConfigureAwait(false);

            progress?.Report("EXTRACTING RIFE + MODELS...");
            string modelsRoot = Path.Combine(toolsDir, "models");
            Directory.CreateDirectory(modelsRoot);

            using var archive = ZipFile.OpenRead(tempZip);
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                string normalized = entry.FullName.Replace('\\', '/');
                string fileName = Path.GetFileName(normalized);

                if (fileName.Equals("rife-ncnn-vulkan.exe", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals("vcomp140.dll", StringComparison.OrdinalIgnoreCase))
                {
                    entry.ExtractToFile(Path.Combine(toolsDir, fileName), overwrite: true);
                }
                else if (normalized.Contains("/rife-v4.6/", StringComparison.OrdinalIgnoreCase) ||
                         normalized.Contains("/rife-v4", StringComparison.OrdinalIgnoreCase))
                {
                    // Preserve model folder name inside tools/models/<model-dir>/
                    var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    string? modelFolder = segments.FirstOrDefault(s => s.StartsWith("rife-v", StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrEmpty(modelFolder))
                    {
                        string destDir = Path.Combine(modelsRoot, modelFolder);
                        Directory.CreateDirectory(destDir);
                        entry.ExtractToFile(Path.Combine(destDir, fileName), overwrite: true);
                    }
                }
            }

            logger?.Info("rife-ncnn-vulkan & models extracted to tools/ successfully.");
        }
        finally
        {
            TryDeleteFile(tempZip);
        }
    }

    private static async Task DownloadFileAsync(
        HttpClient http,
        string url,
        string destinationPath,
        string label,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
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

            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            totalRead += read;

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
