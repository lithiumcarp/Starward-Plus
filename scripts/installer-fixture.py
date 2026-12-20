"""Non-user SQLite and image fixtures for verify-plus-installer.ps1."""

import argparse
import hashlib
import re
import shutil
import sqlite3
import struct
import tempfile
import zlib
from contextlib import closing
from pathlib import Path


def png():
    def chunk(kind, data):
        return (struct.pack(">I", len(data)) + kind + data
                + struct.pack(">I", zlib.crc32(kind + data)))

    return (b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", struct.pack(">IIBBBBB", 2, 2, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress((b"\x00" + b"\x1c\xa8\x77" * 2) * 2))
            + chunk(b"IEND", b""))


parser = argparse.ArgumentParser()
parser.add_argument("action", choices=["source", "target", "skip", "verify", "snapshot", "edit-target", "append-source", "verify-appended"])
parser.add_argument("folder", type=Path)
options = parser.parse_args()
game_id = "hk4e_cn-1Z8W5NHUQb"
folder = options.folder
database = folder / "StarwardDatabase.db"
schema_path = Path(__file__).resolve().parents[1] / "src/Starward/Features/Database/DatabaseService.cs"
sample_time = 1_735_689_600_000

if options.action == "source":
    folder.mkdir(parents=True)
    (folder / "bg").mkdir()
    (folder / "bg" / "fixture.png").write_bytes(png())
    (folder / "config.ini").write_text("Language=zh-CN\n", encoding="utf-8")
    game = folder.parent / "模拟游戏"
    game.mkdir()
    (game / "YuanShen.exe").write_bytes(b"fixture; never executed")
    (game / "config.ini").write_text("[General]\ngame_biz=hk4e_cn\ngame_version=6.1.0\n")
    migrations = re.findall(r'private const string Sql_v\d+ = """(.*?)""";',
                            schema_path.read_text(encoding="utf-8"), re.S)
    with closing(sqlite3.connect(database)) as db:
        for sql in migrations:
            db.executescript(sql)
        db.execute("INSERT INTO PlayTimeStats (GameBiz, Pid, StartTime, EndTime) VALUES (?,?,?,?)",
                   ("hk4e_cn", 4221, sample_time, sample_time + 60_000))
        db.execute("""INSERT INTO GenshinGachaItem
                      (Uid, Id, Name, Time, ItemId, ItemType, RankType, GachaType, Count, Lang)
                      VALUES (100000001, 99001, 'Fixture Item', '2025-01-01 12:00:00', 42, 'Weapon', 3, 301, 1, 'en-us')""")
        db.execute("INSERT INTO GameAccount VALUES (?,?,?,?,?,?)",
                   ("fixture-account", 11, "123", "Fixture", b"synthetic credential", "2025-01-01"))
        db.executemany("INSERT INTO Setting (Key, GameId, Value) VALUES (?, ?, ?)", [
            ("CloseWindowOption", "", "Hide"),
            ("PlayTimeDayStartHour", "", "7"),
            ("DownloadSpeedLimit", "", "not-a-number"),
            ("EnableThirdPartyTool", game_id, "True"),
            ("ThirdPartyToolPath", game_id, str(game / "YuanShen.exe")),
            ("InstallPath", game_id, str(game)),
            ("CustomBg", game_id, "fixture.png"),
            ("EnableCustomBg", game_id, "True"),
        ])
        db.commit()
        assert db.execute("PRAGMA quick_check").fetchone()[0] == "ok"
    # Leave the second session committed only in WAL. The source path has no live SQLite handle.
    with tempfile.TemporaryDirectory(dir=folder.parent) as scratch:
        staged = Path(scratch) / database.name
        shutil.copyfile(database, staged)
        with closing(sqlite3.connect(staged)) as db:
            db.execute("PRAGMA journal_mode=WAL")
            db.execute("PRAGMA wal_autocheckpoint=0")
            db.execute("INSERT INTO PlayTimeStats (GameBiz, Pid, StartTime, EndTime) VALUES (?,?,?,?)",
                       ("hk4e_cn", 4221, sample_time + 120_000, sample_time + 180_000))
            db.commit()
            shutil.copyfile(staged, database)
            shutil.copyfile(str(staged) + "-wal", str(database) + "-wal")
elif options.action == "target":
    with closing(sqlite3.connect(database)) as db:
        db.execute("INSERT OR REPLACE INTO Setting VALUES ('CloseWindowOption', '', 'Exit')")
        db.execute("DELETE FROM Setting WHERE Key='PlayTimeDayStartHour' AND GameId=''")
        db.commit()
elif options.action == "edit-target":
    with closing(sqlite3.connect(database)) as db:
        db.execute("UPDATE Setting SET Value='11' WHERE Key='PlayTimeDayStartHour' AND GameId=''")
        db.execute("UPDATE GenshinGachaItem SET Name='Kept in Plus' WHERE Id=99001")
        db.commit()
elif options.action == "append-source":
    with closing(sqlite3.connect(database)) as db:
        db.execute("INSERT INTO PlayTimeStats (GameBiz, Pid, StartTime, EndTime) VALUES (?,?,?,?)",
                   ("hk4e_cn", 4222, sample_time + 240_000, sample_time + 300_000))
        db.execute("""INSERT INTO GenshinGachaItem
                      (Uid, Id, Name, Time, ItemId, ItemType, RankType, GachaType, Count, Lang)
                      VALUES (100000001, 99002, 'New Source Item', '2025-01-02 12:00:00', 43, 'Weapon', 3, 301, 1, 'en-us')""")
        db.execute("UPDATE GenshinGachaItem SET Name='Changed in original' WHERE Id=99001")
        db.execute("UPDATE Setting SET Value='9' WHERE Key='PlayTimeDayStartHour' AND GameId=''")
        # Old raw events covered by an already-imported session must never be counted again.
        db.executemany("INSERT INTO PlayTimeItem (TimeStamp, GameBiz, Pid, State, CursorPos) VALUES (?,?,?,?,?)", [
            (sample_time + 10_000, "hk4e_cn", 4221, 1, 0),
            (sample_time + 59_000, "hk4e_cn", 4221, 4, 0),
        ])
        db.commit()
elif options.action == "verify-appended":
    with closing(sqlite3.connect(database.as_uri() + "?mode=ro", uri=True)) as db:
        assert db.execute("PRAGMA quick_check").fetchone()[0] == "ok"
        assert db.execute("SELECT count(*) FROM PlayTimeStats WHERE Pid=4221").fetchone()[0] == 2
        assert db.execute("SELECT count(*) FROM PlayTimeStats WHERE Pid=4222").fetchone()[0] == 1
        assert db.execute("SELECT Name FROM GenshinGachaItem WHERE Id=99001").fetchone()[0] == "Kept in Plus"
        assert db.execute("SELECT count(*) FROM GenshinGachaItem WHERE Id=99002").fetchone()[0] == 1
        assert db.execute("SELECT Value FROM Setting WHERE Key='PlayTimeDayStartHour' AND GameId=''").fetchone()[0] == "11"
        assert db.execute("SELECT count(*) FROM PlayTimeItem WHERE Pid=4221").fetchone()[0] == 0
        assert db.execute("SELECT Value FROM Setting WHERE Key='CloseWindowOption' AND GameId=''").fetchone()[0] == "Exit"
        wall = db.execute("SELECT Value FROM Setting WHERE GameId=? AND Key='CustomBg'", (game_id,)).fetchone()
        assert wall and (folder / "bg" / wall[0]).read_bytes() == png()
elif options.action == "snapshot":
    digest = hashlib.sha256()
    with closing(sqlite3.connect(database.as_uri() + "?mode=ro", uri=True)) as db:
        for line in db.iterdump():
            digest.update(line.encode("utf-8") + b"\n")
    for file in sorted((folder / "bg").glob("*")):
        if file.is_file():
            digest.update(file.name.encode("utf-8") + b"\x00" + file.read_bytes())
    print(digest.hexdigest())
else:
    with closing(sqlite3.connect(database.as_uri() + "?mode=ro", uri=True)) as db:
        assert db.execute("PRAGMA quick_check").fetchone()[0] == "ok"
        expected = int(options.action == "verify")
        assert db.execute("SELECT count(*) FROM PlayTimeStats WHERE Pid=4221").fetchone()[0] == expected * 2
        assert db.execute("SELECT count(*) FROM GenshinGachaItem WHERE Id=99001").fetchone()[0] == expected
        settings = dict(db.execute("SELECT Key, Value FROM Setting WHERE GameId=''"))
        assert settings["CloseWindowOption"] == "Exit"
        assert settings.get("PlayTimeDayStartHour") == ("7" if expected else None)
        assert "not-a-number" not in settings.values()
        unsafe = db.execute("SELECT count(*) FROM Setting WHERE Key='ThirdPartyToolPath'").fetchone()[0]
        assert unsafe == 0
        assert db.execute("SELECT count(*) FROM GameAccount WHERE SHA256='fixture-account'").fetchone()[0] == 0
        if expected:
            game = db.execute("SELECT InstallPath FROM GameEntry WHERE GameId='1Z8W5NHUQb'").fetchone()
            assert game and Path(game[0], "YuanShen.exe").is_file()
            wall = db.execute("SELECT Value FROM Setting WHERE GameId=? AND Key='CustomBg'", (game_id,)).fetchone()
            assert wall and (folder / "bg" / wall[0]).read_bytes() == png()
