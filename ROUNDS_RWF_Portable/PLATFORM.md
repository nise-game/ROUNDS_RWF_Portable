# RWF Portable プラットフォーム（追加 mod の出し入れ）

RWF Portable に、追加 mod を「保管庫（modules/）に置いておき、profile.txt で選んだものだけを起動前に有効化する」仕組みを足したものです。
install / play / uninstall の使い方は README_ja.txt を参照してください。ゲームフォルダに置くのは今まで通り 2 ファイル（winhttp.dll / doorstop_config.ini）だけです。Linux の起動方式は 2026-12-10 に変わりました（[Linux の起動方式](#linux-の起動方式)）。

## 構成

```
RWF Portable/
├─ play.bat / play.sh ……… 起動（未導入なら導入も行う）。起動前に tools/sync_modules.* を自動で実行
├─ profile.txt …………… 有効にする追加 mod の一覧（1 行 1 モジュール名）
├─ modules/ ………………… 追加 mod の保管庫（ここに置いただけでは無効）
│   └─ <作者>-<名前>/
│       ├─ *.dll, manifest.json など（プラグイン一式）
│       ├─ patchers/ ………（あれば）BepInEx/patchers/<名前>/ へ展開
│       ├─ config/ …………（あれば）BepInEx/config/ へ展開（既存ファイルは上書きしない）
│       ├─ extra/ ………… zip の中の正体不明なフォルダの退避先（展開されない）
│       └─ module.json …… 版・出典・依存・互換性判定
├─ tools/
│   ├─ sync_modules.sh / sync_modules.ps1 …… 同期（play 時に実行。bash / PowerShell のみ）
│   ├─ add_mod.py …… 管理者用: Thunderstore の URL から mod を取り込む（Python 3）
│   ├─ list_mods.py …… 管理者用: 一覧とハッシュの表示（Python 3）
│   ├─ lockfile.py …… 管理者用: 構成をロックファイルに書き出す（Python 3）
│   └─ ensure.py …… 管理者用: ロックファイルと実物を比べて直す（Python 3）
└─ BepInEx/
    ├─ plugins/
    │   ├─ RoundsWithFriends / UnboundLib / MMHook / RoundsJPSettings ← 土台（コア）。常に有効・同期は触らない
    │   ├─ <作者>-<名前>/ ← profile で有効な mod（目印 .deployed_by_platform 付き）
    │   └─ .platform_state.txt ← 最後に同期した構成とハッシュ
    ├─ patchers/ , config/
    └─ core/ ← BepInEx 本体
```

関係をひとことで言うと、**土台（コア 4 つ）＋ profile.txt で選んだ modules/ の mod ＝ 実際に読み込まれる構成** です。

## フレンド向け: mod の出し入れ

1. `profile.txt` をメモ帳などで開く。
2. 有効にしたい mod のフォルダ名（`modules/` の中の名前。例 `Pykess-PlayerJumpPatch`）を 1 行に 1 つ書く。
   無効にしたいときは行頭に `#` を付けるか、行を消す。
3. 保存して、いつも通り `play.bat`（Linux / Steam Deck は `play.sh`）で起動する。

起動前に次のような表示が出ます。

```
Profile: 566cef710c3d (有効 1 個)
  Pykess-PlayerJumpPatch@0.0.2
```

- 名前は大文字小文字まで正確に書いてください（Linux では区別されます）。
- `modules/` に無い名前や、コアと同じ名前を書いた場合は「注意:」と表示されて無視されます。
- 有効にした mod が別の mod を必要としているのに、その mod が無効のとき、または `modules/` に無いときも「注意:」が出ます。

## Linux の起動方式

Windows と同じく、**`play.sh` から起動したときだけ mod 入り、Steam から起動したら通常のまま** です。Steam の起動オプションは使わず、書き換えもしません。

`play.sh` は Proton を直接実行します。`WINEDLLOVERRIDES="winhttp=n,b"` と `--doorstop-enable true --doorstop-target <BepInEx.Preloader.dll>` は、この起動にだけ付きます。

1. ROUNDS のあるライブラリを探す。Proton 環境は同じライブラリの `steamapps/compatdata/1557740` を使う（Steam から起動したときと共用）。
2. 使う Proton を決める。上から順に、見つかったものを使う。
   1. Steam の `config/config.vdf` の `CompatToolMapping` で ROUNDS に割り当てられたもの
   2. 同じ場所の全体の既定（ID `0`）
   3. 導入済みの最新（番号付きの正式版 → Experimental → Hotfix → GE-Proton などの追加ツール）
3. mod を同期する（`tools/sync_modules.sh`）。
4. Steam が動いていなければ起動して待つ（最大 120 秒。画面が出てからさらに 10 秒）。
5. `proton run ROUNDS.exe …` を実行する。Proton の出力は `BepInEx/proton_launch.log` に残る。

次のときは直接実行できないので、理由を表示して従来の `steam -applaunch` で起動します。**この場合は mod なしで起動することがあります。**

- Proton か python3 が見つからない
- ROUNDS の Proton 環境がまだ無い（Steam から一度起動すると作られる）
- Steam が Flatpak / Snap 版
- Steam を起動できない

`bash play.sh --dry-run` は、選んだ Proton と実行するコマンドを表示するだけで、起動も導入も同期もしません。

## 全員が同じ構成か確かめる（プロファイルハッシュ）

マルチでは全員が同じ mod・同じ版を入れている必要があります。起動時の `Profile: xxxxxxxxxxxx` の 12 文字を見せ合い、**全員同じなら同じ構成**です。

- ハッシュは「実際に有効になったモジュールの `名前@版`」から作ります。profile.txt の並び順やコメントは関係しません。
- 計算方法: 有効モジュールの `名前@版`（module.json が無いものは版 `unknown`）を序数順（バイト順）に並べ、各行の末尾に改行（LF）を付けて連結した UTF-8 文字列の SHA-256。有効 0 個なら空文字列の SHA-256（`e3b0c44298fc`）。
- bash 版・PowerShell 版・list_mods.py は同じ計算をするので、Windows と Steam Deck の間でも比べられます。
- コア 4 つと BepInEx 本体、ファイルの中身はハッシュに含まれません。これらも含む `profile_hash_v2` は次の節を参照してください。

## ロックファイル（プロトタイプ・管理者用）

`profile.lock.json` は、いまの構成を「どこから取った、どの版の、どの中身か」まで記録したファイルです。Python 3 が必要で、play のときには使いません。

```
python3 tools/lockfile.py      # いまの構成を profile.lock.json に書く
python3 tools/ensure.py        # ロックと実物を比べる（何も変えない）
python3 tools/ensure.py --fix  # 不足・不一致のモジュールを Thunderstore から取り直す
```

- `ensure.py` の終了コードは、0 が一致、1 が違いあり、2 がロックファイルの異常です。
- `--fix` は、取り直した中身の sha256 がロックと一致したときだけ置き換えます。元のフォルダは `tools/.cache/ensure_backup/` に残ります。
- 余分なものは表示するだけで消しません。コアと、入手元 URL の無いモジュールは自動では直せません。
- `modules/` の中身を変えたら（更新・追加・削除）、ロックを作り直してください。

`profile_hash_v2` の計算方法（どれも UTF-8、行末は LF、並びは序数順）:

1. ファイルごとに `<sha256>  <相対パス>`（空白 2 つ、区切りは `/`）の行を作り、パス順に並べて連結し、SHA-256 を取る。これが中身ハッシュ。
   - モジュールでは `module.json`・`extra/`・`config/` を除く。`Thumbs.db`・`desktop.ini`・`.DS_Store` はどこにあっても除く。
2. 次の行を連結して SHA-256 を取る。core と module は、それぞれの中で並べる。

```
rwfp-profile-hash-v2
core <名前>@<版> <中身ハッシュ>      … BepInEx（core フォルダ）とコア 4 つ
module <名前>@<版> <中身ハッシュ>    … 有効なモジュール
```

`BepInEx/plugins` や `patchers` に手で置いたものは、読み込まれますがハッシュには入りません。`lockfile.py` と `ensure.py` が警告します。

## ゲーム内検証（参加前）【設計決定・未実装】

2026-12-10 本人決定：マッチング時のプロファイル「解決」は **検証のみ** とし、**参加する前に** 行う。構成を自動で揃えること（mod の動的ロード／アンロード）はしない（BepInEx のアセンブリは起動時ロードで、後から外せないため。切替は従来どおりランチャー＋再起動）。

- 常駐コアプラグイン（BepInEx）が起動時に自機のプロファイルハッシュを計算する（計算方法は上記ハッシュ節と同一にすること）。
- ホストはルームのカスタムプロパティに自機のハッシュを公開する（ロビーのルーム一覧から見えるよう `CustomRoomPropertiesForLobby` に含める）。
- 参加側はルーム一覧の時点でハッシュを比較し、 **不一致なら警告を表示して参加を止める** （参加してから気づく形にはしない）。
- 検証が機能するには、全員がこのコアプラグイン入りのパックを使っている必要がある。

## 管理者向け: Thunderstore の URL で mod を足す

Python 3（標準ライブラリのみ）が必要です。フレンド側には不要です。

```
python3 tools/add_mod.py https://thunderstore.io/c/rounds/p/Pykess/PlayerJumpPatch/
python3 tools/add_mod.py https://thunderstore.io/c/rounds/p/Pykess/PlayerJumpPatch/v/0.0.2/   # 版を指定
python3 tools/add_mod.py Pykess/PlayerJumpPatch
python3 tools/add_mod.py --dry-run https://thunderstore.io/c/rounds/p/willuwontu/WillsWackyCards/
```

| オプション | 意味 |
|---|---|
| `--dry-run` | 依存の一覧と互換性ゲートの判定だけ表示。ダウンロードも profile 変更もしない |
| `--no-deps` | 本体だけ取り込む（依存は取り込まない） |
| `--no-enable` | 取り込むだけで profile.txt には書かない |
| `--force` | 手で置いた（module.json の source が URL でない）同名モジュールも上書きする |
| `--refresh` | パッケージ一覧のキャッシュ（24 時間）を無視して取り直す |

やっていること:

1. Thunderstore の ROUNDS パッケージ一覧（`/c/rounds/api/v1/package/`）を取得し、`tools/.cache/ts_rounds.json` に 24 時間キャッシュ。
2. 指定版（無ければ最新版）の依存を再帰的にたどる。同じ mod が複数の版で要求されたら一番新しい要求版を使う。
3. 土台が提供する依存はダウンロードしない: `BepInEx-BepInExPack_ROUNDS`、`olavim-RoundsWithFriends`、`willis81808-MMHook`。要求版が土台の版と違うときはレポートに出る。
4. 旧 UnboundLib（`willis81808-UnboundLib`、同系統の `olavim-UnboundLib`）もダウンロードしない（入れるとコアの UnboundLib v4 とぶつかるため）。依存に含まれていれば互換性ゲートで `legacy-unboundlib` と判定。
5. zip を展開して正規化し、`modules/<作者>-<名前>/` に置いて `module.json` を作る。
   - `BepInEx/plugins/<X>/` や `plugins/<X>/` の中身 → モジュール直下
   - 直下の dll・manifest.json など → そのまま
   - `BepInEx/patchers/`・`patchers/` → `patchers/`、`BepInEx/config/`・`config/` → `config/`
   - それ以外のフォルダ → `extra/<元のパス>` に退避（展開されない。レポートと module.json の notes に残る。必要なら手で移す）
6. ゲートが `ok` なら本体＋依存を profile.txt に追記して有効化。`legacy-unboundlib` ならダウンロードまでで、profile.txt には書かない。
7. 最後に要約（モジュール・版・判定・追記した行）を表示。

取り込んだら `python3 tools/list_mods.py` で一覧と現在のハッシュを確認し、パックフォルダ（`tools/.cache` は除く）をフレンドに配り直してください。

手で mod を足すこともできます: `modules/<好きな名前>/` に dll などを入れ、必要なら `module.json` を書きます（無くても動き、版は `unknown` 扱い）。

```json
{
  "name": "Someone-SomeMod",
  "version": "1.0.0",
  "source": "manual",
  "dependencies": [],
  "compat": "unknown",
  "notes": "どこで入手したか等"
}
```

## 互換性ゲートと UnboundLib の注意

この土台の UnboundLib は **Bknibb 版フォーク v4（4.2.7）**です。Thunderstore にある mod の多く（特にカード系）は willis81808 版 UnboundLib 2.x / 3.x 向けに作られていて、v4 では読み込めない・ゲーム中にエラーになる・マルチで同期がずれる、といった可能性があります。

| compat | 意味 |
|---|---|
| `ok` | 旧 UnboundLib への依存が（依存経由を含めて）無い。ゲートは通過。ただし動作保証ではないので実機で確認すること |
| `legacy-unboundlib` | 自分または依存のどれかが旧 UnboundLib 2.x/3.x に依存している。この土台では動作未検証。add_mod.py は有効化しない |
| `unknown` | 手で置いたものなど、判定していない |

`legacy-unboundlib` の mod も、自分で試して動くと分かれば profile.txt に手で書けば有効になります（依存も一緒に書くこと。module.json の dependencies を参照）。試すときは BepInEx/LogOutput.log でエラーを確認し、全員で同じ構成にしてください。

## 同期（tools/sync_modules）がしていること

play の起動直前に毎回実行されます（手動なら `bash tools/sync_modules.sh`、Windows は `powershell -NoProfile -ExecutionPolicy Bypass -File tools\sync_modules.ps1`）。

1. profile.txt を読む（空行・`#` 以降は無視、重複は 1 つに、前後の空白・BOM・CRLF は無視）。
2. 有効なモジュールごとに `BepInEx/plugins/<名前>/` を作り直して中身をコピーし、目印 `.deployed_by_platform` を置く（`patchers/`・`config/`・`extra/` はコピーしない）。
3. モジュールに `patchers/` があれば `BepInEx/patchers/<名前>/` に同じく目印付きで展開。
4. モジュールに `config/` があれば、`BepInEx/config/` に**まだ無いファイルだけ**コピー（設定を変えていても上書きしない）。
5. 今回有効でない、**目印の付いた** `BepInEx/plugins/*` と `BepInEx/patchers/*` を削除。
6. `BepInEx/plugins/.platform_state.txt` に構成とハッシュを書き、`Profile: …` を表示。

消すもの・消さないもの:

| 対象 | 無効化したとき |
|---|---|
| 目印付きの `BepInEx/plugins/<名前>/` | 削除 |
| 目印付きの `BepInEx/patchers/<名前>/` | 削除 |
| `BepInEx/config/` に置いた設定ファイル | **消さない**（設定を残すため） |
| 目印の無いフォルダ（コア 4 つ、手で入れた mod） | **絶対に触らない**。同名のモジュールがあっても展開せず「注意:」を出す |
| `modules/` の中身 | 触らない（保管庫なので無効でも残る） |

同期に失敗したとき（ファイルが使用中など）はゲームを起動せずにエラーを表示します。ROUNDS を終了してからもう一度 play してください。
