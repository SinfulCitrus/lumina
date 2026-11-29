#!/usr/bin/env bash
set -euo pipefail

MODE="full"
WITH_SLM=false
SKIP_YTDLP=false
PUBLISH=false

while [[ $# -gt 0 ]]; do
  case "$1" in
    --mode) MODE="${2:-full}"; shift 2 ;;
    --with-slm) WITH_SLM=true; shift ;;
    --skip-ytdlp) SKIP_YTDLP=true; shift ;;
    --publish) PUBLISH=true; shift ;;
    *) echo "Unknown flag: $1"; exit 1 ;;
  esac
done

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TOOLS_DIR="$REPO_ROOT/tools"
OS_NAME="$(uname -s)"
ARCH_NAME="$(uname -m)"

echo "=== Lumina Linux/macOS Bootstrap Installer (OS: $OS_NAME $ARCH_NAME, Mode: $MODE) ==="

# 1. .NET 11 SDK
HAS_NET11=false
if command -v dotnet >/dev/null 2>&1; then
  if dotnet --list-sdks | grep -q "^11\."; then
    HAS_NET11=true
  fi
fi

if [[ "$HAS_NET11" == "false" ]]; then
  echo "[1/6] Installing .NET 11 SDK to ~/.dotnet..."
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  chmod +x /tmp/dotnet-install.sh
  /tmp/dotnet-install.sh --channel 11.0 --install-dir "$HOME/.dotnet"
  export PATH="$HOME/.dotnet:$PATH"
else
  echo "[1/6] .NET 11 SDK detected."
fi

# 2. Node.js (needed for Web UI in full/server modes)
if [[ "$MODE" == "full" || "$MODE" == "server" ]]; then
  if ! command -v npm >/dev/null 2>&1; then
    echo "[2/6] Node.js not found — attempting install via package manager..."
    if [[ "$OS_NAME" == "Darwin" ]] && command -v brew >/dev/null 2>&1; then
      brew install node
    elif command -v apt-get >/dev/null 2>&1; then
      sudo apt-get update && sudo apt-get install -y nodejs npm
    elif command -v dnf >/dev/null 2>&1; then
      sudo dnf install -y nodejs npm
    elif command -v pacman >/dev/null 2>&1; then
      sudo pacman -S --noconfirm nodejs npm
    else
      echo "Please install Node.js LTS (v20+) manually and re-run ./install.sh"
      exit 1
    fi
  else
    echo "[2/6] Node.js detected: $(node -v)"
  fi
fi

# 3. FFmpeg + Real-ESRGAN NCNN Vulkan
mkdir -p "$TOOLS_DIR/ffmpeg" "$TOOLS_DIR/realesrgan" "$TOOLS_DIR/yt-dlp" "$TOOLS_DIR/llama" "$TOOLS_DIR/models"

if ! command -v ffmpeg >/dev/null 2>&1; then
  echo "[3/6] Installing FFmpeg..."
  if [[ "$OS_NAME" == "Darwin" ]] && command -v brew >/dev/null 2>&1; then
    brew install ffmpeg
  elif command -v apt-get >/dev/null 2>&1; then
    sudo apt-get update && sudo apt-get install -y ffmpeg unzip curl
  elif command -v dnf >/dev/null 2>&1; then
    sudo dnf install -y ffmpeg unzip curl
  elif command -v pacman >/dev/null 2>&1; then
    sudo pacman -S --noconfirm ffmpeg unzip curl
  else
    echo "Warning: Install ffmpeg + ffprobe manually on your PATH."
  fi
else
  echo "[3/6] FFmpeg detected: $(command -v ffmpeg)"
fi

if [[ "$MODE" == "full" || "$MODE" == "compute" ]]; then
  ESRGAN_BIN="$TOOLS_DIR/realesrgan/realesrgan-ncnn-vulkan"
  if [[ ! -f "$ESRGAN_BIN" ]]; then
    echo "Downloading Real-ESRGAN NCNN Vulkan..."
    if [[ "$OS_NAME" == "Darwin" ]]; then
      ESRGAN_URL="https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-macos.zip"
    else
      ESRGAN_URL="https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-ubuntu.zip"
    fi
    curl -fsSL "$ESRGAN_URL" -o "$TOOLS_DIR/realesrgan.zip"
    unzip -o "$TOOLS_DIR/realesrgan.zip" -d "$TOOLS_DIR/realesrgan" >/dev/null
    rm -f "$TOOLS_DIR/realesrgan.zip"
    chmod +x "$ESRGAN_BIN" 2>/dev/null || true
    echo "Real-ESRGAN installed to $TOOLS_DIR/realesrgan"
  else
    echo "Real-ESRGAN already present."
  fi
fi

# 4. yt-dlp
if [[ "$SKIP_YTDLP" == "false" && ( "$MODE" == "full" || "$MODE" == "server" ) ]]; then
  YTDLP_BIN="$TOOLS_DIR/yt-dlp/yt-dlp"
  if [[ ! -f "$YTDLP_BIN" ]]; then
    echo "[4/6] Downloading yt-dlp..."
    if [[ "$OS_NAME" == "Darwin" ]]; then
      YTDLP_URL="https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_macos"
    else
      YTDLP_URL="https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp"
    fi
    curl -fsSL "$YTDLP_URL" -o "$YTDLP_BIN"
    chmod +x "$YTDLP_BIN"
  fi
fi

# 5. Optional SLM (Qwen 2.5 3B GGUF)
if [[ "$WITH_SLM" == "true" ]]; then
  MODEL_FILE="$TOOLS_DIR/models/qwen2.5-3b-instruct-q4_k_m.gguf"
  if [[ ! -f "$MODEL_FILE" ]]; then
    echo "[5/6] Downloading Qwen2.5-3B-Instruct Q4_K_M GGUF (~2.1 GB)..."
    curl -fsSL "https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF/resolve/main/qwen2.5-3b-instruct-q4_k_m.gguf" -o "$MODEL_FILE"
  fi
  echo "Note: For llama-server on Linux/macOS, place llama-server in tools/llama/ or point SLM Endpoint URL to Ollama/LM Studio in Settings."
fi

# 6. Build frontend & .NET solution
echo "[6/6] Building Lumina..."
if [[ "$MODE" == "full" || "$MODE" == "server" ]]; then
  (cd "$REPO_ROOT/web" && (npm ci || npm install) && npm run build)
fi

export DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet restore "$REPO_ROOT/Lumina.sln"
dotnet build "$REPO_ROOT/Lumina.sln" -c Release --no-restore

if [[ "$PUBLISH" == "true" ]]; then
  RID="linux-x64"
  if [[ "$OS_NAME" == "Darwin" ]]; then
    RID=$([[ "$ARCH_NAME" == "arm64" ]] && echo "osx-arm64" || echo "osx-x64")
  elif [[ "$ARCH_NAME" == "aarch64" || "$ARCH_NAME" == "arm64" ]]; then
    RID="linux-arm64"
  fi

  if [[ "$MODE" == "full" || "$MODE" == "server" ]]; then
    dotnet publish "$REPO_ROOT/server/Lumina.Server/Lumina.Server.csproj" -c Release -r "$RID" --self-contained true -o "$REPO_ROOT/dist/Lumina"
  fi
  if [[ "$MODE" == "full" || "$MODE" == "compute" ]]; then
    dotnet publish "$REPO_ROOT/server/Lumina.Compute/Lumina.Compute.csproj" -c Release -r "$RID" --self-contained true -o "$REPO_ROOT/dist/Lumina.Compute"
  fi
  if [[ "$MODE" == "full" || "$MODE" == "storage" ]]; then
    dotnet publish "$REPO_ROOT/server/Lumina.Storage/Lumina.Storage.csproj" -c Release -r "$RID" --self-contained true -o "$REPO_ROOT/dist/Lumina.Storage"
  fi
fi

echo ""
echo "Bootstrap complete!"
echo "  - Start Server:       dotnet run --project server/Lumina.Server -c Release"
echo "  - Start GPU Node:     dotnet run --project server/Lumina.Compute -c Release"
echo "  - Start Storage Node: dotnet run --project server/Lumina.Storage -c Release"
