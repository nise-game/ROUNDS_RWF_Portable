#!/usr/bin/env bash
# RWF Portable: profile.txt に従って modules/ の mod を BepInEx へ展開する（play のたびに実行）
#   bash tools/sync_modules.sh [パックのフォルダ]
# 意味論は tools/sync_modules.ps1 と同じ。詳細は PLATFORM.md を参照。
set -euo pipefail
export LC_ALL=C

ROOT="${1:-$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)}"
MODULES="$ROOT/modules"
PROFILE="$ROOT/profile.txt"
PLUGINS="$ROOT/BepInEx/plugins"
PATCHERS="$ROOT/BepInEx/patchers"
CONFIG="$ROOT/BepInEx/config"
STATE="$PLUGINS/.platform_state.txt"
MARKER=".deployed_by_platform"

warn() { echo "注意: $*" >&2; }

[ -d "$PLUGINS" ] || { echo "エラー: BepInEx/plugins が見つかりません: $PLUGINS" >&2; exit 1; }
mkdir -p "$PATCHERS" "$CONFIG"

# モジュール名として安全か（空・ドット始まり・パス区切りを含むものは拒否）
valid_name() { case "$1" in ""|.*|*/*|*\\*|*:*) return 1;; esac; return 0; }

# module.json から文字列値を1つ取り出す（jq なしで動くよう正規表現で読む）
json_str() {
  [ -f "$1" ] || return 0
  tr -d '\r\n' < "$1" | grep -o "\"$2\"[[:space:]]*:[[:space:]]*\"[^\"]*\"" | head -n 1 \
    | sed 's/^.*:[[:space:]]*"\(.*\)"$/\1/' || true
}

# module.json の dependencies 配列の要素を1行ずつ出す
json_deps() {
  [ -f "$1" ] || return 0
  tr -d '\r\n' < "$1" | grep -o '"dependencies"[[:space:]]*:[[:space:]]*\[[^]]*\]' | head -n 1 \
    | grep -o '"[^"]*"' | sed '1d; s/"//g' || true
}

sha256_hex() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum | cut -c1-64
  elif command -v shasum >/dev/null 2>&1; then shasum -a 256 | cut -c1-64
  else openssl dgst -sha256 -r | cut -c1-64; fi
}

# src の中身を dst へコピー（除外名を指定可）
copy_contents() {
  local src="$1" dst="$2"; shift 2
  local e base x skip
  for e in "$src"/* "$src"/.[!.]* "$src"/..?*; do
    [ -e "$e" ] || continue
    base="${e##*/}"; skip=0
    for x in "$@"; do [ "$base" = "$x" ] && skip=1; done
    [ "$skip" = 1 ] || cp -R "$e" "$dst/"
  done
}

# --- profile.txt を読む ---------------------------------------------------
requested=()
declare -A seen=()
if [ -f "$PROFILE" ]; then
  while IFS= read -r line || [ -n "$line" ]; do
    line="${line#$'\xef\xbb\xbf'}"
    line="${line%%#*}"
    line="${line//$'\r'/}"
    line="${line#"${line%%[![:space:]]*}"}"
    line="${line%"${line##*[![:space:]]}"}"
    [ -n "$line" ] || continue
    [ -n "${seen[$line]:-}" ] && continue
    seen[$line]=1
    requested+=("$line")
  done < "$PROFILE"
fi

# --- 有効モジュールを展開 ------------------------------------------------
declare -A deployed=() deployed_patch=()
keys=()
names=()
for name in "${requested[@]}"; do
  if ! valid_name "$name"; then warn "profile.txt の「$name」はモジュール名として使えないので無視しました"; continue; fi
  src="$MODULES/$name"
  if [ ! -d "$src" ]; then warn "「$name」は modules/ にないので無視しました"; continue; fi
  dst="$PLUGINS/$name"
  if [ -e "$dst" ] && [ ! -f "$dst/$MARKER" ]; then
    warn "BepInEx/plugins/$name は手動で置かれたもの（コア等）と名前が重なるので「$name」は展開しませんでした"; continue
  fi
  if [ -d "$src/patchers" ] && [ -e "$PATCHERS/$name" ] && [ ! -f "$PATCHERS/$name/$MARKER" ]; then
    warn "BepInEx/patchers/$name は手動で置かれたものと名前が重なるので「$name」は展開しませんでした"; continue
  fi
  version="$(json_str "$src/module.json" version)"
  [ -n "$version" ] || version="unknown"

  rm -rf "$dst"; mkdir -p "$dst"
  copy_contents "$src" "$dst" patchers config extra
  printf 'name=%s\nversion=%s\n' "$name" "$version" > "$dst/$MARKER"
  deployed[$name]=1

  if [ -d "$src/patchers" ]; then
    rm -rf "${PATCHERS:?}/$name"; mkdir -p "$PATCHERS/$name"
    copy_contents "$src/patchers" "$PATCHERS/$name"
    printf 'name=%s\nversion=%s\n' "$name" "$version" > "$PATCHERS/$name/$MARKER"
    deployed_patch[$name]=1
  fi

  # config はまだ無いファイルだけ置く（ユーザーの設定を上書きしない・無効化しても消さない）
  if [ -d "$src/config" ]; then
    while IFS= read -r -d '' f; do
      rel="${f#"$src/config/"}"
      if [ ! -e "$CONFIG/$rel" ]; then mkdir -p "$(dirname "$CONFIG/$rel")"; cp "$f" "$CONFIG/$rel"; fi
    done < <(find "$src/config" -type f -print0)
  fi

  keys+=("$name@$version")
  names+=("$name")
done

# --- 依存チェック（警告のみ） -------------------------------------------
# modules/ に無くても警告しない依存（土台が提供するもの、その別名、旧 UnboundLib）。
# tools/sync_modules.ps1 と tools/list_mods.py にも同じ一覧がある。変えるときは 3 つとも直すこと。
not_in_modules_ok() {
  case "$1" in
    BepInEx-BepInExPack_ROUNDS|BepInEx-BepInExPack|bbepis-BepInExPack) return 0;;
    olavim-RoundsWithFriends|willis81808-MMHook|Bknibb-UnboundLib_Bknibb) return 0;;
    willis81808-UnboundLib|olavim-UnboundLib) return 0;;
  esac
  return 1
}
for name in "${names[@]}"; do
  while IFS= read -r dep; do
    [ -n "$dep" ] || continue
    depmod="${dep%-*}"
    if [ -d "$MODULES/$depmod" ]; then
      [ -n "${deployed[$depmod]:-}" ] || warn "「$name」は「$depmod」を必要としますが、profile.txt で有効になっていません"
    elif ! not_in_modules_ok "$depmod"; then
      warn "「$name」は「$dep」を必要としますが、modules/ にありません（パックを配った人に確認してください）"
    fi
  done < <(json_deps "$MODULES/$name/module.json")
done

# --- 今回有効でない展開済みフォルダ（目印付きのみ）を片付ける -------------
for d in "$PLUGINS"/*/; do
  d="${d%/}"; n="${d##*/}"
  [ -f "$d/$MARKER" ] || continue
  if [ -z "${deployed[$n]:-}" ]; then rm -rf "$d"; echo "無効化: $n"; fi
done
for d in "$PATCHERS"/*/; do
  d="${d%/}"; n="${d##*/}"
  [ -f "$d/$MARKER" ] || continue
  if [ -z "${deployed_patch[$n]:-}" ]; then rm -rf "$d"; fi
done

# --- プロファイルハッシュと状態ファイル ----------------------------------
sorted=()
if [ "${#keys[@]}" -gt 0 ]; then mapfile -t sorted < <(printf '%s\n' "${keys[@]}" | sort); fi
if [ "${#sorted[@]}" -gt 0 ]; then
  hash="$(printf '%s\n' "${sorted[@]}" | sha256_hex)"
else
  hash="$(printf '' | sha256_hex)"
fi

tmp="$STATE.tmp"
{
  echo "# RWF Portable の展開状態（tools/sync_modules が自動生成。編集しないでください）"
  echo "synced_at=$(date '+%Y-%m-%dT%H:%M:%S')"
  echo "profile_hash=$hash"
  echo "enabled_count=${#sorted[@]}"
  for k in "${sorted[@]}"; do echo "module=$k"; done
  for k in "${!deployed_patch[@]}"; do echo "patcher=$k"; done | sort
} > "$tmp"
mv -f "$tmp" "$STATE"

echo "Profile: ${hash:0:12} (有効 ${#sorted[@]} 個)"
for k in "${sorted[@]}"; do echo "  $k"; done
