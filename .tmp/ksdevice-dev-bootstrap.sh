#!/usr/bin/env bash
# Bootstrap KsDevice coding toolchain for Victoria (guest user: ksdevice).
set -euo pipefail
export DEBIAN_FRONTEND=noninteractive

USER_NAME="$(id -un)"
HOME_DIR="$(getent passwd "$USER_NAME" | cut -d: -f6)"
PASS_FILE="${1:-}"

echo "== whoami =="
id
echo "HOME=$HOME_DIR"

echo "== configure passwordless sudo =="
SUDOERS_LINE="${USER_NAME} ALL=(ALL) NOPASSWD:ALL"
DROPIN="/etc/sudoers.d/99-ksdevice-nopasswd"

if sudo -n true 2>/dev/null; then
  echo "$SUDOERS_LINE" | sudo -n tee "$DROPIN" >/dev/null
  sudo -n chmod 440 "$DROPIN"
  sudo -n visudo -cf "$DROPIN"
elif [[ -n "$PASS_FILE" && -f "$PASS_FILE" ]]; then
  PASS="$(tr -d '\r\n' < "$PASS_FILE")"
  rm -f "$PASS_FILE"
  # shellcheck disable=SC2024
  printf '%s\n' "$PASS" | sudo -S -p '' bash -c \
    "printf '%s\n' '$SUDOERS_LINE' > '$DROPIN' && chmod 440 '$DROPIN' && visudo -cf '$DROPIN'"
  unset PASS
else
  echo "ERROR: need passwordless sudo or a pass file arg" >&2
  exit 1
fi

sudo -n true
echo "NOPASSWD ok"

echo "== apt update =="
sudo -n apt-get update -y

echo "== install base packages =="
sudo -n apt-get install -y \
  ca-certificates curl wget git build-essential pkg-config \
  unzip zip jq tree \
  python3 python3-pip python3-venv python3-flask \
  software-properties-common gnupg

# ripgrep may be named differently on some Ubuntu images
sudo -n apt-get install -y ripgrep || sudo -n apt-get install -y silversearcher-ag || true

echo "== nodejs (NodeSource 20.x if missing / too old) =="
NEED_NODE=1
if command -v node >/dev/null 2>&1; then
  MAJOR="$(node -v | sed -E 's/^v([0-9]+).*/\1/')"
  if [[ "$MAJOR" -ge 20 ]]; then
    NEED_NODE=0
    echo "node already $(node -v)"
  fi
fi
if [[ "$NEED_NODE" -eq 1 ]]; then
  # Trusted NodeSource bootstrap (operator-run, not via guest_shell).
  curl -fsSL https://deb.nodesource.com/setup_20.x -o /tmp/nodesource_setup.sh
  sudo -n bash /tmp/nodesource_setup.sh
  sudo -n apt-get install -y nodejs
  rm -f /tmp/nodesource_setup.sh
fi

echo "== npm user prefix =="
mkdir -p "$HOME_DIR/.npm-global"
npm config set prefix "$HOME_DIR/.npm-global"
PROFILE="$HOME_DIR/.profile"
MARKER="# hv-dev-toolchain"
if ! grep -qF "$MARKER" "$PROFILE" 2>/dev/null; then
  {
    echo ""
    echo "$MARKER"
    echo 'export PATH="$HOME/.npm-global/bin:$PATH"'
    echo 'export PATH="$HOME/projects/bin:$PATH"'
  } >> "$PROFILE"
fi
export PATH="$HOME_DIR/.npm-global/bin:$PATH"

echo "== projects workspace =="
mkdir -p "$HOME_DIR/projects" "$HOME_DIR/code" "$HOME_DIR/projects/bin"
if [[ ! -e /home/victoria && "$USER_NAME" != "victoria" ]]; then
  if ! id victoria >/dev/null 2>&1; then
    sudo -n ln -sfn "$HOME_DIR" /home/victoria
    echo "linked /home/victoria -> $HOME_DIR"
  fi
fi

echo "== smoke =="
sudo -n true
curl --version | head -1
git --version
node -v
npm -v
python3 --version
python3 -c "import flask; print('flask', getattr(flask, '__version__', 'ok'))"
mkdir -p "$HOME_DIR/projects/_bootstrap_ok"
echo ok > "$HOME_DIR/projects/_bootstrap_ok/hello.txt"
# React scaffold capability check (does not create a full app)
npx --yes create-vite@latest --help >/dev/null
echo "npx create-vite available"
ls -la "$HOME_DIR/projects"
echo "BOOTSTRAP_OK"
