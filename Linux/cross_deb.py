"""Package an existing self-contained linux-x64 publish from Windows (no dpkg)."""
from io import BytesIO
from pathlib import Path
import sys
import tarfile
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
VERSION = ET.parse(HERE / 'WushiZip.Linux.csproj').findtext('PropertyGroup/Version')


def add_file(archive, name, source, mode=0o644):
    item = tarfile.TarInfo('./' + name)
    item.mode = mode
    if isinstance(source, bytes):
        stream = BytesIO(source)
        item.size = len(source)
    else:
        stream = source.open('rb')
        item.size = source.stat().st_size
    with stream:
        archive.addfile(item, stream)


def ar_member(output, name, data):
    header = f'{name+"/":<16}{0:<12}{0:<6}{0:<6}{"100644":<8}{len(data):<10}`\n'
    assert len(header) == 60
    output.write(header.encode('ascii'))
    output.write(data)
    if len(data) % 2:
        output.write(b'\n')


def package(base, target):
    app = base / 'opt/wushizip'
    for path in [app / 'wushizip', app / 'libhostfxr.so', base / 'libwzportable.so']:
        with path.open('rb') as src:
            header = src.read(20)
            if header[:6] != b'\x7fELF\x02\x01' or header[18:] != b'\x3e\x00':
                raise ValueError(f'Not Linux x86-64: {path}')
    control = BytesIO()
    with tarfile.open(fileobj=control, mode='w:gz', format=tarfile.GNU_FORMAT) as tar:
        metadata = (HERE / 'control.in').read_text('utf-8').replace('$version', VERSION)
        add_file(tar, 'control', metadata.encode('utf-8'))
    data = BytesIO()
    with tarfile.open(fileobj=data, mode='w:xz', preset=4, format=tarfile.GNU_FORMAT) as tar:
        for name in ['opt', 'opt/wushizip', 'opt/wushizip/licenses', 'usr', 'usr/bin',
                     'usr/share', 'usr/share/applications', 'usr/share/pixmaps']:
            item = tarfile.TarInfo('./' + name)
            item.type = tarfile.DIRTYPE
            item.mode = 0o755
            tar.addfile(item)
        for path in sorted(app.rglob('*')):
            if not path.is_file() or path.name == 'libwzportable.so':
                continue
            mode = 0o755 if path.name in ('wushizip', 'createdump') or path.suffix == '.so' else 0o644
            add_file(tar, path.relative_to(base).as_posix(), path, mode)
        add_file(tar, 'opt/wushizip/libwzportable.so', base / 'libwzportable.so', 0o755)
        project = ROOT / 'Apple/WushiZip.App/WushiZip.App.csproj'
        for node in ET.parse(project).iter('MauiAsset'):
            name = node.get('LogicalName')
            if name.startswith('licenses/'):
                add_file(tar, 'opt/wushizip/' + name, project.parent / node.get('Include'))
        add_file(tar, 'usr/share/applications/wushizip.desktop', (HERE / 'wushizip.desktop').read_text('utf-8').encode())
        add_file(tar, 'usr/share/pixmaps/wushizip.png', app / 'wushizip.png')
        link = tarfile.TarInfo('./usr/bin/wushizip')
        link.type = tarfile.SYMTYPE
        link.linkname = '/opt/wushizip/wushizip'
        link.mode = 0o777
        tar.addfile(link)
    target.parent.mkdir(parents=True, exist_ok=True)
    with target.open('xb') as output:
        output.write(b'!<arch>\n')
        ar_member(output, 'debian-binary', b'2.0\n')
        ar_member(output, 'control.tar.gz', control.getvalue())
        ar_member(output, 'data.tar.xz', data.getvalue())
    print(target, target.stat().st_size)


if __name__ == '__main__':
    package(Path(sys.argv[1]), Path(sys.argv[2]))
