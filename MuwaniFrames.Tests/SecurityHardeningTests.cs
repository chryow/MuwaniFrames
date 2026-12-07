using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MuwaniFrames.Core.Engine;
using Xunit;

namespace MuwaniFrames.Tests;

public sealed class SecurityHardeningTests
{
    [Fact]
    public async Task VerifyFileSha256Async_AcceptsMatchingHashAndRejectsMismatch()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"muwani_sha_test_{Guid.NewGuid():N}.bin");
        try
        {
            byte[] data = Encoding.UTF8.GetBytes("muwaniframes-integrity-test-payload");
            await File.WriteAllBytesAsync(tempFile, data);
            string expected = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

            await DependencyDownloader.VerifyFileSha256Async(tempFile, expected);

            string wrongHash = new string('0', 64);
            await Assert.ThrowsAsync<InvalidDataException>(
                () => DependencyDownloader.VerifyFileSha256Async(tempFile, wrongHash));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void EnsurePathWithinRoot_BlocksTraversalAndSiblingPrefixConfusion()
    {
        string root = Path.Combine(Path.GetTempPath(), $"muwani_root_{Guid.NewGuid():N}");
        string valid = DependencyDownloader.EnsurePathWithinRoot(Path.Combine(root, "models", "rife-v4.6", "flownet.bin"), root);
        Assert.StartsWith(Path.GetFullPath(root), valid);

        Assert.Throws<InvalidOperationException>(() =>
            DependencyDownloader.EnsurePathWithinRoot(Path.Combine(root, "..", "escaped.exe"), root));

        // Sibling directory sharing the same string prefix must still be blocked
        Assert.Throws<InvalidOperationException>(() =>
            DependencyDownloader.EnsurePathWithinRoot(root + "_sibling/payload.exe", root));
    }

    [Fact]
    public void ExtractRifeArchive_AllowlistsOnlyExpectedBinariesAndModelWeights()
    {
        string workDir = Path.Combine(Path.GetTempPath(), $"muwani_zip_test_{Guid.NewGuid():N}");
        string zipPath = Path.Combine(workDir, "rife.zip");
        string toolsDir = Path.Combine(workDir, "tools");
        Directory.CreateDirectory(workDir);

        try
        {
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                AddTextEntry(archive, "rife-ncnn-vulkan/rife-ncnn-vulkan.exe", "bin");
                AddTextEntry(archive, "rife-ncnn-vulkan/vcomp140.dll", "dll");
                AddTextEntry(archive, "rife-ncnn-vulkan/rife-v4.6/flownet.param", "param");
                AddTextEntry(archive, "rife-ncnn-vulkan/rife-v4.6/flownet.bin", "weights");
                // Unexpected files that MUST NOT be extracted
                AddTextEntry(archive, "rife-ncnn-vulkan/rife-v4.6/unexpected.exe", "nope");
                AddTextEntry(archive, "rife-ncnn-vulkan/rife-v4.6/script.bat", "nope");
                AddTextEntry(archive, "rife-ncnn-vulkan/../../outside.exe", "nope");
                AddTextEntry(archive, "rife-ncnn-vulkan/random.dll", "nope");
            }

            DependencyDownloader.ExtractRifeArchive(zipPath, toolsDir);

            Assert.True(File.Exists(Path.Combine(toolsDir, "rife-ncnn-vulkan.exe")));
            Assert.True(File.Exists(Path.Combine(toolsDir, "vcomp140.dll")));
            Assert.True(File.Exists(Path.Combine(toolsDir, "models", "rife-v4.6", "flownet.param")));
            Assert.True(File.Exists(Path.Combine(toolsDir, "models", "rife-v4.6", "flownet.bin")));

            Assert.False(File.Exists(Path.Combine(toolsDir, "models", "rife-v4.6", "unexpected.exe")));
            Assert.False(File.Exists(Path.Combine(toolsDir, "models", "rife-v4.6", "script.bat")));
            Assert.False(File.Exists(Path.Combine(toolsDir, "random.dll")));
            Assert.False(File.Exists(Path.Combine(workDir, "outside.exe")));
        }
        finally
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("http://example.com/video.mp4")]
    [InlineData("https://example.com/video.mp4")]
    [InlineData("concat:a.mp4|b.mp4")]
    [InlineData("pipe:0")]
    [InlineData("file:///etc/passwd")]
    [InlineData("clip\0.mp4")]
    public void ValidateLocalInputPath_RejectsProtocolUrisAndControlCharacters(string badInput)
    {
        Assert.Throws<ArgumentException>(() => VideoPipelineEngine.ValidateLocalInputPath(badInput));
    }

    [Fact]
    public void ValidateLocalInputPath_CanonicalizesExistingLocalFile()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"muwani_clip_{Guid.NewGuid():N}.mp4");
        try
        {
            File.WriteAllBytes(tempFile, new byte[] { 0x00, 0x01 });
            string canonical = VideoPipelineEngine.ValidateLocalInputPath(tempFile);
            Assert.Equal(Path.GetFullPath(tempFile), canonical);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void ToolLocator_DoesNotRecurseIntoUntrustedArbitrarySubdirectories()
    {
        string tempTools = Path.Combine(Path.GetTempPath(), $"muwani_tools_{Guid.NewGuid():N}");
        string untrustedNested = Path.Combine(tempTools, "downloads", "untrusted");
        Directory.CreateDirectory(untrustedNested);

        try
        {
            string exeSuffix = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
                System.Runtime.InteropServices.OSPlatform.Windows) ? ".exe" : string.Empty;
            string fakeBin = Path.Combine(untrustedNested, "muwani_custom_probe_tool" + exeSuffix);
            File.WriteAllText(fakeBin, "stub");

            // Should NOT discover binaries buried in arbitrary nested directories
            string? located = ToolLocator.LocateBinary("muwani_custom_probe_tool", tempTools);
            Assert.Null(located);

            // SHOULD discover binaries placed directly in tools/
            string allowedBin = Path.Combine(tempTools, "muwani_custom_probe_tool" + exeSuffix);
            File.WriteAllText(allowedBin, "stub");
            string? allowedLocated = ToolLocator.LocateBinary("muwani_custom_probe_tool", tempTools);
            Assert.Equal(Path.GetFullPath(allowedBin), allowedLocated);
        }
        finally
        {
            if (Directory.Exists(tempTools)) Directory.Delete(tempTools, recursive: true);
        }
    }

    [Fact]
    public void PinnedReleaseConstants_UseImmutableHttpsUrlsAndValid64HexSha256()
    {
        Assert.StartsWith("https://github.com/", DependencyDownloader.FfmpegEssentialsUrl);
        Assert.StartsWith("https://github.com/", DependencyDownloader.RifeVulkanReleaseUrl);
        Assert.Equal(64, DependencyDownloader.FfmpegExpectedSha256.Length);
        Assert.Equal(64, DependencyDownloader.RifeExpectedSha256.Length);
        Assert.Equal(32, Convert.FromHexString(DependencyDownloader.FfmpegExpectedSha256).Length);
        Assert.Equal(32, Convert.FromHexString(DependencyDownloader.RifeExpectedSha256).Length);
    }

    private static void AddTextEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }
}
