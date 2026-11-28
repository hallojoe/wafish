#!/usr/bin/env python3
"""Run visitor checks against an owned standalone Redis and three cluster primaries."""
import argparse
import os
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import tempfile
import time

import redis


def port():
    with socket.socket() as listener:
        listener.bind(('127.0.0.1', 0))
        return listener.getsockname()[1]


def wait_until(check, seconds=30):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        try:
            if check():
                return
        except redis.RedisError:
            pass
        time.sleep(.1)
    raise RuntimeError('Owned Redis fixture did not become ready')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--configuration', choices=('Debug', 'Release'), default='Release')
    parser.add_argument('--groups', nargs='+', default=['visitor-cluster', 'google-login', 'visitor-accounts'])
    args = parser.parse_args()
    binary = os.environ.get('WAFISH_REDIS_SERVER') or shutil.which('redis-server')
    if not binary:
        parser.error('Set WAFISH_REDIS_SERVER to a Redis 7+ server executable')
    root = Path(__file__).resolve().parent.parent
    processes, clients, logs = [], [], []
    with tempfile.TemporaryDirectory(prefix='wafish-visitor-cluster-') as directory:
        try:
            ports = [port() for _ in range(4)]
            bus_ports = [port() for _ in range(4)]
            for index, number in enumerate(ports):
                node = Path(directory) / str(index)
                node.mkdir()
                log = (node / 'redis.log').open('w')
                logs.append(log)
                command = [binary, '--bind', '127.0.0.1', '--port', str(number), '--dir', str(node),
                           '--save', '', '--appendonly', 'no']
                if index:
                    command += ['--cluster-enabled', 'yes', '--cluster-config-file', 'nodes.conf',
                                '--cluster-port', str(bus_ports[index]), '--cluster-announce-ip', '127.0.0.1']
                processes.append(subprocess.Popen(command, stdout=log, stderr=subprocess.STDOUT))
                client = redis.Redis(host='127.0.0.1', port=number, socket_timeout=3)
                clients.append(client)
                wait_until(client.ping)
            for client in clients[2:]:
                client.execute_command('CLUSTER', 'MEET', '127.0.0.1', ports[1], bus_ports[1])
            wait_until(lambda: all(len(client.cluster('nodes')) == 3 for client in clients[1:]))
            for client, bounds in zip(clients[1:], [(0, 5460), (5461, 10922), (10923, 16383)]):
                client.execute_command('CLUSTER', 'ADDSLOTSRANGE', *bounds)
            wait_until(lambda: all(client.cluster('info')['cluster_state'] == 'ok' for client in clients[1:]))
            environment = dict(os.environ, WAFISH_EXTERNALLOGIN_REDIS=f'127.0.0.1:{ports[0]},abortConnect=false',
                               WAFISH_EXTERNALLOGIN_CLUSTER=f'127.0.0.1:{ports[1]},allowAdmin=true,abortConnect=false',
                               WAFISH_REDIS_SOURCE_URL=f'redis://127.0.0.1:{ports[0]}/0',
                               WAFISH_REDIS_TARGET_URL=f'redis://127.0.0.1:{ports[1]}/0',
                               WAFISH_REDIS_MIGRATION_PYTHON=sys.executable)
            for group in args.groups:
                subprocess.run(['dotnet', 'run', '--project', 'tests/Wafish.Regression', '-c', args.configuration,
                                '--no-build', '--', '--group', group], cwd=root, env=environment, check=True)
        finally:
            for client in clients:
                client.close()
            for process in processes:
                if process.poll() is None:
                    process.terminate()
            for process in processes:
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
            for log in logs:
                log.close()


if __name__ == '__main__':
    main()
