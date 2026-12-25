#!/bin/sh
set -eu
cd "$(dirname "$0")"
mkdir -p artifacts/aot
xml="$(pkg-config --variable=pkgdatadir wayland-protocols)/stable/presentation-time/presentation-time.xml"
wayland-scanner client-header "$xml" artifacts/presentation-time.h
wayland-scanner private-code "$xml" artifacts/presentation-time.c
cc -O2 -std=c11 -fPIC -shared -Iartifacts artifacts/presentation-time.c -Wall -Wextra -Werror gpu.c \
    $(pkg-config --cflags --libs vulkan libplacebo wayland-client) -o artifacts/aot/liboakgpu.so
cc -O2 -std=c11 -Iartifacts artifacts/presentation-time.c -Wall -Wextra -Werror feedback-test.c \
    $(pkg-config --cflags --libs vulkan libplacebo wayland-client) -o artifacts/feedback-test
artifacts/feedback-test

# Opt-in hardware gate. Exit 77 (unsupported device) must fail a required run.
if [ "${OAK_TEST_VK_SHARE:-0}" = 1 ]; then
    cc -O2 -std=c11 -Wall -Wextra -Werror vk-share-test.c \
        $(pkg-config --cflags --libs vulkan) -o artifacts/vk-share-test
    timeout 30 artifacts/vk-share-test
fi
