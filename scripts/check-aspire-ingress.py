#!/usr/bin/env python3
"""Exercise both local ingress launch profiles with temporary data and credentials."""
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
from contextlib import ExitStack

ROOT = Path(__file__).resolve().parents[1]
APPHOST = ROOT / "Wafish.AppHost/Wafish.AppHost.csproj"


def aspire(*args, env=None):
    # The start result includes a dashboard token. Never print it.
    result = subprocess.run(["aspire", *args, "--apphost", APPHOST, "--non-interactive"],
                            cwd=ROOT, env=env, capture_output=True, text=True, check=True)
    return result.stdout


def check(provider, directory):
    profile = "ingress-" + provider
    key = secrets.token_hex(32)
    env = os.environ | {"GatewayDataDirectory": directory, f"Parameters__{profile}-{profile}-api-key": key}
    with ExitStack() as stack:
        for name in ("Https", "Admin", "Gateway", "Proxy", "Grpc"):
            listener = stack.enter_context(socket.socket())
            listener.bind(("127.0.0.1", 0))
            env[f"Ingress__{name}Port"] = str(listener.getsockname()[1])

    client = urllib.request.build_opener(urllib.request.ProxyHandler({}))

    def api(path, method="GET"):
        url = f"http://127.0.0.1:{env['Ingress__GatewayPort']}/wafish/api/ingress/{path}"
        request = urllib.request.Request(url, headers={"X-Api-Key": key}, method=method)
        with client.open(request, timeout=45) as response:
            return json.load(response)

    output = aspire("start", "--isolated", "--launch-profile", profile, "--format", "Json", env=env)
    info, _ = json.JSONDecoder().raw_decode(output[output.index("{"):])
    pid = str(info["appHostPid"])
    try:
        aspire("wait", "native-" + provider)
        aspire("wait", "ingress-gateway", "--status", "up")
        for attempt in range(60):
            try:
                preview = api("preview")
                break
            except urllib.error.HTTPError:
                raise
            except urllib.error.URLError:
                if attempt == 59:
                    raise
                time.sleep(0.25)

        assert api("status")["provider"].lower() == provider
        assert [route["host"] for route in preview["routes"]] == ["native.dev.localhost"]
        api(f"synchronize/{preview['revision']}", "POST")
        assert api("status")["phaseName"] == "Observed"

        port = env["Ingress__HttpsPort"]
        result = subprocess.check_output([
            "curl", "-kfsS", "--noproxy", "*", "--max-time", "10",
            "--resolve", f"native.dev.localhost:{port}:127.0.0.1",
            f"https://native.dev.localhost:{port}/api/local-service/instance",
        ])
        assert json.loads(result)["instance"] == "ingress-service"
        print(f"{profile} served the sample over HTTPS.")
    finally:
        aspire("stop", "--pid", pid)


if __name__ == "__main__":
    running = json.loads(subprocess.check_output(["aspire", "ps", "--format", "Json", "--non-interactive"], cwd=ROOT))
    if any(Path(item["appHostPath"]).resolve() == APPHOST for item in running):
        raise SystemExit("Stop the existing Wafish AppHost before running this check.")
    with tempfile.TemporaryDirectory(prefix="wafish-ingress-") as directory:
        for provider in ("caddy", "traefik"):
            check(provider, directory)
