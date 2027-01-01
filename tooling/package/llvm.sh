#!/usr/bin/env bash
# Build only the native target, without dependencies on distro compression/XML libraries.
set -euo pipefail
out=${OAK_LLVM_RUNTIME:?set OAK_LLVM_RUNTIME to an absolute staging directory}
mkdir -p "$out"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"
curl -fsSL --retry 4 https://github.com/llvm/llvm-project/releases/download/llvmorg-23.1.7/llvm-project-23.1.7.src.tar.xz -o src.tar.xz
python3 - <<'PY'
import hashlib
with open("src.tar.xz","rb") as f:
    if hashlib.sha256(f.read()).hexdigest() != "dad1251bcc0b96000c6dc68097b571b7de9794cb77c30c0adbd35d297de6923c":
        raise SystemExit("LLVM digest mismatch")
PY
tar xf src.tar.xz --strip-components=1 --exclude='*/test/*' --exclude='*/mlgo-utils/*.py' llvm-project-23.1.7.src/{llvm,cmake,third-party,libc}
target=LLVM
option=LLVM_BUILD_LLVM_DYLIB
case $(uname -s) in
    Linux) file=lib/libLLVM.so; name=libLLVM-23.so ;;
    Darwin) file=lib/libLLVM.dylib; name=libLLVM-23.dylib ;;
    MINGW*|MSYS*) target=LLVM-C; option=LLVM_BUILD_LLVM_C_DYLIB; file=bin/LLVM-C.dll; name=LLVM-C.dll ;;
    *) exit 1 ;;
esac
cmake -S llvm -B build -G Ninja -DCMAKE_BUILD_TYPE=Release "-D$option=ON" \
    -DLLVM_TARGETS_TO_BUILD=Native -DLLVM_INCLUDE_TESTS=OFF -DLLVM_INCLUDE_EXAMPLES=OFF \
    -DLLVM_ENABLE_ZLIB=OFF -DLLVM_ENABLE_ZSTD=OFF -DLLVM_ENABLE_LIBXML2=OFF \
    -DLLVM_ENABLE_Z3_SOLVER=OFF -DLLVM_ENABLE_LIBEDIT=OFF -DLLVM_ENABLE_LIBCURL=OFF -DLLVM_PARALLEL_LINK_JOBS=1
cmake --build build --target "$target" --parallel "${LLVM_JOBS:-4}"
cp -L "build/$file" "$out/$name"
cp llvm/LICENSE.TXT "$out/LICENSE.txt"
