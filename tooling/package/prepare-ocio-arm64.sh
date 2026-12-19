#!/usr/bin/env bash
# ocio-rs 0.3.0 declares C char pointers as signed even on Linux AArch64.
# Apply the pointer correction to private copies from the locked archives.
set -euo pipefail
mkdir -p .cache/ocio-arm64
for name in ocio-rs ocio-sys; do
  crate="$name-0.3.0"
  archive=".cache/ocio-arm64/$crate.crate"
  checksum=$(awk -v name="$name" '$0 == "name = \"" name "\""{found=1} found && /^checksum = /{gsub(/"/,"",$3); print $3; exit}' Cargo.lock)
  [[ "$checksum" =~ ^[0-9a-f]{64}$ ]]
  if [[ ! -f "$archive" ]]; then
    curl -fsSL --retry 4 "https://static.crates.io/crates/$name/$crate.crate" -o "$archive"
  fi
  echo "$checksum  $archive" | sha256sum -c -
  tar -xzf "$archive" -C .cache/ocio-arm64
  dir=".cache/ocio-arm64/$crate"
  find "$dir/src" -name '*.rs' -exec sed -Ei 's/\*(const|mut) i8\b/*\1 std::ffi::c_char/g' {} +
  sed -i "/^\[patch.crates-io\]/a $name = { path = \"$dir\" }" Cargo.toml
  # Only the two package sources change. Keep --locked for the build.
  sed -i "/^name = \"$name\"$/,/^$/ { /^source = /d; /^checksum = /d; }" Cargo.lock
done
