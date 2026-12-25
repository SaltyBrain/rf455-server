import hashlib
import json
from pathlib import Path
import zipfile

with Path('old.zip').open('rb') as previous, zipfile.ZipFile('rebuild.zip') as blueprint, blueprint.open('chunks.bin') as chunks, Path('RF455-Server.zip').open('wb') as output:
    assert hashlib.file_digest(previous, 'sha256').hexdigest() == 'a5c1b6bc953b53ca2d5e5f73f1d34ab260c22a1111a6a21fd285c0dc22462737'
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
with Path('RF455-Server.zip').open('rb') as output:
    assert hashlib.file_digest(output, 'sha256').hexdigest() == '50c063784382d3a33cc9985ce306e77d7abc9599126a9f4b3707432437880094'
print('Verified World repair server archive')
