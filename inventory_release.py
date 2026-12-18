"""Compare the installed publisher against the clean Taiwan client archive."""
from pathlib import Path
import collections, json, subprocess, zlib

ROOT = Path(__file__).resolve().parent
SOURCE = Path(r'C:\Server455\rf455-v0.6.0')
CLEAN_CLIENT = Path.home() / 'Downloads/RFOnline Taiwan Updated.rar'
SEVEN_ZIP = Path(r'C:\Program Files\7-Zip\7z.exe')


def records():
    raw = subprocess.check_output([str(SEVEN_ZIP), 'l', '-slt', '-sccUTF-8', str(CLEAN_CLIENT)]).decode('utf-8').replace('\r\n', '\n')
    for block in raw.split('----------')[-1].strip().split('\n\n'):
        fields = dict(line.split(' = ', 1) for line in block.splitlines() if ' = ' in line)
        if fields.get('Folder') == '-' and fields['Path'].lower().startswith('rfonline\\'):
            yield fields['Path'][9:].replace('\\', '/').lower(), (int(fields['Size']), fields.get('CRC'))


def crc(path):
    checksum = 0
    with path.open('rb') as stream:
        while block := stream.read(1024 * 1024):
            checksum = zlib.crc32(block, checksum)
    return '%08X' % checksum


def main():
    base = dict(records())
    assert len(base) > 30000
    publisher = SOURCE / 'client'
    local = SOURCE.parent / 'RFOnline'
    manifest = [(digest, name, int(size)) for digest, name, size in (line.split('\t') for line in (publisher / 'manifest.txt').read_text('utf-8-sig').splitlines() if line)]
    changes = []
    stats = collections.Counter()
    for index, (_, name, size) in enumerate(manifest, 1):
        path = publisher / name
        assert path.stat().st_size == size, name
        digest = crc(path)
        if base.get(name.lower()) != (size, digest):
            assert crc(local / name) == digest, name
            changes.append(name)
            stats[name.split('/')[0]] += 1
        if index % 5000 == 0:
            print(index, len(manifest), 'changed', len(changes), flush=True)
    (ROOT / 'client-delta.json').write_text(json.dumps(changes, indent=2, ensure_ascii=False), 'utf-8')
    print(len(changes), sum((publisher / name).stat().st_size for name in changes), stats)


if __name__ == '__main__':
    main()
