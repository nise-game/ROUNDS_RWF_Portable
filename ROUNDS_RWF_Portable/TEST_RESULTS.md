# TEST_RESULTS：ロックファイルのプロトタイプ

実施日: 2026-12-10 / 環境: Linux、Python 3.12.3、bash、PowerShell 7.7.1（検証用に一時フォルダへ展開した Linux 版）

`rwfp_next/` を `/tmp` に複製し、その複製の上で実行した。`rwfp2/` と納品側の `rwfp_next/` には、試験で入れた mod を残していない。
ログは実行結果をそのまま貼った（省いた箇所は各節に明記）。

## 結果のまとめ

| # | 試験 | 結果 |
|---|---|---|
| 1 | ロック生成と、直後の照合 | 成功 |
| 2 | モジュールを 1 つ削除して `ensure.py` で検出 | 成功 |
| 3 | 通信を切って `--fix` | **復旧は失敗（想定どおり）**。失敗理由と、取得する予定だった URL を表示し、終了コード 1 |
| 4 | 通信ありで `--fix` | 成功。Thunderstore から取り直し、sha256 が一致し、`profile_hash_v2` も元に戻った |
| 5 | DLL の改変・余分な mod の検出と `--fix` | 成功。改変は復旧。余分は表示だけ（仕様） |
| 6 | コアの DLL 改変 | 検出は成功。**自動では直せない**（仕様。コアは取り直せる zip の URL が無いため） |
| 7 | P0: `modules/` に無い依存の警告 | 成功。sh・ps1・`list_mods.py` の 3 つとも警告。修正前は sh と `list_mods.py` とも出なかった |
| 8 | 壊れた構成でのロック生成、URL を書き換えたロック | どちらも拒否（終了コード 1 と 2） |
| 9 | `tests/test_tools.py`（通信なし） | 9 件すべて成功 |
| 10 | Linux の Proton 直接実行（`tests/test_launch.py`。偽の Steam と Proton を使用） | 18 件すべて成功。**実ゲームでは未確認** |

## 確認できていないこと

- **Windows と PowerShell 5.1 では動かしていない。** `sync_modules.ps1` は Linux 上の PowerShell 7.7.1 で動かし、sh 版と展開結果・状態ファイルが同じになることだけを確かめた。フレンドの Windows が使うのは 5.1。
- **ゲームは起動していない。** 試験に使った mod が ROUNDS で動くかどうかは分からない。DuctTape は「patchers を持つ mod」の例として取り込んだだけで、RWFP での動作検証ではない。
- `install.*` と `play.*` は、この VM に Steam と ROUNDS が無いので本物に対しては実行していない。sh 版だけ、偽の環境で動かした（10 節）。
- Thunderstore から取り直せることを確かめたのは PlayerJumpPatch 0.0.2 の 1 つだけ。

## 1. ロック生成

準備として `add_mod.py` で `Pykess/PlayerJumpPatch` と `kieron_exe/DuctTape` を取り込み、`sync_modules.sh` を実行した（ログは省略）。

```console
$ python3 tools/lockfile.py
ロックファイルを書きました: /tmp/rwfp_work.etl8/sb/profile.lock.json
  [コア] BepInEx@5.4.19.0
  [コア] MMHook@1.0.0
  [コア] RoundsJPSettings@1.0.0
  [コア] RoundsWithFriends@3.0.10
  [コア] UnboundLib@4.2.7
  Pykess-PlayerJumpPatch@0.0.2  中身 740306ff3218  https://thunderstore.io/package/download/Pykess/PlayerJumpPatch/0.0.2/
  kieron_exe-DuctTape@1.1.1  中身 dec043df4638  https://thunderstore.io/package/download/kieron_exe/DuctTape/1.1.1/
Profile:    2a8f8946511a (有効 2 個)
Profile v2: 5a2d2ad2adc4 (コアと中身を含む)
[終了コード 0]

$ python3 tools/ensure.py
照合: /tmp/rwfp_work.etl8/sb/profile.lock.json（コア 5 / モジュール 2）
不足・不一致・余分はありません。

Profile v2: ロック 5a2d2ad2adc4 / 実物 5a2d2ad2adc4
[終了コード 0]

$ head -c 300 profile.lock.json; echo; python3 -c "import json;[print(m[\"name\"],m[\"source\"],m[\"download_url\"],len(m[\"files\"])) for m in json.load(open(\"profile.lock.json\"))[\"modules\"]]"
{
  "lock_version": 1,
  "profile_hash": "2a8f8946511ac596ea7f4ae097c7beaa0cb06f5160ac4fc304272be10b7eb95d",
  "profile_hash_v2": "5a2d2ad2adc46f586844b9b7b25c66b026f840facf1b1a0b7c920de586c90813",
  "core": [
    {
      "name": "BepInEx",
      "version": "5.4.19.0",
      "source": "https://githu
Pykess-PlayerJumpPatch https://thunderstore.io/c/rounds/p/Pykess/PlayerJumpPatch/v/0.0.2/ https://thunderstore.io/package/download/Pykess/PlayerJumpPatch/0.0.2/ 4
kieron_exe-DuctTape https://thunderstore.io/c/rounds/p/kieron_exe/DuctTape/v/1.1.1/ https://thunderstore.io/package/download/kieron_exe/DuctTape/1.1.1/ 13
[終了コード 0]
```

## 2. 1 つ削除して検出

```console
$ rm -r modules/Pykess-PlayerJumpPatch
[終了コード 0]

$ python3 tools/ensure.py
照合: /tmp/rwfp_work.etl8/sb/profile.lock.json（コア 5 / モジュール 2）
  [不足] Pykess-PlayerJumpPatch: modules/ に無い
  計: 不足 1 / 不一致 0 / 余分 0

直し方（今は何も変えていません。「取り直す」「追記」は --fix で実行）:
  Pykess-PlayerJumpPatch: https://thunderstore.io/package/download/Pykess/PlayerJumpPatch/0.0.2/ から取り直す

Profile v2: ロック 5a2d2ad2adc4 / 実物 96aef4d5a148
[終了コード 1]
```

## 3. 通信できない状態で復旧（失敗する場合）

`unshare -rn` で、このコマンドだけネットワークを切った。

```console
$ unshare -rn python3 tools/ensure.py --fix
照合: /tmp/rwfp_work.etl8/sb/profile.lock.json（コア 5 / モジュール 2）
  [不足] Pykess-PlayerJumpPatch: modules/ に無い
  計: 不足 1 / 不一致 0 / 余分 0

修復 (--fix):
  取得: https://thunderstore.io/package/download/Pykess/PlayerJumpPatch/0.0.2/
    失敗: Pykess-PlayerJumpPatch: 取得できませんでした（<urlopen error [Errno 101] Network is unreachable>）

修復後の照合:
  [不足] Pykess-PlayerJumpPatch: modules/ に無い
  計: 不足 1 / 不一致 0 / 余分 0

残っている違いと、その直し方:
  Pykess-PlayerJumpPatch: https://thunderstore.io/package/download/Pykess/PlayerJumpPatch/0.0.2/ から取り直す

Profile v2: ロック 5a2d2ad2adc4 / 実物 96aef4d5a148
[終了コード 1]

$ ls modules
README.txt
kieron_exe-DuctTape
[終了コード 0]
```

## 4. 通信できる状態で復旧

```console
$ python3 tools/ensure.py --fix
照合: /tmp/rwfp_work.etl8/sb/profile.lock.json（コア 5 / モジュール 2）
  [不足] Pykess-PlayerJumpPatch: modules/ に無い
  計: 不足 1 / 不一致 0 / 余分 0

修復 (--fix):
  取得: https://thunderstore.io/package/download/Pykess/PlayerJumpPatch/0.0.2/
    復旧: Pykess-PlayerJumpPatch@0.0.2（sha256 一致）

修復後の照合:
不足・不一致・余分はありません。

Profile v2: ロック 5a2d2ad2adc4 / 実物 5a2d2ad2adc4
[終了コード 0]

$ python3 tools/ensure.py
照合: /tmp/rwfp_work.etl8/sb/profile.lock.json（コア 5 / モジュール 2）
不足・不一致・余分はありません。

Profile v2: ロック 5a2d2ad2adc4 / 実物 5a2d2ad2adc4
[終了コード 0]

$ cat modules/Pykess-PlayerJumpPatch/module.json
{
  "name": "Pykess-PlayerJumpPatch",
  "version": "0.0.2",
  "source": "https://thunderstore.io/c/rounds/p/Pykess/PlayerJumpPatch/v/0.0.2/",
  "dependencies": [
    "BepInEx-BepInExPack_ROUNDS-5.4.1100"
  ],
  "compat": "ok",
  "notes": "tools/ensure.py がロックファイルから復旧"
}
[終了コード 0]
```

## 5. 改変と余分

```console
$ printf x >> modules/Pykess-PlayerJumpPatch/PlayerJumpPatch.dll; ls modules/Pykess-PlayerJumpPatch
PlayerJumpPatch.dll
README.md
icon.png
manifest.json
module.json
[終了コード 0]

$ mkdir modules/Test-Extra BepInEx/plugins/HandMade; echo a > modules/Test-Extra/a.dll; echo b > BepInEx/plugins/HandMade/b.dll; echo Test-Extra >> profile.txt
[終了コード 0]

$ python3 tools/ensure.py
照合: /tmp/rwfp_work.etl8/sb/profile.lock.json（コア 5 / モジュール 2）
  [不一致] Pykess-PlayerJumpPatch: 変更: PlayerJumpPatch.dll
  [余分] Test-Extra: ロックに無いのに有効
  [余分] BepInEx/plugins/HandMade: 手で置かれたもの
  計: 不足 0 / 不一致 1 / 余分 2

直し方（今は何も変えていません。「取り直す」「追記」は --fix で実行）:
  Pykess-PlayerJumpPatch: https://thunderstore.io/package/download/Pykess/PlayerJumpPatch/0.0.2/ から取り直す
  Test-Extra: 自動では消さない。不要なら profile.txt の行頭に # を付ける
  BepInEx/plugins/HandMade: 自動では消さない。不要なら手で移動する

Profile v2: ロック 5a2d2ad2adc4 / 実物 f47510a4ffb9
[終了コード 1]

$ python3 tools/list_mods.py
name                    version      compat             profile  source
kieron_exe-DuctTape     1.1.1        ok                 有効      https://thunderstore.io/c/rounds/p/kieron_exe/DuctTape/v/1.1.1/
Pykess-PlayerJumpPatch  0.0.2        ok                 有効      https://thunderstore.io/c/rounds/p/Pykess/PlayerJumpPatch/v/0.0.2/
Test-Extra              unknown      unknown            有効      (module.json なし)

現在の profile.txt のハッシュ: Profile: c48c57f64fad (有効 3 個)
最後に同期した構成のハッシュ:   2a8f8946511a  （次の play で同期されます）
[終了コード 0]

$ python3 tools/ensure.py --fix
照合: /tmp/rwfp_work.etl8/sb/profile.lock.json（コア 5 / モジュール 2）
  [不一致] Pykess-PlayerJumpPatch: 変更: PlayerJumpPatch.dll
  [余分] Test-Extra: ロックに無いのに有効
  [余分] BepInEx/plugins/HandMade: 手で置かれたもの
  計: 不足 0 / 不一致 1 / 余分 2

修復 (--fix):
  取得: https://thunderstore.io/package/download/Pykess/PlayerJumpPatch/0.0.2/
    元のフォルダは tools/.cache/ensure_backup/Pykess-PlayerJumpPatch.20261210132911278672 に残しました
    復旧: Pykess-PlayerJumpPatch@0.0.2（sha256 一致）
  対象外: Test-Extra: 自動では消さない。不要なら profile.txt の行頭に # を付ける
  対象外: BepInEx/plugins/HandMade: 自動では消さない。不要なら手で移動する

修復後の照合:
  [余分] Test-Extra: ロックに無いのに有効
  [余分] BepInEx/plugins/HandMade: 手で置かれたもの
  計: 不足 0 / 不一致 0 / 余分 2

残っている違いと、その直し方:
  Test-Extra: 自動では消さない。不要なら profile.txt の行頭に # を付ける
  BepInEx/plugins/HandMade: 自動では消さない。不要なら手で移動する

Profile v2: ロック 5a2d2ad2adc4 / 実物 ca960cec9257
[終了コード 1]

$ find tools/.cache/ensure_backup -maxdepth 1 -mindepth 1
tools/.cache/ensure_backup/Pykess-PlayerJumpPatch.20261210132911278672
[終了コード 0]
```

## 6. コアの改変

```console
$ cp BepInEx/plugins/UnboundLib/UnboundLib.dll /tmp/ub.bak; printf x >> BepInEx/plugins/UnboundLib/UnboundLib.dll
[終了コード 0]

$ python3 tools/ensure.py --fix
照合: /tmp/rwfp_work.etl8/sb/profile.lock.json（コア 5 / モジュール 2）
  [不一致] [コア] UnboundLib: 変更: UnboundLib.dll
  [余分] Test-Extra: ロックに無いのに有効
  [余分] BepInEx/plugins/HandMade: 手で置かれたもの
  計: 不足 0 / 不一致 1 / 余分 2

修復 (--fix):
  対象外: [コア] UnboundLib: 自動では直せない。パックを配り直してもらう
  対象外: Test-Extra: 自動では消さない。不要なら profile.txt の行頭に # を付ける
  対象外: BepInEx/plugins/HandMade: 自動では消さない。不要なら手で移動する

修復後の照合:
  [不一致] [コア] UnboundLib: 変更: UnboundLib.dll
  [余分] Test-Extra: ロックに無いのに有効
  [余分] BepInEx/plugins/HandMade: 手で置かれたもの
  計: 不足 0 / 不一致 1 / 余分 2

残っている違いと、その直し方:
  [コア] UnboundLib: 自動では直せない。パックを配り直してもらう
  Test-Extra: 自動では消さない。不要なら profile.txt の行頭に # を付ける
  BepInEx/plugins/HandMade: 自動では消さない。不要なら手で移動する

Profile v2: ロック 5a2d2ad2adc4 / 実物 bbec0cbe3c2a
[終了コード 1]

$ mv /tmp/ub.bak BepInEx/plugins/UnboundLib/UnboundLib.dll; rm -r BepInEx/plugins/HandMade modules/Test-Extra; sed -i /Test-Extra/d profile.txt
[終了コード 0]

$ python3 tools/ensure.py
照合: /tmp/rwfp_work.etl8/sb/profile.lock.json（コア 5 / モジュール 2）
不足・不一致・余分はありません。

Profile v2: ロック 5a2d2ad2adc4 / 実物 5a2d2ad2adc4
[終了コード 0]
```

## 7. P0：modules/ に無い依存の警告

`RS_Mind-VanillaMapObjects` を `--no-deps` で取り込み、依存の `olavim-MapsExtended` が無い状態を作った（取り込みのログと、比較用ファイルを保存する行は省略）。

```console
$ echo RS_Mind-VanillaMapObjects >> profile.txt
[終了コード 0]

$ bash tools/sync_modules.sh
注意: 「RS_Mind-VanillaMapObjects」は「olavim-MapsExtended-1.4.2」を必要としますが、modules/ にありません（パックを配った人に確認してください）
Profile: c8b6049f62c5 (有効 3 個)
  Pykess-PlayerJumpPatch@0.0.2
  RS_Mind-VanillaMapObjects@1.1.0
  kieron_exe-DuctTape@1.1.1
[終了コード 0]

$ /tmp/rwfp_work.etl8/pwsh/pwsh -NoProfile -File tools/sync_modules.ps1
注意: 「RS_Mind-VanillaMapObjects」は「olavim-MapsExtended-1.4.2」を必要としますが、modules/ にありません（パックを配った人に確認してください）
Profile: c8b6049f62c5 (有効 3 個)
  Pykess-PlayerJumpPatch@0.0.2
  RS_Mind-VanillaMapObjects@1.1.0
  kieron_exe-DuctTape@1.1.1
[終了コード 0]

$ find BepInEx/plugins BepInEx/patchers -type f ! -name .platform_state.txt -exec sha256sum {} + | sort | diff - /tmp/tree_sh.txt && echo 展開結果は同じ; diff <(grep -v synced_at BepInEx/plugins/.platform_state.txt) <(grep -v synced_at /tmp/state_sh.txt) && echo 状態ファイルは同じ
展開結果は同じ
状態ファイルは同じ
[終了コード 0]

$ python3 tools/list_mods.py
name                       version      compat             profile  source
kieron_exe-DuctTape        1.1.1        ok                 有効      https://thunderstore.io/c/rounds/p/kieron_exe/DuctTape/v/1.1.1/
Pykess-PlayerJumpPatch     0.0.2        ok                 有効      https://thunderstore.io/c/rounds/p/Pykess/PlayerJumpPatch/v/0.0.2/
RS_Mind-VanillaMapObjects  1.1.0        legacy-unboundlib  有効      https://thunderstore.io/c/rounds/p/RS_Mind/VanillaMapObjects/v/1.1.0/

現在の profile.txt のハッシュ: Profile: c8b6049f62c5 (有効 3 個)
最後に同期した構成のハッシュ:   c8b6049f62c5

注意: 「RS_Mind-VanillaMapObjects」は legacy-unboundlib（旧 UnboundLib 向け）です。動作未検証
注意: 「RS_Mind-VanillaMapObjects」は「olavim-MapsExtended-1.4.2」を必要としますが modules/ にありません
[終了コード 0]
```

修正前のツール（`rwfp2/tools/`）を同じ状態で動かすと、依存の警告は出ない。

```console
$ cp -r tools /tmp/oldtools_bk; cp "$HOME"/workspace/rwfp2/tools/*.sh "$HOME"/workspace/rwfp2/tools/list_mods.py tools/; bash tools/sync_modules.sh; python3 tools/list_mods.py | tail -4; rm -r tools; mv /tmp/oldtools_bk tools
Profile: c8b6049f62c5 (有効 3 個)
  Pykess-PlayerJumpPatch@0.0.2
  RS_Mind-VanillaMapObjects@1.1.0
  kieron_exe-DuctTape@1.1.1
現在の profile.txt のハッシュ: Profile: c8b6049f62c5 (有効 3 個)
最後に同期した構成のハッシュ:   c8b6049f62c5

注意: 「RS_Mind-VanillaMapObjects」は legacy-unboundlib（旧 UnboundLib 向け）です。動作未検証
[終了コード 0]
```

`profile.txt` を空にした後の片付けも sh 版と ps1 版の両方で実行した。どちらも 3 モジュールが消え、コア 4 つのファイルは元と同じだった。

## 8. 不正な構成とロック

```console
$ echo Nai-Mod >> profile.txt
[終了コード 0]

$ python3 tools/lockfile.py
注意: 「RS_Mind-VanillaMapObjects」は legacy-unboundlib（旧 UnboundLib 向け）です。動作未検証
注意: 「RS_Mind-VanillaMapObjects」は「olavim-MapsExtended-1.4.2」を必要としますが modules/ にありません
注意: 「Nai-Mod」は profile.txt にありますが modules/ にありません
エラー: profile.txt にあるのに有効にできないものがあるので、ロックを作りません: Nai-Mod
[終了コード 1]

$ sed -i /Nai-Mod/d profile.txt; sed "s#https://thunderstore.io/package#https://evil.example/package#" profile.lock.json > bad.json
[終了コード 0]

$ python3 tools/ensure.py --lock bad.json
エラー: Pykess-PlayerJumpPatch の download_url が Thunderstore のものではありません
[終了コード 2]

$ find . -name __pycache__
[終了コード 0]
```

## 9. 回帰テスト

```console
$ python3 tests/test_tools.py
.........
----------------------------------------------------------------------
Ran 9 tests in 0.090s

OK
```

上のほか、取得した中身の sha256 が違うときに置き換えないこと、`../` を含む zip を拒むこと、`profile_hash_v2` が固定の見本（シェルの `sha256sum` で別に計算した値）と一致することを確かめている。

## 途中で見つけて直したこと

- BepInEx に `bbepis-BepInExPack`・`BepInEx-BepInExPack` という別名で依存する mod がある（最新版で計 14 件の依存）。そのまま警告すると誤報になるため、例外に入れた。
- `lockfile.py` と `ensure.py` は他のツールを import するので、パックに `__pycache__` ができた。作らないようにした。

## 10. Linux の起動方式の変更（Proton 直接実行）

`scripts/rwf.sh` の `play` を、`steam -applaunch` から Proton の直接実行に変えた。方式の説明は PLATFORM.md の「Linux の起動方式」を参照。

**この VM には Steam・Proton・ROUNDS が無いため、実ゲームの起動は試していない。** 一時フォルダに偽の HOME・Steam・Proton・pgrep を作り、スクリプトの判断と、Proton に渡る環境変数・引数・作業フォルダを確かめた。

```console
$ python3 tests/test_launch.py
..................
----------------------------------------------------------------------
Ran 18 tests in 7.710s

OK

$ python3 tests/test_tools.py
.........
----------------------------------------------------------------------
Ran 9 tests in 0.092s

OK
```

awk は gawk と mawk の両方で成功した。

確かめたこと:

- Proton の選択: ROUNDS への割り当て → 既定 → 最新の順。割り当て先が未導入なら次の候補へ進む。10.0 を 9.0 より新しいと判定する。GE-Proton は内部名で探す。
- 起動: 別ライブラリ（空白入りのパス）での compatdata の解決。Steam が未起動なら先に起動して待つ。Proton がすぐ失敗したらログを表示する。ROUNDS が起動中なら同期も起動もしない。
- フォールバック: Proton なし、Proton 環境なし、Steam が起動しない、Flatpak 版の 4 通りで、理由を表示して `-applaunch` に切り替わる。
- `install` → `play` → `uninstall` を通しても、`config.vdf` と、起動オプションの入る `localconfig.vdf` は変わらない。

偽の環境でのドライラン（一時フォルダ名は `/tmp/T` に置き換えた）:

```console
$ bash play.sh --dry-run
[ドライラン] 起動も mod の同期もしません
方式: Proton 直接実行
Proton: /tmp/T/home/.local/share/Steam/steamapps/common/Proton 9.0 (Beta)（ROUNDS への割り当て: proton_9）
Steam: 起動中
作業フォルダ: /tmp/T/Game Library/steamapps/common/ROUNDS
コマンド: env STEAM_COMPAT_CLIENT_INSTALL_PATH=/tmp/T/home/.local/share/Steam STEAM_COMPAT_DATA_PATH=/tmp/T/Game\ Library/steamapps/compatdata/1557740 STEAM_COMPAT_INSTALL_PATH=/tmp/T/Game\ Library/steamapps/common/ROUNDS STEAM_COMPAT_APP_ID=1557740 SteamAppId=1557740 SteamGameId=1557740 WINEDLLOVERRIDES=winhttp=n\,b /tmp/T/home/.local/share/Steam/steamapps/common/Proton\ 9.0\ \(Beta\)/proton run /tmp/T/Game\ Library/steamapps/common/ROUNDS/ROUNDS.exe --doorstop-enable true --doorstop-target Z:\\tmp\\T\\pack\\BepInEx\\core\\BepInEx.Preloader.dll
```

### 実機で確かめること

1. `bash play.sh` で MOD ボタンが出て、`BepInEx/LogOutput.log` が更新されるか。Steam から起動すると mod なしのままか。
2. `--dry-run` に出る Proton が、Steam がふだん使うものと同じか。Steam 側に割り当ても既定も無いときは「導入済みの最新」を使うので、違う版になることがある。Proton 環境を共用しているため、その場合は ROUNDS に Proton を明示的に割り当てるのが安全。
3. Steamworks の初期化とオンライン対戦。Steam のオーバーレイ（Shift+Tab、フレンド招待）は、Steam 経由でない起動では出ない可能性がある。
4. Steam を終了した状態からの起動。Steam の準備は「画面のプロセスが出てから 10 秒」で判断しており、ログインの完了は見ていない。足りなければ `RWFP_STEAM_SETTLE=30 bash play.sh` のように延ばせる。
5. Steam Linux Runtime（Steam が Proton を動かすときに使うコンテナ）は使わず、ホスト上で直接実行する。ディストリビューションによってはライブラリ不足で起動しない可能性がある。そのときは `BepInEx/proton_launch.log` を見る。

## play での自動導入（2026-12-24）

`play` が、未導入のときだけ `install` と同じ 2 ファイルを置いてから起動するようにした。`tests/test_launch.py` に 5 件を追加し、WSL の Ubuntu で 23 件すべて成功（`tests/test_tools.py` の 9 件も成功）。

- 未導入: 導入してから起動する。2 回目は導入しない。
- 中身の違う `winhttp.dll` / `doorstop_config.ini` がある: 置き換えず、同期も起動もせずに止まる。`install` なら退避してから置き換える。
- `--dry-run` のときと、ROUNDS が起動中のとき: 導入しない。

Windows の `rwf.ps1` は、偽の Steam フォルダと偽の `steam.exe` を使って、導入・再起動・競合・置き換え・削除を手動で確認した。実機の ROUNDS では、Windows / Linux とも未確認。

## uninstall の改良（2026-12-24）

`uninstall` が、退避した元のファイルを戻し、確認のうえパックのフォルダをゴミ箱へ移すようにした。`tests/test_launch.py` に 7 件を追加し、WSL の Ubuntu で 30 件すべて成功（`tests/test_tools.py` の 9 件も成功）。ゴミ箱は偽の `gio` で代用している。

- 2 ファイルを消し、一番新しい退避ファイルを戻す。古い退避ファイルは残して知らせる。
- ほかの mod ローダーのファイルは消さず、退避ファイルにも触らない。
- `y` と答えたときだけフォルダをゴミ箱へ移す。移せないときはフォルダを残して案内する。
- ROUNDS が起動中なら何もしない。

Windows は、偽の Steam フォルダと `uninstall.bat` で、復元・「残す」・本物のゴミ箱への移動を手動で確認した。Linux の本物のゴミ箱（`gio trash`）は未確認。

## レビュー指摘の修正（2026-12-26）

導入判定が `winhttp.dll` の一致だけで決まっていたため、手動 BepInExPack のように
`winhttp.dll` が同一で `doorstop_config.ini` だけ違う環境では競合検知を素通りし、
`uninstall` で既存の `winhttp.dll` を消してしまう問題があった。2 ファイルとも
一致したときだけ導入済みとし、片方だけ欠けていれば不足分を配置するよう、
`rwf.sh` / `rwf.ps1` の両方を直した。あわせて Windows の `play` にも
ROUNDS 起動中チェックを追加した（Linux 版・uninstall と同じ挙動）。

`tests/test_launch.py` に 2 件を追加し、32 件すべて成功
（`tests/test_tools.py` の 9 件も成功）。Windows の `rwf.ps1` は静的確認のみで、
実機の ROUNDS では未確認。
