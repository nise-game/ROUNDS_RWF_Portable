#!/usr/bin/env python3
"""lockfile.py / ensure.py / P0 依存警告の回帰テスト（通信しない・パック本体は変えない）。

  python3 tests/test_tools.py

HASH_V2_* は profile_hash_v2 の固定の見本（シェルの sha256sum で別に計算した値）。
sh / ps1 / C# で計算を実装したら、同じ入力で同じ値になることを確かめる。
"""
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile

PACK = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(PACK, "tools"))
sys.dont_write_bytecode = True
import ensure  # noqa: E402
import list_mods  # noqa: E402
import lockfile  # noqa: E402

# 入力: コア 1 つと、dll・patcher・config を持つモジュール 1 つ。config は計算に入らない
HASH_V2_FILES = {"A.dll": b"dll", "patchers/P.dll": b"patch", "config/a.cfg": b"cfg"}
HASH_V2_CONTENT = "f276d8a86e3591fa20990126b126971a9a753eb0f2ba2f508d3ced5c72a643db"
HASH_V2_PROFILE = "b9098bc0959f1f5ba41920b4fa0d6a47ccc0e826be4204423b213dfea523a3b6"


def write(path, data=b""):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(data)


def add_module(root, name, files, deps=(), enable=True):
    for rel, data in files.items():
        write(os.path.join(root, "modules", name, rel), data)
    owner, _, short = name.partition("-")
    meta = {"name": name, "version": "1.0.0", "dependencies": list(deps), "compat": "ok",
            "source": f"https://thunderstore.io/c/rounds/p/{owner}/{short}/v/1.0.0/"}
    write(os.path.join(root, "modules", name, "module.json"), json.dumps(meta).encode())
    if enable:
        with open(os.path.join(root, "profile.txt"), "a", encoding="utf-8") as f:
            f.write(name + "\n")


class Base(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp(prefix="rwfp_test_")
        self.addCleanup(shutil.rmtree, self.root)
        write(os.path.join(self.root, "BepInEx", "core", "BepInEx.dll"), b"core")
        for n in lockfile.CORE_PLUGINS:
            write(os.path.join(self.root, "BepInEx", "plugins", n, "manifest.json"), b'{"version_number": "1.0.0"}')
        self.files = {"A.dll": b"dll", "config/a.cfg": b"cfg"}
        add_module(self.root, "Me-Mod", self.files)
        self.lock, _ = lockfile.snapshot(self.root)

    def path(self, *p):
        return os.path.join(self.root, *p)

    def rows(self):
        return [(r[0], r[1]) for r in ensure.compare(self.lock, self.root)[0]]

    def fix_with(self, files):
        """Thunderstore の代わりに files を入れた zip を返させて --fix 相当を実行する。"""
        def fake_fetch(url, dest):
            self.assertEqual(url, "https://thunderstore.io/package/download/Me/Mod/1.0.0/")
            with zipfile.ZipFile(dest, "w") as z:
                for rel, data in files.items():
                    z.writestr(rel, data)
        orig, ensure.fetch = ensure.fetch, fake_fetch
        try:
            return ensure.refetch(self.lock["modules"][0], self.root)
        finally:
            ensure.fetch = orig


class HashTest(Base):
    def test_fixed_vector(self):
        files = {p: lockfile.hashlib.sha256(d).hexdigest() for p, d in HASH_V2_FILES.items()}
        c = lockfile.content_hash(files)
        core = [{"name": "BepInEx", "version": "5.4.19.0", "content_sha256": "0" * 64}]
        mods = [{"name": "Me-Mod", "version": "1.0.0", "content_sha256": c}]
        self.assertEqual((c, lockfile.profile_hash_v2(core, mods)), (HASH_V2_CONTENT, HASH_V2_PROFILE))

    def test_v2_sees_what_v1_misses(self):
        for rel in (("modules", "Me-Mod", "A.dll"), ("BepInEx", "core", "BepInEx.dll")):
            before, _ = lockfile.snapshot(self.root)
            write(self.path(*rel), b"changed")
            after, _ = lockfile.snapshot(self.root)
            self.assertEqual(before["profile_hash"], after["profile_hash"])
            self.assertNotEqual(before["profile_hash_v2"], after["profile_hash_v2"])


class EnsureTest(Base):
    def test_same(self):
        self.assertEqual(self.rows(), [])

    def test_restore_deleted(self):
        shutil.rmtree(self.path("modules", "Me-Mod"))
        self.assertEqual(self.rows(), [("不足", "Me-Mod")])
        self.assertIsNone(self.fix_with(self.files))
        self.assertEqual(self.rows(), [])

    def test_wrong_download_is_not_installed(self):
        write(self.path("modules", "Me-Mod", "A.dll"), b"local edit")
        self.assertIn("sha256 と一致しない", self.fix_with({"A.dll": b"evil", "config/a.cfg": b"cfg"}))
        with open(self.path("modules", "Me-Mod", "A.dll"), "rb") as f:
            self.assertEqual(f.read(), b"local edit")

    def test_unsafe_zip_is_not_installed(self):
        self.assertIn("展開できません", self.fix_with({"../x.dll": b"x"}))
        self.assertEqual(self.rows(), [])

    def test_disabled_and_extra(self):
        write(self.path("profile.txt"))
        add_module(self.root, "Other-Mod", {"B.dll": b"b"})
        write(self.path("BepInEx", "plugins", "Hand.dll"), b"h")
        self.assertEqual(self.rows(), [("不足", "Me-Mod"), ("余分", "Other-Mod"), ("余分", "BepInEx/plugins/Hand.dll")])

    def test_edited_lock_is_rejected(self):
        edits = {
            "url": lambda m: m.update(download_url="https://example.com/a/b/1/"),
            "name": lambda m: m.update(name="../x"),
            "file": lambda m: m["files"].update({"A.dll": "0" * 64}),
            "version": lambda m: m.update(version="9.9.9"),
        }
        for label, edit in edits.items():
            with self.subTest(label):
                lock = json.loads(json.dumps(self.lock))
                edit(lock["modules"][0])
                write(self.path("l.json"), json.dumps(lock).encode())
                self.assertRaises(ensure.LockError, ensure.load_lock, self.path("l.json"))


class DependencyWarningTest(Base):
    def test_py_and_sh_agree(self):
        add_module(self.root, "Off-Mod", {"o.dll": b"o"}, enable=False)
        add_module(self.root, "Need-Mod", {"n.dll": b"n"}, deps=[
            "Gone-Mod-1.0.0", "Off-Mod-1.0.0", "Me-Mod-1.0.0",
            *(f"{d}-1.0.0" for d in sorted(list_mods.NOT_IN_MODULES_OK))])
        _, problems = list_mods.active_modules(self.root)
        sh = subprocess.run(["bash", os.path.join(PACK, "tools", "sync_modules.sh"), self.root],
                            capture_output=True, text=True, check=True).stderr.splitlines()
        for got in (problems, sh):
            self.assertEqual(len(got), 2, got)
            self.assertIn("Gone-Mod-1.0.0", got[0])
            self.assertIn("Off-Mod", got[1])


if __name__ == "__main__":
    unittest.main()
