# shellcheck shell=bash

# Remove native libraries for other platforms from a publish directory.
#
# Whisper.net (and a couple of other plugin deps) bundle native libs for every
# RID they support. The other platforms' directories are dead weight (~50 MB per
# package format) and they also break rpmbuild's auto-strip phase, which can't
# read non-host ELF formats.
# Note: whisper.cpp names its Apple runtime dirs "macos-*", while SkiaSharp and the
# .NET runtime pack use "osx-*" — prune both families.
#
# Usage: prune_foreign_runtimes <publish-dir> <target-rid>
prune_foreign_runtimes() {
  local publish_dir="$1" rid="$2"

  find "$publish_dir" -mindepth 1 -type d ! -name "$rid" \
    \( -name "linux-x64" -o -name "linux-arm" -o -name "linux-arm64" -o -name "linux-musl-*" \
       -o -name "linux-x86" -o -name "linux-loongarch64" -o -name "linux-riscv64" \
       -o -name "win-*" -o -name "osx-*" -o -name "macos-*" \
       -o -name "browser-*" -o -name "android-*" \
    \) -prune -exec rm -rf -- {} +

  # Some ONNX Runtime consumers (sherpa-onnx, supertonic-tts) also drop the
  # Windows-native onnxruntime DLLs flat into the output root and per-plugin dirs,
  # not under a runtimes/win-* directory the prune above would catch. They are PE
  # binaries with no use on Linux — the managed Microsoft.ML.OnnxRuntime.dll loads
  # libonnxruntime.so instead — so strip them too. Match case-insensitively so a
  # differently-cased native drop (e.g. OnnxRuntime.dll) is pruned too; the glob is
  # anchored at the filename start, so it still never matches the managed wrapper,
  # which keeps its Microsoft. prefix.
  find "$publish_dir" -type f -iname "onnxruntime*.dll" -delete
}
