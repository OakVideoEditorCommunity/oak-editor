#!/usr/bin/env bash
# Run the ARM64 conversion check from Linux x64 without a target sysroot.
set -euo pipefail
cd "$(dirname "$0")"
tmp=$(mktemp -d)
trap 'rm -rf -- "$tmp"' EXIT
clang --target=aarch64-linux-gnu -march=armv8-a -O2 -Wall -Wextra -Werror \
    -nostdlib -ffreestanding -fno-stack-protector -static -fuse-ld=lld \
    -x c - -o "$tmp/check" <<'CHECK'
#include "half.h"
void _start(void) {
    long failed = !(can_pack_half() && verify_half());
    float row[20] = {0, 0.5f, 1, 0.25f, -1, 2, 4, 8, 1, 1, 1, 1,
                     8, 4, 2, -1, 0.25f, 1, 0.5f, 0};
    uint16_t expected[8] = {0, 0x3800, 0x3c00, 0x3400, 0xbc00, 0x4000, 0x4400, 0x4800};
    uint16_t packed[18] = {[0] = 0xa55a, [17] = 0x5aa5};
    pack_half_frame(row, 12, packed + 1, 8, 2);
    for (int i = 0; i < 8; i++) failed |= packed[i + 1] != expected[i];
    for (int i = 0; i < 8; i++) failed |= packed[i + 9] != expected[7 - i];
    failed |= packed[0] != 0xa55a || packed[17] != 0x5aa5;
    __asm__ volatile("mov x0, %0\n mov x8, #93\n svc #0" : : "r"(failed) : "x0", "x8", "memory");
    __builtin_unreachable();
}
CHECK
qemu-aarch64 -cpu cortex-a53 "$tmp/check"
echo ARM64_HALF_OK
