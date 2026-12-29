#!/bin/bash
set -euo pipefail
: "${COMPOSE_PROJECT_NAME:?missing test project}"
[[ $COMPOSE_PROJECT_NAME = shopper-proof-* ]] || exit 1
case $1 in
  --urls)
    port=${2##*:}
    export SHOPPER_LISTEN_PORT=${port%/}
    export SHOPPER_CONTAINER_DB="Host=postgres;Username=shopper;Password=$POSTGRES_PASSWORD;Database=${SHOPPER_DATABASE##*Database=}"
    exec docker compose up --no-deps --force-recreate --no-build --pull never box
    ;;
  inspect)
    processes=$(docker top "$(docker compose ps -q box)" -eo pid,comm)
    echo "$processes"
    [[ $(awk 'NR>1 {print $2}' <<<"$processes") = shopper ]]
    curl -fsS --cacert "$SHOPPER_TEST_CA" "$SHOPPER_TLS_URL/health" >/dev/null
    curl -fsS --cacert "$SHOPPER_TEST_CA" "$SHOPPER_TLS_URL/sign-in" | grep data-page >/dev/null
    curl -fsS --cacert "$SHOPPER_TEST_CA" "$SHOPPER_TLS_URL/ca.crt" | cmp - "$SHOPPER_TEST_CA"
    awk 'NR>1 {print $2}' <<<"$processes" >"$SHOPPER_INSPECTION"
    ;;
  kill) exec docker compose kill -s SIGKILL box ;;
  *) exit 1 ;;
esac
