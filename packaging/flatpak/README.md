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

Oak requests `--filesystem=host` so commercial OFX plug-ins can find
vendor-specific license files and write activation data at their usual
locations. This also gives Oak and its plug-ins read and write access to
unrelated personal files where the current user has permission. Install
only trusted plug-ins.

The launcher restores the host XDG roots. Oak and Quercus share settings,
saved AI credentials, project libraries, models, caches and language packs
with native installations. Avoid editing one project from both at once.
Removing the Flatpak leaves the shared files in place.

Flatpak still reserves some paths. In particular, host /usr and /etc
appear at /run/host/usr and /run/host/etc. Oak adds the host's system
OFX directories to OFX_PLUGIN_PATH and translation directories to
XDG_DATA_DIRS. This does not redirect absolute paths hardcoded inside
a plug-in, install its dependencies or connect to vendor services.
See [Flatpak filesystem permissions](https://docs.flatpak.org/en/latest/sandbox-permissions.html#filesystem-access).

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
