#!/usr/bin/env python3
"""Exercise the actual SampleGateway administration and both hybrid traffic paths on Linux."""

import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
PATH = "/api/local-service/instance"


def ports(count):
    sockets = []
    try:
        for _ in range(count):
            sock = socket.socket()
            sockets.append(sock)
            sock.bind(("127.0.0.1", 0))
        return [sock.getsockname()[1] for sock in sockets]
    finally:
        for sock in sockets:
            sock.close()


def curl(url, *args):
    return subprocess.run(
        ["curl", "--noproxy", "*", "--silent", "--show-error", "--max-time", "3", *args, url],
        text=True, capture_output=True, check=True,
    ).stdout


def until(action, description):
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline:
        try:
            return action()
        except (subprocess.CalledProcessError, ValueError, AssertionError, KeyError):
            time.sleep(0.5)
    raise RuntimeError(f"Timed out: {description}")


def run(provider):
    https, admin, dashboard, proxy, grpc, inline, direct = ports(7)
    key = secrets.token_hex(32)
    prefix = f"wafish-hybrid-{provider}-{secrets.token_hex(6)}"
    processes = []
    with tempfile.TemporaryDirectory(prefix=prefix) as tmp:
        work = Path(tmp)
        dynamic = work / "dynamic"
        dynamic.mkdir()
        state = work / "state"
        state.mkdir()

        def project(name, env, log):
            base = os.environ | {
                "ASPNETCORE_ENVIRONMENT": "Development",
                "ASPNETCORE_AUTO_BROWSER": "0",
                "Sample__Orchestrated": "true",
                "Gateway__Registration__Enabled": "false",
            }
            with (work / log).open("w") as output:
                process = subprocess.Popen(
                    ["dotnet", "run", "--project", str(ROOT / "samples" / name),
                     "-c", "Release", "--no-build", "--no-launch-profile"],
                    cwd=ROOT, env=base | env, stdout=output, stderr=subprocess.STDOUT,
                    start_new_session=True,
                )
            processes.append(process)

        def get_api(route, *extra):
            response = curl(
                f"http://127.0.0.1:{dashboard}/wafish/api/ingress/{route}",
                "--fail-with-body", "-H", f"X-Api-Key: {key}", *extra,
            )
            return json.loads(response)

        def request(host, path):
            return curl(f"https://{host}:{https}{path}", "-k", "-i",
                        "--resolve", f"{host}:{https}:127.0.0.1")

        def fixture(host, instance, expect_inline):
            response = request(host, PATH)
            headers, body = response.split("\n\n", 1)
            assert " 200 " in headers.splitlines()[0], headers.splitlines()[0]
            assert json.loads(body)["instance"] == instance
            assert ("x-wafish-inline-fixture: true" in headers.lower()) == expect_inline

        try:
            project("SampleLocalService", {
                "BACKEND_HTTP_PORT": str(inline),
                "Gateway__Registration__InstanceId": "hybrid-inline",
            }, "inline.log")
            project("SampleLocalService", {
                "BACKEND_HTTP_PORT": str(direct),
                "Gateway__Registration__InstanceId": "hybrid-direct",
                "Sample__NativeDirectFixture": "true",
            }, "direct.log")
            for port in (inline, direct):
                until(lambda: curl(f"http://127.0.0.1:{port}/health", "--fail"), "backend readiness")

            docker = ["docker", "run", "-d", "--name", prefix, "--network", "host"]
            if provider == "caddy":
                bootstrap = work / "bootstrap.json"
                bootstrap.write_text(json.dumps({"admin": {"listen": f"127.0.0.1:{admin}"}}))
                docker += ["-v", f"{bootstrap}:/etc/wafish/bootstrap.json:ro",
                           "docker.io/library/caddy:2.10.2", "caddy", "run", "--config",
                           "/etc/wafish/bootstrap.json"]
                ready_path = "config/"
            else:
                docker += ["-v", f"{dynamic}:/etc/wafish/dynamic:ro", "docker.io/library/traefik:v3.5.4",
                           "--api.insecure=true", f"--entrypoints.traefik.address=127.0.0.1:{admin}",
                           f"--entrypoints.websecure.address=127.0.0.1:{https}",
                           "--providers.file.directory=/etc/wafish/dynamic", "--providers.file.watch=true"]
                ready_path = "api/version"
            subprocess.run(docker, check=True, stdout=subprocess.DEVNULL)
            until(lambda: curl(f"http://127.0.0.1:{admin}/{ready_path}", "--fail"), "provider readiness")

            project("SampleGateway", {
                "GATEWAY_HTTP_PORT": str(dashboard),
                "GATEWAY_GRPC_PORT": str(grpc),
                "GATEWAY_PROXY_PORT": str(proxy),
                "Gateway__Deployment__Mode": "Split",
                "Gateway__Deployment__EndpointRoles__Gateway": "Dashboard",
                "Gateway__Deployment__EndpointRoles__Grpc": "Proxy",
                "Gateway__Deployment__EndpointRoles__NativeProxy": "Proxy",
                "Gateway__Dashboard__Auth__AuthMode": "ApiKey",
                "Gateway__Dashboard__Auth__ApiKey": key,
                "Gateway__Dashboard__Auth__TwoFactorStatePath": str(work / "twofactor.json"),
                "Gateway__Storage__Sqlite__ConnectionString": f"Data Source={work / 'gateway.db'}",
                "Sample__NativeIngress__Provider": provider,
                "Sample__NativeIngress__DedicatedInstance": "true",
                "Sample__NativeIngress__AdminUrl": f"http://127.0.0.1:{admin}/",
                "Sample__NativeIngress__ProxyOrigin": f"http://127.0.0.1:{proxy}/",
                "Sample__NativeIngress__HttpsPort": str(https),
                "Sample__NativeIngress__ApprovedHosts__0": "native.dev.localhost",
                "Sample__NativeIngress__StateDirectory": str(state),
                "Sample__NativeIngress__Scope": prefix,
                "Sample__NativeIngress__DynamicDirectory": str(dynamic),
                "Sample__NativeIngress__EnableDirectFixture": "true",
                "Sample__NativeIngress__ManageApplications": "true",
                "Sample__NativeIngress__DirectFixturePort": str(direct),
                "ReverseProxy__Routes__native-fixture__ClusterId": "native-fixture",
                "ReverseProxy__Routes__native-fixture__Match__Hosts__0": "native.dev.localhost",
                "ReverseProxy__Routes__native-fixture__Match__Path": PATH,
                "ReverseProxy__Clusters__native-fixture__Destinations__one__Address": f"http://127.0.0.1:{inline}/",
            }, "gateway.log")
            preview = until(lambda: get_api("preview"), "gateway preview")
            assert preview["selectionRevision"] == 0
            assert all(route["host"] != "direct.dev.localhost" for route in preview["routes"])
            catalog = get_api("applications")
            assert catalog["enabledIds"] == [] and catalog["revision"] == 0
            selected = get_api("applications", "-X", "PUT", "-H", "Content-Type: application/json",
                               "-d", json.dumps({"expectedRevision": 0, "enabledIds": ["direct-fixture"]}))
            assert selected["revision"] == 1
            preview = get_api("preview")
            assert preview["selectionRevision"] == 1
            routes = {route["host"]: route for route in preview["routes"]}
            assert routes["direct.dev.localhost"]["executionMode"] in (0, "NativeDirect")
            assert routes["native.dev.localhost"]["executionMode"] in (1, "WafishInline")
            # No credentials: the administration bridge must not allow deployment.
            unauth = curl(f"http://127.0.0.1:{dashboard}/wafish/api/ingress/synchronize/{preview['revision']}",
                          "-X", "POST", "-o", "/dev/null", "-w", "%{http_code}")
            assert unauth in ("401", "403"), unauth
            status = get_api(f"synchronize/{preview['revision']}?selectionRevision=1", "-X", "POST", "--max-time", "45")
            assert status["phase"] in (3, "Observed"), status
            until(lambda: fixture("native.dev.localhost", "hybrid-inline", True), "inline traffic")
            until(lambda: fixture("direct.dev.localhost", "hybrid-direct", False), "direct traffic")
            for host in ("direct.dev.localhost", "native.dev.localhost"):
                response = request(host, "/wafish/api/ingress/status")
                assert " 404 " in response.splitlines()[0], response.splitlines()[0]
            print(f"{provider}: hybrid traffic and management isolation passed")
        except Exception:
            for log in work.glob("*.log"):
                print(f"--- {log.name} ---")
                print(log.read_text(errors="replace").replace(key, "[redacted]")[-10000:])
            subprocess.run(["docker", "logs", prefix], check=False)
            raise
        finally:
            subprocess.run(["docker", "rm", "-f", prefix], stdout=subprocess.DEVNULL,
                           stderr=subprocess.DEVNULL, check=False)
            for process in reversed(processes):
                if process.poll() is None:
                    import signal
                    os.killpg(process.pid, signal.SIGTERM)
            for process in reversed(processes):
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    import signal
                    os.killpg(process.pid, signal.SIGKILL)
                    process.wait()


if __name__ == "__main__":
    for provider in ("caddy", "traefik"):
        run(provider)
