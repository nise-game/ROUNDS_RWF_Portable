#!/usr/bin/env python3
"""RWF Portable 管理者用: ロックファイルと実物を比べ、不足・不一致・余分を表示する。

  python3 tools/ensure.py                 # 比べるだけ（何も変えない）。--fix で何をするかも表示
  python3 tools/ensure.py --fix           # 不足・不一致のモジュールを Thunderstore から取り直す
  python3 tools/ensure.py --lock 別名.json

終了コード: 0 = 一致 / 1 = 違いが残っている / 2 = ロックファイルが読めない・壊れている

--fix は、取得した中身の sha256 がロックと一致したときだけ置き換える。置き換える前のフォルダは
tools/.cache/ensure_backup/ に残す。余分なものは消さず、直し方を表示するだけ。
"""
import argparse
import datetime
import http.client
import json
import os
import re
import shutil
import sys
import tempfile

sys.dont_write_bytecode = True  # 配布するパックに __pycache__ を残さない
from add_mod import append_profile, fetch, normalize, safe_extract
from list_mods import ROOT, profile_entries, valid_name
from lockfile import (LOCK_NAME, LOCK_VERSION, content_hash, describe_module, module_files,
                      profile_hash_v2, snapshot, unmanaged)

URL_RE = re.compile(r"^https://thunderstore\.io/package/download/[^/?#]+/[^/?#]+/[^/?#]+/$")


class LockError(Exception):
    pass


def load_lock(path):
    """ロックを読み、形と内部の整合を確かめる。人から受け取るファイルなので中の名前と URL も疑う。"""
    try:
        with open(path, encoding="utf-8-sig") as f:
            lock = json.load(f)
    except (OSError, ValueError) as e:
        raise LockError(f"ロックファイルを読めません: {e}")
    try:
        if lock["lock_version"] != LOCK_VERSION:
            raise LockError(f"対応していない lock_version です: {lock['lock_version']}")
        for e in lock["core"] + lock["modules"]:
            if not valid_name(e["name"]):
                raise LockError(f"使えない名前があります: {e['name']}")
            if content_hash(e["files"]) != e["content_sha256"]:
                raise LockError(f"{e['name']} の files と content_sha256 が合いません（手で編集されたか壊れています）")
        for m in lock["modules"]:
            if m["download_url"] is not None and not URL_RE.match(m["download_url"]):
                raise LockError(f"{m['name']} の download_url が Thunderstore のものではありません")
        if profile_hash_v2(lock["core"], lock["modules"]) != lock["profile_hash_v2"]:
            raise LockError("profile_hash_v2 が中身と合いません（手で編集されたか壊れています）")
    except (KeyError, TypeError, AttributeError) as e:
        raise LockError(f"ロックファイルの形が正しくありません: {e!r}")
    return lock


def diff_entry(want, have):
    """同じ名前の 2 つを比べて違いを文字列で返す。同じなら空。"""
    out = []
    if want["version"] != have["version"]:
        out.append(f"版が違う（ロック {want['version']} / 実物 {have['version']}）")
    w, h = want["files"], have["files"]
    for label, paths in (("欠け", [p for p in w if p not in h]),
                         ("変更", [p for p in w if p in h and w[p] != h[p]]),
                         ("余分なファイル", [p for p in h if p not in w])):
        if paths:
            out.append(f"{label}: " + ", ".join(paths[:3]) + (f" ほか {len(paths) - 3} 個" if len(paths) > 3 else ""))
    return "、".join(out)


def compare(lock, root):
    """戻り値: [(種別, 対象, 説明, 直し方, ロックの項目)]。直し方は fetch / enable / None（自動では直せない）。"""
    now, _ = snapshot(root)
    rows = []
    have = {c["name"]: c for c in now["core"]}
    for c in lock["core"]:
        if c["name"] not in have:
            rows.append(("不足", f"[コア] {c['name']}", "フォルダが無い", None, c))
        elif diff_entry(c, have[c["name"]]):
            rows.append(("不一致", f"[コア] {c['name']}", diff_entry(c, have[c["name"]]), None, c))

    active = {m["name"]: m for m in now["modules"]}
    enabled = profile_entries(os.path.join(root, "profile.txt"))
    for m in lock["modules"]:
        n = m["name"]
        if not os.path.isdir(os.path.join(root, "modules", n)):
            rows.append(("不足", n, "modules/ に無い", "fetch", m))
        else:
            d = diff_entry(m, active.get(n) or describe_module(root, n))
            if d:
                rows.append(("不一致", n, d, "fetch", m))
        if n not in enabled:
            rows.append(("不足", n, "profile.txt で有効になっていない", "enable", m))

    locked = {m["name"] for m in lock["modules"]}
    for n in active:
        if n not in locked:
            rows.append(("余分", n, "ロックに無いのに有効", None, None))
    for p in unmanaged(root):
        rows.append(("余分", p, "手で置かれたもの", None, None))
    return rows, now


def plan_text(row):
    kind, target, _, action, entry = row
    if action == "enable":
        return f"{target}: profile.txt に追記して有効にする"
    if action == "fetch":
        if entry["download_url"]:
            return f"{target}: {entry['download_url']} から取り直す"
        return f"{target}: 入手元 URL が無いので自動では直せない。配った人から modules/{target}/ をもらう"
    if target.startswith("[コア]"):
        return f"{target}: 自動では直せない。パックを配り直してもらう"
    if target.startswith("BepInEx/"):
        return f"{target}: 自動では消さない。不要なら手で移動する"
    return f"{target}: 自動では消さない。不要なら profile.txt の行頭に # を付ける"


def print_rows(rows):
    if not rows:
        print("不足・不一致・余分はありません。")
        return
    for kind, target, detail, _, _ in rows:
        print(f"  [{kind}] {target}: {detail}")
    count = {k: sum(r[0] == k for r in rows) for k in ("不足", "不一致", "余分")}
    print("  計: " + " / ".join(f"{k} {v}" for k, v in count.items()))


def refetch(entry, root):
    """1 モジュールを取り直す。失敗したら理由を返し、元の状態は変えない。成功なら None。"""
    name = entry["name"]
    cache = os.path.join(root, "tools", ".cache")
    os.makedirs(cache, exist_ok=True)
    tmp = tempfile.mkdtemp(prefix="rwf_ensure_", dir=cache)
    try:
        zpath, raw, out = (os.path.join(tmp, x) for x in ("pkg.zip", "raw", "module"))
        try:
            fetch(entry["download_url"], zpath)
        except (OSError, http.client.HTTPException) as e:
            return f"取得できませんでした（{e}）"
        os.makedirs(raw)
        try:
            safe_extract(zpath, raw)
            normalize(raw, out)
        except (Exception, SystemExit) as e:  # 外から来た zip なので何が起きても元の状態を守る
            return f"zip を展開できませんでした（{e}）"
        files = module_files(out)
        if files != entry["files"]:
            return ("取得した中身がロックの sha256 と一致しないので、置き換えませんでした（"
                    + diff_entry(entry, {"version": entry["version"], "files": files}) + "）")
        meta = {k: entry[k] for k in ("name", "version", "source", "dependencies", "compat")}
        meta["notes"] = "tools/ensure.py がロックファイルから復旧"
        with open(os.path.join(out, "module.json"), "w", encoding="utf-8", newline="\n") as f:
            json.dump(meta, f, ensure_ascii=False, indent=2)
            f.write("\n")

        dest = os.path.join(root, "modules", name)
        os.makedirs(os.path.dirname(dest), exist_ok=True)
        backup = None
        try:
            if os.path.exists(dest):
                stamp = datetime.datetime.now().strftime("%Y%m%d%H%M%S%f")
                backup = os.path.join(cache, "ensure_backup", f"{name}.{stamp}")
                os.makedirs(os.path.dirname(backup), exist_ok=True)
                os.replace(dest, backup)
            os.replace(out, dest)
        except OSError as e:
            if backup and os.path.exists(backup) and not os.path.exists(dest):
                os.replace(backup, dest)
            return f"置き換えられませんでした（{e}）"
        if backup:
            print(f"    元のフォルダは {os.path.relpath(backup, root)} に残しました")
        return None
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def fix(rows, root):
    for row in rows:
        _, target, _, action, entry = row
        if action == "fetch" and entry["download_url"]:
            print(f"  取得: {entry['download_url']}")
            err = refetch(entry, root)
            print(f"    失敗: {target}: {err}" if err else f"    復旧: {target}@{entry['version']}（sha256 一致）")
        elif action != "enable":
            print(f"  対象外: {plan_text(row)}")
    enable = [r[1] for r in rows if r[3] == "enable"]
    if enable:
        append_profile(os.path.join(root, "profile.txt"), enable,
                       f"# ensure.py {datetime.date.today().isoformat()}: ロックファイルに合わせて有効化")
        print("  profile.txt に追記: " + ", ".join(enable))


def main():
    ap = argparse.ArgumentParser(description="ロックファイルと実物を比べる（管理者用）")
    ap.add_argument("--lock", default=os.path.join(ROOT, LOCK_NAME), help=f"ロックファイル（既定: パック直下の {LOCK_NAME}）")
    ap.add_argument("--fix", action="store_true", help="不足・不一致のモジュールを Thunderstore から取り直す")
    a = ap.parse_args()
    try:
        lock = load_lock(a.lock)
    except LockError as e:
        print(f"エラー: {e}", file=sys.stderr)
        return 2

    rows, now = compare(lock, ROOT)
    print(f"照合: {a.lock}（コア {len(lock['core'])} / モジュール {len(lock['modules'])}）")
    print_rows(rows)
    if rows and a.fix:
        print("\n修復 (--fix):")
        fix(rows, ROOT)
        rows, now = compare(lock, ROOT)
        print("\n修復後の照合:")
        print_rows(rows)
    if rows:
        print("\n" + ("残っている違いと、その直し方:" if a.fix else "直し方（今は何も変えていません。「取り直す」「追記」は --fix で実行）:"))
        for r in rows:
            print("  " + plan_text(r))
    print(f"\nProfile v2: ロック {lock['profile_hash_v2'][:12]} / 実物 {now['profile_hash_v2'][:12]}")
    return 1 if rows else 0


if __name__ == "__main__":
    sys.exit(main())
