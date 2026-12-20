#!/usr/bin/env bash
# Install the two development proxies for the AppHost without changing PATH.
set -euo pipefail

if [[ $(uname -s) != Linux || $(uname -m) != x86_64 ]]; then
    echo "Install the native Caddy and Traefik executables for your platform on PATH." >&2
    exit 1
fi

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
tools="$root/Wafish.AppHost/.data/ingress-tools"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cd "$work"

curl -fsSLO https://github.com/caddyserver/caddy/releases/download/v2.10.2/caddy_2.10.2_linux_amd64.tar.gz
echo '747df7ee74de188485157a383633a1a963fd9233b71fbb4a69ddcbcc589ce4e2cc82dacf5dbbe136cb51d17e14c59daeb5d9bc92487610b0f3b93680b2646546  caddy_2.10.2_linux_amd64.tar.gz' | sha512sum -c -
tar -xzf caddy_2.10.2_linux_amd64.tar.gz caddy

curl -fsSLO https://github.com/traefik/traefik/releases/download/v3.5.4/traefik_v3.5.4_linux_amd64.tar.gz
echo '9f1d30b3f3b547da88bf95e49c416cd898968be6f9157571d000e646b2ef8bae  traefik_v3.5.4_linux_amd64.tar.gz' | sha256sum -c -
tar -xzf traefik_v3.5.4_linux_amd64.tar.gz traefik

install -d "$tools"
install -m 755 caddy traefik "$tools/"
