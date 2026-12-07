# MuwaniFrames

Lightweight Windows app for smooth 480fps-look frame blending (RIFE + `tmix`), quick timeline cutting, and GPU-accelerated clip exports. Runs 100% locally.

**[Download latest `.exe`](https://github.com/chryow/MuwaniFrames/releases/latest)**

## Setup

1. Download `MuwaniFrames-win-x64.exe` from [Releases](https://github.com/chryow/MuwaniFrames/releases/latest) and put it in a folder.
2. Open it and click **`AUTO-SETUP`** once (downloads FFmpeg + RIFE into a `tools\` folder next to the `.exe`).
3. Drop in an `.mp4`, `.mkv`, or `.mov`, cut what you want, and hit **`RENDER CLIP`**.

## What Each Button Does

### Top Bar
- **Hardware Badge** (`[ ● NVENC · RIFE READY ]`) — shows your detected GPU encoder and RIFE status. Click it to show/hide the setup bar.
- **`AUTO-SETUP`** / **`GET RIFE-V4+`** — downloads and verifies FFmpeg + RIFE automatically into `tools\`.
- **`OPEN TOOLS/`** — opens the `tools\` folder if you want to drop in your own FFmpeg/RIFE builds.
- **`RE-CHECK`** — re-scans `tools\` and GPU encoders.

### Timeline & Cuts
- **`LOAD CLIP`** / **Preview Box** — browse for a clip, or just drag-and-drop a video anywhere on the window.
- **`SPLIT (B)`** — cuts the clip at the playhead (`B` or `S`).
- **`CUT/KEEP (DEL)`** — toggles the selected section between kept and cut (`Delete`, `Backspace`, or double-click a section). Drag any vertical cut line to adjust it.
- **`◄ -1F` / `+1F ►`** — steps the playhead ±1 frame (`←` / `→`, or hold `Shift` for ±0.5s).
- **`UNDO`** (`Ctrl+Z`) / **`RESET`** — undo last edit, or clear all cuts back to the full clip.

### Fluidity Engine
- **`480FPS BLEND (8X)`** — RIFE 8× interpolation + frame blend for the classic ultra-smooth look.
- **`240FPS BLEND (4X)`** — faster RIFE 4× interpolation + frame blend.
- **`DIRECT BLEND`** — blends source frames without RIFE (auto-used on 240fps+ source clips too).
- **`NO INTERPOLATION`** — turns off blending for clean trims/cuts only.
- **`VEGAS` / `GAUSSIAN` / `EQUAL`** — frame-blending weight curves (`VEGAS` = crisp trail, `GAUSSIAN` = softer cinematic, `EQUAL` = flat even blend).
- **`BLUR INTENSITY` (`0.50` – `1.50`)** — lower is sharper, higher is heavier motion blur.
- **`OUTPUT FPS` (`60` / `120`)** — final constant framerate (locked to `60` on Discord/Share size caps).

### Output Quality
- **`VISUALLY LOSSLESS CQ14`** — default high-quality GPU encode (`NVENC` / `AMF` / `QSV`, CPU fallback).
- **`TRUE LOSSLESS`** — NVENC lossless `.mp4` (or `FFV1` `.mkv` on non-NVIDIA GPUs).
- **`DISCORD 9.5 MB` / `SHARE 25 MB`** — auto-calculates bitrate to fit under the upload cap (steps down to 720p only if needed).
- **`INSTANT COPY`** — fast `-c copy` single-clip trim with no re-encoding (auto-switches to CQ14 if you have multiple cuts).
- **`H.264` / `HEVC`** — output video codec.
- **`1440p UPSCALE (YT VP9)`** — upscales 1080p clips to 1440p so YouTube assigns a higher-bitrate encoder.

### Render Bar
- **`OUTPUT FOLDER`** — pick where rendered videos are saved (remembers your choice; if not set, saves next to the original clip).
- **`DEFAULT`** — clears the custom output folder and goes back to saving next to the original clip.
- **`RENDER CLIP`** — starts rendering (never overwrites the original file).
- **`CANCEL`** — stops FFmpeg/RIFE immediately and deletes temp files.
- **`OPEN FOLDER`** — opens File Explorer with your rendered clip highlighted.

## Notes
- Updating is just replacing the `.exe` next to your existing `tools\` folder.
- Since the `.exe` isn't code-signed, Windows SmartScreen may pop up on first launch (**More info → Run anyway**). Checksums are in `SHA256SUMS.txt` on every release.
- Logs go to `%LocalAppData%\MuwaniFrames\logs\`.

<details>
<summary>Build from source</summary>

```bash
dotnet test MuwaniFrames.Tests/MuwaniFrames.Tests.csproj
dotnet build MuwaniFrames.sln -c Release
```

</details>
