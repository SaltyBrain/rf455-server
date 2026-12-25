import json, hashlib, subprocess, zipfile, pathlib, sys, tempfile, shutil
ROOT=pathlib.Path('RF455_Release').resolve()
sys.path.insert(0,str(ROOT)); from server_manifest import write_manifest
scratch=tempfile.TemporaryDirectory(dir=ROOT,prefix='update-test-'); TEST=pathlib.Path(scratch.name)
compiler=pathlib.Path(r'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe')
exe=TEST/'UpdateTest.exe'
subprocess.run([str(compiler),'/nologo','/target:exe','/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll','/reference:System.IO.Compression.dll','/reference:System.IO.Compression.FileSystem.dll','/out:'+str(exe),str(ROOT/'Update/Program.cs'),str(ROOT/'Update/Incremental.cs'),str(ROOT/'Update/Startup.cs'),str(ROOT/'Update/Transfer.cs'),'/resource:'+str(ROOT/'Start_Server.exe')+',RF455.StartServer.exe'],check=True)
files={'GoMMO_Manager.exe':b'manager','Start_RF455.cmd':b'start','client/manifest.txt':b'original','Launcher/rflauncher.exe':b'launcher','PatchData/initial-world.db':b'template','db/gamedata_rf455.db':b'content','db/gommo_rf455.db':b'world','settings/settings.ini':b'default settings','Launcher/launcher.ini':b'default launcher','client/launcher.ini':b'default config','scripts/one.lua':b'one','scripts/remove.lua':b'delete','client/asset.bin':b'original asset'}
def release(dir, files, version):
 folder=TEST/dir;folder.mkdir();archive=folder/'RF455-Server.zip'
 with zipfile.ZipFile(archive,'w',compression=zipfile.ZIP_DEFLATED) as z:
  for n,b in files.items():z.writestr(n,b)
 d={'archive':archive.name,'version':version,'size':archive.stat().st_size,'sha256':hashlib.sha256(archive.read_bytes()).hexdigest()}; (folder/'release.json').write_text(json.dumps(d),'utf8')
 write_manifest(archive,d,folder/'server-manifest.json');return folder/'release.json'
def run(target, source, success=True, executable=None):
 p=subprocess.run([str(executable or exe),'--install',str(target),'--release',str(source)],capture_output=True,encoding='utf-8',errors='replace')
 print('exit',p.returncode,repr(p.stdout[-180:]),repr(p.stderr[-180:]),flush=True)
 assert (p.returncode==0)==success
 return p
initial=release('one',files,'v1')
target=TEST/'install';target.mkdir();local_updater=target/'Update.exe';shutil.copyfile(exe,local_updater)
(target/'unrelated.txt').write_bytes(b'user file')
original_updater=local_updater.read_bytes()
run(target,initial,executable=local_updater)
assert local_updater.read_bytes()==original_updater and (target/'unrelated.txt').read_bytes()==b'user file'
partial=TEST/'partial';partial.mkdir();(partial/'scripts').mkdir();present=partial/'scripts/one.lua';present.write_bytes(b'one');timestamp=present.stat().st_mtime_ns
run(partial,initial);assert present.stat().st_mtime_ns==timestamp and (partial/'GoMMO_Manager.exe').exists()
assert '0 файлов (0 байт)' in run(partial,initial).stdout
accounts=TEST/'accounts';(accounts/'db').mkdir(parents=True);(accounts/'db/gommo_accounts.db').write_bytes(b'accounts')
run(accounts,initial);assert (accounts/'db/gommo_accounts.db').read_bytes()==b'accounts' and not (accounts/'db/gommo_rf455.db').exists()

assert (target/'scripts/one.lua').read_bytes()==b'one'
assert (target/'.rf455-server-manifest.json').exists()
assert (target/'Update.exe').exists() and (target/'Start_Server.exe').read_bytes()==(ROOT/'Start_Server.exe').read_bytes()
assert "0 файлов (0 байт)" in run(target,initial).stdout
(target/'db/gommo_accounts.db').write_bytes(b'accounts');(target/'db/gommo_rf455.db').write_bytes(b'characters');(target/'db/gamedata_rf455.db').write_bytes(b'user edited content');(target/'settings/settings.ini').write_bytes(b'custom settings');(target/'Launcher/launcher.ini').write_bytes(b'custom host');(target/'client/launcher.ini').write_bytes(b'custom update url');(target/'backups').mkdir();(target/'backups/old.bak').write_bytes(b'old')
new=dict(files);new['scripts/one.lua']=b'two';new['scripts/new.lua']=b'new';del new['scripts/remove.lua'];new['settings/settings.ini']=b'new default';new['db/gommo_rf455.db']=b'new template';new['Launcher/launcher.ini']=b'default new'
second=release('two',new,'v2'); run(target,second)
assert (target/'scripts/one.lua').read_bytes()==b'two' and (target/'scripts/new.lua').read_bytes()==b'new' and not (target/'scripts/remove.lua').exists()
for n,data in {'db/gommo_accounts.db':b'accounts','db/gommo_rf455.db':b'characters','db/gamedata_rf455.db':b'user edited content','settings/settings.ini':b'custom settings','Launcher/launcher.ini':b'custom host','client/launcher.ini':b'custom update url','backups/old.bak':b'old'}.items():assert (target/n).read_bytes()==data,n
assert len(list((target/'backups').glob('update-*/scripts/remove.lua')))==1
assert len(list((target/'backups').glob('update-*/scripts/one.lua')))==1
count=len(list((target/'backups').iterdir()));assert "0 файлов (0 байт)" in run(target,second).stdout;assert len(list((target/'backups').iterdir()))==count
(target/'scripts/one.lua').write_bytes(b'bad');run(target,second);assert (target/'scripts/one.lua').read_bytes()==b'two'
(target/'client/asset.bin').unlink();run(target,second);assert (target/'client/asset.bin').read_bytes()==b'original asset'
third=dict(new); third['scripts/one.lua']=b'three';third['scripts/new.lua']=b'different';bad=release('three',third,'v3'); manifest=bad.parent/'server-manifest.json';value=json.loads(manifest.read_text());next(x for x in value['files'] if x['path']=='scripts/new.lua')['sha256']='0'*64;manifest.write_text(json.dumps(value));run(target,bad,False);assert (target/'scripts/one.lua').read_bytes()==b'two' and (target/'scripts/new.lua').read_bytes()==b'new'
print('PASS: install beside updater, partial installation, existing accounts, no-change, changed/add/removed, backups, protected data, repair, bad SHA rollback',flush=True)

scratch.cleanup()
