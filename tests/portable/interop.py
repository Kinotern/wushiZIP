"""Check the Apple --export fixtures with the PC 7-Zip ZS and shared Android/PC ZIP bridge."""
import argparse
import base64
from pathlib import Path
import subprocess
import tempfile
import tarfile
import shutil
import zipfile
import json


def verify(folder, seven, classes, reference=None, reverse=None):
    def test(path, password=None):
        args = [seven, 't', '-y']
        if password: args.append('-p' + password)
        subprocess.run([*args, path], check=True, stdout=subprocess.DEVNULL)

    for method in ('LZMA2','LZMA','PPMd','Copy','BZip2','Deflate','Deflate64','FLZMA2','ZSTD','BROTLI','LZ4','LZ5','LIZARD'):
        test(folder / (method + '.7z'), '样例42')
    for algorithm in ('AES256','XChaCha20','XChaCha20-Poly1305','AXP','AXA','XAA'):
        test(folder / ('advanced-' + algorithm + '.7z'), '样例42')
    print('PASS: 13 7Z codecs and 6 encryption choices')
    for method, spec in [('LZMA', b'LZMA:20'), ('LZMA2', b'LZMA2:20'), ('FLZMA2', b'LZMA2:20'), ('PPMd', b':mem20')]:
        report = subprocess.check_output([seven, 'l', '-slt', folder / ('dictionary-' + method + '.7z')])
        assert spec in report and b'Solid = -' in report and b'Blocks = 2' in report, method
    print('PASS: 4 dictionary sizes and non-solid blocks')
    for method in ('off','BCJ','BCJ2','ARM','ARMT','ARM64','PPC','IA64','SPARC','RISCV','Delta','Swap2','Swap4'):
        path = folder / ('filter-' + method + '.7z')
        test(path)
        report = subprocess.check_output([seven, 'l', '-slt', path])
        fields = [row.split(b' = ', 1)[1].lower().split() for row in report.splitlines() if row.startswith(b'Method = ')]
        if method != 'off' and not any(any(word.split(b':')[0] == method.lower().encode() for word in row) for row in fields):
            raise AssertionError('Missing 7Z filter: ' + method)
    print('PASS: 13 7Z filter settings checked with 7-Zip ZS')
    with tempfile.TemporaryDirectory() as tmp:
        for method in ('Deflate','Copy','Deflate64','BZip2','LZMA','PPMd','ZSTD','XZ'):
            source = folder / (method + '.zipx')
            plain = Path(tmp) / (method + '.zip')
            subprocess.run(['java','-cp',classes,'com.wushizip.core.ZipTranscoder','decrypt-bytes',source,plain],
                           input=base64.b64encode('样例テスト42'.encode()) + b'\n', check=True, stdout=subprocess.DEVNULL)
            test(plain)
    print('PASS: 8 UTF-8 ZIPX methods decoded by ZipTranscoder and tested by 7-Zip ZS')
    if not reverse: return
    reverse.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp)
        encodings = [
            (65001, 'utf-8', '中文テスト42'),
            (936, 'gbk', '密码42'),
            (54936, 'gb18030', '密码🎫42'),
            (932, 'shift_jis', 'テスト42'),
            (950, 'big5', '密碼42'),
            (1200, 'utf-16-le', '中文A42'),
            (1201, 'utf-16-be', '中文A42'),
            (12000, 'utf-32-le', '中文🎫42'),
            (12001, 'utf-32-be', '中文🎫42'),
            (51949, 'euc_kr', '한글42'),
            (1252, 'cp1252', 'café42'),
            (437, 'cp437', 'café42'),
            (28591, 'latin1', 'café42'),
        ]
        bridge = ['java', '-cp', classes, 'com.wushizip.core.ZipTranscoder']
        original_zip = work / 'zip-input.zip'
        with zipfile.ZipFile(original_zip, 'w', zipfile.ZIP_DEFLATED) as archive:
            archive.writestr('互通.txt', 'ZIP-42')
        for page, codec, key in encodings:
            name = f'cp-{page}.zip'
            header = base64.b64encode(key.encode(codec)) + b'\n'
            subprocess.run([*bridge, 'decrypt-bytes', folder / name, work / name], input=header, check=True, stdout=subprocess.DEVNULL)
            with zipfile.ZipFile(work / name) as archive:
                assert archive.read('输入.txt') == ('文件归档テスト' * 8192).encode()
            (reverse / name).unlink(missing_ok=True)
            subprocess.run([*bridge, 'encrypt-bytes', original_zip, reverse / name], input=header, check=True, stdout=subprocess.DEVNULL)
        print('PASS: 13 ZIP password encodings with the Windows/Android bridge')
        if reference:
            for i in range(3):
                shutil.copyfile(folder / f'task-{i}.tar.lpaq1', work / 'input.lpaq1')
                subprocess.run([reference.resolve(), 'd', 'input.lpaq1', 'output.tar'], cwd=work, check=True)
                with tarfile.open(work / 'output.tar') as archive:
                    assert archive.extractfile('输入.txt').read() == ('文件归档テスト' * 8192).encode()
                    with zipfile.ZipFile(archive.extractfile('例.zip')) as inner:
                        assert inner.testzip() is None
            subprocess.run([reference.resolve(), '1', 'output.tar', 'reference.tar.lpaq1'], cwd=work, check=True)
            shutil.copyfile(work / 'reference.tar.lpaq1', reverse / 'reference.tar.lpaq1')
            print('PASS: three Apple TAR.LPAQ1 files decoded with original LPAQ1')
        video = folder / 'Mkv.mkv'
        cover = Path(__file__).resolve().parents[2] / 'android/android/project/assets/media/cover.mkv'
        report = json.loads(subprocess.check_output(['mkvmerge', '-J', video]))
        assert len(report['attachments']) == 1 and any(t['type'] == 'video' for t in report['tracks'])
        raw = work / 'extracted.zip'
        subprocess.run(['mkvextract', video, 'attachments', f"{report['attachments'][0]['id']}:{raw}"], check=True)
        plain = work / 'plain.zip'
        subprocess.run(['java','-cp',classes,'com.wushizip.core.ZipTranscoder','decrypt-bytes',raw,plain],
                       input=base64.b64encode('测试テスト42'.encode()) + b'\n', check=True)
        test(plain)
        original = work / 'original.zip'
        with zipfile.ZipFile(original, 'w') as archive: archive.writestr('互通.txt', 'MKV-42')
        subprocess.run(['mkvmerge', '-o', work/'pc.mkv', '--attachment-mime-type', 'application/octet-stream',
                        '--attach-file', original, cover], check=True)
        android = work / 'android'
        android.mkdir()
        subprocess.run(['java','-cp',classes,Path(__file__).with_name('MkvInterop.java'),android,video,raw,original,cover],check=True)
        for path in [work/'pc.mkv',android/'android.mkv']: shutil.copyfile(path, reverse / path.name)
        print('PASS: Apple MKV read by MKVToolNix, Android and Windows 7-Zip ZS')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('folder','seven','classes'): parser.add_argument(arg, type=Path)
    parser.add_argument('--reference', type=Path, help='Original lpaq1 executable')
    parser.add_argument('--reverse', type=Path, help='Write external fixtures for WushiZip.Tests --reverse')
    verify(**vars(parser.parse_args()))
