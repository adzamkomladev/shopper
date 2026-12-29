#!/bin/bash
# Run during maintenance with a separately provisioned public key. Keep the database and keys outside this tree.
set -euo pipefail
archive=${1:?package .tar.gz}
trust=${2:?trusted public key}
root=${3:-/opt/shopper}
mkdir -p "$root/releases"
work=$(mktemp -d "$root/.install.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
cp "$archive" "$work/package"
sha256sum <"$work/package" | cut -c1-64 >"$work/digest"
openssl pkeyutl -verify -pubin -inkey "$trust" -rawin -in "$work/digest" -sigfile "$archive.sig"
version=$(cat "$work/digest")
release=$root/releases/$version
mkdir "$work/app"
tar -xzf "$work/package" --no-same-owner -C "$work/app"
test -x "$work/app/shopper"
test -s "$work/app/wwwroot/build/.vite/manifest.json"
test -s "$work/app/shopper.service"
if [[ -d "$release" ]]; then
  diff -qr --no-dereference "$work/app" "$release"
else
  mv -T "$work/app" "$release"
fi
ln -s "releases/$version" "$work/current"
mv -Tf "$work/current" "$root/current"
