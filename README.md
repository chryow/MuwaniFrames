# MuwaniFrames

**Buttery 480fps-look frame blending, DaVinci-style razor cutting, and GPU-accelerated exports — in one portable Windows app.**

[![Latest Release](https://img.shields.io/github/v/release/chryow/MuwaniFrames?label=Download&style=flat-square&color=1A1A1A)](https://github.com/chryow/MuwaniFrames/releases/latest)
[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-1A1A1A?style=flat-square)](https://github.com/chryow/MuwaniFrames/releases/latest)
[![GPU Accelerated](https://img.shields.io/badge/GPU-NVENC%20%7C%20AMF%20%7C%20QSV%20%7C%20Vulkan-C83E2B?style=flat-square)](#4-output-quality)
[![Local Only](https://img.shields.io/badge/Privacy-100%25%20Local-5A5A5A?style=flat-square)](#why-muwaniframes)

MuwaniFrames turns raw gameplay clips (ShadowPlay, OBS, Medal, Steam Recordings) into ultra-smooth high-FPS-style edits with synced audio, clean multi-cuts, and exact Discord / YouTube export profiles — no bloated editing suite, no subscriptions, and zero cloud uploads.

---

## Quick Start (30 Seconds)

1. **[Download `MuwaniFrames-win-x64.exe`](https://github.com/chryow/MuwaniFrames/releases/latest)** and place it in its own folder (for example, `Documents\MuwaniFrames\`).
2. Launch the app and click **`AUTO-SETUP`** once. MuwaniFrames automatically downloads, SHA-256-verifies, and sets up portable FFmpeg and RIFE Vulkan right beside the `.exe` in a `tools\` folder.
3. Drag and drop any `.mp4`, `.mkv`, or `.mov` clip onto the window, make any cuts you want on the timeline, and click **`RENDER CLIP`**.

> **Updating later?** Just replace `MuwaniFrames-win-x64.exe` next to your existing `tools\` folder — you never need to run Auto-Setup again.

---

## What Every Button Does

### 1. Top Bar & Tool Setup Strip

| Control | What it does |
| --- | --- |
| **Hardware Badge** (`[ ● NVENC · RIFE READY ]`) | Shows your detected GPU encoder (`NVENC`, `AMF`, `QSV`, or CPU fallback) and RIFE status. **Click the badge** anytime to show or hide the tool setup strip. |
| **`AUTO-SETUP`** / **`GET RIFE-V4+`** | One-click installer that downloads, SHA-256-verifies, and extracts portable FFmpeg + RIFE v4.6 into `tools\`. Automatically upgrades older 2×-only RIFE models if found. |
| **`OPEN TOOLS/`** | Opens the portable `tools\` folder in File Explorer if you want to inspect or drop in your own custom FFmpeg/RIFE builds. |
| **`RE-CHECK`** | Re-scans `tools\` and your GPU encoders without restarting the app. |

---

### 2. Clip Stage & Razor Timeline

Cut out dead air or stitch multiple highlights from one recording without losing a single frame of audio sync.

| Control | What it does |
| --- | --- |
| **Preview Box / `LOAD CLIP`** | Click either one to browse for a video, or drag-and-drop any `.mp4`, `.mkv`, or `.mov` anywhere onto the window. Scrubbing the timeline updates the live frame preview automatically. |
| **Timeline Track** | **Click or drag** anywhere to move the red playhead. **Drag any vertical cut line** left or right to fine-tune a split. **Double-click** any segment to flip it between **KEEP** (solid) and **CUT** (cross-hatched). |
| **`SPLIT (B)`** | Slices the timeline right at the playhead, just like a razor blade tool. |
| **`CUT/KEEP (DEL)`** | Marks the selected segment as **CUT** (skipped on export) or restores it to **KEEP**. Edits are completely non-destructive. |
| **`◄ -1F`** / **`+1F ►`** | Steps the playhead backward or forward by exactly 1 frame for pinpoint cuts. |
| **`UNDO`** | Reverts your last timeline action (split, cut/keep toggle, or boundary drag). |
| **`RESET`** | Clears all splits and restores the entire original clip. |
| **`PLAYHEAD` & `KEPT` Ledger** | Shows the exact playhead timestamp and how much total video (`KEPT` duration and clip count) will be in your final export. |

#### Keyboard Shortcuts

| Shortcut | Action |
| --- | --- |
| `B` or `S` | Split clip at playhead |
| `Delete` or `Backspace` | Toggle selected segment between Cut and Keep |
| `←` / `→` | Nudge playhead by ±1 frame |
| `Shift + ←` / `Shift + →` | Jump playhead by ±0.5 seconds |
| `Ctrl + Z` | Undo last timeline edit |

---

### 3. Fluidity Engine *(Left Column)*

Controls how MuwaniFrames creates the smooth high-FPS motion-blur look.

#### Interpolation Mode
| Option | What it does | Best for |
| --- | --- | --- |
| **`480FPS BLEND (8X)`** | Interpolates frames with RIFE AI up to 480fps, then blends them down to 60/120fps. | Standard 60fps gameplay clips when you want the signature silky montage feel. |
| **`240FPS BLEND (4X)`** | Interpolates frames 4× with RIFE AI before blending down. | Faster renders with a clean, slightly lighter motion-blur look. |
| **`DIRECT BLEND`** | Skips AI interpolation and blends source frames directly. | Clips already recorded at 240fps+, or quick subtle motion blur. |
| **`NO INTERPOLATION`** | Turns off interpolation and frame blending completely. | Clean trimming, multi-cut stitching, Discord compression, or 1440p upscaling without motion blur. |

> **Smart 240fps+ Shortcut:** If your source clip is already 240fps or higher, MuwaniFrames automatically skips RIFE and blends your real frames directly — faster renders and cleaner motion.

#### Weight Curve & Blur Controls
| Control | What it does |
| --- | --- |
| **`VEGAS`** | Weighted curve inspired by Vegas Pro resampling — crisp leading motion with a smooth trailing blur. |
| **`GAUSSIAN`** | Smooth bell-curve blend centered on each frame for a natural, cinematic look. |
| **`EQUAL`** | Uniform average across all blended sub-frames for maximum silky smoothness. |
| **`BLUR INTENSITY` (`0.50` – `1.50`)** | Fine-tunes motion blur strength. Lower values (`0.50`–`0.85`) stay sharper; `1.00` is balanced; higher values (`1.20`–`1.50`) give heavier cinematic smear. |
| **`OUTPUT FPS` (`60` / `120`)** | Sets the final constant framerate (CFR) of your exported clip. *(Automatically locked to `60` on Discord/Share size-cap profiles so bitrate stays sharp.)* |

---

### 4. Output Quality *(Right Column)*

Controls compression quality, file size, codec, and resolution.

#### Export Profile
| Option | What it does |
| --- | --- |
| **`VISUALLY LOSSLESS CQ14`** *(Default)* | High-bitrate GPU encode (`NVENC` / `AMF` / `QSV`, with automatic `x264`/`x265` fallback). Virtually indistinguishable from raw footage while keeping file sizes practical for YouTube and sharing. |
| **`TRUE LOSSLESS`** | Mathematically lossless master (`NVENC` lossless `.mp4`, or `FFV1` `.mkv` on non-NVIDIA GPUs) for importing into After Effects, Premiere, or DaVinci Resolve. |
| **`DISCORD 9.5 MB`** | Automatically calculates exact video and audio bitrates so your clip fits under Discord's 10 MB upload limit. Automatically steps 1080p → 720p only when needed to avoid blocky compression. |
| **`SHARE 25 MB`** | Same smart bitrate targeting sized for 25 MB upload caps. |
| **`INSTANT COPY`** | Zero re-encoding (`-c copy`) instant trim for single-segment cuts. *(If you make multiple cuts, MuwaniFrames automatically switches to `VISUALLY LOSSLESS CQ14` so every cut stays frame-accurate.)* |

#### Codec & Upscale
| Control | What it does |
| --- | --- |
| **`H.264`** | Plays everywhere — Discord embeds, web browsers, phones, and every video editor. |
| **`HEVC`** | Better detail-per-megabyte (great for 1440p and fast-moving games). |
| **`1440p UPSCALE (YT VP9)`** | Upscales 1080p clips to 1440p with sharp Lanczos scaling so YouTube uses its higher-bitrate VP9/AV1 encoder instead of heavy 1080p compression. |
| **Live Estimate Line (`EST: ...`)** | Previews the exact encoder, target bitrate, resolution, and container before you render. |

---

### 5. Render Bar & Receipt Ledger

| Control | What it does |
| --- | --- |
| **`RENDER CLIP`** | Starts rendering and writes the finished video next to your original clip (your original file is never overwritten). |
| **`CANCEL`** | Immediately stops active FFmpeg/RIFE processes and deletes temporary scratch files. |
| **Progress Bar** | Displays the current stage, chunk/clip count, and live completion percentage. |
| **Receipt Ledger** | Summarizes your finished clip — filename, final file size, duration, bitrate, and total render time. |
| **`OPEN FOLDER`** | Opens File Explorer directly to your exported video with the file highlighted. |

---

## Why MuwaniFrames?

- **Segment-Isolated Multi-Cuts:** Each kept segment runs through RIFE + `tmix` independently before stitching, so AI interpolation never creates weird ghosting or morph frames across hard cuts — and audio joins get a clean 10ms micro-fade to eliminate clicks.
- **Locked VFR Audio Sync:** ShadowPlay and OBS clips with variable framerates are locked to exact constant framerate timelines before RIFE runs, keeping audio and video tight from start to finish.
- **Low SSD Footprint:** Long clips are processed in 3-second chunks and temporary PNG frames are deleted as each chunk finishes, keeping scratch disk usage minimal.
- **100% Local & Portable:** Everything runs locally on your machine with zero telemetry, zero accounts, and zero background services. Portable downloads are pinned and SHA-256 verified.

---

## FAQ

- **Where does `AUTO-SETUP` put FFmpeg and RIFE?**
  Inside a `tools\` folder right next to `MuwaniFrames-win-x64.exe` (nothing is added to your system `PATH` or Windows Registry).
- **Where are exported videos saved?**
  In the same folder as your input clip, with a descriptive suffix like `_muwani_60fps.mp4`, `_muwani_discord_60fps.mp4`, or `_trim.mp4`.
- **Windows SmartScreen popped up when opening the `.exe` — is that normal?**
  Yes. Because this is an independent open-source release without a paid code-signing certificate, Windows Defender SmartScreen may show *"Windows protected your PC"* on first launch. Click **More info → Run anyway**, and feel free to verify the executable against `SHA256SUMS.txt` on the Releases page.
- **Where are logs saved if something goes wrong?**
  `%LocalAppData%\MuwaniFrames\logs\muwaniframes.log` (and `crash.log` for unexpected errors).

---

<details>
<summary><strong>Building from Source (Developers)</strong></summary>

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
dotnet test MuwaniFrames.Tests/MuwaniFrames.Tests.csproj
dotnet build MuwaniFrames.sln -c Release
```

To publish a self-contained Windows x64 single-file binary:

```bash
dotnet publish MuwaniFrames/MuwaniFrames.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish/win-x64
```

</details>
