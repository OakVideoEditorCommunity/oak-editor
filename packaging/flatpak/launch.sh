#!/bin/sh
# Flatpak changes XDG roots. Point Oak and Quercus at the native installation's
# directories. Only explicitly mounted subdirectories are visible in the sandbox.
set -eu
export XDG_CONFIG_HOME="${HOST_XDG_CONFIG_HOME:-$HOME/.config}"
export XDG_DATA_HOME="${HOST_XDG_DATA_HOME:-$HOME/.local/share}"
export XDG_CACHE_HOME="${HOST_XDG_CACHE_HOME:-$HOME/.cache}"
export XDG_STATE_HOME="${HOST_XDG_STATE_HOME:-$HOME/.local/state}"
export XDG_DATA_DIRS="/run/host/etc:/run/host/usr/local/share:/run/host/usr/share:${XDG_DATA_DIRS:-/app/share:/usr/share}"

# /usr belongs to the Freedesktop runtime. Never mix host libraries into its
# dynamic linker search path. The scanner accepts additional bundle roots.
system=/run/host/usr
export OFX_PLUGIN_PATH="${OFX_PLUGIN_PATH:+$OFX_PLUGIN_PATH:}$system/OFX/Plugins:$system/local/OFX/Plugins:$system/share/olive/ofx/Plugins:$system/lib/olive/ofx/Plugins"
exec /app/bin/oak-editor "$@"
