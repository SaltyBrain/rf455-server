"""Prepare the local SQLite world before the first start after copying the overlay."""
from pathlib import Path
import configparser
from contextlib import closing
import json
import os
import shutil
import sqlite3
import sys
import tempfile
from datetime import datetime
import ac_indices
import migrate_banks

DATA = Path(__file__).resolve().parent
VERSION = 'RF455-v0.5.0-remove-AC-20261026'
CATALOG = ('rf_cosmetic_registry','bp_season','bp_level','bp_reward','bp_quest_rule','bp_capsule','bp_gold_product')
def quote(name):
    return '"' + name.replace('"','""') + '"'
def read_only(path):
    return sqlite3.connect(path.resolve().as_uri()+'?mode=ro',uri=True)
def schema(c):
    return {name:(kind,ddl) for kind,name,ddl in c.execute(
        "SELECT type,name,sql FROM sqlite_schema WHERE name GLOB 'bp_*' OR name GLOB 'rfbank_*' OR name GLOB 'rf_cosmetic_*' ORDER BY rowid")}
def check(c):
    if c.execute('PRAGMA integrity_check').fetchall()!=[('ok',)] or c.execute('PRAGMA foreign_key_check').fetchone():
        raise ValueError('Ошибка целостности базы персонажей.')
def up_to_date(c, template):
    if schema(c)!=schema(template):
        return False
    if ac_indices.check_legacy_index_space(c,VERSION).get('fresh_install'):
        return False
    return all(set(template.execute('SELECT * FROM '+quote(n))).issubset(
        set(c.execute('SELECT * FROM '+quote(n)))) for n in CATALOG)

def sync(c, template):
    expected=schema(template)
    actual=schema(c)
    mapping=json.loads((DATA/'migration-map.json').read_text('utf-8'))
    legacy=ac_indices.check_legacy_index_space(c,VERSION).get('fresh_install',False)
    if legacy:
        if actual:
            raise ValueError('В мире есть модули без отметки миграции индексов. Необходима сверка исходной базы.')
        with c:
            c.execute('BEGIN IMMEDIATE')
            ac_indices.migrate(c,mapping,VERSION)
    if not any(k.startswith('rfbank_') for k in actual):
        migrate_banks.migrate(c)
        c.row_factory=None
        actual=schema(c)
    if actual.keys()-expected.keys():
        raise ValueError('В мире есть дополнительные версии модулей '+str(sorted(actual.keys()-expected.keys())))
    with c:
        c.execute('BEGIN IMMEDIATE')
        for name,(kind,ddl) in actual.items():
            if kind=='table' and ddl!=expected[name][1]:
                raise ValueError('Отличается схема таблицы '+name)
            if kind!='table':
                c.execute('DROP '+kind+' IF EXISTS '+quote(name))
        for name,(kind,ddl) in expected.items():
            if kind=='table' and name not in actual:
                c.execute(ddl)
        for name in CATALOG:
            cols=list(template.execute('PRAGMA table_info('+quote(name)+')'))
            keys=[r[1] for r in sorted(cols,key=lambda r:r[5]) if r[5]]
            updates=[r[1] for r in cols if not r[5]]
            action='DO NOTHING' if not updates else 'DO UPDATE SET '+','.join(quote(k)+'=excluded.'+quote(k) for k in updates)
            insert='INSERT INTO '+quote(name)+' VALUES ('+','.join('?' for _ in cols)+') ON CONFLICT ('+','.join(map(quote,keys))+') '+action
            c.executemany(insert,template.execute('SELECT * FROM '+quote(name)))
        for kind,ddl in expected.values():
            if kind!='table':c.execute(ddl)
        check(c)

# Hotbackup can replay a saved progress row and its credits before the
# character. The missing race cap makes min(..., NULL) NULL in that case.
# Keep the already saved XP. Live writes in the hot database are unaffected.
REPLAY_GUARD = """CREATE TRIGGER rf455_replay_quest_xp_guard
BEFORE UPDATE OF xp ON bp_progress
WHEN NEW.xp IS NULL AND OLD.xp IS NOT NULL
 AND NOT EXISTS (SELECT 1 FROM sqlite_master WHERE name='_hot_dirty' AND type='table')
 AND NOT EXISTS (SELECT 1 FROM characters WHERE serial=NEW.character_serial)
 AND EXISTS (SELECT 1 FROM bp_quest_credit WHERE character_serial=OLD.character_serial AND season_id=OLD.season_id)
BEGIN
 SELECT RAISE(IGNORE);
END"""

def guard_present(c):
    obj = c.execute("SELECT sql FROM sqlite_master WHERE name='rf455_replay_quest_xp_guard'").fetchone()
    if obj and obj[0] != REPLAY_GUARD:
        raise ValueError('Конфликт версии защиты опыта боевого пропуска.')
    return bool(obj)

def install_guard(c):
    if not guard_present(c):
        with c:
            c.execute(REPLAY_GUARD)
    check(c)

def validate_recovery(hot, world, accounts, template):
    # Leave replay to GoMMO. Avoid any migration while a recovery is pending.
    if not world.is_file() or not accounts.is_file():
        raise ValueError('Для восстановления нужны исходные базы мира и аккаунтов.')
    with closing(read_only(hot)) as journal, closing(read_only(world)) as disk, closing(read_only(accounts)) as users:
        check(journal)
        check(disk)
        if not journal.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='_hot_dirty'").fetchone():
            raise ValueError('Неизвестный формат журнала восстановления.')
        if not up_to_date(disk, template) or not up_to_date(journal, template):
            raise ValueError('До миграции завершите восстановление в исходной версии сервера.')
        ids = {x[0] for x in users.execute("SELECT account_id FROM accounts")}
        for source in (journal, disk):
            if any(row[0] not in ids for row in source.execute("SELECT DISTINCT account_id FROM characters WHERE deleted_at IS NULL")):
                raise ValueError('Журнал и база аккаунтов требуют сверки.')
        if not guard_present(disk):
            return True
    return False

def prepare(server):
    (server/"settings").mkdir(exist_ok=True)
    for default in (DATA/"defaults/settings").glob("*"):
        dest = server/"settings"/default.name
        if not dest.exists():
            shutil.copyfile(default,dest)
    parser=configparser.ConfigParser(interpolation=None,strict=False,inline_comment_prefixes=('#',';'))
    parser.read(server/'settings/settings.ini',encoding='utf-8-sig')
    cfg={k:v for sec in parser.sections() for k,v in parser[sec].items()}
    if cfg.get('database_provider','sqlite').lower()!='sqlite':
        raise ValueError('Эта сборка подготовлена для SQLite.')
    folder=(server/cfg.get('database_path','./db')).resolve()
    folder.mkdir(exist_ok=True,parents=True)
    world=folder/'gommo_rf455.db'
    hot=server/'settings/hotbackup/gommo_rf455.db'
    if world.exists() and any(Path(str(world)+suffix).exists() and Path(str(world)+suffix).stat().st_size for suffix in ('-wal','-journal')):
        raise ValueError('В базе есть незавершённая запись. Штатно остановите исходный сервер.')
    if hot.exists():
        with closing(read_only(DATA/'initial-world.db')) as template:
            if not validate_recovery(hot, world, folder/'gommo_accounts.db', template):
                return
    with tempfile.TemporaryDirectory(dir=folder,prefix='rf455-patch-') as tmp:
        working=Path(tmp)/world.name
        if not world.exists():
            if (folder/'gommo_accounts.db').exists():
                with closing(read_only(folder/'gommo_accounts.db')) as a:
                    if a.execute("select 1 from accounts limit 1").fetchone():
                        raise ValueError('Есть аккаунты, но отсутствует их мир. Верните соответствующую базу персонажей.')
            shutil.copyfile(DATA/'initial-world.db',working)
            with closing(sqlite3.connect(working)) as c:
                install_guard(c)
        else:
            with closing(read_only(world)) as original, closing(sqlite3.connect(working)) as c, closing(read_only(DATA/'initial-world.db')) as template:
                original.backup(c)
                before=list(c.execute('SELECT serial,account_id,slot FROM characters ORDER BY serial'))
                if before:
                    with closing(read_only(folder/'gommo_accounts.db')) as a:
                        ids={v for v, in a.execute('select account_id from accounts')}
                    if not any(row[1] in ids for row in before):
                        raise ValueError('Базы аккаунтов и персонажей принадлежат разным мирам.')
                if up_to_date(c,template):
                    if guard_present(c):
                        check(c)
                        return
                else:
                    if hot.exists():
                        raise ValueError('Нельзя менять схему во время восстановления.')
                    sync(c,template)
                install_guard(c)
                if before!=list(c.execute('SELECT serial,account_id,slot FROM characters ORDER BY serial')):
                    raise ValueError('Ошибка сверки персонажей.')
            # Preserve the pre-migration world before replacing it with its verified copy.
            backup=server/'backups'/('before-overlay-'+datetime.now().strftime('%Y%m%d-%H%M%S-%f'))
            backup.mkdir(parents=True)
            shutil.copyfile(world,backup/world.name)
            if hot.exists():
                with closing(read_only(hot)) as journal, closing(sqlite3.connect(backup/'hotbackup.db')) as archived:
                    journal.backup(archived)
                    check(archived)
        os.replace(working,world)
if __name__=='__main__':
    try:
        prepare(DATA.parent)
        print('RF455 SQLite OK')
    except Exception as err:
        print(str(err),file=sys.stderr)
        sys.exit(1)

