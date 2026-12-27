"""Exchange actual SSE archives with the packaged Windows/Android implementation."""
from pathlib import Path
import argparse
import base64
import os
import random
import subprocess
import tempfile
import zipfile


def check(enc, exported):
    root = Path(__file__).resolve().parents[2]
    enc = enc.resolve()
    java = enc / 'paranoia/runtime/bin/java.exe'
    jars = os.pathsep.join(str(enc / f) for f in ('ZipEncoder.jar', 'enc-core.jar'))
    def bridge(*args):
        subprocess.run([java, '-XX:-UsePerfData', '-Xmx1g', '-cp', jars, 'PortableEnc', *args],
                       input=base64.b64encode('测试テスト42'.encode()) + b'\n', check=True, stdout=subprocess.DEVNULL)

    with tempfile.TemporaryDirectory() as temp:
        folder = Path(temp)
        if exported:
            methods = {'Deflate': 8, 'Copy': 0, 'Deflate64': 9, 'BZip2': 12, 'LZMA': 14, 'PPMd': 98, 'ZSTD': 93, 'XZ': 95}
            for name, number in methods.items():
                target = folder / name
                target.mkdir()
                bridge('decrypt', exported / f'inner-{name}.enc', target)
                payload = target / 'payload.zip'
                with zipfile.ZipFile(payload) as archive:
                    entry, = archive.infolist()
                    if entry.compress_type != number or entry.flag_bits & 1:
                        raise AssertionError(f'Unexpected inner ZIP method or encryption: {name}')
                subprocess.run([enc.parent / '7zip/7z.exe', 't', '-y', payload], check=True, stdout=subprocess.DEVNULL)
                print('PASS Apple to Windows inner ZIP ' + name, flush=True)
            return
        original = folder / 'input.zip'
        with zipfile.ZipFile(original, 'w') as archive:
            archive.writestr('多块.bin', random.Random(42).randbytes(262157))
        pairs = [(str(v), str(i)) for v in (3, 4) for i in range(10)]
        for version, code in pairs:
            bridge('encrypt', original, folder / f'android-{version}-{code}.enc', version, code)
        subprocess.run(['dotnet', 'run', '--project', 'WushiZip.Tests/WushiZip.Tests.csproj', '--no-build',
                        '-c', 'Release', '--', '--enc', folder], cwd=root / 'Apple', check=True)
        for version, code in pairs:
            suffix = version + '-' + code
            target = folder / suffix
            target.mkdir()
            bridge('decrypt', folder / f'apple-{suffix}.enc', target)
            if (target / 'payload.zip').read_bytes() != original.read_bytes():
                raise AssertionError('Payload mismatch: ' + suffix)
            print('PASS Apple to Windows/Android ENC ' + suffix, flush=True)


if __name__ == '__main__':
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument('enc', type=Path, help='Installed Windows tools/enc folder')
    cli.add_argument('--check-inner', type=Path, help='Check ENC packages exported by WushiZip.Tests --export')
    args = cli.parse_args()
    check(args.enc, args.check_inner)
