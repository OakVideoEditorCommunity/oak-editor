#!/bin/bash
# Sign the completed bundle inside out, then seal the distribution image.
set -euo pipefail
umask 077
app=${1:?expected app path}
dmg=${2:?expected DMG path}
here=$(dirname "$0")
work=$(mktemp -d "${RUNNER_TEMP:?}/oak-sign.XXXXXXXX")
keychain="$work/signing.keychain-db"
# codesign resolves the certificate chain using the user search list.
# Save it before create-keychain, which can also change that list.
security list-keychains -d user > "$work/search-list"
previous=()
while IFS= read -r path; do
    previous+=("$path")
done < <(sed -E 's/^[[:space:]]*"//; s/"$//' "$work/search-list")
cleanup() {
    security delete-keychain "$keychain" 2>/dev/null || true
    if (( ${#previous[@]} )); then
        security list-keychains -d user -s "${previous[@]}" || true
    fi
    rm -rf "$work"
}
trap cleanup EXIT

password=$(openssl rand -hex 32)
security create-keychain -p "$password" "$keychain"
security set-keychain-settings -lut 21600 "$keychain"
security unlock-keychain -p "$password" "$keychain"
printf '%s' "${APPLE_CERTIFICATE_BASE64:?}" | /usr/bin/base64 -D > "$work/certificate.p12"
security import "$work/certificate.p12" -k "$keychain" -P "${APPLE_CERTIFICATE_PASSWORD:?}" -T /usr/bin/codesign
unset APPLE_CERTIFICATE_BASE64 APPLE_CERTIFICATE_PASSWORD
security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "$password" "$keychain" >/dev/null
security list-keychains -d user -s "$keychain" ${previous[@]+"${previous[@]}"}
identity=$(security find-identity -v -p codesigning "$keychain" | awk '/"Developer ID Application: / {print $2}')
if [[ ! "$identity" =~ ^[0-9A-Fa-f]{40}$ ]]; then
    echo "Expected exactly one valid Developer ID Application identity in the P12" >&2
    exit 1
fi

security find-identity -v -p codesigning | grep -F "$identity" >/dev/null || {
    echo "Developer ID is not visible in the user keychain search list" >&2
    exit 1
}
sign=(codesign --force --timestamp --sign "$identity")
bin="$app/Contents/MacOS"
for lib in "$app"/Contents/Frameworks/*.dylib "$bin"/*.dylib; do
    [[ -f "$lib" ]] || continue
    "${sign[@]}" "$lib"
done
"${sign[@]}" --options runtime --entitlements "$here/worker.entitlements" "$bin/quercus-worker"
"${sign[@]}" --options runtime --entitlements "$here/editor.entitlements" "$app"
codesign --verify --deep --strict --verbose=2 "$app"
for exe in "$bin/oak-editor" "$bin/quercus-worker"; do
    codesign --display --xml --entitlements - "$exe" > "$work/check.plist"
    /usr/libexec/PlistBuddy -c 'Print :com.apple.security.cs.disable-library-validation' "$work/check.plist" | grep -qx true
done

umask 022
mkdir -m 755 "$work/staging"
ditto "$app" "$work/staging/Oak Video Editor.app"
ln -s /Applications "$work/staging/Applications"
hdiutil create -size "$(( $(du -sk "$work/staging" | cut -f1) / 1024 + 192 ))m" -volname "Oak Video Editor" -srcfolder "$work/staging" -format UDZO "$dmg"
"${sign[@]}" "$dmg"
codesign --verify --verbose "$dmg"
