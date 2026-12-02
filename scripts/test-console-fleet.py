#!/usr/bin/env python3
"""Qualify the console against isolated HTTPS hosts and outbound-only managed gateways."""
import contextlib
import hashlib
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import tempfile
import time
import uuid

REPO = Path(__file__).resolve().parents[1]
IMAGE = "mcr.microsoft.com/dotnet/aspnet:10.0"
BASELINE = "1.2.1-pre"


def run(*args, **kwargs):
    return subprocess.run([str(arg) for arg in args], check=True, text=True, capture_output=True, **kwargs).stdout.strip()


def wait(check, label):
    deadline = time.monotonic() + 90
    while time.monotonic() < deadline:
        if check():
            return
        time.sleep(0.5)
    raise RuntimeError("Timed out waiting for " + label)


def qualification(root, cleanup):
    prefix = "wafish-qa-" + uuid.uuid4().hex[:10]
    tool = os.environ.get("CONTAINER_CLI", "podman")
    ca = root / "ca.pem"
    signing_key = root / "authority.key"
    run("openssl", "req", "-new", "-x509", "-nodes", "-newkey", "rsa:2048", "-days", "1",
        "-subj", "/CN=Wafish QA", "-keyout", signing_key, "-out", ca)

    def leaf(name, purpose, hosts=()):
        private, csr, pem = [root / (name + suffix) for suffix in (".key", ".csr", ".pem")]
        run("openssl", "req", "-new", "-nodes", "-newkey", "rsa:2048", "-subj", "/CN=" + name, "-keyout", private, "-out", csr)
        ext = root / (name + ".ext")
        ext.write_text("basicConstraints=CA:FALSE\nextendedKeyUsage=" + purpose + "\n" +
                       ("subjectAltName=" + ",".join("DNS:" + host for host in hosts) if hosts else "") + "\n")
        run("openssl", "x509", "-req", "-in", csr, "-CA", ca, "-CAkey", signing_key, "-CAcreateserial",
            "-days", "1", "-extfile", ext, "-out", pem)
        pfx = root / (name + ".pfx")
        run("openssl", "pkcs12", "-export", "-in", pem, "-inkey", private, "-out", pfx, "-passout", "pass:")
        der = subprocess.check_output(["openssl", "x509", "-in", pem, "-outform", "DER"])
        return pfx, hashlib.sha256(der).hexdigest().upper()

    service = root / "service"
    console = root / "console"
    legacy = root / "legacy"
    for project, dest in [("tests/Wafish.Fleet.Host", service), ("tools/Wafish.Console", console)]:
        run("dotnet", "publish", REPO / project, "-c", "Release", "-o", dest)
    old = root / "previous-source"
    old.mkdir()
    shutil.copy(REPO / "tests/Wafish.Fleet.Host/Program.cs", old)
    (old / "Wafish.Fleet.Host.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
        '<Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup>' +
        ''.join(f'<PackageReference Include="{name}" Version="{BASELINE}" />' for name in ("Wafish.Administration", "Wafish.Storage.Sqlite")) +
        '</ItemGroup></Project>')
    run("dotnet", "publish", old, "-c", "Release", "-o", legacy)

    front, management = prefix + "-operators", prefix + "-gateways"
    for network in (front, management):
        run(tool, "network", "create", network)
        cleanup.callback(run, tool, "network", "rm", network)
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
    origins = {name: f"https://{name}.console.test:{port}" for name in ("fleet", "standalone")}
    passwords = {name: secrets.token_urlsafe(32) for name in origins}

    def start(name, networks, assembly, args, certs):
        directory = root / ("certs-" + name)
        directory.mkdir()
        shutil.copy(ca, directory / "ca.pem")
        for destination, credential in certs.items():
            shutil.copy(credential, directory / destination)
        state = root / ("state-" + name)
        state.mkdir()
        command = [tool, "run", "-d", "--name", prefix + "-" + name, "--hostname", name,
                   "-v", f"{assembly}:/app:ro,z", "-v", f"{directory}:/certs:ro,z", "-v", f"{state}:/state:z",
                   "-w", "/state", "-e", "SSL_CERT_FILE=/certs/ca.pem"]
        for network in networks:
            command += ["--network", network + ":alias=" + name]
        run(*command, *args, IMAGE, "dotnet", "/app/" + ("Wafish.Console.dll" if name == "console" else "Wafish.Fleet.Host.dll"))
        cleanup.callback(run, tool, "rm", "-f", prefix + "-" + name)
        return directory

    for name, key, networks in [("controller", "fleet", [front, management]), ("standalone", "standalone", [front])]:
        secret = root / (key + ".secret")
        secret.write_text(passwords[key])
        start(name, networks, service, ["-e", "FleetRole=" + name, "-e", "Gateway__Console__DisplayName=" + name],
              {"server.pfx": leaf(name, "serverAuth", [name, key + ".console.test"])[0], "key": secret})
    flags = ["-p", f"127.0.0.1:{port}:8443", "-e", "ASPNETCORE_URLS=https://+:8443",
             "-e", "ASPNETCORE_Kestrel__Certificates__Default__Path=/certs/server.pfx"]
    for target, host in [("fleet", "controller"), ("standalone", "standalone")]:
        flags += ["-e", f"Console__Targets__{target}__Address=https://{host}:8443/ops",
                  "-e", f"Console__Targets__{target}__Origin={origins[target]}"]
    start("console", [front], console, flags, {"server.pfx": leaf("console", "serverAuth", [n + ".console.test" for n in origins])[0]})

    def api(path, body=None, target="fleet", expected=200, password=None):
        url = origins[target] + "/wafish/api/" + path
        # Pass credentials through stdin and keep them out of process listings.
        flags = ["curl", "--noproxy", "*", "--silent", "--show-error", "--max-time", "5", "--cacert", ca,
                 "--resolve", f"{target}.console.test:{port}:127.0.0.1", "--write-out", "\n%{http_code}", "--config", "-"]
        if body is not None:
            flags += ["--json", json.dumps(body)]
        result = run(*flags, url, input='header = "X-Api-Key: ' + (password or passwords[target]) + '"\n')
        payload, _, status = result.rpartition("\n")
        if int(status) != expected:
            raise RuntimeError(f"{path} returned HTTP {status}, expected {expected}")
        return json.loads(payload) if payload else {}

    def available():
        try:
            return api("console/v1/capabilities")["role"] == "controller"
        except (RuntimeError, subprocess.CalledProcessError):
            return False

    wait(available, "controller TLS and console routing")
    assert api("console/v1/capabilities", target="standalone")["identity"] == "standalone"
    api("console/v1/capabilities", target="standalone", password=passwords["fleet"], expected=401)
    print("PASS independent TLS targets and operator authentication", flush=True)
    fingerprints = {}
    directories = {}
    for name, assembly in [("east", service), ("west", service), ("previous", legacy)]:
        cert, fingerprints[name] = leaf(name, "clientAuth")
        directories[name] = start(name, [management], assembly, ["-e", "FleetRole=managed", "-e", "GatewayId=" + name], {"client.pfx": cert})
        api("fleet/enroll", {"id": name, "group": "production", "certificates": [fingerprints[name]], "revoked": False, "expectedRevision": api("fleet")["revision"]})

    def gateways():
        return {g["id"]: g for g in api("fleet/status")["gateways"]}

    def publish(configuration, targets):
        return api("fleet/publish", {"expectedRevision": api("fleet")["revision"], "group": "production", "configuration": configuration, "targets": targets})

    names = list(fingerprints)
    base = {"protocol": 1, "schema": 1, "bindings": [], "routes": [{"routeId": "site", "clusterId": "origin", "match": {"path": "/site"}}],
            "clusters": [{"clusterId": "origin", "destinations": {"site": {"address": "https://upstream.invalid/"}}}]}
    publish(base, ["east"])
    wait(lambda: gateways()["east"]["active"] == 1, "canary activation")
    assert gateways()["west"]["desired"] == 0
    api("fleet/rollout", {"expectedRevision": api("fleet")["revision"], "group": "production", "revision": 1, "targets": names})
    wait(lambda: all(g["active"] == 1 for g in gateways().values()), "mixed-version rollout")
    assert api("fleet/previous/inspections", {})["status"] == "unsupported"
    ticket = api("fleet/east/inspections", {})["id"]
    wait(lambda: api("fleet/east/inspections/" + ticket)["status"] == "complete", "outbound-only inspection")
    result = api("fleet/east/inspections/" + ticket)["result"]
    assert result["activeRevision"] == 1 and result["routes"][0]["route"] == "site"
    print("PASS canary, mixed-version rollout, and outbound inspection", flush=True)
    changed = json.loads(json.dumps(base))
    changed["routes"][0]["authorizationPolicy"] = "east-only"
    publish(changed, ["east", "west"])
    wait(lambda: gateways()["east"]["active"] == 2 and gateways()["west"]["outcome"] == "rejected", "partial activation")
    assert gateways()["west"]["active"] == 1
    publish(base, names)
    wait(lambda: all(g["active"] == 3 for g in gateways().values()), "rollback")
    print("PASS partial activation and rollback as a new revision", flush=True)

    new_cert, new_print = leaf("east-rotated", "clientAuth")
    def enroll(fingerprints, revoked):
        api("fleet/enroll", {"expectedRevision": api("fleet")["revision"], "id": "east", "group": "production",
                             "certificates": fingerprints, "revoked": revoked})
    enroll([fingerprints["east"], new_print], False)
    shutil.copy(new_cert, directories["east"] / "next.pfx")
    (directories["east"] / "next.pfx").replace(directories["east"] / "client.pfx")
    enroll([new_print], False)
    publish(base, ["east"])
    wait(lambda: gateways()["east"]["active"] == 4, "rotated client certificate")
    enroll([new_print], True)
    assert api("fleet/east/inspections/" + ticket)["status"] == "unavailable"
    run(tool, "stop", "-t", "2", prefix + "-controller")
    # No controller listener is available while this gateway serves its recovered active state.
    run(tool, "restart", prefix + "-west")
    def ready():
        try:
            result = run(tool, "exec", prefix + "-west", "bash", "-c",
                         "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /ready HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3 && head -1 <&3")
            return " 200 " in result
        except subprocess.CalledProcessError:
            return False
    wait(ready, "offline recovery")
    print("PASS certificate rotation, revocation, and controller-outage recovery", flush=True)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="wafish-fleet-") as directory, contextlib.ExitStack() as cleanup:
        try:
            qualification(Path(directory), cleanup)
        except subprocess.CalledProcessError as error:
            raise SystemExit(f"Qualification command failed: {error.stderr or error.stdout}") from None
