"""Build shared checksums and the in-process Apple 7-Zip ZS engine."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import os
import subprocess
import sys
import hashlib
import platform as host_platform
import seven_sources

ROOT = Path(__file__).resolve().parents[2]
RH = ROOT / 'PC/third_party/RHash/librhash'
ZS = ROOT / 'android/android/native/7-Zip-zstd/C'
PORT = ROOT / 'native/portable'


def build(rid, output, ndk=None, jdk=None, with_archives=False):
    output = output.resolve()
    obj = output.parent / ('obj-' + rid)
    obj.mkdir(exist_ok=True, parents=True)
    sources = sorted(p for p in RH.glob('*.c') if p.name not in ('test_lib.c','test_utils.c','sha3.c'))
    sources += [ZS / p for p in ('Blake2s.c','CpuArch.c','Sha512.c','Sha512Opt.c','hashes/xxhash.c','hashes/md2.c')]
    sources += [PORT / 'digest.c', PORT / 'shake.c']
    flags = ['-std=gnu11','-O2','-DNDEBUG','-DRHASH_XVERSION=0x010407','-I', str(RH), '-I', str(ZS)]
    link = []
    if rid != 'android-arm64' or with_archives:
        sources.extend(seven_sources.sources(ZS))
        sources.append(PORT / 'seven.cpp')
        sources.append(PORT / 'lpaq.cpp')
        sources.append(PORT / 'frames.c')
        flags += ['-I', str(ZS.parent / 'CPP'), '-D_REENTRANT', '-D_FILE_OFFSET_BITS=64']
    if rid == 'android-arm64':
        tools = ndk / 'toolchains/llvm/prebuilt/windows-x86_64/bin'
        compiler = [tools / 'clang.exe','--target=aarch64-linux-android26']
        flags += ['-fPIC']
        link += ['-Wl,-z,max-page-size=16384','-Wl,--no-undefined','-s']
        if with_archives: link += ['-static-libstdc++','-lm']
        sources.append(PORT / 'jni.c')
    elif rid == 'linux-x64':
        compiler = [os.environ.get('ZIG', 'zig'), 'cc', '-target', 'x86_64-linux-gnu.2.35']
        flags += ['-fPIC', '-g0']
        link += ['-Wl,--no-undefined', '-s', '-lm', '-lpthread']
    elif rid == 'host':
        compiler = ['gcc' if os.name == 'nt' else 'cc']
        if os.name == 'nt': link.extend(['-static','-lws2_32','-loleaut32','-lole32','-ladvapi32','-luuid'])
        else: flags += ['-fPIC']
        if jdk:
            flags += ['-I', str(jdk / 'include'), '-I', str(jdk / 'include' / ('win32' if os.name=='nt' else sys.platform))]
            sources.append(PORT / 'jni.c')
    else:
        platform, arch = rid.split('-')
        sdk, target = {'ios':('iphoneos','ios15.0'), 'iossimulator':('iphonesimulator','ios15.0-simulator'),
                       'maccatalyst':('macosx','ios17.0-macabi')}[platform]
        triple = ('x86_64' if arch == 'x64' else 'arm64') + '-apple-' + target
        compiler = ['xcrun','--sdk',sdk,'clang','-target',triple]
    cxx = (['g++' if os.name == 'nt' else 'c++'] if rid == 'host' else
           ['clang++' if arg == 'clang' else arg for arg in compiler])
    if rid == 'linux-x64': cxx[1] = 'c++'
    if rid == 'android-arm64': cxx[0] = tools / 'clang++.exe'
    newest_header = max(p.stat().st_mtime_ns for d in (PORT, RH, ZS.parent) for p in d.rglob('*.h'))
    def compile_source(pair):
        i, source = pair
        cpp = source.suffix == '.cpp'
        args = list(cxx if cpp else compiler) + (['-std=c++17',*flags[1:]] if cpp else flags)
        # Zig 0.13's Clang requires explicit evex512 only for dispatched AVX-512 routines.
        if rid == 'linux-x64' and source.stem in ('Ascon','Cascade'): args.append('-DWUSHI_ZIG_EVEX512')
        if source.parent.name == 'Zip': args.append('-DWUSHI_ZIP_BYTES')
        if source == PORT / 'lpaq.cpp': args.append('-fwrapv')
        if source.parent.name == 'zstd':
            args.extend(['-DZSTD_DISABLE_ASM','-DZSTD_MULTITHREAD','-DZSTD_LEGACY_SUPPORT'])
        if source.parent.name == 'zstdmt':
            if rid == 'host' and os.name == 'nt': args.append('-Dpthread_create=wz_zstdmt_create')
            for directory in ('brotli','lz4','lz5','lizard','zstd'):
                args.extend(['-I', str(ZS / directory)])
        if rid.endswith('-arm64') or (rid == 'host' and host_platform.machine().lower() in ('arm64','aarch64')):
            if source.stem == 'Sha512Opt': args.append('-march=armv8.2-a+crypto+crc+sha3')
            elif source.stem in ('AesOpt','7zCrcOpt','XzCrc64Opt','Sha1Opt','Sha256Opt','Aegis256'): args.append('-march=armv8-a+crypto+crc')
        key = hashlib.sha256(str((args,source)).encode()).hexdigest()[:12]
        target = obj / f'{key}-{source.stem}.o'
        updated = max(newest_header, source.stat().st_mtime_ns)
        if source == PORT / 'lpaq.cpp': updated = max(updated, (ROOT / 'third-party/lpaq1/lpaq1.cpp').stat().st_mtime_ns)
        if not target.exists() or target.stat().st_mtime_ns < updated:
            subprocess.run([*args,'-c',source,'-o',target],check=True)
        return target
    with ThreadPoolExecutor(max_workers=6) as pool:
        objects = list(pool.map(compile_source, enumerate(sources)))
    if rid in ('host','android-arm64','linux-x64'):
        response = obj / 'objects.rsp'
        response.write_text(''.join(p.name + '\n' for p in objects), encoding='utf-8')
        driver = compiler if rid == 'android-arm64' and not with_archives else cxx
        subprocess.run([*driver,'-shared','-o',output,'@objects.rsp',*link],cwd=obj,check=True)
    else:
        subprocess.run(['xcrun','libtool','-static','-o',output,*objects],check=True)
    print(output)


if __name__ == '__main__':
    args = argparse.ArgumentParser()
    args.add_argument('rid')
    args.add_argument('output', type=Path)
    args.add_argument('--ndk', type=Path)
    args.add_argument('--jdk', type=Path)
    args.add_argument('--with-archives', action='store_true', help='Also link archive handlers for Android ARM64 integration tests')
    build(**vars(args.parse_args()))
