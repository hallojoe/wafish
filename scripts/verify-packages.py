#!/usr/bin/env python3
"""Pack public libraries, validate APIs, and execute consumers outside repository build imports."""
from pathlib import Path
import argparse,json,os,shutil,subprocess,tempfile,zipfile,xml.etree.ElementTree as ET
from package_version import check_archive, validate_version
root=Path(__file__).resolve().parent.parent
parser=argparse.ArgumentParser();parser.add_argument('--update-api',action='store_true');parser.add_argument('--skip-pack',action='store_true')
parser.add_argument('--version', default=ET.parse(root/'src/Directory.Build.props').findtext('.//Version'), help='Version used for the preceding Release build; defaults to the local development version')
parser.add_argument('--output', type=Path, default=root/'artifacts/package-checks', help='Directory for local package verification outputs')
args=parser.parse_args()
version=args.version
try: validate_version(version)
except ValueError as error: parser.error(str(error))
properties=[f'-p:Version={version}', f'-p:PackageVersion={version}']
packages=args.output.resolve();packages.mkdir(parents=True,exist_ok=True)
def run(command,**kwargs):subprocess.run(command,check=True,timeout=240,**kwargs)
if not args.skip_pack:
 for artifact in [*packages.glob('*.nupkg'), *packages.glob('*.snupkg')]:
  artifact.unlink()
 for project in sorted((root/'src').glob('*/*.csproj')):
  run(['dotnet','pack',str(project),'-c','Release','--no-build',*properties,'-o',str(packages)],cwd=root)
for project in sorted((root/'src').glob('*/*.csproj')):
 tree=ET.parse(project)
 if tree.findtext('.//IsPackable','').lower() == 'false': continue
 package_id=tree.findtext('.//PackageId',project.stem)
 for extension in ('nupkg','snupkg'):
  check_archive(packages/f'{package_id}.{version}.{extension}',package_id,version)
with tempfile.TemporaryDirectory(prefix='wafish-package-consumers-') as temporary:
 temp = Path(temporary)
 frameworks = ('net10.0', 'net11.0')
 for framework in frameworks:
  assemblies = temp / framework
  assemblies.mkdir()
  for package in packages.glob(f'*.{version}.nupkg'):
   with zipfile.ZipFile(package) as archive:
    for name in archive.namelist():
     if name.startswith(f'lib/{framework}/') and name.endswith('.dll'):
      (assemblies / Path(name).name).write_bytes(archive.read(name))
  # Both targets must satisfy the same public API. Update it only from the lowest target.
  update = ['--update'] if args.update_api and framework == frameworks[0] else []
  run(['dotnet', 'run', '--project', str(root/'tests/Wafish.PackageChecks'), '-c', 'Release',
       '--', str(assemblies), str(root/'tests/contracts/public-api'), '--version', version, *update], cwd=root)
 for profile,extra in [('runtime',[]),('admin',['Wafish.Administration']),('ui',['Wafish.ReactUi']),('messaging',['Wafish.Messaging.Besitos','Wafish.Messaging.Administration']),('s3',['Wafish.Plugin.Media.S3']),('azureblob',['Wafish.Plugin.Media.AzureBlob'])]:
  work=temp/profile;work.mkdir();shutil.copyfile(root/'tests/PackageConsumer/Program.cs',work/'Program.cs')
  refs=''.join(f'<PackageReference Include="{name}" Version="{version}" />' for name in ['Wafish.Runtime','Wafish.Storage.Sqlite']+extra)
  targets = ";".join(frameworks)
  (work/'Consumer.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFrameworks>{targets}</TargetFrameworks><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><DefineConstants>{profile.upper()}</DefineConstants></PropertyGroup><ItemGroup>{refs}</ItemGroup></Project>')
  (work/'NuGet.Config').write_text(f'''<configuration><packageSources><clear/><add key="local" value="{packages.as_posix()}"/><add key="nuget" value="https://api.nuget.org/v3/index.json"/></packageSources><packageSourceMapping><packageSource key="local"><package pattern="Wafish*"/></packageSource><packageSource key="nuget"><package pattern="*"/></packageSource></packageSourceMapping></configuration>''')
  env=dict(os.environ,NUGET_PACKAGES=str(temp/'cache'))
  for framework in frameworks:
   run(['dotnet', 'run', '--project', 'Consumer.csproj', '-c', 'Release', '-f', framework], cwd=work, env=env)
