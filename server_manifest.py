"""Index compressed ZIP entries so Update.exe can fetch individual files via HTTP Range."""
from pathlib import Path
import hashlib
import json
import struct
import zipfile

ROOT = Path(__file__).resolve().parent


def write_manifest(archive, descriptor, destination):
    files = []
    with zipfile.ZipFile(archive) as package, archive.open('rb') as raw:
        for entry in package.infolist():
            if entry.is_dir():
                continue
            raw.seek(entry.header_offset)
            header = raw.read(30)
            if header[:4] != b'PK\x03\x04' or entry.compress_type not in (0, 8) or entry.flag_bits & 1:
                raise ValueError(f'Unsupported ZIP entry {entry.filename}')
            name_length, extra_length = struct.unpack_from('<HH', header, 26)
            offset = entry.header_offset + 30 + name_length + extra_length
            with package.open(entry) as stream:
                sha = hashlib.file_digest(stream, 'sha256').hexdigest()
            files.append({'path': entry.filename, 'size': entry.file_size, 'sha256': sha,
                          'offset': offset, 'compressed_size': entry.compress_size,
                          'method': entry.compress_type})
    manifest = {'version': descriptor['version'], 'archive': descriptor['archive'],
                'archive_size': descriptor['size'], 'archive_sha256': descriptor['sha256'], 'files': files}
    destination.write_text(json.dumps(manifest, separators=(',', ':'), ensure_ascii=False) + '\n', encoding='utf-8')
    print('Manifest:', len(files), 'files,', destination.stat().st_size, 'bytes')


if __name__ == '__main__':
    dist = ROOT / 'dist'
    descriptor = json.loads((dist / 'release.json').read_text('utf-8'))
    write_manifest(dist / descriptor['archive'], descriptor, dist / 'server-manifest.json')
