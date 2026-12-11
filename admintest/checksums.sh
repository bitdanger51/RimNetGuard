#!/bin/bash
# Lists SHA-256 and MD5 of every program file in the Workshop mod folder, for players to compare with what Steam downloaded.
# Usage: checksums.sh <mod folder> <output file>
set -e
OUT="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"
cd "$1"
{
  echo "# RimNetGuard Workshop mod: SHA-256  MD5  file (relative to the mod folder)"
  find Assemblies Installer -type f | LC_ALL=C sort | while read -r f; do
    printf '%s  %s  %s\n' "$(sha256sum "$f" | cut -d' ' -f1)" "$(md5sum "$f" | cut -d' ' -f1)" "$f"
  done
} > "$OUT"
