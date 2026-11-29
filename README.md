# Lumina Media Server

A self-hosted, Jellyfin-like LAN media server built with **.NET 11 (ASP.NET Core + EF Core SQLite + SignalR)**, **React + TypeScript + Tailwind CSS**, a **hybrid GPU upscaling & transcoding pipeline** (**FFmpeg NVENC + Real-ESRGAN NCNN Vulkan**), an optional **AI Smart Classifier** (`llama.cpp` + Qwen 2.5 3B), a **Security-First Downloads Hub**, and **Distributed GPU Compute (`Lumina.Compute`)**.

## One-Command Bootstrap (Recommended)

### Windows (PowerShell / CMD)
Double-click **`install.cmd`** or run in PowerShell:
```powershell
# Full setup (Lumina Server + Compute + FFmpeg + Real-ESRGAN + yt-dlp)
.\install.ps1

# Include optional 2.1 GB local AI Classifier (Qwen 2.5 3B) & build standalone .exes
.\install.ps1 -WithSlm -Publish -Firewall

# Dedicated GPU Compute Node only (on a second gaming/GPU PC)
.\install.ps1 -Mode compute -WithSlm -Publish -Firewall
```

### Linux / macOS
```bash
chmod +x install.sh
./install.sh                  # Full install & build
./install.sh --with-slm --publish
./install.sh --mode compute --publish   # Dedicated GPU node only
```

## Quick Start
- **Web & Storage Server**: Run `start-lumina.cmd` (or `dist\Lumina\Lumina.Server.exe`), then open **`http://localhost:8096`** (or `http://<your-LAN-IP>:8096`).
- **Dedicated GPU Node (Optional)**: Run `dist\Lumina.Compute\Lumina.Compute.exe` on any GPU PC (`http://<gpu-pc>:8097`) and pair it inside **Settings → GPU Compute Nodes** using **Scan LAN**.
- **Single-PC Usage**: Only `Lumina.Server.exe` is needed — it embeds the full GPU compute engine in-process.

## Architecture
- `server/Lumina.Server`: .NET 11 Web API (`/api/v1`), OpenAPI (`/openapi/v1.json`), SignalR (`/hubs/events`), UDP LAN discovery (`7359`), HLS transcoder, Downloads Hub (`MonoTorrent` + qBittorrent bridge + `yt-dlp` + fail-closed VPN Guard), and Compute orchestration.
- `server/Lumina.Compute`: Standalone GPU Compute Node (`Lumina.Compute.exe`, HTTP `8097`, UDP `7360`) with its own dark-mode telemetry & ad-hoc upscaler dashboard.
- `server/Lumina.Compute.Core`: Shared `.NET 11` GPU upscaling, HLS, SLM, VRAM coordinator, and Wake-on-LAN engine library.
- `web/`: React 18 + Vite + TypeScript + Tailwind CSS cinema UI (builds into `server/Lumina.Server/wwwroot/`).
- `android-tv/`: Kotlin + Jetpack Compose for TV + Media3 ExoPlayer companion app scaffold.
- `server/Lumina.Tests`: xUnit automated test suite (media scanning, auth, streaming, Downloads security/VPN guard, and distributed GPU compute E2E).

## License
Released under the [MIT License](LICENSE). Intended for self-hosted, legally obtained media on a trusted LAN.

