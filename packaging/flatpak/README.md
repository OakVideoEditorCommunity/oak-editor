# Oak Flatpak repository

This is an independent, signed x86-64 repository for Wayland desktops.
It uses the Freedesktop runtime from Flathub. Oak itself comes from
[Oak's R2 bucket](https://flatpak.oakvideoeditor.org/oak.flatpakrepo).
The packaging and metadata here are AI-assisted and are for this independent
repository only. Do not use them for a Flathub submission.

Open [oak.flatpakref](https://flatpak.oakvideoeditor.org/oak.flatpakref) in
a software center, or run the following with the Flathub runtime remote enabled.

```sh
flatpak remote-add --user --if-not-exists oak https://flatpak.oakvideoeditor.org/oak.flatpakrepo
flatpak install --user oak io.github.OakVideoEditorCommunity.Oak
flatpak run --user io.github.OakVideoEditorCommunity.Oak
flatpak update --user io.github.OakVideoEditorCommunity.Oak
```

## Sandbox and native installations

Oak and Quercus share their native settings, project libraries, cached media,
logs, downloaded models and personal language packs. This includes saved AI
credentials. Avoid editing one project from both installations at once.
Removing the Flatpak does not remove these shared files.

The launcher restores the host XDG configuration, data, cache and state
roots. Only Oak and Quercus subdirectories are mounted there. The default
state root is ~/.local/state. For a custom state root, grant its Oak and
Quercus subdirectories separately. The migration sources ~/.oak and
~/.local/share/oak-nativeaot are read-only.

User OFX bundles in ~/.OFX/Plugins, ~/.local/share/OFX/Plugins and
~/.local/share/olive/ofx/Plugins are read-only. The read-only host-os
mount makes /usr/OFX/Plugins and /usr/local/OFX/Plugins visible under
/run/host/usr. The launcher adds those paths to OFX_PLUGIN_PATH. It does
not load the host's entire library path. Third-party plug-ins may still
need additional runtime libraries or vendor services.

Personal translations in ~/.local/share/oak/i18n and system translations
in /usr/{local/,}share/oak/i18n are available by default. For installations
using /etc/oak/i18n, copy the language packs into the personal directory
or explicitly grant host-etc:ro. Flatpak reserves /etc and the latter
option makes the entire host /etc tree visible read-only.

Media access covers the standard Videos, Pictures, Music, Documents and
Downloads folders and /run/media. Grant additional working directories
individually, for example:

```sh
flatpak override --user --filesystem=/mnt/footage io.github.OakVideoEditorCommunity.Oak
```

## Releases

A stable vX.Y.Z tag runs CD. After the GitHub release job succeeds, the
Flatpak job imports the amd64 Debian artifact from the same run and checks
its version. Nightly and prerelease builds do not update the stable remote.
Publishing to R2 makes the update public even when the GitHub release is a draft.

The flatpak GitHub environment holds OAK_FLATPAK_SIGNING_KEY (armored),
R2_ACCOUNT_ID, AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY. Limit R2 access
to the oak-flatpak bucket. Allow deployments only from version tags.
The public key in oak.gpg must match the offline backup of the signing key.
Verify its fingerprint with `gpg --show-keys --fingerprint packaging/flatpak/oak.gpg`.

Keep previous objects and summaries available for clients with cached
indexes. Never mirror with --delete. When changing the runtime, check
libplacebo, oneVPL and FFmpeg again in the sandbox.
