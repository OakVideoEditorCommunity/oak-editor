#!/usr/bin/env bash
set -euo pipefail
runtime=${OAK_LLVM_RUNTIME:?LLVM 23 runtime required}
python3 "$(dirname "$0")/check-llvm.py" "$runtime"
install -Dm755 "$runtime/libLLVM-23.so" "$1/libLLVM-23.so"
install -Dm644 "$runtime/LICENSE.txt" "$2/llvm-23/copyright"
