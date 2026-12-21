#!/usr/bin/env python3
"""RWF Portable 管理者用: Thunderstore (ROUNDS) の mod を modules/ に取り込む。

使い方:
  python3 tools/add_mod.py https://thunderstore.io/c/rounds/p/<作者>/<名前>/
  python3 tools/add_mod.py <作者>/<名前> [--dry-run] [--no-deps] [--no-enable]

Python 3 の標準ライブラリだけで動く。フレンド側（play 時）には不要。
"""
import argparse
import datetime
import json
import os
import re
import shutil
import sys
import tempfile
import time
import urllib.request
import zipfile

API_URL = "https://thunderstore.io/c/rounds/api/v1/package/"
CACHE_TTL = 24 * 3600
USER_AGENT = "rwf-portable-add-mod/1.0"

# 土台（BepInEx/plugins のコア + BepInEx 本体）が提供するのでダウンロードしない依存
# 値は土台に入っている版（TS の版表記）。RWF と MMHook はコアの manifest.json から読む。
BASE_PROVIDED = {
    "BepInEx-BepInExPack_ROUNDS": ("5.4.1900", None, "BepInEx 5.4.19"),
    "olavim-RoundsWithFriends": (None, "RoundsWithFriends", "Bknibb 版"),
    "willis81808-MMHook": (None, "MMHook", "UnboundLib 4 同梱"),
}
# 互換性ゲート: 旧 UnboundLib（willis81808 版 2.x/3.x。olavim 版も同系統）に依存するものは要注意
LEGACY_UNBOUNDLIB = {"willis81808-UnboundLib", "olavim-UnboundLib"}

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def log(msg=""):
    print(msg, flush=True)


# ---------------------------------------------------------------- 版・依存の文字列

def parse_dep(s):
    """'作者-名前-版' → (作者-名前, 版)。名前にハイフンがあり得るので末尾から版、冒頭から作者を切る。"""
    rest, _, ver = s.rpartition("-")
    owner, _, name = rest.partition("-")
    if not rest or not owner or not name or not ver:
        raise ValueError(f"依存文字列を解釈できません: {s}")
    return f"{owner}-{name}", ver


def vkey(v):
    out = []
    for p in str(v).split("."):
        m = re.match(r"\d+", p)
        out.append(int(m.group()) if m else -1)
    return tuple(out)


def parse_target(arg):
    m = re.match(r"^https?://(?:www\.)?thunderstore\.io/c/rounds/p/([^/]+)/([^/]+)(?:/v/([^/]+))?/?(?:[?#].*)?$", arg.strip())
    if m:
        return f"{m.group(1)}-{m.group(2)}", m.group(3)
    m = re.match(r"^([^/\s]+)/([^/\s]+)$", arg.strip())
    if m:
        return f"{m.group(1)}-{m.group(2)}", None
    raise SystemExit(f"エラー: 解釈できない指定です: {arg}\n  例: https://thunderstore.io/c/rounds/p/Pykess/PlayerJumpPatch/  または  Pykess/PlayerJumpPatch")


# ---------------------------------------------------------------- メタデータ

def fetch(url, dest):
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=180) as r, open(dest, "wb") as f:
        shutil.copyfileobj(r, f)


def load_index(refresh=False):
    cache = os.path.join(ROOT, "tools", ".cache", "ts_rounds.json")
    os.makedirs(os.path.dirname(cache), exist_ok=True)
    fresh = os.path.exists(cache) and time.time() - os.path.getmtime(cache) < CACHE_TTL
    if refresh or not fresh:
        log("Thunderstore のパッケージ一覧を取得しています...")
        tmp = cache + ".part"
        fetch(API_URL, tmp)
        with open(tmp, encoding="utf-8") as f:
            json.load(f)  # 壊れていないことを確認
        os.replace(tmp, cache)
    with open(cache, encoding="utf-8") as f:
        data = json.load(f)
    return {p["full_name"]: p for p in data}


def find_version(pkg, ver):
    if ver is None:
        return pkg["versions"][0]  # 最新（API は新しい順）
    for v in pkg["versions"]:
        if v["version_number"] == ver:
            return v
    return None


def base_version(key):
    ver, core_dir, _ = BASE_PROVIDED[key]
    if core_dir:
        try:
            with open(os.path.join(ROOT, "BepInEx", "plugins", core_dir, "manifest.json"), encoding="utf-8-sig") as f:
                return json.load(f).get("version_number", "?")
        except (OSError, ValueError):
            return "?"
    return ver


# ---------------------------------------------------------------- 依存解決

class Resolved:
    def __init__(self):
        self.chosen = {}      # key -> TS version dict
        self.requests = {}    # key -> {requester: requested version}
        self.base_notes = {}  # (土台 key, 要求版) -> [要求元]
        self.legacy_reqs = {} # 旧 UnboundLib key -> {requester: ver}
        self.missing = []     # TS に見つからない依存


def resolve(index, root_key, root_ver, follow_deps=True):
    res = Resolved()
    pkg = index.get(root_key)
    if not pkg:
        raise SystemExit(f"エラー: Thunderstore (ROUNDS) に {root_key} が見つかりません")
    v = find_version(pkg, root_ver)
    if not v:
        raise SystemExit(f"エラー: {root_key} に版 {root_ver} がありません（最新は {pkg['versions'][0]['version_number']}）")
    res.chosen[root_key] = v
    queue = [root_key]
    while queue:
        key = queue.pop(0)
        for dep in res.chosen[key]["dependencies"]:
            dkey, dver = parse_dep(dep)
            if dkey in BASE_PROVIDED:
                have = base_version(dkey)
                if have != dver:
                    res.base_notes.setdefault((dkey, dver), set()).add(key)
                continue
            if dkey in LEGACY_UNBOUNDLIB:
                res.legacy_reqs.setdefault(dkey, {})[key] = dver
                continue
            res.requests.setdefault(dkey, {})[key] = dver
            if dkey == root_key:
                continue
            dpkg = index.get(dkey)
            if not dpkg:
                res.missing.append(f"{dep}（{key} の依存）")
                continue
            want = max(res.requests[dkey].values(), key=vkey)
            dv = find_version(dpkg, want) or dpkg["versions"][0]
            cur = res.chosen.get(dkey)
            if cur is None or vkey(dv["version_number"]) > vkey(cur["version_number"]):
                res.chosen[dkey] = dv
                queue.append(dkey)  # 版が変わったら依存をたどり直す
    # 依存として登場したが、より高い版の要求で置き換わった古い要求の依存は残らない（chosen のみ有効）
    return res


def compute_compat(res):
    """旧 UnboundLib への依存を推移的に判定する。"""
    memo = {}

    def legacy(key, stack=()):
        if key in memo:
            return memo[key]
        if key in stack:
            return False
        v = res.chosen.get(key)
        if v is None:
            return False
        result = False
        for dep in v["dependencies"]:
            dkey, _ = parse_dep(dep)
            if dkey in LEGACY_UNBOUNDLIB or (dkey in res.chosen and legacy(dkey, stack + (key,))):
                result = True
        memo[key] = result
        return result

    return {k: ("legacy-unboundlib" if legacy(k) else "ok") for k in res.chosen}


def direct_legacy(v):
    out = []
    for dep in v["dependencies"]:
        dkey, dver = parse_dep(dep)
        if dkey in LEGACY_UNBOUNDLIB:
            out.append(f"{dkey} {dver}")
    return out


# ---------------------------------------------------------------- zip の正規化

def safe_extract(zip_path, dest):
    with zipfile.ZipFile(zip_path) as z:
        for info in z.infolist():
            name = info.filename.replace("\\", "/")
            parts = [p for p in name.split("/") if p not in ("", ".")]
            if not parts or ".." in parts or re.match(r"^[A-Za-z]:", parts[0]) or name.startswith("/"):
                if parts:
                    raise SystemExit(f"エラー: zip に危険なパスがあります: {info.filename}")
                continue
            target = os.path.join(dest, *parts)
            if name.endswith("/"):
                os.makedirs(target, exist_ok=True)
                continue
            os.makedirs(os.path.dirname(target), exist_ok=True)
            with z.open(info) as src, open(target, "wb") as out:
                shutil.copyfileobj(src, out)


def merge_into(src, dst, rel_label, conflicts):
    """src（ファイルまたはフォルダ）を dst に重ねる。"""
    if os.path.isdir(src):
        os.makedirs(dst, exist_ok=True)
        for e in sorted(os.listdir(src)):
            merge_into(os.path.join(src, e), os.path.join(dst, e), f"{rel_label}/{e}", conflicts)
    else:
        if os.path.exists(dst):
            conflicts.append(rel_label)
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        shutil.copy2(src, dst)


def normalize(raw, out):
    """展開した zip (raw) を モジュール構造 (out) に整える。戻り値: (退避したパス, 衝突したパス, 構造メモ)"""
    extra, conflicts, layout = [], [], set()
    os.makedirs(out, exist_ok=True)

    def take_plugins(pdir, label):
        layout.add(label)
        for e in sorted(os.listdir(pdir)):
            p = os.path.join(pdir, e)
            if os.path.isdir(p):
                for c in sorted(os.listdir(p)):  # plugins/<X>/ の中身をモジュール直下へ
                    merge_into(os.path.join(p, c), os.path.join(out, c), f"{label}/{e}/{c}", conflicts)
            else:
                merge_into(p, os.path.join(out, e), f"{label}/{e}", conflicts)

    def to_extra(path, rel):
        merge_into(path, os.path.join(out, "extra", rel), rel, conflicts)
        extra.append(rel)

    for e in sorted(os.listdir(raw)):
        p = os.path.join(raw, e)
        low = e.lower()
        if not os.path.isdir(p):
            merge_into(p, os.path.join(out, e), e, conflicts)
            layout.add("root")
        elif low == "bepinex":
            for c in sorted(os.listdir(p)):
                cp, cl = os.path.join(p, c), c.lower()
                if cl == "plugins" and os.path.isdir(cp):
                    take_plugins(cp, f"{e}/{c}")
                elif cl in ("patchers", "config") and os.path.isdir(cp):
                    merge_into(cp, os.path.join(out, cl), f"{e}/{c}", conflicts)
                    layout.add(f"{e}/{c}")
                else:
                    to_extra(cp, f"{e}/{c}")
        elif low == "plugins":
            take_plugins(p, e)
        elif low in ("patchers", "config"):
            merge_into(p, os.path.join(out, low), e, conflicts)
            layout.add(e)
        else:
            to_extra(p, e)
    return extra, conflicts, sorted(layout)


# ---------------------------------------------------------------- modules/ と profile.txt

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


def append_profile(profile, lines, comment):
    if not lines:
        return
    text = ""
    if os.path.exists(profile):
        with open(profile, encoding="utf-8-sig") as f:
            text = f.read()
    nl = "\r\n" if "\r\n" in text else "\n"
    if text and not text.endswith(("\n", "\r")):
        text += nl
    text += nl.join([comment] + lines) + nl
    with open(profile, "w", encoding="utf-8", newline="") as f:
        f.write(text)


def install_module(key, v, pkg, compat, modules_dir, notes_extra):
    """ダウンロード→正規化→ modules/<key>/ に置く。戻り値: (状態, extra, conflicts, layout)"""
    dest = os.path.join(modules_dir, key)
    ver = v["version_number"]
    tmp = tempfile.mkdtemp(prefix="rwf_add_", dir=os.path.join(ROOT, "tools", ".cache"))
    try:
        zpath = os.path.join(tmp, "pkg.zip")
        log(f"  ダウンロード: {key} {ver}")
        fetch(v["download_url"], zpath)
        raw = os.path.join(tmp, "raw")
        os.makedirs(raw)
        safe_extract(zpath, raw)
        out = os.path.join(tmp, "module")
        extra, conflicts, layout = normalize(raw, out)
        notes = [f"zip 構造: {', '.join(layout) or '(空)'}"]
        if compat == "legacy-unboundlib":
            notes.append("旧 UnboundLib (2.x/3.x) 依存。土台の Bknibb 版 UnboundLib v4 では動作未検証のため既定で無効")
        else:
            notes.append("互換性ゲート通過（旧 UnboundLib 依存なし）。動作は実機で確認すること")
        if extra:
            notes.append("未知のフォルダを extra/ に退避（展開されない）: " + ", ".join(extra))
        if conflicts:
            notes.append("同名ファイルを上書き統合: " + ", ".join(conflicts))
        if pkg.get("is_deprecated"):
            notes.append("Thunderstore で非推奨 (deprecated) のパッケージ")
        notes += notes_extra
        meta = {
            "name": key,
            "version": ver,
            "source": f"{pkg['package_url'].rstrip('/')}/v/{ver}/",
            "dependencies": list(v["dependencies"]),
            "compat": compat,
            "notes": " / ".join(notes),
        }
        with open(os.path.join(out, "module.json"), "w", encoding="utf-8", newline="\n") as f:
            json.dump(meta, f, ensure_ascii=False, indent=2)
            f.write("\n")
        os.makedirs(modules_dir, exist_ok=True)
        old = None
        if os.path.exists(dest):
            old = dest + ".old_" + str(os.getpid())
            os.replace(dest, old)
        shutil.move(out, dest)
        if old:
            shutil.rmtree(old, ignore_errors=True)
        return "導入" if not old else "更新", extra, conflicts, layout
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


# ---------------------------------------------------------------- main

def main():
    ap = argparse.ArgumentParser(description="Thunderstore (ROUNDS) の mod を modules/ に取り込む（管理者用）")
    ap.add_argument("target", help="TS のパッケージ URL（/v/<版>/ 付きも可）または <作者>/<名前>")
    ap.add_argument("--dry-run", action="store_true", help="メタデータとゲート判定のレポートのみ（ダウンロードしない）")
    ap.add_argument("--no-deps", action="store_true", help="依存をダウンロードしない（本体のみ）")
    ap.add_argument("--no-enable", action="store_true", help="profile.txt に追記しない")
    ap.add_argument("--force", action="store_true", help="手動で置かれた（TS 由来でない）同名モジュールも上書きする")
    ap.add_argument("--refresh", action="store_true", help="24 時間キャッシュを無視して一覧を取り直す")
    a = ap.parse_args()

    key, ver = parse_target(a.target)
    if key in BASE_PROVIDED or key in LEGACY_UNBOUNDLIB:
        raise SystemExit(f"エラー: {key} は土台（コア）が提供するものなので modules/ には入れません")
    index = load_index(a.refresh)
    res = resolve(index, key, ver)
    compat = compute_compat(res)
    root_v = res.chosen[key]
    deps = [k for k in res.chosen if k != key]

    # ---- レポート
    log("")
    log(f"=== {key} {root_v['version_number']} ===")
    log(f"  {root_v.get('description', '')}")
    if index[key].get("is_deprecated"):
        log("  注意: Thunderstore で非推奨 (deprecated) になっています")
    log(f"  直接の依存 ({len(root_v['dependencies'])} 個): " + (", ".join(root_v["dependencies"]) or "なし"))
    log("")
    log(f"取得対象のモジュール: 本体 1 + 依存 {len(deps)} 個（土台提供・旧 UnboundLib を除く）")
    for k in [key] + sorted(deps, key=str.lower):
        v = res.chosen[k]
        dl = direct_legacy(v)
        mark = "OK    " if compat[k] == "ok" else "LEGACY"
        extra = f"  ← {', '.join(dl)} に直接依存" if dl else ("  ← 依存経由" if compat[k] != "ok" else "")
        log(f"  [{mark}] {k} {v['version_number']}{extra}")
    if res.missing:
        log("")
        log("Thunderstore に見つからない依存:")
        for m in res.missing:
            log(f"  - {m}")
    if res.base_notes:
        log("")
        log("土台が提供する依存（ダウンロードしない。版の違いに注意）:")
        for (bk, bv), who in sorted(res.base_notes.items()):
            have = base_version(bk)
            names = sorted(who, key=str.lower)
            shown = ", ".join(names[:4]) + (f" ほか {len(names) - 4} 個" if len(names) > 4 else "")
            log(f"  - {bk} {bv} を要求（土台は {have} / {BASE_PROVIDED[bk][2]}）: {shown}")

    gate = compat[key]
    log("")
    if gate == "legacy-unboundlib":
        reqs = sorted({f"{lk} {lv}" for lk, d in res.legacy_reqs.items() for lv in d.values()}, key=lambda s: vkey(s.split()[-1]))
        log("!" * 72)
        log("!! 互換性ゲート: legacy-unboundlib")
        mine = direct_legacy(root_v)
        if mine:
            log(f"!! {key} は {', '.join(mine)} に直接依存しています。")
        log(f"!! 依存経由を含めて要求されている旧 UnboundLib: {', '.join(reqs)}")
        log("!! この土台の UnboundLib は Bknibb 版フォーク v4 で、2.x/3.x 向け mod の動作は未検証です。")
        log("!! 読み込み失敗・ゲーム内エラー・マルチの同期ずれが起きる可能性があります。")
        log("!! ダウンロードまでは行いますが、profile.txt には追記しません（有効化しません）。")
        log("!" * 72)
    else:
        log("互換性ゲート: ok（旧 UnboundLib 2.x/3.x への依存なし）")

    if a.dry_run:
        log("")
        log("--dry-run のため、ダウンロードと profile.txt の変更は行いません。")
        return 0

    # ---- ダウンロード
    modules_dir = os.path.join(ROOT, "modules")
    targets = [key] if a.no_deps else deps + [key]
    results = []
    log("")
    for k in targets:
        v = res.chosen[k]
        dest = os.path.join(modules_dir, k)
        cur = read_module_json(dest) if os.path.isdir(dest) else None
        if os.path.isdir(dest):
            from_ts = cur is not None and str(cur.get("source", "")).startswith("http")
            if not from_ts and not a.force:
                log(f"  スキップ: modules/{k} は手動で置かれたもの（--force で上書き）")
                results.append((k, cur.get("version", "unknown") if cur else "unknown", compat[k], "手動のため保持"))
                continue
            if cur and cur.get("version") == v["version_number"]:
                results.append((k, v["version_number"], cur.get("compat", compat[k]), "導入済み"))
                continue
            if cur and k != key and vkey(cur.get("version", "0")) > vkey(v["version_number"]):
                results.append((k, cur["version"], cur.get("compat", compat[k]), "より新しい版を保持"))
                continue
        state, extra, conflicts, layout = install_module(k, v, index[k], compat[k], modules_dir, [])
        results.append((k, v["version_number"], compat[k], state))
        if extra:
            log(f"    注意: 未知のフォルダを modules/{k}/extra/ に退避しました（展開されません）: {', '.join(extra)}")
        if conflicts:
            log(f"    注意: 同名ファイルを上書き統合しました: {', '.join(conflicts)}")

    # ---- 有効化
    added = []
    enable_msg = ""
    if a.no_enable:
        enable_msg = "--no-enable のため profile.txt は変更していません"
    elif gate != "ok":
        enable_msg = "legacy-unboundlib のため profile.txt には追記していません（動作確認後に手で追記すれば有効になります）"
    else:
        profile = os.path.join(ROOT, "profile.txt")
        current = profile_entries(profile)
        for k in targets:
            if k not in current and os.path.isdir(os.path.join(modules_dir, k)):
                added.append(k)
        if a.no_deps:
            for k in deps:
                if not os.path.isdir(os.path.join(modules_dir, k)):
                    log(f"  注意: 依存 {k} は modules/ にありません（--no-deps）。別途導入してください")
                elif k not in current and k not in added:
                    log(f"  注意: 依存 {k} は modules/ にありますが profile.txt で無効です")
        append_profile(profile, added, f"# add_mod.py {datetime.date.today().isoformat()}: {key} {root_v['version_number']}")
        enable_msg = "profile.txt に追記: " + (", ".join(added) if added else "なし（すべて記載済み）")

    # ---- 要約
    log("")
    log("=== 要約 ===")
    w = max(len(r[0]) for r in results) if results else 10
    for k, ver_, comp, state in results:
        log(f"  {k.ljust(w)}  {ver_:<10} {comp:<18} {state}")
    log(f"  ゲート判定: {gate}")
    log(f"  {enable_msg}")
    if added:
        log("  追記した行:")
        for k in added:
            log(f"    {k}")
    log("  次の play で反映されます（手動なら bash tools/sync_modules.sh）。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
