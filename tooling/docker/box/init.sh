#!/bin/sh
set -eu
cd "$(dirname "$0")"
if [ -e .env ]; then echo "Already initialised. Keeping .env."; exit 0; fi
case "${1:-}" in ''|*[!0-9A-Za-z._-]*) echo "Usage: sh init.sh VERSION" >&2; exit 1 ;; esac
umask 077
export LC_ALL=C
random() { tr -dc 'a-f0-9' </dev/urandom | head -c "$1"; }
code=$(tr -dc 'A-HJ-NP-Z2-9' </dev/urandom | head -c 12)
hash=$(printf '%s' "$code" | sha256sum | cut -d' ' -f1)
set -C
sed -e "s/^SHOPPER_VERSION=$/&$1/" \
    -e "s/^POSTGRES_PASSWORD=$/&$(random 40)/" \
    -e "s/^SHOPPER_DB_PASSWORD=$/&$(random 40)/" \
    -e "s/^SHOPPER_AUTH_SECRET=$/&$(random 64)/" \
    -e "s/^SHOPPER_LINK_SECRET=$/&$(random 64)/" \
    -e "s/^RIVET_TOKEN=$/&$(random 48)/" \
    -e "s/^SHOPPER_SETUP_CODE_HASH=$/&$hash/" .env.example > .env
echo "Setup code: $(echo "$code" | sed 's/\(....\)\(....\)\(....\)/\1-\2-\3/')"
