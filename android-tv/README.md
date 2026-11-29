# Lumina TV — Android TV Companion App

A Kotlin + **Jetpack Compose for TV** + **Media3 ExoPlayer** companion app built specifically for **Lumina Media Server**.

## Features
- **Zero-config LAN Auto-Discovery**: Automatically finds your PC running Lumina Server over UDP port `7359` (with manual `http://<PC-IP>:8096` fallback).
- **10-Foot D-Pad UI**: Built with `androidx.tv:tv-material` for Google TV, Android TV, and NVIDIA Shield TV remotes.
- **Version Picker**: Choose between `Original` and any GPU-upscaled version (`Upscaled 4K AI`, `Fast 4K NVENC`, etc.) before playing.
- **Media3 ExoPlayer**: Smooth hardware-decoded Direct Play & HLS streaming with automatic watch-progress sync back to your PC server.

## How to Build & Install on Your TV
1. Open this `android-tv/` folder in **Android Studio**.
2. Let Gradle sync dependencies.
3. Connect your Android TV / Google TV over ADB (`adb connect <TV-IP>:5555`) or select an Android TV Emulator.
4. Click **Run** (`Shift+F10`) to install **Lumina TV**.
5. Make sure your PC has run `scripts/enable-lan-firewall.ps1` (Admin PowerShell) so TCP `8096` and UDP `7359` are open on your local Wi-Fi/LAN.
