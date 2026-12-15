#!/usr/bin/env bash
# Real TLS-ALPN-01 validation against a disposable private ACME CA; no public ACME calls.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"
work="$(mktemp -d)"
prefix="wafish-acme-$$-${RANDOM}"
network="$prefix-network"
cleanup() {
  for resource in caddy traefik pebble backend; do
    docker rm -f "$prefix-$resource" >/dev/null 2>&1 || true
  done
  docker network rm "$network" >/dev/null 2>&1 || true
  docker volume rm "$prefix-caddy-state" "$prefix-traefik-state" >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT
mkdir "$work/pebble" "$work/trust" "$work/dynamic"
chmod 755 "$work" "$work/pebble" "$work/trust" "$work/dynamic"

# This CA authenticates the Pebble API endpoint, not the site certificates Pebble issues.
# The CA signing key is never mounted into a container.
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj '/CN=Wafish ACME Endpoint Fixture CA' \
  -addext 'basicConstraints=critical,CA:TRUE' -addext 'keyUsage=critical,keyCertSign,cRLSign' \
  -keyout "$work/endpoint-ca-key.pem" -out "$work/trust/endpoint-ca.pem" >/dev/null 2>&1
openssl req -new -newkey rsa:2048 -nodes -subj '/CN=pebble.wafish-acme.test' \
  -keyout "$work/pebble/key.pem" -out "$work/endpoint.csr" >/dev/null 2>&1
printf '%s\n' 'subjectAltName=DNS:pebble.wafish-acme.test,IP:127.0.0.1' \
  'basicConstraints=critical,CA:FALSE' 'keyUsage=critical,digitalSignature,keyEncipherment' \
  'extendedKeyUsage=serverAuth' > "$work/endpoint.ext"
openssl x509 -req -in "$work/endpoint.csr" -CA "$work/trust/endpoint-ca.pem" \
  -CAkey "$work/endpoint-ca-key.pem" -set_serial 1 -days 1 -extfile "$work/endpoint.ext" \
  -out "$work/pebble/cert.pem" >/dev/null 2>&1

cat > "$work/pebble/pebble.json" <<'PEBBLE_CONFIG'
{
  "pebble": {
    "listenAddress": "0.0.0.0:14000",
    "managementListenAddress": "0.0.0.0:15000",
    "certificate": "/etc/wafish/pebble/cert.pem",
    "privateKey": "/etc/wafish/pebble/key.pem",
    "httpPort": 80,
    "tlsPort": 443,
    "externalAccountBindingRequired": false,
    "retryAfter": { "authz": 1, "order": 1 },
    "keyAlgorithm": "ecdsa",
    "profiles": { "default": { "description": "Fixture", "validityPeriod": 7776000 } }
  }
}
PEBBLE_CONFIG
printf '%s\n' '{"admin":{"listen":"0.0.0.0:2019"}}' > "$work/bootstrap.json"
dotnet run --project tests/Wafish.Ingress.Regression -c Release --no-build -- --acme-static "$work/traefik.yaml"

docker network create "$network" >/dev/null
# Native account and key material stay in disposable private Docker volumes.
docker volume create "$prefix-caddy-state" >/dev/null
docker volume create "$prefix-traefik-state" >/dev/null
docker run -d --name "$prefix-pebble" --network "$network" --network-alias pebble.wafish-acme.test \
  -p 127.0.0.1::14000 -p 127.0.0.1::15000 \
  -e PEBBLE_VA_NOSLEEP=1 -e PEBBLE_WFE_NONCEREJECT=0 \
  -v "$work/pebble:/etc/wafish/pebble:ro" ghcr.io/letsencrypt/pebble:2.10.1 \
  -config /etc/wafish/pebble/pebble.json >/dev/null
docker run -d --name "$prefix-backend" --hostname backend-one --network "$network" \
  --network-alias ingress-backend-one docker.io/traefik/whoami:v1.11.0 >/dev/null
docker run -d --name "$prefix-caddy" --network "$network" --network-alias caddy.wafish-acme.test \
  -p 127.0.0.1::443 -p 127.0.0.1::2019 \
  -v "$work/trust:/etc/wafish/acme-ca:ro" -v "$prefix-caddy-state:/etc/wafish/acme-state" \
  -v "$work/bootstrap.json:/etc/wafish/bootstrap.json:ro" docker.io/library/caddy:2.10.2 \
  caddy run --config /etc/wafish/bootstrap.json >/dev/null
docker run -d --name "$prefix-traefik" --network "$network" --network-alias traefik.wafish-acme.test \
  -p 127.0.0.1::443 -p 127.0.0.1::8080 \
  -v "$work/trust:/etc/wafish/acme-ca:ro" -v "$prefix-traefik-state:/etc/wafish/acme-state" \
  -v "$work/dynamic:/etc/wafish/dynamic:ro" -v "$work/traefik.yaml:/etc/wafish/traefik.yaml:ro" \
  docker.io/library/traefik:v3.5.4 --configFile=/etc/wafish/traefik.yaml >/dev/null

published() { docker port "$1" "$2/tcp" | awk -F: 'NR == 1 {print $NF}'; }
export WAFISH_TEST_TRAEFIK_DIRECTORY="$work/dynamic"
export WAFISH_TEST_ACME_ISSUING_ROOT="$work/issuing-root.pem"
export WAFISH_TEST_ACME_EVIDENCE="$work/observations.json"

ready() {
  for ((attempt=0; attempt<80; attempt++)); do
    if curl --silent --fail --max-time 2 "$@" >/dev/null; then return; fi
    sleep 0.25
  done
  return 1
}
providers_ready() {
  export WAFISH_TEST_CADDY_HTTPS="$(published "$prefix-caddy" 443)"
  export WAFISH_TEST_CADDY_ADMIN="http://127.0.0.1:$(published "$prefix-caddy" 2019)/"
  export WAFISH_TEST_TRAEFIK_HTTPS="$(published "$prefix-traefik" 443)"
  export WAFISH_TEST_TRAEFIK_ADMIN="http://127.0.0.1:$(published "$prefix-traefik" 8080)/"
  ready "${WAFISH_TEST_CADDY_ADMIN}config/" && ready "${WAFISH_TEST_TRAEFIK_ADMIN}api/version"
}
logs() {
  for resource in pebble caddy traefik; do
    docker logs "$prefix-$resource" >&2 || true
  done
}

# Obtain the ephemeral issuing root through Pebble's authenticated private management endpoint.
# No permissive TLS callback, curl -k, system trust modification, or challenge bypass is used.
pebble_admin="https://127.0.0.1:$(published "$prefix-pebble" 15000)/roots/0"
if ! ready --cacert "$work/trust/endpoint-ca.pem" "$pebble_admin" ||
   ! curl --silent --fail --cacert "$work/trust/endpoint-ca.pem" "$pebble_admin" -o "$WAFISH_TEST_ACME_ISSUING_ROOT" ||
   ! providers_ready ||
   ! dotnet run --project tests/Wafish.Ingress.Regression -c Release --no-build -- --acme; then
  logs
  exit 1
fi

# The provider state volumes stay intact; the same issued leaf must survive a process restart.
if ! docker restart "$prefix-caddy" "$prefix-traefik" >/dev/null ||
   ! providers_ready ||
   ! dotnet run --project tests/Wafish.Ingress.Regression -c Release --no-build -- --acme-restart; then
  logs
  exit 1
fi
