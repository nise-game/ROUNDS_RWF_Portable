#!/usr/bin/env bash
# ROUNDS + RoundsWithFriends portable launcher for Linux / Steam Deck (Proton)
set -euo pipefail

APPID=1557740
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
GAME_FILES="$ROOT/game_files"
PRELOADER="$ROOT/BepInEx/core/BepInEx.Preloader.dll"
PROTON_LOG="$ROOT/BepInEx/proton_launch.log"
# 待ち時間（秒）。tests/test_launch.py が短くするために環境変数で変えられる
STEAM_TIMEOUT="${RWFP_STEAM_TIMEOUT:-120}"   # Steam の起動を待つ上限
STEAM_SETTLE="${RWFP_STEAM_SETTLE:-10}"      # Steam の画面が出てからログインが済むまでの余裕
LAUNCH_CHECK="${RWFP_LAUNCH_CHECK:-5}"       # 起動直後の失敗を見張る時間

die() { echo "エラー: $*" >&2; exit 1; }

# Linux パス -> Wine から見える Windows パス (Z:\...)
win_path() { printf 'Z:%s' "${1//\//\\}"; }

steam_roots() {
  local r
  for r in "$HOME/.steam/steam" "$HOME/.local/share/Steam" \
           "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam" \
           "$HOME/snap/steam/common/.local/share/Steam"; do
    [ -d "$r/steamapps" ] && echo "$r"
  done
}

# $1 = Steam 本体のフォルダ。ライブラリのフォルダを 1 行ずつ出す
steam_libs() {
  echo "$1"
  grep -oP '"path"\s+"\K[^"]+' "$1/steamapps/libraryfolders.vdf" 2>/dev/null || true
}

# ROUNDS を探して STEAM_ROOT / LIB / GAME を設定する
find_game() {
  local root lib
  while IFS= read -r root; do
    while IFS= read -r lib; do
      if [ -f "$lib/steamapps/common/ROUNDS/ROUNDS.exe" ]; then
        STEAM_ROOT="$root"; LIB="$lib"; GAME="$lib/steamapps/common/ROUNDS"; return 0
      fi
    done < <(steam_libs "$root")
  done < <(steam_roots)
  return 1
}

same_file() { [ -f "$1" ] && [ -f "$2" ] && cmp -s "$1" "$2"; }

# ゲームフォルダに 2 ファイルを置く。途中で失敗しても導入済みと誤認しないよう、winhttp.dll は最後に置く
install_files() {
  local f bak
  for f in doorstop_config.ini winhttp.dll; do
    if [ -f "$GAME/$f" ] && ! same_file "$GAME_FILES/$f" "$GAME/$f"; then
      bak="$GAME/$f.bak_$(date +%Y%m%d%H%M%S)"
      mv "$GAME/$f" "$bak"; echo "既存の $f を $bak に退避しました"
    fi
    cp "$GAME_FILES/$f" "$GAME/$f"
  done
}

# 導入済みなら 0、未導入なら 1。2 ファイルとも一致したときだけ導入済みとし、
# 片方だけ欠けていれば未導入（不足分を配置する）。このパック以外のファイルが
# あるときは、勝手に置き換えずに止まる（winhttp.dll が同一でも ini が違えば止まる）
check_installed() {
  local f all=1
  for f in winhttp.dll doorstop_config.ini; do
    if same_file "$GAME_FILES/$f" "$GAME/$f"; then continue; fi
    if [ -e "$GAME/$f" ]; then
      die "ゲームフォルダに、このパックのものと違う $f があります（ほかの mod ローダーや別の版のパックなど）。置き換えてよければ install.sh を実行してください（元のファイルは退避されます）: $GAME/$f"
    fi
    all=0
  done
  [ "$all" = 1 ]
}

# このパックの 2 ファイルを消し、install が退避した元のファイルがあれば一番新しいものを戻す
remove_files() {
  local f b bak
  for f in winhttp.dll doorstop_config.ini; do
    if same_file "$GAME_FILES/$f" "$GAME/$f"; then
      rm "$GAME/$f"; echo "$f を削除しました"
      bak=""
      for b in "$GAME/$f.bak_"*; do [ -f "$b" ] && bak="$b"; done
      if [ -n "$bak" ]; then mv "$bak" "$GAME/$f"; echo "退避していた元の $f を戻しました（${bak##*/}）"; fi
    elif [ -f "$GAME/$f" ]; then echo "$f はこのパッケージ以外のものなので残しました"; fi
    for b in "$GAME/$f.bak_"*; do
      if [ -f "$b" ]; then echo "注意: 退避ファイルが残っています。不要なら手で削除してください: $b"; fi
    done
  done
}

# 確認してから、このパックのフォルダごとゴミ箱へ移す。完全削除はしない
offer_trash() {
  local answer="" ok=0
  echo
  echo "このパックのフォルダもゴミ箱に入れますか？ 追加した mod と設定も一緒に入ります。"
  echo "  $ROOT"
  printf '入れる場合は y を入力してください [y/N]: '
  read -r answer || true
  echo
  case "$answer" in
    y|Y|yes|YES) ;;
    *) echo "フォルダは残しました。不要になったら、フォルダごとゴミ箱に入れてください。"; return 0;;
  esac
  cd /
  if command -v gio >/dev/null 2>&1; then gio trash "$ROOT" && ok=1
  elif command -v trash-put >/dev/null 2>&1; then trash-put "$ROOT" && ok=1; fi
  if [ "$ok" = 1 ] && [ ! -e "$ROOT" ]; then echo "フォルダをゴミ箱に入れました。"
  else echo "注意: ゴミ箱に移せませんでした。フォルダを手でゴミ箱に入れてください: $ROOT" >&2; fi
}

steam_cmd() {
  if command -v steam >/dev/null 2>&1; then echo steam
  elif command -v flatpak >/dev/null 2>&1 && flatpak info com.valvesoftware.Steam >/dev/null 2>&1; then echo "flatpak run com.valvesoftware.Steam"
  else return 1; fi
}

# --- Proton の選択 ---------------------------------------------------------

# Valve の VDF を「キー/キー/キー<TAB>値」の行に直す
vdf_flat() {
  awk '
    {
      line = $0
      while (1) {
        sub(/^[ \t\r]+/, "", line)
        if (line == "" || substr(line, 1, 2) == "//") break
        c = substr(line, 1, 1)
        if (c == "{") { stack[++depth] = key; has_key = 0; line = substr(line, 2); continue }
        if (c == "}") { if (depth > 0) depth--; has_key = 0; line = substr(line, 2); continue }
        if (c == "\"") {
          if (!match(line, /^"([^"\\]|\\.)*"/)) break
          tok = substr(line, 2, RLENGTH - 2); gsub(/\\\\/, "\\", tok)
        } else {
          match(line, /^[^ \t\r{}"]+/)
          tok = substr(line, 1, RLENGTH)
        }
        line = substr(line, RLENGTH + 1)
        if (!has_key) { key = tok; has_key = 1; continue }
        path = ""
        for (i = 1; i <= depth; i++) path = path stack[i] "/"
        print path key "\t" tok
        has_key = 0
      }
    }' "$1"
}

# config.vdf の CompatToolMapping で $1（AppID。0 は全体の既定）に割り当てられたツール名
mapped_tool() {
  [ -f "$STEAM_ROOT/config/config.vdf" ] || return 0
  vdf_flat "$STEAM_ROOT/config/config.vdf" | awk -F '\t' \
    -v want="installconfigstore/software/valve/steam/compattoolmapping/$1/name" \
    'tolower($1) == want { name = $2 } END { print name }'
}

# 追加の互換ツール（GE-Proton など）を「内部名<TAB>フォルダ」で出す
custom_protons() {
  local base vdf path value dir extra=()
  IFS=: read -r -a extra <<< "${STEAM_EXTRA_COMPAT_TOOLS_PATHS:-}"
  for base in "$STEAM_ROOT/compatibilitytools.d" "${extra[@]}" \
              /usr/local/share/steam/compatibilitytools.d /usr/share/steam/compatibilitytools.d; do
    [ -n "$base" ] || continue
    for vdf in "$base"/*/compatibilitytool.vdf "$base"/*.vdf; do
      [ -f "$vdf" ] || continue
      while IFS=$'\t' read -r path value; do
        case "$path" in compatibilitytools/compat_tools/*/install_path) ;; *) continue;; esac
        case "$value" in /*) dir="$value";; .) dir="${vdf%/*}";; *) dir="${vdf%/*}/$value";; esac
        path="${path%/install_path}"
        if [ -x "$dir/proton" ]; then printf '%s\t%s\n' "${path##*/}" "$dir"; fi
      done < <(vdf_flat "$vdf")
    done
  done
}

# Steam で入れた Proton を「メジャー<TAB>マイナー<TAB>フォルダ」で出す（Experimental と Hotfix は番号の代わりに名前）
official_protons() {
  local lib d
  while IFS= read -r lib; do
    for d in "$lib/steamapps/common/Proton"*; do
      [ -x "$d/proton" ] || continue
      if [[ "${d##*/}" =~ ^Proton\ ([0-9]+)\.([0-9]+) ]]; then
        printf '%s\t%s\t%s\n' "${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}" "$d"
      elif [ "${d##*/}" = "Proton - Experimental" ]; then printf 'experimental\t-\t%s\n' "$d"
      elif [ "${d##*/}" = "Proton Hotfix" ]; then printf 'hotfix\t-\t%s\n' "$d"
      fi
    done
  done < <(steam_libs "$STEAM_ROOT")
}

# Steam 内部のツール名（proton_9, proton_63, proton_experimental, GE-Proton9-20 など）-> フォルダ
tool_dir() {
  local name major minor dir id
  while IFS=$'\t' read -r name dir; do
    if [ "$name" = "$1" ]; then echo "$dir"; return 0; fi
  done < <(custom_protons)
  case "$1" in proton_*|proton-*) id="${1#proton?}";; *) return 1;; esac
  while IFS=$'\t' read -r major minor dir; do
    # 5.0 は proton_5、6.3 は proton_63 のように、.0 だけ省略される
    if [ "$id" = "$major" ] && [[ "$minor" = 0 || "$minor" = - ]] || [ "$id" = "$major$minor" ]; then
      echo "$dir"; return 0
    fi
  done < <(official_protons)
  return 1
}

# 番号付きの正式版で一番新しいもの -> Experimental -> Hotfix -> 追加の互換ツール
latest_proton() {
  local list dir
  list="$(official_protons)"
  dir="$(grep -P '^\d' <<< "$list" | sort -t $'\t' -k1,1n -k2,2n | tail -n 1 | cut -f 3 || true)"
  [ -n "$dir" ] || dir="$(grep '^experimental' <<< "$list" | head -n 1 | cut -f 3 || true)"
  [ -n "$dir" ] || dir="$(grep '^hotfix' <<< "$list" | head -n 1 | cut -f 3 || true)"
  [ -n "$dir" ] || dir="$(custom_protons | sort -V | tail -n 1 | cut -f 2)"
  [ -n "$dir" ] && echo "$dir"
}

# PROTON（フォルダ）と PROTON_WHY（選んだ理由）を設定する
resolve_proton() {
  local id label name
  for id in "$APPID" 0; do
    if [ "$id" = 0 ]; then label="Steam の既定"; else label="ROUNDS への割り当て"; fi
    name="$(mapped_tool "$id")"
    [ -n "$name" ] || continue
    if PROTON="$(tool_dir "$name")"; then PROTON_WHY="$label: $name"; return 0; fi
    echo "注意: ${label}「$name」の Proton が見つからないので、次の候補を探します" >&2
  done
  PROTON="$(latest_proton)" || return 1
  PROTON_WHY="Steam に指定がないので導入済みの最新"
}

# --- 起動 -------------------------------------------------------------------

# Proton を直接実行できるなら CMD を組み立てる。できないなら WHY_NOT に理由を入れて 1 を返す
build_direct_command() {
  local compat="$LIB/steamapps/compatdata/$APPID"
  case "$(readlink -f "$STEAM_ROOT")" in
    "$(readlink -f "$HOME")"/.var/app/*|"$(readlink -f "$HOME")"/snap/*)
      WHY_NOT="Flatpak / Snap 版の Steam では Proton を外から直接実行できません"; return 1;;
  esac
  if ! command -v python3 >/dev/null 2>&1; then WHY_NOT="Proton の実行に必要な python3 がありません"; return 1; fi
  if ! resolve_proton; then WHY_NOT="Proton が見つかりません"; return 1; fi
  if [ ! -d "$compat/pfx" ]; then
    WHY_NOT="ROUNDS の Proton 環境がまだ作られていません（Steam から一度起動すると作られます。次からは直接実行できます）"; return 1
  fi
  # SteamAppId が無いと、ゲームが Steam 経由で起動し直して mod なしになることがある
  CMD=(env
    "STEAM_COMPAT_CLIENT_INSTALL_PATH=$STEAM_ROOT"
    "STEAM_COMPAT_DATA_PATH=$compat"
    "STEAM_COMPAT_INSTALL_PATH=$GAME"
    "STEAM_COMPAT_APP_ID=$APPID"
    "SteamAppId=$APPID"
    "SteamGameId=$APPID"
    "WINEDLLOVERRIDES=winhttp=n,b"
    "$PROTON/proton" run "$GAME/ROUNDS.exe"
    --doorstop-enable true --doorstop-target "$(win_path "$PRELOADER")")
}

running() { pgrep -u "$(id -u)" -x "$1" >/dev/null 2>&1; }

# Steam が動いていなければ起動して待つ。起動できなければ WHY_NOT に理由を入れて 1 を返す
ensure_steam() {
  local steam i
  running steam && return 0
  if ! steam="$(steam_cmd)"; then WHY_NOT="Steam が起動しておらず、steam コマンドも見つかりません"; return 1; fi
  echo "Steam を起動して待っています（ログイン画面が出たらログインしてください）..."
  # shellcheck disable=SC2086
  nohup $steam -silent >/dev/null 2>&1 &
  for ((i = 0; i < STEAM_TIMEOUT; i++)); do
    # steamwebhelper は Steam の画面を出すプロセス。本体の更新が終わってから現れる
    if running steam && running steamwebhelper; then sleep "$STEAM_SETTLE"; return 0; fi
    sleep 1
  done
  if running steam; then echo "注意: Steam の準備が終わったか確認できませんでしたが、続けます" >&2; return 0; fi
  WHY_NOT="Steam が ${STEAM_TIMEOUT} 秒待っても起動しませんでした"; return 1
}

launch_direct() {
  local pid rc=0
  echo "mod 入り ROUNDS を起動します...（${PROTON##*/} / $PROTON_WHY）"
  cd "$GAME"
  nohup "${CMD[@]}" >"$PROTON_LOG" 2>&1 &
  pid=$!
  sleep "$LAUNCH_CHECK"
  if ! kill -0 "$pid" 2>/dev/null; then
    wait "$pid" || rc=$?
    tail -n 15 "$PROTON_LOG" >&2
    die "Proton がすぐに終了しました（終了コード $rc）。ログ: $PROTON_LOG"
  fi
}

fallback_notice() {
  echo "注意: $WHY_NOT" >&2
  echo "注意: 代わりに Steam 経由（-applaunch）で起動します。この方法では mod が読み込まれず、通常の ROUNDS になることがあります。" >&2
}

launch_fallback() {
  local steam
  fallback_notice
  steam="$(steam_cmd)" || die "steam コマンドが見つかりません"
  # shellcheck disable=SC2086
  nohup $steam "${APPLAUNCH[@]}" >/dev/null 2>&1 &
}

dry_run() {
  echo "[ドライラン] 起動も mod の同期もしません"
  if [ "$INSTALLED" = 0 ]; then echo "導入: まだ（実際の起動では、先に $GAME へ 2 ファイルを置きます）"; fi
  if build_direct_command; then
    echo "方式: Proton 直接実行"
    echo "Proton: $PROTON（$PROTON_WHY）"
    if running steam; then echo "Steam: 起動中"; else echo "Steam: 未起動（実際の起動では先に起動して待ちます）"; fi
    echo "作業フォルダ: $GAME"
    echo "コマンド:$(printf ' %q' "${CMD[@]}")"
  else
    echo "方式: Steam 経由（フォールバック）"
    fallback_notice
    echo "コマンド: $(steam_cmd || echo steam)$(printf ' %q' "${APPLAUNCH[@]}")"
  fi
}

case "${1:-}" in
  install)
    find_game || die "ROUNDS のインストール先が見つかりません"
    echo "ROUNDS のフォルダ: $GAME"
    install_files
    echo
    echo "導入しました。bash play.sh で mod 入り ROUNDS が起動します。"
    echo "(Steam から普通に起動した場合は今まで通り mod なしです。Steam 側の設定は要りません)"
    case "$ROOT" in *" "*) echo "注意: このフォルダのパスにスペースが含まれています。英数字だけのパスに移すことをおすすめします。";; esac
    ;;
  play)
    [ -f "$PRELOADER" ] || die "BepInEx が見つかりません: $PRELOADER"
    find_game || die "ROUNDS のインストール先が見つかりません"
    if check_installed; then INSTALLED=1; else INSTALLED=0; fi
    APPLAUNCH=(-applaunch "$APPID" --doorstop-enable true --doorstop-target "$(win_path "$PRELOADER")")
    case "${2:-}" in
      "") ;;
      --dry-run) dry_run; exit 0;;
      *) die "play で使えるオプションは --dry-run だけです: $2";;
    esac
    if running ROUNDS.exe; then die "ROUNDS がすでに起動しています。終了してからもう一度実行してください"; fi
    if [ "$INSTALLED" = 0 ]; then
      echo "初回の導入をします。ROUNDS のフォルダ: $GAME"
      install_files
    fi
    if [ -f "$ROOT/tools/sync_modules.sh" ]; then bash "$ROOT/tools/sync_modules.sh" "$ROOT" || die "追加 mod の同期に失敗しました"; fi
    if build_direct_command && ensure_steam; then launch_direct; else launch_fallback; fi
    ;;
  uninstall)
    find_game || die "ROUNDS のインストール先が見つかりません"
    if running ROUNDS.exe; then die "ROUNDS が起動しています。終了してからもう一度実行してください"; fi
    remove_files
    echo "ゲームフォルダの片付けが終わりました。"
    echo "(以前の版の案内で Steam の起動オプションに WINEDLLOVERRIDES=... を貼った場合は、それも消してください)"
    offer_trash
    ;;
  *)
    echo "使い方: bash $0 install|play [--dry-run]|uninstall"; exit 1;;
esac
