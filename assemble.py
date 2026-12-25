import hashlib
import json
from pathlib import Path
import zipfile

with Path('old.zip').open('rb') as previous, zipfile.ZipFile('rebuild.zip') as blueprint, blueprint.open('chunks.bin') as chunks, Path('RF455-Server-built.zip').open('wb') as output:
    assert hashlib.file_digest(previous, 'sha256').hexdigest() == '43996b906b68cdd6273e32b39f5801744af3bba4bb6d6654aeb3e35780ea0f10'
    for kind, *params in json.loads(blueprint.read('recipe.json')):
        if kind == 'old':
            previous.seek(params[0])
            data = previous.read(params[1])
            assert len(data) == params[1]
        else:
            data = chunks.read(params[0])
            assert len(data) == params[0]
        output.write(data)
    assert chunks.read(1) == b''
with Path('RF455-Server-built.zip').open('rb') as output:
    assert hashlib.file_digest(output, 'sha256').hexdigest() == '441b8cad50d891cf38e165455642bbad568845d66d854924ff7c8d5a7a67975e'
print('Verified Magistr server archive')
