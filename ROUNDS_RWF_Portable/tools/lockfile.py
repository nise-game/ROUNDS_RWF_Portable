#!/usr/bin/env python3
"""RWF Portable 管理者用: いま有効な構成をロックファイル（profile.lock.json）に書き出す。

  python3 tools/lockfile.py              # パック直下の profile.lock.json に書く
  python3 tools/lockfile.py -o 別名.json

記録するもの: コア（BepInEx 本体と土台の 4 つ）の版、有効モジュールの名前・版・入手元 URL・
ファイルごとの sha256、profile_hash（従来と同じ計算）、profile_hash_v2（中身とコアも含む）。
計算の定義は PLATFORM.md の「ロックファイル」を参照。照合と復旧は tools/ensure.py。
"""
import argparse
import hashlib
import json
import os
import re
import sys

sys.dont_write_bytecode = True  # 配布するパックに __pycache__ を残さない
from list_mods import MARKER, ROOT, active_modules, profile_entries, profile_hash, read_module_json

LOCK_NAME = "profile.lock.json"
LOCK_VERSION = 1
CORE_PLUGINS = ("MMHook", "RoundsJPSettings", "RoundsWithFriends", "UnboundLib")
OS_JUNK = {"Thumbs.db", "desktop.ini", ".DS_Store"}
SOURCE_RE = re.compile(
    r"^https?://(?:www\.)?thunderstore\.io/(?:c/[^/]+/p|package)/([^/]+)/([^/]+)/(?:v/)?(\d[^/]*)/?$")


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def hash_files(base, skip=()):
    """base 以下の {相対パス(/区切り): sha256}。skip は base 直下の名前。"""
    out = {}
    for d, dirs, files in os.walk(base):
        if d == base:
            dirs[:] = [x for x in dirs if x not in skip]
            files = [x for x in files if x not in skip]
        for fn in files:
            if fn in OS_JUNK:
                continue
            p = os.path.join(d, fn)
            out[os.path.relpath(p, base).replace(os.sep, "/")] = sha256_file(p)
    return dict(sorted(out.items()))


def content_hash(files):
    """ゲームに読み込まれるファイルの中身のハッシュ。config/ は初期値にすぎないので含めない。"""
    text = "".join(f"{h}  {p}\n" for p, h in sorted(files.items()) if not p.startswith("config/"))
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def profile_hash_v2(core, modules):
    lines = ["rwfp-profile-hash-v2"]
    for kind, entries in (("core", core), ("module", modules)):
        lines += sorted(f"{kind} {e['name']}@{e['version']} {e['content_sha256']}" for e in entries)
    return hashlib.sha256("".join(x + "\n" for x in lines).encode("utf-8")).hexdigest()


def download_url(source):
    """module.json の source（TS の版つき URL）から zip の URL を作る。TS 以外なら None。"""
    m = SOURCE_RE.match(source or "")
    return "https://thunderstore.io/package/download/{}/{}/{}/".format(*m.groups()) if m else None


def dll_version(path):
    """DLL の版リソースから FileVersion を読む。"""
    try:
        with open(path, "rb") as f:
            data = f.read()
    except OSError:
        return "unknown"
    m = re.search("FileVersion\0+".encode("utf-16-le") + rb"((?:[0-9.]\0)+)", data)
    return m.group(1).decode("utf-16-le") if m else "unknown"


def module_files(path):
    # module.json は取り込み時の記録、extra/ は展開されない退避先なので、中身としては数えない
    return hash_files(path, skip=("module.json", "extra", MARKER))


def describe_module(root, name):
    path = os.path.join(root, "modules", name)
    meta = read_module_json(path) or {}
    files = module_files(path)
    return {
        "name": name,
        "version": meta.get("version") or "unknown",
        "source": meta.get("source") or "unknown",
        "download_url": download_url(meta.get("source")),
        "compat": meta.get("compat") or "unknown",
        "dependencies": list(meta.get("dependencies") or []),
        "content_sha256": content_hash(files),
        "files": files,
    }


def describe_core(root):
    """コアの一覧。フォルダが無いものは含めない。"""
    bep = os.path.join(root, "BepInEx")
    out = []
    core = os.path.join(bep, "core")
    if os.path.isdir(core):
        out.append(("BepInEx", dll_version(os.path.join(core, "BepInEx.dll")), "https://github.com/BepInEx/BepInEx", core))
    for n in CORE_PLUGINS:
        d = os.path.join(bep, "plugins", n)
        if os.path.isdir(d):
            try:
                with open(os.path.join(d, "manifest.json"), encoding="utf-8-sig") as f:
                    man = json.load(f)
            except (OSError, ValueError):
                man = {}
            out.append((n, man.get("version_number") or "unknown", man.get("website_url") or None, d))
    entries = []
    for name, version, source, d in out:
        files = hash_files(d)
        entries.append({"name": name, "version": version, "source": source,
                        "content_sha256": content_hash(files), "files": files})
    return entries


def unmanaged(root):
    """BepInEx/plugins・patchers に手で置かれたもの。読み込まれるのに、どのハッシュにも入らない。"""
    out = []
    for sub, known in (("plugins", CORE_PLUGINS), ("patchers", ())):
        d = os.path.join(root, "BepInEx", sub)
        for e in sorted(os.listdir(d)) if os.path.isdir(d) else []:
            p = os.path.join(d, e)
            if e in known or e.startswith(".") or e in OS_JUNK or os.path.isfile(os.path.join(p, MARKER)):
                continue
            out.append(f"BepInEx/{sub}/{e}")
    return out


def snapshot(root):
    """いまのパックの状態をロックファイルの形で返す。戻り値: (ロック, 注意の一覧)"""
    names, problems = active_modules(root)
    core = describe_core(root)
    modules = [describe_module(root, n) for n in sorted(names)]
    return {
        "lock_version": LOCK_VERSION,
        "profile_hash": profile_hash([f"{m['name']}@{m['version']}" for m in modules]),
        "profile_hash_v2": profile_hash_v2(core, modules),
        "core": core,
        "modules": modules,
    }, problems


def main():
    ap = argparse.ArgumentParser(description="いま有効な構成をロックファイルに書き出す（管理者用）")
    ap.add_argument("-o", "--output", default=os.path.join(ROOT, LOCK_NAME), help=f"出力先（既定: パック直下の {LOCK_NAME}）")
    a = ap.parse_args()

    lock, problems = snapshot(ROOT)
    for p in problems:
        print("注意: " + p, flush=True)
    for p in unmanaged(ROOT):
        print(f"注意: {p} は手で置かれたものです。読み込まれますが、ロックにもハッシュにも入りません", flush=True)

    # 一部が欠けたままのロックを配ると、全員が「欠けた構成」で一致してしまうので作らない
    have = {c["name"] for c in lock["core"]}
    lacking = [c for c in ("BepInEx",) + CORE_PLUGINS if c not in have]
    if lacking:
        print("エラー: コアが足りないのでロックを作りません: " + ", ".join(lacking), file=sys.stderr)
        return 1
    active = {m["name"] for m in lock["modules"]}
    skipped = [n for n in profile_entries(os.path.join(ROOT, "profile.txt")) if n not in active]
    if skipped:
        print("エラー: profile.txt にあるのに有効にできないものがあるので、ロックを作りません: " + ", ".join(skipped), file=sys.stderr)
        return 1

    with open(a.output, "w", encoding="utf-8", newline="\n") as f:
        json.dump(lock, f, ensure_ascii=False, indent=2)
        f.write("\n")
    print(f"ロックファイルを書きました: {a.output}")
    for c in lock["core"]:
        print(f"  [コア] {c['name']}@{c['version']}")
    for m in lock["modules"]:
        print(f"  {m['name']}@{m['version']}  中身 {m['content_sha256'][:12]}  "
              + (m["download_url"] or "（入手元 URL なし。自動では再取得できません）"))
    print(f"Profile:    {lock['profile_hash'][:12]} (有効 {len(lock['modules'])} 個)")
    print(f"Profile v2: {lock['profile_hash_v2'][:12]} (コアと中身を含む)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
