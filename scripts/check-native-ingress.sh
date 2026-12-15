#!/usr/bin/env bash
# Start isolated local fixtures. All published ports are loopback-only.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"
work="$(mktemp -d)"
prefix="wafish-ingress-$$-${RANDOM}"
network="$prefix-network"
cleanup() {
  for resource in caddy traefik one two; do
    docker rm -f "$prefix-$resource" >/dev/null 2>&1 || true
  done
  docker network rm "$network" >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT
mkdir "$work/dynamic" "$work/certificates"
chmod 755 "$work" "$work/dynamic"
# Create a disposable private CA and two immutable leaf generations for trusted rotation checks.
# The CA signing key stays outside the provider mount.
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj '/CN=Wafish Fixture CA' \
  -addext 'basicConstraints=critical,CA:TRUE' -addext 'keyUsage=critical,keyCertSign,cRLSign' \
  -keyout "$work/ca-key.pem" -out "$work/ca.pem" >/dev/null 2>&1
printf '%s\n' 'subjectAltName=DNS:cert.dev.localhost' 'basicConstraints=critical,CA:FALSE' \
  'keyUsage=critical,digitalSignature,keyEncipherment' 'extendedKeyUsage=serverAuth' > "$work/leaf.ext"
for generation in 1 2; do
  openssl req -new -newkey rsa:2048 -nodes -subj '/CN=cert.dev.localhost' \
    -keyout "$work/certificates/key-$generation.pem" -out "$work/leaf.csr" >/dev/null 2>&1
  openssl x509 -req -in "$work/leaf.csr" -CA "$work/ca.pem" -CAkey "$work/ca-key.pem" \
    -set_serial "$generation" -days 1 -extfile "$work/leaf.ext" \
    -out "$work/certificates/cert-$generation.pem" >/dev/null 2>&1
done
printf '%s\n' '{"admin":{"listen":"0.0.0.0:2019"}}' > "$work/caddy.json"

docker network create "$network" >/dev/null
docker run -d --name "$prefix-one" --hostname backend-one --network "$network" --network-alias ingress-backend-one docker.io/traefik/whoami:v1.11.0 >/dev/null
docker run -d --name "$prefix-two" --hostname backend-two --network "$network" --network-alias ingress-backend-two docker.io/traefik/whoami:v1.11.0 >/dev/null
docker run -d --name "$prefix-caddy" --network "$network" -p 127.0.0.1::443 -p 127.0.0.1::2019 \
  -v "$work/certificates:/etc/wafish/certificates:ro" -v "$work/caddy.json:/etc/wafish/bootstrap.json:ro" docker.io/library/caddy:2.10.2 \
  caddy run --config /etc/wafish/bootstrap.json >/dev/null
docker run -d --name "$prefix-traefik" --network "$network" -p 127.0.0.1::443 -p 127.0.0.1::8080 \
  -v "$work/certificates:/etc/wafish/certificates:ro" -v "$work/dynamic:/etc/wafish/dynamic:ro" docker.io/library/traefik:v3.5.4 \
  --api.insecure=true --entrypoints.websecure.address=:443 \
  --providers.file.directory=/etc/wafish/dynamic --providers.file.watch=true >/dev/null

published() { docker port "$1" "$2/tcp" | awk -F: 'NR == 1 {print $NF}'; }
export WAFISH_TEST_CADDY_HTTPS="$(published "$prefix-caddy" 443)"
export WAFISH_TEST_CADDY_ADMIN="http://127.0.0.1:$(published "$prefix-caddy" 2019)/"
export WAFISH_TEST_TRAEFIK_HTTPS="$(published "$prefix-traefik" 443)"
export WAFISH_TEST_TRAEFIK_ADMIN="http://127.0.0.1:$(published "$prefix-traefik" 8080)/"
export WAFISH_TEST_TRAEFIK_DIRECTORY="$work/dynamic"
export WAFISH_TEST_CERTIFICATE_DIRECTORY="$work/certificates"
export WAFISH_TEST_CERTIFICATE_ROOT="$work/ca.pem"

ready() {
  for ((attempt=0; attempt<60; attempt++)); do
    if curl --silent --fail --max-time 2 "$1" >/dev/null; then return; fi
    sleep 0.25
  done
  return 1
}
if ! ready "${WAFISH_TEST_CADDY_ADMIN}config/" || ! ready "${WAFISH_TEST_TRAEFIK_ADMIN}api/version" ||
   ! dotnet run --project tests/Wafish.Ingress.Regression -c Release -- --live; then
  docker logs "$prefix-caddy" >&2 || true
  docker logs "$prefix-traefik" >&2 || true
  exit 1
fi
