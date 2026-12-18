# SPARK RECORDER

**Spark Recorder** is a native Windows 11 desktop screen recording studio built with **C# / .NET 8**, **WinUI 3 (Windows App SDK)**, **Direct3D 11**, **Windows Graphics Capture API**, **DXGI Desktop Duplication API**, **WASAPI**, **FFmpeg**, and **SQLite**.

It is a true native Windows x64 application — no Electron, no web wrapper, and no browser UI.

---

## Features

### Screen Capture Engine (`SparkRecorder.Capture`)
- **6 Capture Modes**: Full Screen, Select Area (interactive resizable overlay), Custom Region, Specific Window, Application Window, and Multiple Display spanning.
- **Dual Native GPU Capture Backends + Fallback**:
  - **Windows Graphics Capture (WGC)** via `GraphicsCaptureItem` + `Direct3D11CaptureFramePool` (hardware D3D11).
  - **DXGI Desktop Duplication API** via `IDXGIOutput1.DuplicateOutput` (Direct3D 11).
  - **GDI Multi-Display / Fallback** for seamless virtual-desktop multi-monitor spanning and ultra-reliable fallback.
- **Zero-Allocation Frame Pooling**: Pooled BGRA frame buffers (`ArrayPool<byte>`) and bounded asynchronous `Channel<T>` queuing to keep CPU & RAM low and UI 100% responsive.

### Video Encoding & Hardware Acceleration (`SparkRecorder.Encoder`)
- **Resolutions**: Original Display, 480p, 720p, 1080p, 1440p, 4K UHD.
- **Frame Rates**: 15, 24, 30, 50, 60, 90, 120 FPS.
- **Formats & Codecs**: MP4, MKV, MOV, AVI with H.264, H.265 (HEVC), and AV1 (when supported).
- **Quality Presets**: Low, Medium, High, Ultra, and Custom Bitrate (kbps).
- **Automatic GPU Hardware Encoder Detection & Fallback**: Probes and verifies **NVIDIA NVENC**, **Intel Quick Sync (QSV)**, **AMD AMF**, and **Windows Media Foundation**, falling back cleanly to software `libx264`/`libx265`/`libsvtav1`.

### WASAPI Audio Studio (`SparkRecorder.Audio`)
- System Audio loopback (`WasapiLoopbackCapture` with silent clock-keeper for rock-solid A/V sync), Microphone capture (`WasapiCapture`), or System + Microphone.
- Device selection for System Audio, Microphone, and Monitoring Output.
- Adjustable Microphone Input Volume (0–200%), Live Microphone Monitoring, real-time Dual Audio Level Meters, live Mute/Unmute during recording, and **Separate Audio Tracks** (Mixed + System + Microphone tracks in MP4/MKV/MOV).

### Floating Controls, Hotkeys, Webcam & Annotations (`SparkRecorder.App`)
- **Floating Recording Control Bar**: Draggable always-on-top toolbar (excluded from capture via `SetWindowDisplayAffinity`) with Start, Pause, Resume, Stop, Screenshot, Mute Mic, Mute System, Annotate, Webcam, plus live Timer, FPS, Resolution, File Size, and Audio Status.
- **Customizable Global Hotkeys**: Native Win32 `RegisterHotKey` — `F9` (Start/Stop), `F10` (Pause/Resume), `F11` (Screenshot).
- **Webcam Overlay**: Live WinRT `MediaCapture` floating resizable overlay with Circular or Rounded Rectangle frame, corner/drag positioning, size, mirror, and border color/thickness controls.
- **Transparent Screen Annotation Overlay**: Draw live during recording with Pen, Highlighter, Arrow, Rectangle, Circle, Text, auto-fading Laser Pointer, and Eraser.
- **System Tray Integration**: Minimize to System Tray with context menu and desktop notifications.

### Screenshots, Library & Video Tools
- **Screenshot System** (`SparkRecorder.Screenshots`): Full Screen, Selected Area, and Active Window screenshots saved as PNG, JPG, or BMP with instant Preview, Copy to Clipboard, and Save As.
- **Recording History** (`SparkRecorder.Storage`): SQLite-backed library with FFmpeg thumbnail previews, Search, Sort, Rename (updates disk + DB), Delete, Open File Location, and Double-Click to Play.
- **Video Tools** (`SparkRecorder.VideoTools`): FFmpeg-powered Trim Video, Crop Video, Extract Audio (MP3/WAV/AAC/FLAC), Convert Format, Compress Video, and Merge Recordings with live progress & cancellation.
- **Settings & Auto-Update Architecture** (`SparkRecorder.Settings`): SQLite-backed preferences, Windows Startup registry integration, Dark/Light/System theme, Accent Color customization, Automatic File Naming templates, and release manifest update checker.

---

## Modular Solution Architecture

```text
SparkRecorder.sln
├── src/
│   ├── SparkRecorder.Core          # Shared domain models, interfaces, logging, formatters
│   ├── SparkRecorder.Settings      # SQLite settings store, startup registry, update service
│   ├── SparkRecorder.Storage       # SQLite recording history repository & storage metrics
│   ├── SparkRecorder.Capture       # WGC, DXGI Desktop Duplication, D3D11, GDI & Webcam capture
│   ├── SparkRecorder.Audio         # WASAPI loopback, microphone, monitoring & level meters
│   ├── SparkRecorder.Encoder       # FFmpeg locator, GPU encoder prober, streaming encoder & orchestrator
│   ├── SparkRecorder.Screenshots   # Full screen, area & active window capture (PNG/JPG/BMP)
│   ├── SparkRecorder.VideoTools    # FFmpeg Trim, Crop, Extract Audio, Convert, Compress, Merge
│   └── SparkRecorder.App           # Native WinUI 3 desktop UI, overlays, hotkeys & system tray
├── tests/
│   └── SparkRecorder.Tests         # xUnit unit & end-to-end integration test suite
└── installer/
    ├── generate-assets.ps1         # Brand camera-spark icon (.ico) & PNG asset generator
    ├── SparkRecorder.wxs           # WiX v5 Windows MSI installer definition
    ├── build-msi.ps1               # Builds production win-x64 MSI installer
    ├── build-portable.ps1          # Builds self-contained win-x64 portable folder & ZIP
    └── uninstall-spark.ps1         # Clean MSI, startup registry & optional data uninstaller
```

---

## Prerequisites

- **Windows 10 (build 19041+) or Windows 11 (x64)**
- **.NET 8 SDK (8.0.400+)**
- **Windows 10/11 SDK** (included with Visual Studio / Build Tools for MSIX `makeappx.exe` & `signtool.exe`)
- **FFmpeg** (`ffmpeg.exe` & `ffprobe.exe`):
  - Install via WinGet: `winget install --id Gyan.FFmpeg.Essentials -e`
  - Or place `ffmpeg.exe` and `ffprobe.exe` in `./ffmpeg/` next to `SparkRecorder.exe`.

---

## Building, Running, and Testing

### Build Full Solution (x64)
```powershell
dotnet build SparkRecorder.sln -c Release -p:Platform=x64
```

### Run Spark Recorder
```powershell
dotnet run --project src\SparkRecorder.App\SparkRecorder.App.csproj -c Release -p:Platform=x64
```

### Run Automated Test Suite
```powershell
dotnet test tests\SparkRecorder.Tests\SparkRecorder.Tests.csproj -c Debug -p:Platform=x64
```

---

## Creating Production Installers (v1.5.0)

### 1. Build Windows MSI Installer (Recommended – x64 + Bundled FFmpeg)
Requires WiX Toolset v5 (`dotnet tool install --global wix`):
```powershell
powershell -ExecutionPolicy Bypass -File .\installer\build-msi.ps1 -Configuration Release -Version 1.5.0
```
Output:
- `dist\SparkRecorder-1.5.0-x64.msi` (installs to `C:\Program Files\Spark Recorder`, creates Start Menu & Desktop shortcuts, registers native Windows Apps & Features uninstaller, supports seamless Major Upgrades)

### 2. Build Portable Version (Self-Contained win-x64 + Bundled FFmpeg)
```powershell
powershell -ExecutionPolicy Bypass -File .\installer\build-portable.ps1 -Configuration Release -Version 1.5.0
```
Output:
- `dist\SparkRecorder-Portable-win-x64\SparkRecorder.exe` (includes `portable.marker` so settings & DB stay in `.\Data\`)
- `dist\SparkRecorder-1.5.0-Portable-win-x64.zip`

### 3. Uninstall Spark Recorder
Uninstall directly from **Windows Settings → Apps → Installed apps → Spark Recorder**, or via script:
```powershell
powershell -ExecutionPolicy Bypass -File .\installer\uninstall-spark.ps1
```
Pass `-RemoveUserData` to also delete `%LocalAppData%\SparkRecorder`.
