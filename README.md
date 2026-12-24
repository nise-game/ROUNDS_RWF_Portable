# ROUNDS_RWF_Portable

ROUNDS（Steam）に **RoundsWithFriends（RWF）と日本語化を同梱したポータブルパック**です。Thunderstore のマネージャ（r2modman / Gale など）を入れなくても、フォルダを置いて起動するだけで mod 入り ROUNDS が遊べます。

さらに、追加の mod を **URL を入れるだけで取り込み、`profile.txt` で出し入れできる**プラットフォーム層を備えています。

## ダウンロード

[![Download for Linux](https://img.shields.io/badge/%E2%AC%87%20Download-Linux%20%2F%20Steam%20Deck-2ea44f?style=for-the-badge)](https://github.com/nise-game/ROUNDS_RWF_Portable/releases/latest/download/RWFP-linux.zip)
[![Download for Windows](https://img.shields.io/badge/%E2%AC%87%20Download-Windows-0969da?style=for-the-badge)](https://github.com/nise-game/ROUNDS_RWF_Portable/releases/latest/download/RWFP-windows.zip)

zipを展開して `ROUNDS_RWF_Portable` フォルダを開き、`play.sh`（Linux / Steam Deck）/ `play.bat`（Windows）を実行すると、mod入りROUNDSが起動します。初回に必要な導入も `play` が自動で行います。

## 特徴

- **マネージャ不要・ポータブル** ：フレンド側の追加インストールはなし。パックを配って `play` するだけ
- **素の Steam 起動はバニラのまま** ：`play.bat` / `play.sh` から起動したときだけ mod 入り。Steam の起動オプションも触らない（Linux も 2026-12-10 から起動オプション不要）
- **URL で mod 導入** ：Thunderstore の URL を渡すと、依存 mod まで自動で取り込む（管理者側のみ Python 3 が必要）
- **プロファイル切替** ：`profile.txt` に1行1モジュール。有効な構成は起動前に自動で同期される
- **構成ハッシュで全員一致を確認** ：起動時に表示される `Profile: xxxxxxxxxxxx` を見せ合えば、同じ構成かどうかが分かる（中身まで見る `profile_hash_v2` とロックファイルにも対応）
- **互換性ゲート** ：土台の UnboundLib は Bknibb 版フォーク v4。旧 UnboundLib 向け mod は取り込み時に判定し、自動では有効化しない

## 使い方（遊ぶ側）

1. パックを展開する
2. `play.bat`（Linux / Steam Deck は `play.sh`）で起動（mod 入り。初回は導入も自動）。Steam から普通に起動すればバニラ
3. mod の出し入れは `profile.txt` を編集して再起動（詳細は [PLATFORM.md](ROUNDS_RWF_Portable/PLATFORM.md)）

ゲームフォルダに別の mod ローダーのファイルがあるときは、`play` は置き換えずに止まります。置き換えてよければ `install.bat` / `install.sh` を実行してください（元のファイルは退避されます）。

やめるときは `uninstall.bat` / `uninstall.sh` を実行してください。ゲームフォルダに置いたファイルを消し、退避した元のファイルを戻します。続けて確認に `y` と答えると、パックのフォルダもゴミ箱に入ります。

導入手順の詳細はパック内の `README_ja.txt` を参照してください。

## 管理者向け

```bash
# Thunderstore の URL から mod を取り込む（依存も自動解決）
python3 tools/add_mod.py https://thunderstore.io/c/rounds/p/Pykess/PlayerJumpPatch/

# 一覧と現在のプロファイルハッシュ
python3 tools/list_mods.py

# 構成をロックファイルに記録し、実物との差分検出・自動修復
python3 tools/lockfile.py
python3 tools/ensure.py --fix
```

## ドキュメント

- [プラットフォームの仕様（PLATFORM.md）](ROUNDS_RWF_Portable/PLATFORM.md) — 構成、同期の挙動、ハッシュ計算、互換性ゲート
- [実装計画（IMPLEMENTATION_PLAN.md）](ROUNDS_RWF_Portable/IMPLEMENTATION_PLAN.md) — フェーズ計画と決定事項
- [テスト結果（TEST_RESULTS.md）](ROUNDS_RWF_Portable/TEST_RESULTS.md) — 検証済み範囲と未検証項目

## 状態と注意

- プラットフォーム層のロジックは自動テスト（39件）で検証済み。ただし **実ゲームでの起動・オンライン対戦は検証中** のため、表示されるハッシュやログ（`BepInEx/LogOutput.log`）でエラー確認をしながら使ってください
- 参加者全員が同じ構成（同じハッシュ）でないとマルチで同期がずれます
- パックを共有するときは `BepInEx/LogOutput.log` を含めないでください（セッション情報が記録されることがあります）
