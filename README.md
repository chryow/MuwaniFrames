# MuwaniFrames

**MuwaniFrames** is a lightweight Windows 10/11 desktop video trimmer, high-FPS frame-blending smoother ("400fps+ look"), and GPU-accelerated encoder built in **C# (.NET 8 WinForms)** using the **Editorial E-Ink** design system.

## Features

- **480fps-Look Smooth Master (RIFE + Weighted `tmix` → 60/120fps CFR):**
  - Processes trimmed clips in **3-second temporal chunks** inside a temporary scratch directory, wiping chunk PNGs immediately after encoding to cap peak SSD usage under ~1–2 GB.
  - Supports **Vegas**, **Gaussian**, and **Equal** `tmix` weight curves with configurable **Blur Intensity** (`0.50` – `1.50`).
  - **Smart 240fps+ Shortcut:** Automatically skips RIFE when `ffprobe` detects a source clip already at 240fps+ and applies direct FFmpeg `tmix` frame blending.
  - Preserves synced original audio (`-c:a copy` or 320k AAC).
- **Quality & Export Profiles:**
  - **Visually Lossless CQ14 (Default):** Auto-detects `h264_nvenc` / `hevc_nvenc` (`-preset p7 -tune hq -rc vbr -cq 14 -b:v 0 -pix_fmt yuv420p -movflags +faststart`), falling back seamlessly to AMF, QSV, or `libx264 -crf 14`.
  - **True Lossless Master:** Uses NVENC `-tune lossless` or `ffv1` `.mkv` fallback.
  - **Discord 9.5 MB / Share 25 MB Cap:** Calculates exact video bitrate from trimmed duration, enforces 60fps CFR, and automatically steps 1080p → 720p only when video bitrate drops below 2.5 Mbps.
  - **Fast Trim Only:** Instant `-c copy` stream-copy trim or frame-accurate Visually Lossless trim, plus optional **1440p Upscale** for YouTube VP9/AV1 tier.
- **Portable Binaries & Guided Setup:**
  - Wraps `ffmpeg.exe`, `ffprobe.exe`, and `rife-ncnn-vulkan.exe` + `models/` (`rife-v4.6`+) from `./tools/` or `PATH`.
  - Includes a non-crashing Dependency Check strip with `OPEN TOOLS/` and one-click `AUTO-SETUP`.
  - All subprocesses run with `UseShellExecute = false` and `CreateNoWindow = true` (zero CMD window flashes) with full process-tree cancellation.

## Building & Testing

```bash
dotnet test MuwaniFrames.Tests/MuwaniFrames.Tests.csproj
dotnet build MuwaniFrames.sln -c Release
```
