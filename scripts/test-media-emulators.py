#!/usr/bin/env python3
"""Run media regressions against disposable TLS S3 and Azurite processes."""
import argparse
import base64
from contextlib import ExitStack
import os
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import tempfile
import time


def port():
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return listener.getsockname()[1]


def start(stack, command, env, number):
    process = subprocess.Popen(command, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, env=env)
    def stop():
        process.terminate()
        try:
            process.wait(timeout=8)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
    stack.callback(stop)
    for _ in range(200):
        if process.poll() is not None:
            raise RuntimeError(f"{command[0]} exited before it became ready")
        try:
            with socket.create_connection(("127.0.0.1", number), timeout=0.3):
                return
        except OSError:
            time.sleep(0.1)
    raise TimeoutError(command[0])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--coverage", type=Path, help="Collect .NET line coverage in Cobertura format")
    options = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    for binary in ["moto_server", "azurite-blob", "openssl", "dotnet"]:
        if shutil.which(binary) is None:
            raise SystemExit(f"Missing {binary}. See docs/media.md.")
    with tempfile.TemporaryDirectory(prefix="wafish-media-") as folder, ExitStack() as stack:
        path = Path(folder)
        cert, key = str(path / "cert.pem"), str(path / "key.pem")
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-noenc", "-days", "1",
                        "-subj", "/CN=localhost", "-addext", "subjectAltName=IP:127.0.0.1,DNS:localhost",
                        "-keyout", key, "-out", cert], check=True, stderr=subprocess.DEVNULL)
        s3port, azport = port(), port()
        while azport == s3port:
            azport = port()
        azure_key = base64.b64encode(secrets.token_bytes(32)).decode()
        env = dict(os.environ, SSL_CERT_FILE=cert, AZURITE_ACCOUNTS=f"fixture:{azure_key}",
                   WAFISH_MEDIA_TEST_ACCESS="fixture", WAFISH_MEDIA_TEST_SECRET=secrets.token_hex(20),
                   WAFISH_MEDIA_S3_EMULATOR=f"https://127.0.0.1:{s3port}",
                   WAFISH_MEDIA_AZURITE=f"DefaultEndpointsProtocol=https;AccountName=fixture;AccountKey={azure_key};BlobEndpoint=https://127.0.0.1:{azport}/fixture;")
        env.pop("WAFISH_MEDIA_LIVE_SOURCE", None)
        env["AWS_ACCESS_KEY_ID"] = env["WAFISH_MEDIA_TEST_ACCESS"]
        env["AWS_SECRET_ACCESS_KEY"] = env["WAFISH_MEDIA_TEST_SECRET"]
        env.pop("AWS_SESSION_TOKEN", None)
        start(stack, ["moto_server", "-H", "127.0.0.1", "-p", str(s3port), "-c", cert, "-k", key], env, s3port)
        start(stack, ["azurite-blob", "--blobHost", "127.0.0.1", "--blobPort", str(azport),
                      "--cert", cert, "--key", key, "--oauth", "basic", "--disableTelemetry", "--location", str(path / "azurite")], env, azport)
        runner = ["dotnet", str(root / "tests/Wafish.Regression/bin/Release/net10.0/Wafish.Regression.dll"), "--group", "media"]
        if options.coverage:
            runner = ["dotnet", "dotnet-coverage", "collect", "-f", "cobertura", "-o", str(options.coverage.resolve()), *runner]
        subprocess.run(runner, cwd=root, env=env, check=True)


if __name__ == "__main__":
    main()
