#!/usr/bin/env python3
"""RWF Portable 管理者用: modules/ の一覧と、現在のプロファイルハッシュを表示する。

  python3 tools/list_mods.py

ハッシュの計算は tools/sync_modules.sh / .ps1 と同じ（有効モジュールの name@version を
序数順に並べ、各行末に LF を付けて連結した UTF-8 文字列の SHA-256）。
"""
import hashlib
import json
import os
import sys

sys.dont_write_bytecode = True  # 配布するパックに __pycache__ を残さない
from add_mod import BASE_PROVIDED, LEGACY_UNBOUNDLIB

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MARKER = ".deployed_by_platform"

# modules/ に無くても警告しない依存。土台が提供するもの、その別名、旧 UnboundLib（compat 側で扱う）。
# tools/sync_modules.sh / .ps1 にも同じ一覧がある。変えるときは 3 つとも直すこと。
NOT_IN_MODULES_OK = set(BASE_PROVIDED) | LEGACY_UNBOUNDLIB | {
    "Bknibb-UnboundLib_Bknibb", "BepInEx-BepInExPack", "bbepis-BepInExPack"}


def read_module_json(path):
    try:
        with open(os.path.join(path, "module.json"), encoding="utf-8-sig") as f:
            return json.load(f)
    except (OSError, ValueError):
        return None


def profile_entries(profile):
    names = []
    if os.path.exists(profile):
        with open(profile, encoding="utf-8-sig") as f:
            for line in f:
                n = line.replace("\ufeff", "").split("#", 1)[0].strip()
                if n and n not in names:
                    names.append(n)
    return names


def valid_name(n):
    return bool(n) and not n.startswith(".") and not any(c in n for c in "/\\:")


def profile_hash(keys):
    text = "".join(k + "\n" for k in sorted(keys))
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def module_names(root):
    modules = os.path.join(root, "modules")
    return [d for d in (os.listdir(modules) if os.path.isdir(modules) else [])
            if os.path.isdir(os.path.join(modules, d)) and not d.startswith(".")]


def module_version(path):
    return (read_module_json(path) or {}).get("version") or "unknown"


def active_modules(root):
    """sync と同じ規則で「実際に展開される」モジュール名と、注意の一覧を返す。"""
    modules = os.path.join(root, "modules")
    plugins = os.path.join(root, "BepInEx", "plugins")
    enabled = profile_entries(os.path.join(root, "profile.txt"))
    mods = module_names(root)
    names, problems = [], []
    for n in enabled:
        if not valid_name(n):
            problems.append(f"「{n}」はモジュール名として使えません")
            continue
        if n not in mods:
            problems.append(f"「{n}」は profile.txt にありますが modules/ にありません")
            continue
        dst = os.path.join(plugins, n)
        if os.path.exists(dst) and not os.path.isfile(os.path.join(dst, MARKER)):
            problems.append(f"「{n}」は BepInEx/plugins の手動フォルダと名前が重なるため展開されません")
            continue
        names.append(n)
        meta = read_module_json(os.path.join(modules, n)) or {}
        if meta.get("compat") == "legacy-unboundlib":
            problems.append(f"「{n}」は legacy-unboundlib（旧 UnboundLib 向け）です。動作未検証")
        for dep in meta.get("dependencies", []):
            dm = dep.rpartition("-")[0]
            if dm in mods:
                if dm not in enabled:
                    problems.append(f"「{n}」は「{dm}」を必要としますが profile.txt で無効です")
            elif dm not in NOT_IN_MODULES_OK:
                problems.append(f"「{n}」は「{dep}」を必要としますが modules/ にありません")
    return names, problems


def main():
    modules = os.path.join(ROOT, "modules")
    plugins = os.path.join(ROOT, "BepInEx", "plugins")
    enabled = profile_entries(os.path.join(ROOT, "profile.txt"))

    mods = sorted(module_names(ROOT), key=str.lower)
    rows = []
    for d in mods:
        meta = read_module_json(os.path.join(modules, d)) or {}
        rows.append((d, meta.get("version") or "unknown", meta.get("compat", "unknown") if meta else "unknown",
                     "有効" if d in enabled else "-", meta.get("source", "(module.json なし)")))

    if rows:
        w = max(len(r[0]) for r in rows)
        print(f"{'name'.ljust(w)}  {'version':<12} {'compat':<18} {'profile':<6}  source")
        for name, ver, comp, on, src in rows:
            print(f"{name.ljust(w)}  {ver:<12} {comp:<18} {on:<6}  {src}")
    else:
        print("modules/ にモジュールはありません。")

    names, problems = active_modules(ROOT)
    keys = [f"{n}@{module_version(os.path.join(modules, n))}" for n in names]

    h = profile_hash(keys)
    print()
    print(f"現在の profile.txt のハッシュ: Profile: {h[:12]} (有効 {len(keys)} 個)")
    state = os.path.join(plugins, ".platform_state.txt")
    if os.path.exists(state):
        last = ""
        with open(state, encoding="utf-8-sig") as f:
            for line in f:
                if line.startswith("profile_hash="):
                    last = line.strip().split("=", 1)[1]
        print(f"最後に同期した構成のハッシュ:   {last[:12] or '?'}" + ("" if last == h else "  （次の play で同期されます）"))
    else:
        print("まだ一度も同期されていません（play 時に同期されます）。")
    if problems:
        print()
        for p in problems:
            print("注意: " + p)
    return 0


if __name__ == "__main__":
    sys.exit(main())
