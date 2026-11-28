#!/usr/bin/env python3
"""Migration validation and failure-boundary checks. Real Lua checks use the cluster fixture."""
import importlib.util
from pathlib import Path
import unittest
import os
import sys
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('visitor_migration', Path(__file__).with_name('migrate-visitor-sessions.py'))
migration = importlib.util.module_from_spec(spec)
spec.loader.exec_module(migration)
OLD, NEW = migration.prefixes('fixture')
HANDLE = b'A' * 64


class Source:
    def __init__(self, snapshots):
        self.snapshots = snapshots
        self.changed = False
        self.expired = False

    def scan_iter(self, **kwargs):
        return iter(self.snapshots)

    def eval(self, script, count, key):
        return self.snapshots[key]

    def dump(self, key):
        return None if self.expired else b'changed' if self.changed else self.snapshots[key][2]


class Target:
    def __init__(self):
        self.values = {}
        self.copies = []
        self.acquire = True
        self.finish = True

    def scan_iter(self, **kwargs):
        return iter(list(self.values))

    def set(self, key, value, **kwargs):
        if not self.acquire:
            return False
        self.values[key] = value
        return True

    def get(self, key):
        return self.values.get(key)

    def eval(self, script, count, *args):
        if script == migration.CLEAR:
            del self.values[args[0]]
            return 1
        if script == migration.COPY:
            self.copies.append(args)
            return 1
        if not self.finish:
            return 0
        del self.values[args[0]]
        return 1


class MigrationChecks(unittest.TestCase):
    def source(self, ttl=10000, dump=b'original'):
        return Source({OLD + HANDLE: [b'hash', ttl, dump, [b'ticket', b'encrypted', b'idx1', OLD + b'index:' + HANDLE,
                                                       b'account', OLD + b'account:' + HANDLE], 2000000000000 if ttl >= 0 else -1]})

    def test_reference_boundaries_and_opaque_payloads(self):
        key, values = migration.rewrite(OLD + HANDLE, b'hash', [b'ticket', OLD + b'opaque', b'account', OLD + b'account:' + HANDLE], OLD, NEW)
        self.assertEqual(key, NEW + HANDLE)
        self.assertEqual(values, [b'ticket', OLD + b'opaque', b'account', NEW + b'account:' + HANDLE])
        _, values = migration.rewrite(OLD + b'index:' + HANDLE, b'zset', [OLD + HANDLE, b'42'], OLD, NEW)
        self.assertEqual(values, [b'42', NEW + HANDLE])
        for category in (b'link:', b'link-owner:', b'logout-replay:'):
            self.assertEqual(migration.rewrite(OLD + category + HANDLE, b'string', [b'opaque'], OLD, NEW)[1], [b'opaque'])
        for key, kind, values in [(OLD + b'unknown', b'hash', []), (b'other:' + HANDLE, b'hash', []),
                                   (OLD + HANDLE, b'string', []),
                                   (OLD + HANDLE, b'hash', [b'idx1', b'foreign:index:' + HANDLE]),
                                   (OLD + b'index:' + HANDLE, b'zset', [b'foreign:' + HANDLE, b'42'])]:
            with self.subTest(key=key, kind=kind), self.assertRaises(ValueError):
                migration.rewrite(key, kind, values, OLD, NEW)
        for name in ('', 'Upper', 'bad{tag}', 'a' * 65):
            with self.assertRaises(ValueError):
                migration.prefixes(name)

    def test_ttl_and_persistent_recovery(self):
        for ttl in (10000, -1):
            target = Target()
            with patch.object(migration.time, 'monotonic', side_effect=[0, .25]):
                self.assertEqual(migration.migrate(self.source(ttl), target, 'fixture', 'source'), 1)
            self.assertEqual(target.copies[0][4], -1 if ttl == -1 else 9749)
            self.assertNotIn(NEW + b'migration', target.values)
        target = Target()
        with patch.object(migration.time, 'monotonic', side_effect=[0, 20]):
            self.assertEqual(migration.migrate(self.source(1), target, 'fixture', 'source'), 0)
        self.assertFalse(target.copies)

    def test_failures_retain_fence_and_resume_requires_same_source(self):
        source = self.source(); source.changed = True
        target = Target()
        with self.assertRaises(ValueError):
            migration.migrate(source, target, 'fixture', 'source')
        self.assertIn(NEW + b'migration', target.values)
        with self.assertRaises(ValueError):
            migration.migrate(source, target, 'fixture', 'other-source', resume=True)
        with self.assertRaises(ValueError):
            migration.migrate(source, target, 'fixture', 'source')
        source.changed = False
        target.values[NEW + b'link:' + HANDLE] = b'old-copy-no-longer-in-source'
        self.assertEqual(migration.migrate(source, target, 'fixture', 'source', resume=True), 1)
        self.assertNotIn(NEW + b'link:' + HANDLE, target.values)
        target = Target(); target.acquire = False
        with self.assertRaises(ValueError):
            migration.migrate(source, target, 'fixture', 'source')
        target = Target(); target.finish = False
        with self.assertRaises(ValueError):
            migration.migrate(source, target, 'fixture', 'source')
        self.assertIn(NEW + b'migration', target.values)

    def test_bounds_expiration_and_scan_duplicates(self):
        for source, limit in [(self.source(dump=b'x' * 262145), 100), (self.source(), 0)]:
            target = Target()
            with self.assertRaises(ValueError):
                migration.migrate(source, target, 'fixture', 'source', limit=limit)
            self.assertIn(NEW + b'migration', target.values)
        for source in (Source({OLD + HANDLE: []}), self.source()):
            source.expired = True
            self.assertEqual(migration.migrate(source, Target(), 'fixture', 'source'), 0)
        source = self.source()
        source.scan_iter = lambda **kwargs: iter([OLD + HANDLE, OLD + HANDLE])
        self.assertEqual(migration.migrate(source, Target(), 'fixture', 'source'), 1)

    def test_cli_validation_and_connection_contract(self):
        arguments = ['migrate', '--namespace', 'fixture', '--gateways-stopped']
        environment = {'WAFISH_REDIS_SOURCE_URL': 'rediss://user:secret@source.test:6380/1',
                       'WAFISH_REDIS_TARGET_URL': 'rediss://user:secret@target.test:6380/0'}
        with patch.object(sys, 'argv', arguments), patch.dict(os.environ, environment), \
                patch.object(migration.redis.Redis, 'from_url') as source, \
                patch.object(migration.RedisCluster, 'from_url') as target, patch('builtins.print') as output:
            source.return_value.__enter__.return_value = self.source()
            target.return_value.__enter__.return_value = Target()
            migration.main()
            source.assert_called_once_with(environment['WAFISH_REDIS_SOURCE_URL'], protocol=2, socket_timeout=10)
            target.assert_called_once_with(environment['WAFISH_REDIS_TARGET_URL'], protocol=2, socket_timeout=10)
            self.assertNotIn('secret', str(output.call_args))
        with patch.object(sys, 'argv', arguments + ['--max-keys', '0']), self.assertRaises(ValueError):
            migration.main()
        for invalid in ('https://source.test', 'redis://source.test/0?ssl=false', 'redis://source.test/0#fragment'):
            with patch.object(sys, 'argv', arguments), patch.dict(os.environ, dict(environment, WAFISH_REDIS_SOURCE_URL=invalid)), self.assertRaises(ValueError):
                migration.main()


if __name__ == '__main__':
    result = unittest.TextTestRunner().run(unittest.defaultTestLoader.loadTestsFromTestCase(MigrationChecks))
    raise SystemExit(0 if result.wasSuccessful() else 1)
