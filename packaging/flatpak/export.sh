#!/usr/bin/env bash
# Only the public OSTree repository and install links go in the upload tree.
set -euo pipefail
key=$(realpath "$(dirname "$0")/oak.gpg")
fingerprint=$(gpg --batch --with-colons --show-keys "$key" | awk -F: '$1=="fpr" {print $10;exit}')
url=https://flatpak.oakvideoeditor.org
id=io.github.OakVideoEditorCommunity.Oak
test ! -e repo
flatpak build-export --gpg-sign="$fingerprint" repo build stable
flatpak build-update-repo --gpg-sign="$fingerprint" --title="Oak Video Editor" --default-branch=stable repo
ostree fsck --repo=repo
ostree cat --repo=repo appstream/x86_64 /appstream.xml.gz | gzip -dc > catalog.xml
grep -F "$id" catalog.xml >/dev/null
cat >repo/oak.flatpakrepo <<REPO
[Flatpak Repo]
Title=Oak Video Editor
Url=$url/
Homepage=https://www.oakvideoeditor.org/
DefaultBranch=stable
GPGKey=$(base64 -w0 "$key")
REPO
cat >repo/oak.flatpakref <<REF
[Flatpak Ref]
Name=$id
Title=Oak Video Editor
Url=$url/
Branch=stable
IsRuntime=false
SuggestRemoteName=oak
RuntimeRepo=https://dl.flathub.org/repo/flathub.flatpakrepo
GPGKey=$(base64 -w0 "$key")
REF
