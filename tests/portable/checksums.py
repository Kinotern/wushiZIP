"""Check native streaming output against Windows' catalog, hashlib and optionally 7-Zip ZS."""
import ctypes as c
import hashlib
from pathlib import Path
import re
import subprocess
import sys

root = Path(__file__).resolve().parents[2]
lib = c.CDLL(str(Path(sys.argv[1]).resolve()))
lib.wz_init()
lib.wz_name.restype = c.c_char_p
lib.wz_open.argtypes = [c.c_uint, c.c_char_p, c.c_int64]
lib.wz_open.restype = c.c_void_p
lib.wz_update.argtypes = [c.c_void_p, c.c_char_p, c.c_int]
lib.wz_final.argtypes = [c.c_void_p, c.c_char_p]
lib.wz_close.argtypes = [c.c_void_p]
lib.wz_close.restype = None
catalog = re.findall(r'new\("([^"]+)", "[^"]+", (\d+)\)', (root/'PC/ChecksumService.cs').read_text('utf-8'))
ids = [name for name, length in catalog]
assert len(set(ids)) == 54 and not lib.wz_name(len(ids))


def digest(name, data, chunk=65536):
    i = ids.index(name)
    assert lib.wz_name(i).decode() == name
    ctx = lib.wz_open(i, b'digest.c', len(data))
    assert ctx, name
    try:
        for pos in range(0, len(data), chunk):
            block = data[pos:pos+chunk]
            assert lib.wz_update(ctx, block, len(block)) == 0, name
        result = c.create_string_buffer(129)
        assert lib.wz_final(ctx, result) == int(catalog[i][1]), name
        return result.value.decode().lower()
    finally:
        lib.wz_close(ctx)


source = root/'native/portable/digest.c'
sample = source.read_bytes()
for name in ids:
    assert digest(name, sample) == digest(name, sample, 73), name
    digest(name, b'')
for n in (0, 3, 135, 136, 137, 167, 168, 169, 1048591):
    data = b'abc' if n == 3 else (bytes(range(251)) * (n//251+1))[:n]
    for bits in (128, 256):
        expected = hashlib.new('shake_'+str(bits), data).hexdigest(bits//4)
        assert digest(f'SHAKE{bits}-{2*bits}', data, 83) == expected, (bits,n)
for name, expected in [('CRC16','31c3'), ('CRC24','21cf02'), ('CRC64','995dc9bbdf1939fa'), ('ADLER32','091e01de')]:
    assert digest(name, b'123456789') == expected, name
assert digest('SM3', b'abc') == '66c7f0f462eeedd9d1f2d46bdc10e4e24167c4875cf2f7a2297da02b8f4ba8e0'
print('PASS: 54 Windows IDs, sizes, chunked reads, empty files and known answers')
if len(sys.argv)>2:
    output = subprocess.check_output([sys.argv[2],'h','-scrc*','-sccUTF-8',source]).decode()
    values = re.findall(r'(?m)^([\w-]+)\s+for data:\s*([a-fA-F0-9]+)', output)
    assert len(values) >= 21
    for name, value in values:
        actual = digest(name, sample)
        assert actual == value.lower(), (name,actual,value)
    print('PASS:',len(values),'independent 7-Zip ZS checks')
