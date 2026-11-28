#!/usr/bin/env python3
"""Test publication selection and push routing without contacting registries."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import zipfile

REPO = Path(__file__).resolve().parent.parent
spec = importlib.util.spec_from_file_location('publication', REPO / 'scripts/prepare-publication.py')
publication = importlib.util.module_from_spec(spec)
spec.loader.exec_module(publication)


class PublicationTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='wafish-publication-test-')
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.env = patch.dict(os.environ, {'GITHUB_REF_TYPE': 'branch', 'GITHUB_REF_NAME': 'main', 'GITHUB_EVENT_NAME': 'workflow_dispatch'})
        self.env.start()
        self.addCleanup(self.env.stop)
        (self.root / 'src').mkdir()
        (self.root / 'src/Directory.Build.props').write_text('<Project><PropertyGroup><Version>0.0.0-dev</Version></PropertyGroup></Project>')
        # The dependent sorts first alphabetically. Publication must still put its dependency first.
        for name, reference in [('Wafish.A', 'Wafish.Z'), ('Wafish.Z', None)]:
            folder = self.root / 'src' / name
            folder.mkdir()
            refs = f'<ItemGroup><ProjectReference Include="../{reference}/{reference}.csproj" /></ItemGroup>' if reference else ''
            (folder / f'{name}.csproj').write_text(f'<Project>{refs}</Project>')
            for extension in ('nupkg', 'snupkg'):
                self.archive(name, extension)

    def archive(self, name, extension, version='1.0.0-rc.1'):
        path = self.root / 'artifacts/package-checks' / f'{name}.1.0.0-rc.1.{extension}'
        path.parent.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(path, 'w') as archive:
            archive.writestr(f'{name}.nuspec', f'<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata><id>{name}</id><version>{version}</version></metadata></package>')
        return path

    def prepare(self, package='all'):
        return publication.prepare(self.root, package, '1.0.0-rc.1')

    def test_all_packages_publish_dependencies_first(self):
        manifest = self.prepare()
        self.assertEqual(['Wafish.Z', 'Wafish.A'], manifest['packages'])
        self.assertEqual(4, len(manifest['sha256']))
        self.assertTrue(all(len(value) == 64 for value in manifest['sha256'].values()))

    def test_single_selection_excludes_dependencies_and_stale_output(self):
        self.prepare()
        self.prepare('Wafish.A')
        output = self.root / 'artifacts/publish'
        self.assertEqual(['Wafish.A.1.0.0-rc.1.nupkg'], (output / 'packages.txt').read_text().splitlines())
        self.assertFalse(list(output.glob('Wafish.Z*')))

    def test_manual_version_does_not_require_source_edits(self):
        for version in ('1.0.0', '2.3.4-rc.7'):
            with self.subTest(version=version):
                self.assertEqual(2, len(publication.check_inputs(self.root, 'all', version)))

    def test_unknown_selection_rejected(self):
        with self.assertRaisesRegex(ValueError, 'Unknown package'):
            self.prepare('../Wafish.A')

    def test_mismatched_release_tag_rejected(self):
        with patch.dict(os.environ, {'GITHUB_REF_TYPE': 'tag', 'GITHUB_REF_NAME': 'v1.0.0'}):
            with self.assertRaisesRegex(ValueError, 'selected tag'):
                self.prepare()

    def test_matching_release_tag_accepted(self):
        for tag in ('v1.0.0-rc.1', '1.0.0-rc.1'):
            with self.subTest(tag=tag), patch.dict(os.environ, {'GITHUB_REF_TYPE': 'tag', 'GITHUB_REF_NAME': tag}):
                self.prepare()

    def release_environment(self, tag, prerelease, **overrides):
        event = {'action': 'published', 'release': {'tag_name': tag, 'prerelease': prerelease, 'draft': False}}
        event.update(overrides)
        event_path = self.root / 'release.json'
        event_path.write_text(json.dumps(event))
        return patch.dict(os.environ, {
            'GITHUB_EVENT_NAME': 'release', 'GITHUB_EVENT_PATH': str(event_path),
            'GITHUB_REF_TYPE': 'tag', 'GITHUB_REF_NAME': tag,
        })

    def test_release_tag_and_status_matrix(self):
        for tag, prerelease, allowed in [
            ('v1.1.1', False, True),
            ('v1.1.1-pre', True, True),
            ('v1.2.1-rc', True, True),
            ('v1.2.1-rc.1', True, True),
            ('v1.2.1-alpha-beta.2', True, True),
            ('1.1.0', False, True),
            ('1.1.0-rc.1', True, True),
            ('1.1.0-beta.2', True, True),
            ('1.1.0-rc.1', False, False),
            ('1.1.0', True, False),
            ('v1.1.1-pre', False, False),
            ('v1.2.1-rc', False, False),
            ('v1.1.1', True, False),
        ]:
            with self.subTest(tag=tag, prerelease=prerelease), self.release_environment(tag, prerelease):
                if allowed:
                    self.assertEqual(tag.removeprefix('v'), publication.release_version())
                else:
                    with self.assertRaises(ValueError):
                        publication.release_version()

    def test_invalid_release_tags_rejected(self):
        for tag in [None, '', 'release-1.2.3', 'vv1.2.3', '1.2', '1.02.3', '1.2.3-rc.01',
                    'v1.2', 'v1.2.3.4', 'v01.2.3', 'v1.2.3+build', 'v1.2.3-01',
                    'v1.2.3-rc..1', 'v1.2.3-rc.01', 'v1.2.3\nversion=9.9.9']:
            if tag is None:
                with self.assertRaises(ValueError): publication.version_from_tag(tag)
                continue
            with self.subTest(tag=tag), self.release_environment(tag, True):
                with self.assertRaises(ValueError):
                    publication.release_version()

    def test_unpublished_or_malformed_release_rejected(self):
        for overrides in [
            {'action': 'created'},
            {'action': 'edited'},
            {'release': {'tag_name': 'v1.0.0-rc.1', 'prerelease': True, 'draft': True}},
            {'release': {'tag_name': 'v1.0.0-rc.1', 'prerelease': 'true', 'draft': False}},
            {'release': {}},
        ]:
            with self.subTest(overrides=overrides), self.release_environment('v1.0.0-rc.1', True, **overrides):
                with self.assertRaises(ValueError):
                    publication.release_version()

    def test_release_checks_apply_to_normal_preparation(self):
        with self.release_environment('v1.0.0-rc.1', False):
            with self.assertRaisesRegex(ValueError, 'must be marked'):
                self.prepare()
        self.assertFalse((self.root / 'artifacts/publish').exists())

    def test_release_version_cannot_differ_from_package_version(self):
        with self.release_environment('v1.1.1-pre', True):
            with self.assertRaisesRegex(ValueError, 'match the release tag'):
                self.prepare()

    def test_release_version_overrides_development_metadata(self):
        with self.release_environment('v1.1.1-pre', True):
            self.assertEqual(2, len(publication.check_inputs(self.root, 'all', publication.release_version())))

    def test_cli_resolves_release_and_manual_versions(self):
        version = '1.1.0-rc.1'
        output = self.root / 'outputs.txt'
        command = ['python3', str(REPO / 'scripts/prepare-publication.py'), '--package', 'all', '--resolve-version']
        for tag in ('1.1.0', 'v1.1.0', '1.1.0-rc.1', 'v1.1.0-rc.1'):
            with self.subTest(tag=tag), self.release_environment(tag, '-' in tag):
                result = subprocess.run(command, env=dict(os.environ, GITHUB_OUTPUT=str(output)), capture_output=True, text=True)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual(f'version={tag.removeprefix("v")}\n', output.read_text())
            output.unlink()
        result = subprocess.run(command+['--version', version], env=dict(os.environ, GITHUB_OUTPUT=str(output)), capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(f'version={version}\n', output.read_text())

    def test_invalid_release_writes_no_workflow_output(self):
        output = self.root / 'outputs.txt'
        with self.release_environment('v1.0.0-rc.1', False):
            result = subprocess.run(
                ['python3', str(REPO / 'scripts/prepare-publication.py'), '--package', 'all', '--resolve-version'],
                env=dict(os.environ, GITHUB_OUTPUT=str(output)), capture_output=True, text=True)
        self.assertNotEqual(0, result.returncode)
        self.assertIn('must be marked', result.stderr)
        self.assertFalse(output.exists())

    def test_missing_symbols_rejected_before_staging(self):
        (self.root / 'artifacts/package-checks/Wafish.A.1.0.0-rc.1.snupkg').unlink()
        with self.assertRaisesRegex(ValueError, 'Missing verified artifact'):
            self.prepare()
        self.assertFalse((self.root / 'artifacts/publish').exists())

    def test_wrong_metadata_rejected(self):
        self.archive('Wafish.A', 'nupkg', version='9.0.0')
        with self.assertRaisesRegex(ValueError, 'metadata mismatch'):
            self.prepare()

    def test_stale_dependency_version_rejected(self):
        path = self.root / 'artifacts/package-checks/Wafish.A.1.0.0-rc.1.nupkg'
        with zipfile.ZipFile(path, 'w') as archive:
            archive.writestr('Wafish.A.nuspec', '<package><metadata><id>Wafish.A</id><version>1.0.0-rc.1</version>'
                '<dependencies><dependency id="Wafish.Z" version="0.0.0-dev" /></dependencies></metadata></package>')
        with self.assertRaisesRegex(ValueError, 'dependency version mismatch'):
            self.prepare()
        self.assertFalse((self.root / 'artifacts/publish').exists())

    def test_invalid_manual_version_rejected_before_build(self):
        for version in ('', 'v1.1.0', '1.1.0;OtherProperty=value', '1.1.0\nversion=2.0.0'):
            with self.subTest(version=version):
                result = subprocess.run(['python3', str(REPO / 'scripts/verify-packages.py'), '--version', version], capture_output=True, text=True)
                self.assertNotEqual(0, result.returncode)
                self.assertIn('three-part NuGet version', result.stderr)

    def push(self, registry, fail=False):
        self.prepare('Wafish.A')
        binary = self.root / 'bin'
        binary.mkdir(exist_ok=True)
        stub = binary / 'dotnet'
        stub.write_text('#!/usr/bin/env python3\nimport json,os,sys\nwith open(os.environ["CALLS"], "a") as f: f.write(json.dumps(sys.argv[1:])+"\\n")\nsys.exit(int(os.environ.get("FAIL_PUSH", "0")))\n')
        stub.chmod(0o755)
        calls = self.root / 'calls.jsonl'
        env = dict(os.environ, PATH=str(binary)+os.pathsep+os.environ['PATH'], CALLS=str(calls),
                   PUBLISH_API_KEY='test-token', GITHUB_REPOSITORY_OWNER='Example', FAIL_PUSH='1' if fail else '0')
        result = subprocess.run(['bash', str(REPO / 'scripts/push-packages.sh'), registry], cwd=self.root, env=env, capture_output=True, text=True)
        self.assertNotIn('test-token', result.stdout + result.stderr)
        return result, [json.loads(line) for line in calls.read_text().splitlines()] if calls.exists() else []

    def test_nuget_pushes_selected_package_and_symbols(self):
        result, calls = self.push('nuget')
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(2, len(calls))
        self.assertTrue(calls[0][2].endswith('.nupkg'))
        self.assertTrue(calls[1][2].endswith('.snupkg'))
        for call in calls:
            self.assertIn('https://api.nuget.org/v3/index.json', call)
            self.assertIn('--skip-duplicate', call)

    def test_github_pushes_only_selected_nupkg(self):
        result, calls = self.push('github')
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(1, len(calls))
        self.assertIn('https://nuget.pkg.github.com/example/index.json', calls[0])
        self.assertIn('--no-symbols', calls[0])

    def test_failed_push_stops_before_symbols(self):
        result, calls = self.push('nuget', fail=True)
        self.assertNotEqual(0, result.returncode)
        self.assertEqual(1, len(calls))

    def test_unknown_registry_never_pushes(self):
        result, calls = self.push('wrong')
        self.assertNotEqual(0, result.returncode)
        self.assertEqual([], calls)

    def test_every_package_has_a_workflow(self):
        import re
        workflows = list((REPO / '.github/workflows').glob('publish-*.yml'))
        selections = []
        for workflow in workflows:
            match = re.search(r'^          package: (.+)$', workflow.read_text(), re.M)
            self.assertIsNotNone(match, workflow.name)
            selections.append(match[1])
        self.assertCountEqual(['all', *publication.package_projects(REPO)], selections)



class FeedVerificationTests(unittest.TestCase):
    def setUp(self):
        spec = importlib.util.spec_from_file_location('feed_verification', REPO / 'scripts/verify-publication.py')
        self.feed = importlib.util.module_from_spec(spec); spec.loader.exec_module(self.feed)
        self.temporary = tempfile.TemporaryDirectory(prefix='wafish-feed-test-'); self.addCleanup(self.temporary.cleanup)
        self.directory = Path(self.temporary.name)
        self.version = '1.2.0-rc.1'
        self.content = self.package()
        name = 'Wafish.Example'; filename = f'{name}.{self.version}.nupkg'
        (self.directory / filename).write_bytes(self.content)
        import hashlib
        self.manifest = {'version': self.version, 'commit': 'a' * 40, 'packages': [name], 'sha256': {filename: hashlib.sha256(self.content).hexdigest()}}
        self.save_manifest()

    def save_manifest(self):
        (self.directory / 'manifest.json').write_text(json.dumps(self.manifest))

    def package(self, binary=b'original', signature=False):
        import io
        stream = io.BytesIO()
        with zipfile.ZipFile(stream, 'w') as archive:
            archive.writestr('Example.nuspec', '<package />')
            archive.writestr('lib/net10.0/Example.dll', binary)
            if signature: archive.writestr('.signature.p7s', b'repository-signature')
        return stream.getvalue()

    def fetch(self, url, *credentials):
        if url.endswith('index.json'):
            base = 'https://nuget.pkg.github.com/example/download/' if 'github.com' in url else 'https://api.nuget.org/v3-flatcontainer/'
            return json.dumps({'resources': [{'@type': 'PackageBaseAddress/3.0.0', '@id': base}]}).encode()
        return self.package(signature=True)

    def test_both_feeds_preserve_payload_and_record_download_hash(self):
        for registry in ('nuget', 'github'):
            with patch.object(self.feed, 'fetch', side_effect=self.fetch) as fetch:
                report = self.feed.verify(self.directory, registry, 'example', 'private-token')
                self.assertEqual(report['commit'], 'a' * 40)
                self.assertEqual(list(report['packages']), ['Wafish.Example'])
                self.assertTrue((self.directory / f'verification-{registry}.json').exists())
                self.assertEqual(fetch.call_args.args[1:], ('example', 'private-token') if registry == 'github' else ('', ''))

    def test_changed_payload_and_local_artifact_are_rejected(self):
        original = self.fetch
        with patch.object(self.feed, 'fetch', side_effect=lambda url,*args: original(url) if url.endswith('index.json') else self.package(b'changed')):
            with self.assertRaisesRegex(ValueError, 'content differs'): self.feed.verify(self.directory, 'nuget')
        filename = next(iter(self.manifest['sha256']))
        (self.directory / filename).write_bytes(self.package(b'changed'))
        with patch.object(self.feed, 'fetch', side_effect=self.fetch):
            with self.assertRaisesRegex(ValueError, 'manifest'): self.feed.verify(self.directory, 'nuget')

    def test_feed_delay_retries_and_missing_content_times_out(self):
        import urllib.error
        calls = 0
        def delayed(url,*args):
            nonlocal calls
            if not url.endswith('index.json'):
                calls += 1
                if calls == 1: raise urllib.error.HTTPError(url, 404, 'pending', {}, None)
            return self.fetch(url)
        with patch.object(self.feed, 'fetch', side_effect=delayed), patch.object(self.feed.time, 'sleep') as sleep:
            self.feed.verify(self.directory, 'nuget'); sleep.assert_called_once_with(10)
        for error in (urllib.error.HTTPError('https://example.test', 503, 'unavailable', {}, None), urllib.error.URLError('offline'), TimeoutError()):
            with patch.object(self.feed, 'fetch', side_effect=lambda url,*args: self.fetch(url) if url.endswith('index.json') else (_ for _ in ()).throw(error)), patch.object(self.feed.time, 'monotonic', side_effect=[0, 301]):
                with self.assertRaisesRegex(ValueError, 'did not become available'): self.feed.verify(self.directory, 'nuget')

    def test_credentials_selection_and_endpoint_validation(self):
        for registry, owner, token, timeout in [('other','','',300), ('github','','',300), ('github','bad/name','secret',300), ('nuget','','',0)]:
            with self.assertRaises(ValueError): self.feed.verify(self.directory, registry, owner, token, timeout)
        with patch.object(self.feed, 'fetch', return_value=b'{"resources": []}'):
            with self.assertRaisesRegex(ValueError, 'endpoint'): self.feed.verify(self.directory, 'nuget')
        import urllib.error
        with patch.object(self.feed, 'fetch', side_effect=lambda url,*args: self.fetch(url) if url.endswith('index.json') else (_ for _ in ()).throw(urllib.error.HTTPError(url, 403, 'secret', {}, None))):
            with self.assertRaisesRegex(ValueError, 'HTTP 403'): self.feed.verify(self.directory, 'nuget')
        for names in ([], ['../escape'], ['Wafish.Example', 'Wafish.Example']):
            self.manifest['packages'] = names; self.save_manifest()
            with patch.object(self.feed, 'fetch', side_effect=self.fetch), self.assertRaises(ValueError): self.feed.verify(self.directory, 'nuget')

    def test_redirects_strip_credentials_and_refuse_plain_http(self):
        import urllib.request
        request = urllib.request.Request('https://nuget.pkg.github.com/example', headers={'Authorization':'Basic private-token'})
        redirect = self.feed.SafeRedirect()
        other = redirect.redirect_request(request, None, 302, 'Found', {}, 'https://objects.example.test/file')
        self.assertFalse(other.has_header('Authorization'))
        same = redirect.redirect_request(request, None, 302, 'Found', {}, 'https://nuget.pkg.github.com/file')
        self.assertTrue(same.has_header('Authorization'))
        for url in ('http://example.test', 'https://user:secret@example.test', 'https://example.test:444/file', 'https://example.test/file#fragment'):
            with self.assertRaises(ValueError): redirect.redirect_request(request, None, 302, 'Found', {}, url)

    def test_download_credentials_are_limited_to_github(self):
        from unittest.mock import MagicMock
        response = MagicMock(); response.__enter__.return_value.read.return_value = b'content'
        opener = MagicMock(); opener.open.return_value = response
        with patch.object(self.feed.urllib.request, 'build_opener', return_value=opener):
            for host in ('nuget.pkg.github.com', 'api.nuget.org'):
                self.assertEqual(self.feed.fetch('https://'+host+'/file', 'example', 'private-token'), b'content')
                request = opener.open.call_args.args[0]
                self.assertEqual(request.has_header('Authorization'), host == 'nuget.pkg.github.com')
            class Oversized:
                def __len__(self): return 64 * 1024 * 1024 + 1
            response.__enter__.return_value.read.return_value = Oversized()
            with self.assertRaisesRegex(ValueError, 'limit'): self.feed.fetch('https://api.nuget.org/file')

    def test_duplicate_archive_entries_fail_verification(self):
        import io, warnings
        stream = io.BytesIO()
        with warnings.catch_warnings():
            warnings.simplefilter('ignore', UserWarning)
            with zipfile.ZipFile(stream, 'w') as archive:
                archive.writestr('duplicate', b'one'); archive.writestr('duplicate', b'two')
        with self.assertRaisesRegex(ValueError, 'bounds'): self.feed.payload(stream.getvalue())

    def test_command_line_uses_environment_credentials(self):
        import sys
        with patch.object(sys, 'argv', ['verify-publication', '--registry', 'github', '--directory', str(self.directory)]), patch.dict(os.environ, {'GITHUB_REPOSITORY_OWNER':'example', 'GITHUB_TOKEN':'private-token'}), patch.object(self.feed, 'verify') as verify:
            self.feed.main()
            verify.assert_called_once_with(self.directory, 'github', 'example', 'private-token', 300)

if __name__ == '__main__':
    suite = unittest.TestSuite(unittest.defaultTestLoader.loadTestsFromTestCase(case) for case in (PublicationTests, FeedVerificationTests))
    result = unittest.TextTestRunner().run(suite)
    raise SystemExit(0 if result.wasSuccessful() else 1)
