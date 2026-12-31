#!/bin/bash
# T21. Use a disposable project and the same one-process test that runs against a host publish.
set -euo pipefail
cd "$(dirname "$0")/../.."
export SHOPPER_IMAGE=${1:?pass the locally built box image tag}
work=$(mktemp -d)
export COMPOSE_PROJECT_NAME=shopper-proof-$(openssl rand -hex 6)
export COMPOSE_FILE=$PWD/compose.yaml:$work/test.yaml
export COMPOSE_DISABLE_ENV_FILE=1
export SHOPPER_IP=127.0.0.1 POSTGRES_PASSWORD=$(openssl rand -hex 24)
export SHOPPER_HOST=box.test
export SHOPPER_BOX=$PWD/tests/deploy/service.sh SHOPPER_COMPOSE_CONTROL=$PWD/tests/deploy/service.sh
cat >"$work/test.yaml" <<'YAML'
services:
  postgres:
    ports: ['127.0.0.1::5432']
  caddy:
    ports: !override ['127.0.0.1::443']
  box:
    image: ${SHOPPER_IMAGE}
    restart: "no"
    environment:
      SHOPPER_DATABASE: ${SHOPPER_CONTAINER_DB:-unused}
    ports: ['127.0.0.1:${SHOPPER_LISTEN_PORT:-0}:8080']
YAML
trap 'docker compose down -v; rm -rf "$work"' EXIT
# Verify forwarding without sending messages or starting hosted mode on this local test box.
for setting in TURNSTILE_SITE TURNSTILE_SECRET PUBLIC_ORIGIN SHOP_URL SMS_KEY SMS_FROM SMS_ADDRESS EMAIL_KEY EMAIL_FROM EMAIL_ADDRESS PLATFORM_ORG LICENCE_SIGNING_KEY; do
  env "SHOPPER_$setting=integration-check" docker compose config | grep "SHOPPER_$setting: integration-check$" >/dev/null
done
grep -qx 'Environment=PGGSSENCMODE=disable' deploy/linux/shopper.service
docker compose up -d --wait --no-build --pull never postgres caddy
address=$(docker compose port postgres 5432)
export SHOPPER_TEST_POSTGRES="Host=127.0.0.1;Port=${address##*:};Username=shopper;Password=$POSTGRES_PASSWORD"
export SHOPPER_TLS_URL=https://$(docker compose port caddy 443)
# Pin the CA from our own new volume before trusting any response from the box.
docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt "$work/root.crt"
export SHOPPER_TEST_CA=$work/root.crt
run() {
  rm -f "$work/inspected"
  export SHOPPER_INSPECTION=$work/inspected
  dotnet tests/Shopper.Tests/bin/Release/net10.0/Shopper.Tests.dll -noColor -class '*.OneProcessTests'
  test "$(cat "$work/inspected")" = shopper
}
run
if [[ -n ${2:-} ]]; then
  export SIGNED_RELEASE=$(realpath "$2")
  echo '    volumes: ["${SIGNED_RELEASE}:/app:ro"]' >>"$work/test.yaml"
  run
fi
