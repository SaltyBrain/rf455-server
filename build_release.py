from pathlib import Path
import argparse, hashlib, json, shutil, sqlite3, subprocess, zipfile
from server_manifest import write_manifest

ROOT = Path(__file__).resolve().parent
SOURCE = Path(r'C:\Server455\rf455-v0.6.0')
SERVER = ROOT / 'server'
DIST = ROOT / 'dist'


def copy(relative):
    destination = SERVER / relative
    destination.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(SOURCE / relative, destination)


def copy_matching(folder, pattern):
    for path in (SOURCE / folder).rglob(pattern):
        if path.is_file():
            copy(path.relative_to(SOURCE))


def sha256(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def build(version):
    if SERVER.exists():
        raise SystemExit('Server staging already exists. Use a fresh release folder.')
    SERVER.mkdir()
    DIST.mkdir(exist_ok=True)
    for name in ('GoMMO_Manager.exe', 'Start_RF455.cmd', 'Launcher/rflauncher.exe', 'Launcher/launcher.ini',
                 'db/gamedata_rf455.db', 'server/windows/gameserver.exe', 'server/windows/webserver.exe',
                 'server/windows/manifgen.exe', 'server/windows/rfassets.exe', 'tools/GoMMO_Client_Patcher.exe'):
        copy(name)
    copy_matching('data', '*.json')
    copy_matching('scripts', '*.lua')
    copy_matching('database-mysql', '*.sql')
    copy_matching('PatchData', '*')
    (SERVER / 'settings').mkdir(exist_ok=True)
    for name in ('settings.ini', 'settings.ini.example', 'manager.ini'):
        shutil.copyfile(SERVER / 'PatchData/defaults/settings' / name, SERVER / 'settings' / name)
    source_world = sqlite3.connect((SOURCE / 'db/gommo_rf455.db').as_uri() + '?mode=ro&immutable=1', uri=True)
    template = SERVER / 'PatchData/initial-world.db'
    with sqlite3.connect(template) as clean:
        clean.executemany('INSERT OR IGNORE INTO rf_cosmetic_registry VALUES (?,?,?)', source_world.execute('SELECT * FROM rf_cosmetic_registry'))
        assert clean.execute('SELECT COUNT(*) FROM rf_cosmetic_registry').fetchone() == source_world.execute('SELECT COUNT(*) FROM rf_cosmetic_registry').fetchone()
        assert clean.execute('SELECT 1 FROM rf_cosmetic_registry WHERE table_code=7 AND item_index=2549 AND cosmetic_slot=7').fetchone()
        assert clean.execute('SELECT COUNT(*) FROM characters').fetchone() == (0,)
        assert clean.execute('PRAGMA integrity_check').fetchall() == [('ok',)]
        assert not clean.execute('PRAGMA foreign_key_check').fetchall()
    source_world.close()
    shutil.copyfile(template, SERVER / 'db/gommo_rf455.db')
    paths = json.loads((ROOT / 'client-delta.json').read_text('utf-8'))
    for path in paths:
        copy(Path('client') / path)
    for name in ('rflauncher.exe','launcher.ini'):
        shutil.copyfile(SERVER / 'Launcher' / name, SERVER / 'client' / name)
    manifest = SERVER / 'client/manifest.txt'
    subprocess.run([str(SERVER / 'server/windows/manifgen.exe'), str(SERVER / 'client'), '-o', str(manifest),
                    '-exclude', 'launcher.ini,rflauncher.exe,manifest.txt'], check=True)
    entries = {name: (digest, int(size)) for digest, name, size in (line.split('\t') for line in manifest.read_text('utf-8-sig').splitlines() if line)}
    old = {name: (digest, int(size)) for digest, name, size in (line.split('\t') for line in (SOURCE / 'client/manifest.txt').read_text('utf-8-sig').splitlines() if line)}
    assert set(entries) == set(paths) and all(entries[name] == old[name] for name in paths)
    (SERVER / 'logs').mkdir()
    shutil.copyfile(ROOT / 'README.md', SERVER / 'СТАРТ.md')
    archive = DIST / 'RF455-Server.zip'
    print('Creating server ZIP', len(paths), 'client files', flush=True)
    files = [p for p in SERVER.rglob('*') if p.is_file()]
    with zipfile.ZipFile(archive, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=1) as z:
        for p in files:
            name = p.relative_to(SERVER).as_posix()
            assert not {'backups','backup','hotbackup','studio-link','__pycache__'} & set(name.lower().split('/'))
            assert 'gommo_accounts.db' not in name and 'admin-token' not in name
            z.write(p, name)
    with zipfile.ZipFile(archive) as z:
        assert z.testzip() is None
        assert len(z.infolist()) == len(files)
    release = {'version': version, 'archive': archive.name, 'size': archive.stat().st_size, 'sha256': sha256(archive),
               'client_files': len(entries), 'client_bytes': sum(size for _, size in entries.values())}
    (DIST / 'release.json').write_text(json.dumps(release, indent=2) + '\n', 'utf-8')
    write_manifest(archive, release, DIST / 'server-manifest.json')
    shutil.copyfile(DIST / 'server-manifest.json', ROOT / 'server-manifest.json')
    shutil.copyfile(DIST / 'release.json', ROOT / 'release.json')
    shutil.copyfile(ROOT / 'Update.exe', DIST / 'Update.exe')
    shutil.copyfile(ROOT / 'Start_Server.exe', DIST / 'Start_Server.exe')
    shutil.copyfile(manifest, ROOT / 'client-manifest.txt')
    print(release, flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True, help="GitHub release tag, e.g. v0.6.0-mod.2")
    build(parser.parse_args().version)

