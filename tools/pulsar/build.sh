#!/bin/sh
# Build only Pulsar's in-memory compilers. Pipe Dream already owns the driver,
# ROM layout and Quasar instance. Run from the repository root.
set -eu
# Pulsar main after v0.1.0
pin=7db2bef0806f49f1b939b5c96a813e0447171753
out=bin/pulsar
src=${PULSAR_SRC:-"$out/$pin"}
mkdir -p "$out"
if [ -z "${PULSAR_SRC:-}" ] && [ ! -f "$src/CMakeLists.txt" ]; then
    gh api "repos/john-sparwasser/pulsar/tarball/$pin" > "$out/source.tar.gz"
    mkdir -p "$src"
    tar -xzf "$out/source.tar.gz" --strip-components=1 -C "$src"
fi
# Source-only builds also need the drivers. Keep the embedded copies in sync.
if [ -z "${PULSAR_SRC:-}" ]; then
    for file in main.asm snes.asm; do
        git diff --no-index --ignore-cr-at-eol -- "$src/driver/$file" "src/data/musicdriver/$file"
    done
fi
src=$(cd "$src" && pwd)
if command -v cygpath >/dev/null 2>&1; then src=$(cygpath -m "$src"); fi
cmake -S tools/pulsar -B "$out/build" -DPULSAR_SRC:PATH="$src" -DCMAKE_BUILD_TYPE=Release
cmake --build "$out/build" --parallel 4 --config Release
cmake --install "$out/build" --config Release --prefix "$out"
