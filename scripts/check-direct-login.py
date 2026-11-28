#!/usr/bin/env python3
"""Check direct login profiles and persisted-state restarts using an unused AppHost."""
import json
import pathlib
import socket
import subprocess
import tempfile
import urllib.error
import urllib.parse
import urllib.request
import uuid

ROOT = pathlib.Path(__file__).resolve().parents[1]
APPHOST = ROOT / "Wafish.AppHost/Wafish.AppHost.csproj"


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


OPENER = urllib.request.build_opener(NoRedirect)


def get(url):
    try:
        return OPENER.open(url, timeout=20)
    except urllib.error.HTTPError as error:
        return error


def document(text):
    decoder = json.JSONDecoder()
    for index, character in enumerate(text):
        if character in "[{":
            try:
                return decoder.raw_decode(text[index:])[0]
            except ValueError:
                pass
    raise RuntimeError("CLI did not return JSON.")


def cli(*args, settings=None, allow_failure=False):
    command = ["aspire", *args, "--non-interactive"]
    if args[0] != "ps":
        command += ["--apphost", str(APPHOST)]
    if settings is not None:
        command += ["--", *[f"--{key}={value}" for key, value in settings.items()]]
    result = subprocess.run(command, cwd=ROOT, capture_output=True, text=True, timeout=180)
    # CLI output can contain dashboard credentials. Never print it.
    if result.returncode and not allow_failure:
        raise RuntimeError(f"Aspire {args[0]} failed (exit {result.returncode}). Inspect the local Aspire logs.")
    return result.returncode, result.stdout + result.stderr


def main():
    running = document(cli("ps", "--format", "Json")[1])
    if any(pathlib.Path(item.get("appHostPath", "")).resolve() == APPHOST for item in running):
        raise RuntimeError("The target AppHost is already running. Use an unused checkout.")
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    github_keys = None
    with tempfile.TemporaryDirectory(prefix="wafish-direct-login-") as state:
        settings = {"TopologyId": "verify-" + uuid.uuid4().hex[:12], "GatewayDataDirectory": state,
                    "ExternalLogin:GatewayPort": port}
        for provider in ("github", "google"):
            settings[f"Parameters:{provider}-client-id"] = "verification-client"
            settings[f"Parameters:{provider}-client-secret"] = "verification-secret"
        for mode in ("google", "github", "combined", "conflict"):
            settings.update(EnableGitHubLogin=str(mode in ("github", "combined")).lower(),
                            EnableGoogleLogin=str(mode != "github").lower(),
                            EnableExternalLogin=str(mode == "conflict").lower())
            owned = False
            try:
                code, output = cli("start", "--no-build", "--isolated", "--format", "Json",
                                   settings=settings, allow_failure=mode == "conflict")
                owned = code == 0
                if mode == "conflict":
                    assert code != 0 and "Select direct GitHub/Google login or EnableExternalLogin" in output
                    print("PASS conflicting profiles rejected", flush=True)
                    continue
                prefix = "google" if mode == "google" else "github"
                cli("wait", prefix + "-gateway", "--timeout", "60")
                cli("wait", prefix + "-support", "--status", "up", "--timeout", "60")
                resources = document(cli("describe", "--format", "Json")[1])["resources"]
                names = {resource.get("displayName", "") for resource in resources}
                assert all(prefix + "-" + role in names for role in ("gateway", "static", "support", "sessions"))
                assert not any("keycloak" in name for name in names)
                other = "github" if prefix == "google" else "google"
                assert not any(other + "-" + role in names for role in ("gateway", "static", "support", "sessions"))
                if mode != "combined":
                    assert other + "-client-id" not in names and other + "-client-secret" not in names
                origin = "https://localhost:" + str(port)
                for path in ("/", "/_wafish/auth/token-metadata", "/_wafish/auth/jwks", "/sample-capabilities"):
                    with get(origin + path) as response:
                        assert response.status == 200, (mode, path, response.status)
                        if path.endswith("/jwks") and prefix == "github":
                            keys = json.load(response)
                            assert github_keys is None or keys == github_keys, "GitHub signing key changed after restart."
                            github_keys = keys
                with get(origin + "/logged-in/") as response:
                    assert response.status == 302
                with get(origin + "/_wafish/auth/login") as response:
                    if mode == "combined":
                        html = response.read().decode()
                        assert response.status == 200 and "/login/google" in html and "/login/github" in html
                    else:
                        assert response.status == 302
                providers = ("github", "google") if mode == "combined" else (mode,)
                for provider in providers:
                    with get(origin + "/_wafish/auth/login/" + provider) as response:
                        assert response.status == 302
                        target = urllib.parse.urlsplit(response.headers["Location"])
                        query = urllib.parse.parse_qs(target.query)
                        assert query["redirect_uri"] == [origin + "/_wafish/auth/callback/website/" + provider]
                        assert query["client_id"] == ["verification-client"] and query["code_challenge_method"] == ["S256"]
                        if provider == "google":
                            assert target.hostname == "accounts.google.com"
                            assert set(query["scope"][0].split()) == {"openid", "profile", "email"}
                print("PASS", mode, "readiness, resources, callbacks, PKCE, pages, and persisted signing keys", flush=True)
            finally:
                if owned:
                    cli("stop")


if __name__ == "__main__":
    main()
