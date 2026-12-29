#!/bin/bash
# Sign a published Linux box with the release team's Ed25519 PEM key.
set -euo pipefail
publish=${1:?published directory}
key=${2:?signing key}
archive=${3:?output .tar.gz}
here=$(realpath "$(dirname "$0")")
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
tar -czf "$archive" -C "$publish" shopper libsodium.so app.html wwwroot shopper.staticwebassets.endpoints.json \
  -C "$here" shopper.service
sha256sum <"$archive" | cut -c1-64 >"$work/digest"
openssl pkeyutl -sign -inkey "$key" -rawin -in "$work/digest" -out "$archive.sig"
