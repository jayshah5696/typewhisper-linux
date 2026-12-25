#!/usr/bin/env bash
# Offline check for scripts/lib/prune-foreign-runtimes.sh.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "$0")/../.." && pwd -P)"
# shellcheck source=../../scripts/lib/prune-foreign-runtimes.sh
source "$REPO_ROOT/scripts/lib/prune-foreign-runtimes.sh"

WORK="$(mktemp -d)"
trap 'rm -rf -- "$WORK"' EXIT

check() {
  local rid="$1" foreign="$2" root="$WORK/$1" path
  for path in "$rid" "$foreign" linux-musl-x64 win-x64 osx-arm64 macos-x64 android-arm64 browser-wasm; do
    mkdir -p "$root/Plugins/example/runtimes/$path/native"
    touch "$root/Plugins/example/runtimes/$path/native/library"
  done
  touch "$root/libonnxruntime.so" "$root/Microsoft.ML.OnnxRuntime.dll" \
    "$root/onnxruntime.dll" "$root/Plugins/example/OnnxRuntime_providers_shared.dll"

  prune_foreign_runtimes "$root" "$rid"

  diff <(cd "$root" && find . -type f | LC_ALL=C sort) - <<EXPECTED
./Microsoft.ML.OnnxRuntime.dll
./Plugins/example/runtimes/$rid/native/library
./libonnxruntime.so
EXPECTED
}

check linux-x64 linux-arm64
# install-linux-app.sh accepts RID, so the target's own libraries must survive.
check linux-arm64 linux-x64
printf 'prune-foreign-runtimes: ok\n'
