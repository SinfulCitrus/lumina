# Lumina Media Server

A self-hosted LAN media server built with **.NET 11 (ASP.NET Core + EF Core SQLite + SignalR)**, **React + TypeScript + Tailwind CSS**, a **hybrid GPU upscaling & transcoding pipeline** (**FFmpeg NVENC + Real-ESRGAN NCNN Vulkan**), an optional **AI Smart Classifier** (`llama.cpp` + Qwen 2.5 3B), a **Security-First Downloads Hub**, and **Distributed GPU Compute (`Lumina.Compute`)**.

## One-Command Bootstrap (Recommended)

### Windows (PowerShell / CMD)
Double-click **`install.cmd`** or run in PowerShell:
```powershell
# Full setup (Lumina Server + Compute + Storage + FFmpeg + Real-ESRGAN + yt-dlp)
.\install.ps1

# Include optional 2.1 GB local AI Classifier (Qwen 2.5 3B) & build standalone .exes
.\install.ps1 -WithSlm -Publish -Firewall

# Dedicated GPU Compute Node only (on a second gaming/GPU PC)
.\install.ps1 -Mode compute -WithSlm -Publish -Firewall

# Dedicated Storage Node only (on any spare PC/NAS box)
.\install.ps1 -Mode storage -Publish -Firewall
```

### Linux / macOS
```bash
chmod +x install.sh
./install.sh                  # Full install & build
./install.sh --with-slm --publish
./install.sh --mode compute --publish   # Dedicated GPU node only
./install.sh --mode storage --publish   # Dedicated Storage node only
```

## Quick Start
- **Web & Control Plane Server**: Run `start-lumina.cmd` (or `dist\Lumina\Lumina.Server.exe`), then open **`http://localhost:8096`** (or `http://<your-LAN-IP>:8096`).
- **Dedicated GPU Node (Optional)**: Run `dist\Lumina.Compute\Lumina.Compute.exe` on any GPU PC (`http://<gpu-pc>:8097`) and pair it inside **Settings → GPU Compute Nodes** using **Scan LAN**.
- **Dedicated Storage Node(s) (Optional)**: Run `dist\Lumina.Storage\Lumina.Storage.exe` on any PC/NAS box (`http://<storage-pc>:8098`) and pair it inside **Settings → Storage Nodes** using **Scan LAN**. Multiple storage nodes share one unified library without conflicts.
- **Single-PC Usage**: Only `Lumina.Server.exe` is needed — it embeds local storage and the full GPU compute engine in-process.

## Architecture
- `server/Lumina.Server`: .NET 11 Web API (`/api/v1`), OpenAPI (`/openapi/v1.json`), SignalR (`/hubs/events`), UDP LAN discovery (`7359`), HLS transcoder, Downloads Hub (`MonoTorrent` + qBittorrent bridge + `yt-dlp` + fail-closed VPN Guard), Compute orchestration, and Multi-Storage orchestration.
- `server/Lumina.Compute`: Standalone GPU Compute Node (`Lumina.Compute.exe`, HTTP `8097`, UDP `7360`) with its own dark-mode telemetry & ad-hoc upscaler dashboard.
- `server/Lumina.Compute.Core`: Shared `.NET 11` GPU upscaling, HLS, SLM, VRAM coordinator, and Wake-on-LAN engine library.
- `server/Lumina.Storage`: Standalone LAN Storage Node (`Lumina.Storage.exe`, HTTP `8098`, UDP `7361`) with local `FileSystemWatcher`, `ffprobe`, HMAC-signed streaming, and standalone drive/share dashboard.
- `server/Lumina.Storage.Core`: Shared `.NET 11` path guard, HMAC read/write token signer, drive probe, and media inspection library.

## Headless & Auto-Start
All three services (`Lumina.Server`, `Lumina.Compute`, `Lumina.Storage`) are headless ASP.NET Core services and can run without a monitor or console window:

- **Windows (Silent Startup / Boot Task)**:
  ```powershell
  .\scripts\install-autostart.ps1 -Service server           # Silent startup on sign-in
  .\scripts\install-autostart.ps1 -Service storage -BootTask # Run headless at boot (Admin)
  .\scripts\install-autostart.ps1 -Service all               # Install all published services
  ```
- **Linux (`systemd`)**:
  ```bash
  sudo ./scripts/install-systemd.sh --service server
  sudo ./scripts/install-systemd.sh --service compute
  sudo ./scripts/install-systemd.sh --service storage
  ```
- **Remote Headless Node Management**: Open `http://<node-ip>:8097` (Compute) or `http://<node-ip>:8098` (Storage) from any browser and unlock the dashboard using that node's Pairing Key (`compute-config.json` / `storage-config.json`).
- `web/`: React 18 + Vite + TypeScript + Tailwind CSS cinema UI (builds into `server/Lumina.Server/wwwroot/`).
- `android-tv/`: Kotlin + Jetpack Compose for TV + Media3 ExoPlayer companion app scaffold.
- `server/Lumina.Tests`: xUnit automated test suite (media scanning, auth, streaming, Downloads security/VPN guard, and distributed GPU compute E2E).

## License
Released under the [MIT License](LICENSE). Intended for self-hosted, legally obtained media on a trusted LAN.

