#!/bin/sh
set -eu
cd "$(dirname "$0")"
mkdir -p artifacts/aot
protocols=$(pkg-config --variable=pkgdatadir wayland-protocols)
for name in stable/presentation-time/presentation-time staging/color-management/color-management-v1; do
    wayland-scanner client-header "$protocols/$name.xml" "artifacts/${name##*/}.h"
    wayland-scanner private-code "$protocols/$name.xml" "artifacts/${name##*/}.c"
done
cc -std=c11 -Wall -Wextra -Wno-unused-parameter -Werror -Iartifacts -fPIC -shared plane.c \
    artifacts/presentation-time.c artifacts/color-management-v1.c \
    $(pkg-config --cflags --libs wayland-client) -o artifacts/aot/liboakplane.so
