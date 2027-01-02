#!/bin/bash
# Exercise the installer against an ephemeral signing key. Never sign a release with this key.
set -euo pipefail
cd "$(dirname "$0")/../.."
publish=$(realpath "${1:?pass the published API directory}")
root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
openssl genpkey -algorithm Ed25519 -out "$root/key"
openssl pkey -in "$root/key" -pubout -out "$root/trusted.pem"
archive=$root/shopper.tar.gz
deploy/linux/package.sh "$publish" "$root/key" "$archive"
openssl genpkey -algorithm Ed25519 | openssl pkey -pubout -out "$root/other.pem"
if deploy/linux/install.sh "$archive" "$root/other.pem" "$root/box"; then
  echo 'Accepted a package signed by an untrusted key' >&2
  exit 1
fi
test ! -L "$root/box/current"
install_box() {
  deploy/linux/install.sh "$archive" "$root/trusted.pem" "$root/box"
}
install_box
cmp "$publish/shopper" "$root/box/current/shopper"
cmp "$publish/wwwroot/build/.vite/manifest.json" "$root/box/current/wwwroot/build/.vite/manifest.json"
test -x "$root/box/current/shopper"
grep -Fx 'Environment=SHOPPER_LICENCE_DIR=/var/lib/shopper/licence' "$root/box/current/shopper.service"
test ! -e "$root/box/current/shopper.dbg"
original=$(readlink "$root/box/current")
install_box
test "$(readlink "$root/box/current")" = "$original"
printf 'changed' >>"$archive"
if install_box; then echo 'Accepted a changed payload' >&2; exit 1;fi
test "$(readlink "$root/box/current")" = "$original"
cmp "$publish/shopper" "$root/box/current/shopper"
echo 'The signed package installs offline. The installer rejected the wrong key and changed bytes.'
if [[ -n ${2:-} ]]; then
  tests/deploy/compose.sh "$2" "$root/box/current"
else
  SHOPPER_BOX="$root/box/current/shopper" SHOPPER_KEYS="$root/keys" \
    dotnet tests/bin/Release/net10.0/Shopper.Tests.dll -noColor -failSkips -class '*.OneProcessTests'
fi
