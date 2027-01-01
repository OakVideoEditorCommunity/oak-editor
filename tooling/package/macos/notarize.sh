#!/bin/bash
# Only an accepted, stapled image may reach the release job.
set -euo pipefail
umask 077
dmg=${1:?expected signed DMG path}
work=$(mktemp -d "${RUNNER_TEMP:?}/oak-notary.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
printf '%s' "${APPLE_API_KEY_BASE64:?}" | /usr/bin/base64 -D > "$work/key.p8"
unset APPLE_API_KEY_BASE64
auth=(--key "$work/key.p8" --key-id "${APPLE_API_KEY_ID:?}" --issuer "${APPLE_API_ISSUER_ID:?}")
result="$work/result.json"
status=0
xcrun notarytool submit "$dmg" "${auth[@]}" --wait --timeout 60m --output-format json > "$result" || status=$?
cat "$result"
if id=$(jq -er '.id // empty' "$result") && [[ -n "$id" ]]; then
    xcrun notarytool log "$id" "${auth[@]}" || echo "::warning::Unable to retrieve notary log for $id"
else
    echo "No notarization submission ID returned" >&2
    exit 1
fi
if [[ $status != 0 ]] || ! jq -e '.status == "Accepted"' "$result" >/dev/null; then
    echo "Notarization did not succeed for $id" >&2
    exit 1
fi
xcrun stapler staple "$dmg"
xcrun stapler validate "$dmg"
spctl --assess --type open --context context:primary-signature --verbose=4 "$dmg"
