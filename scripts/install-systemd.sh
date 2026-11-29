#!/usr/bin/env bash
set -euo pipefail

SERVICE=""
RUN_USER="${SUDO_USER:-$(whoami)}"
UNINSTALL=false

while [[ $# -gt 0 ]]; do
  case "$1" in
    --service) SERVICE="${2:-}"; shift 2 ;;
    --user) RUN_USER="${2:-}"; shift 2 ;;
    --uninstall) UNINSTALL=true; shift ;;
    *) echo "Unknown argument: $1"; exit 1 ;;
  esac
done

if [[ "$SERVICE" != "server" && "$SERVICE" != "compute" && "$SERVICE" != "storage" ]]; then
  echo "Usage: sudo $0 --service <server|compute|storage> [--user <linux-user>] [--uninstall]"
  exit 1
fi

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
UNIT_NAME="lumina-${SERVICE}.service"
UNIT_PATH="/etc/systemd/system/${UNIT_NAME}"

if [[ "$UNINSTALL" == "true" ]]; then
  systemctl disable --now "$UNIT_NAME" 2>/dev/null || true
  rm -f "$UNIT_PATH"
  systemctl daemon-reload
  echo "Removed $UNIT_NAME"
  exit 0
fi

case "$SERVICE" in
  server)
    WORK_DIR="$REPO_ROOT/dist/Lumina"
    EXEC_BIN="$WORK_DIR/Lumina.Server"
    DESC="Lumina Media Server"
    ;;
  compute)
    WORK_DIR="$REPO_ROOT/dist/Lumina.Compute"
    EXEC_BIN="$WORK_DIR/Lumina.Compute"
    DESC="Lumina.Compute LAN GPU Node"
    ;;
  storage)
    WORK_DIR="$REPO_ROOT/dist/Lumina.Storage"
    EXEC_BIN="$WORK_DIR/Lumina.Storage"
    DESC="Lumina.Storage LAN Media Storage Node"
    ;;
esac

if [[ ! -x "$EXEC_BIN" ]]; then
  echo "Published binary not found at $EXEC_BIN."
  echo "Build it first with: ./install.sh --mode $SERVICE --publish"
  exit 1
fi

cat > "$UNIT_PATH" <<EOF
[Unit]
Description=$DESC
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=$RUN_USER
WorkingDirectory=$WORK_DIR
ExecStart=$EXEC_BIN
Restart=on-failure
RestartSec=5
Environment=DOTNET_CLI_TELEMETRY_OPTOUT=1

[Install]
WantedBy=multi-user.target
EOF

systemctl daemon-reload
systemctl enable --now "$UNIT_NAME"
echo "Enabled and started headless systemd service: $UNIT_NAME"
systemctl status "$UNIT_NAME" --no-pager || true
