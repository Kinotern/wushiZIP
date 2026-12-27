"""Sign one CI package, keeping private material outside the artifacts."""
import argparse
import base64
import binascii
import os
from pathlib import Path
import secrets
import subprocess
import tempfile

RELEASE_SHA256 = '5d41cac1543a56526fbd69168e39c63501511323602736b895a02ec48d4214ad'


def decode_store(value):
    data = value.encode('utf-8')
    for _ in range(2):
        try:
            data = base64.b64decode(b''.join(data.split()), validate=True)
        except binascii.Error:
            break
        if data.startswith((b'\x30\x82', b'\xfe\xed\xfe\xed')):
            return data
    raise SystemExit('Invalid ANDROID_KEYSTORE_B64: supply Base64 of the original binary PKCS12 or JKS file.')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('mode', choices=['preview', 'release'])
    parser.add_argument('build', type=Path)
    parser.add_argument('--tools', type=Path)
    args = parser.parse_args()
    preview = args.mode == 'preview'
    tools = args.tools or Path(os.environ['ANDROID_HOME']) / 'build-tools/35.0.1'
    jdk = Path(os.environ['JAVA_HOME']) / 'bin'
    signer = [jdk / 'java.exe', '-jar', tools / 'lib/apksigner.jar']
    apk, = args.build.glob('*-arm64-unsigned.apk')
    package = 'com.wushizip.android' + ('.preview' if preview else '')
    info = subprocess.check_output([tools / 'aapt.exe', 'dump', 'badging', apk])
    if not info.startswith(f"package: name='{package}' ".encode()):
        raise SystemExit('Wrong APK package ID for signing mode')
    dest = apk.with_name(apk.name.replace('-unsigned.apk', '-preview.apk' if preview else '.apk'))
    with tempfile.TemporaryDirectory() as tmp:
        key = Path(tmp) / 'signing.p12'
        if preview:
            alias = 'preview'
            os.environ['KEY_PASSWORD'] = secrets.token_hex(24)
            subprocess.run([jdk / 'keytool.exe', '-genkeypair', '-keystore', key, '-storetype', 'PKCS12',
                            '-storepass:env', 'KEY_PASSWORD', '-alias', alias, '-keyalg', 'RSA', '-keysize', '2048',
                            '-validity', '365', '-dname', 'CN=wushiZIP CI Preview'], check=True)
        else:
            alias = os.environ['KEY_ALIAS']
            key.write_bytes(decode_store(os.environ.pop('KEYSTORE_B64')))
        subprocess.run([*signer, 'sign', '--ks', key, '--ks-key-alias', alias, '--ks-pass', 'env:KEY_PASSWORD',
                        '--key-pass', 'env:KEY_PASSWORD', '--out', dest, apk], check=True)
    report = subprocess.check_output([*signer, 'verify', '--verbose', '--print-certs', dest], text=True)
    if not preview and f'Signer #1 certificate SHA-256 digest: {RELEASE_SHA256}' not in report.splitlines():
        raise SystemExit('Unexpected Android release certificate')
    subprocess.run([tools / 'zipalign.exe', '-c', '-P', '16', '4', dest], check=True)
    print('Verified', package, dest)


if __name__ == '__main__':
    main()
