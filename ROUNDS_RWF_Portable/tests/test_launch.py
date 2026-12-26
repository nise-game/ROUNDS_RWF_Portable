#!/usr/bin/env python3
"""scripts/rwf.sh（Linux の起動）の回帰テスト。

  python3 tests/test_launch.py

一時フォルダに偽の HOME・Steam・Proton・pgrep を作って動かす。本物の Steam やゲームは起動しない。
確かめているのはパス解決・Proton の選択・渡す環境変数と引数まで。mod が実際に読み込まれるかは実機で見ること。
"""
import os
import shlex
import shutil
import subprocess
import tempfile
import time
import unittest

PACK = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
APPID = "1557740"

FAKE_PROTON = """#!/bin/bash
{ pwd; printf '%s\\n' "$@"; } > "$HOME/proton_args.tmp"
env > "$HOME/proton_env"
mv "$HOME/proton_args.tmp" "$HOME/proton_args"
if [ -f "$HOME/proton_fails" ]; then echo 'boom'; exit 3; fi
sleep 3
"""
# $HOME/running に書いた名前のプロセスだけが動いていることにする
FAKE_PGREP = """#!/bin/bash
grep -qx -- "${@: -1}" "$HOME/running" 2>/dev/null
"""
# 本物のゴミ箱は使わず、$HOME/trash へ移す
FAKE_GIO = """#!/bin/bash
[ "$1" = trash ] && [ ! -f "$HOME/trash_broken" ] && mkdir -p "$HOME/trash" && mv "$2" "$HOME/trash/"
"""
FAKE_STEAM = """#!/bin/bash
printf '%s\\n' "$*" >> "$HOME/steam_calls"
if [ "$1" = -silent ] && [ ! -f "$HOME/steam_broken" ]; then printf 'steam\\nsteamwebhelper\\n' >> "$HOME/running"; fi
"""


def write(path, text="", mode=0o644):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)
    os.chmod(path, mode)


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


class Base(unittest.TestCase):
    steam_rel = ".local/share/Steam"

    def setUp(self):
        self.tmp = os.path.realpath(tempfile.mkdtemp(prefix="rwfp_launch_"))
        self.addCleanup(shutil.rmtree, self.tmp)
        self.home = os.path.join(self.tmp, "home")
        self.steam = os.path.join(self.home, self.steam_rel)
        self.lib = os.path.join(self.tmp, "Game Library")  # 別ドライブのライブラリ（空白入り）
        self.game = os.path.join(self.lib, "steamapps/common/ROUNDS")
        self.compat = os.path.join(self.lib, "steamapps/compatdata", APPID)
        self.pack = os.path.join(self.tmp, "pack")
        os.makedirs(os.path.join(self.steam, "steamapps"))
        write(os.path.join(self.steam, "steamapps/libraryfolders.vdf"),
              '"libraryfolders"\n{\n\t"0"\n\t{\n\t\t"path"\t\t"%s"\n\t}\n\t"1"\n\t{\n\t\t"path"\t\t"%s"\n\t}\n}\n'
              % (self.steam, self.lib))
        write(os.path.join(self.game, "ROUNDS.exe"))
        os.makedirs(os.path.join(self.compat, "pfx"))

        for d in ("scripts", "game_files"):
            shutil.copytree(os.path.join(PACK, d), os.path.join(self.pack, d))
        for f in ("play.sh", "install.sh", "uninstall.sh"):
            shutil.copy(os.path.join(PACK, f), self.pack)
        write(os.path.join(self.pack, "tools/sync_modules.sh"), 'echo synced > "$1/synced"\n')
        write(os.path.join(self.pack, "BepInEx/core/BepInEx.Preloader.dll"))
        for f in ("winhttp.dll", "doorstop_config.ini"):
            shutil.copy(os.path.join(PACK, "game_files", f), self.game)

        self.bin = os.path.join(self.tmp, "bin")
        write(os.path.join(self.bin, "pgrep"), FAKE_PGREP, 0o755)
        write(os.path.join(self.bin, "steam"), FAKE_STEAM, 0o755)
        write(os.path.join(self.bin, "gio"), FAKE_GIO, 0o755)
        self.set_running("steam", "steamwebhelper")

    # --- 部品 ---
    def h(self, name):
        return os.path.join(self.home, name)

    def set_running(self, *names):
        write(self.h("running"), "".join(n + "\n" for n in names))

    def proton(self, name, lib=None):
        d = os.path.join(lib or self.steam, "steamapps/common", name)
        write(os.path.join(d, "proton"), FAKE_PROTON, 0o755)
        return d

    def custom(self, folder, internal):
        d = os.path.join(self.steam, "compatibilitytools.d", folder)
        write(os.path.join(d, "proton"), FAKE_PROTON, 0o755)
        write(os.path.join(d, "compatibilitytool.vdf"),
              '"compatibilitytools"\n{\n  "compat_tools"\n  {\n    "%s" // Internal name of this tool\n    {\n'
              '      "install_path" "."\n      "display_name" "%s"\n      "from_oslist"  "windows"\n    }\n  }\n}\n'
              % (internal, folder))
        return d

    def mapping(self, steam_key="Steam", **tools):
        """mapping(app="proton_9", default="proton_experimental") で config.vdf を作る。"""
        ids = {"app": APPID, "default": "0", "other": "570"}
        body = "".join('"%s"\n{\n"name"\t\t"%s"\n"config"\t\t""\n"priority"\t\t"250"\n}\n' % (ids[k], v)
                       for k, v in tools.items())
        write(os.path.join(self.steam, "config/config.vdf"),
              '"InstallConfigStore"\n{\n"Software"\n{\n"valve"\n{\n"%s"\n{\n"Note"\t"a \\"b\\" { c"\n'
              '"%s"\n{\n"name"\t"decoy"\n}\n"CompatToolMapping"\n{\n%s}\n}\n}\n}\n}\n' % (steam_key, APPID, body))

    def run_sh(self, script, *args, stdin="", **env):
        e = {"HOME": self.home, "PATH": self.bin + ":/usr/bin:/bin", "LC_ALL": "C.UTF-8",
             "RWFP_STEAM_TIMEOUT": "2", "RWFP_STEAM_SETTLE": "0", "RWFP_LAUNCH_CHECK": "1", **env}
        return subprocess.run(["bash", os.path.join(self.pack, script), *args],
                              env=e, input=stdin, capture_output=True, text=True, timeout=60)

    def dry(self):
        r = self.run_sh("play.sh", "--dry-run")
        self.assertEqual(r.returncode, 0, r.stderr)
        return r

    def field(self, r, key):
        return next(line[len(key) + 1:].strip() for line in r.stdout.splitlines() if line.startswith(key + ":"))

    def assertProton(self, folder, why):
        self.assertEqual(self.field(self.dry(), "Proton"), f"{folder}（{why}）")

    def assertFallback(self, r, reason):
        self.assertIn(reason, r.stderr)
        self.assertIn("-applaunch", r.stderr)
        self.assertIn("mod が読み込まれず", r.stderr)

    def wait_for(self, path):
        for _ in range(50):
            if os.path.exists(path):
                return read(path)
            time.sleep(0.1)
        self.fail(f"{path} ができない")


class ProtonChoiceTest(Base):
    def test_app_mapping_wins(self):
        want = self.proton("Proton 8.0")
        self.proton("Proton 9.0 (Beta)")
        self.proton("Proton - Experimental")
        self.mapping(app="proton_8", default="proton_experimental", other="proton_9")
        self.assertProton(want, "ROUNDS への割り当て: proton_8")

    def test_default_mapping(self):
        self.proton("Proton 9.0")
        want = self.proton("Proton - Experimental", self.lib)
        self.mapping(steam_key="steam", default="proton_experimental", other="proton_9")
        self.assertProton(want, "Steam の既定: proton_experimental")

    def test_empty_name_is_no_mapping(self):
        want = self.proton("Proton 9.0")
        self.proton("Proton 8.0")
        self.mapping(app="", default="proton_9")
        self.assertProton(want, "Steam の既定: proton_9")

    def test_latest_is_numeric(self):
        self.proton("Proton 9.0 (Beta)")
        want = self.proton("Proton 10.0", self.lib)
        self.proton("Proton 6.3")
        self.proton("Proton - Experimental")
        os.makedirs(os.path.join(self.steam, "steamapps/common/Proton 11.0"))  # 中身の無い残骸
        self.assertProton(want, "Steam に指定がないので導入済みの最新")  # config.vdf なし
        self.mapping(other="proton_63")
        self.assertProton(want, "Steam に指定がないので導入済みの最新")

    def test_latest_without_numbered(self):
        ge = self.custom("GE-Proton9-20", "GE-Proton9-20")
        self.assertProton(ge, "Steam に指定がないので導入済みの最新")
        exp = self.proton("Proton - Experimental")
        self.assertProton(exp, "Steam に指定がないので導入済みの最新")

    def test_internal_names(self):
        for folder, name in (("Proton 10.0", "proton_10"), ("Proton 6.3", "proton_63"), ("Proton 5.13", "proton_513"),
                             ("Proton 5.0", "proton_5"), ("Proton Hotfix", "proton_hotfix")):
            want = self.proton(folder)
            self.mapping(app=name)
            with self.subTest(name):
                self.assertProton(want, f"ROUNDS への割り当て: {name}")

    def test_custom_tool(self):
        self.proton("Proton 9.0")
        want = self.custom("my ge folder", "GE-Proton9-20")
        self.mapping(app="GE-Proton9-20")
        self.assertProton(want, "ROUNDS への割り当て: GE-Proton9-20")

    def test_missing_mapped_tool_falls_through(self):
        want = self.proton("Proton 9.0")
        self.mapping(app="GE-Proton7-1", default="proton_9")
        self.assertProton(want, "Steam の既定: proton_9")
        self.assertIn("GE-Proton7-1", self.dry().stderr)


class DirectLaunchTest(Base):
    def setUp(self):
        super().setUp()
        self.proton_dir = self.proton("Proton 9.0 (Beta)")
        self.mapping(app="proton_9")
        self.env = {
            "STEAM_COMPAT_CLIENT_INSTALL_PATH": self.steam, "STEAM_COMPAT_DATA_PATH": self.compat,
            "STEAM_COMPAT_INSTALL_PATH": self.game, "STEAM_COMPAT_APP_ID": APPID,
            "SteamAppId": APPID, "SteamGameId": APPID, "WINEDLLOVERRIDES": "winhttp=n,b",
        }
        target = "Z:" + os.path.join(self.pack, "BepInEx/core/BepInEx.Preloader.dll").replace("/", "\\")
        self.args = ["run", os.path.join(self.game, "ROUNDS.exe"),
                     "--doorstop-enable", "true", "--doorstop-target", target]

    def test_dry_run_command(self):
        self.set_running()
        r = self.dry()
        cmd = shlex.split(self.field(r, "コマンド"))
        n = len(self.env)
        self.assertEqual(cmd[0], "env")
        self.assertEqual(dict(a.split("=", 1) for a in cmd[1:n + 1]), self.env)
        self.assertEqual(cmd[n + 1:], [os.path.join(self.proton_dir, "proton"), *self.args])
        self.assertIn("未起動", self.field(r, "Steam"))
        # 何も起動せず、同期もしない
        for p in (self.h("steam_calls"), self.h("proton_args"), os.path.join(self.pack, "synced")):
            self.assertFalse(os.path.exists(p), p)

    def assertLaunched(self):
        cwd, *args = self.wait_for(self.h("proton_args")).splitlines()
        self.assertEqual((cwd, args), (self.game, self.args))
        env = dict(line.split("=", 1) for line in read(self.h("proton_env")).splitlines() if "=" in line)
        self.assertEqual({k: env.get(k) for k in self.env}, self.env)

    def test_launch_with_steam_running(self):
        r = self.run_sh("play.sh")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertLaunched()
        self.assertTrue(os.path.exists(os.path.join(self.pack, "synced")))
        self.assertFalse(os.path.exists(self.h("steam_calls")))

    def test_starts_steam_first(self):
        self.set_running()
        r = self.run_sh("play.sh")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(read(self.h("steam_calls")), "-silent\n")
        self.assertLaunched()

    def test_proton_failure_is_reported(self):
        write(self.h("proton_fails"))
        r = self.run_sh("play.sh")
        self.assertEqual(r.returncode, 1)
        self.assertIn("終了コード 3", r.stderr)
        self.assertIn("boom", r.stderr)

    def test_game_already_running(self):
        self.set_running("steam", "ROUNDS.exe")
        r = self.run_sh("play.sh")
        self.assertEqual(r.returncode, 1)
        self.assertIn("すでに起動", r.stderr)
        self.assertFalse(os.path.exists(os.path.join(self.pack, "synced")))

    def test_steam_config_is_untouched(self):
        local = os.path.join(self.steam, "userdata/1/config/localconfig.vdf")
        write(local, '"UserLocalConfigStore" { "LaunchOptions" "keep" }')
        conf = os.path.join(self.steam, "config/config.vdf")
        before = read(local), read(conf)
        for script in ("install.sh", "play.sh", "uninstall.sh"):
            r = self.run_sh(script)
            self.assertEqual(r.returncode, 0, r.stderr)
            if script == "install.sh":
                self.assertNotIn("%command%", r.stdout)
                self.assertNotIn("起動オプション", r.stdout)
        self.assertEqual((read(local), read(conf)), before)


class AutoInstallTest(Base):
    FILES = ("winhttp.dll", "doorstop_config.ini")

    def setUp(self):
        super().setUp()
        self.proton("Proton 9.0")
        for f in self.FILES:
            os.remove(os.path.join(self.game, f))

    def assertInstalled(self):
        for f in self.FILES:
            with open(os.path.join(PACK, "game_files", f), "rb") as a, open(os.path.join(self.game, f), "rb") as b:
                self.assertEqual(a.read(), b.read(), f)

    def assertNothingDone(self, before):
        self.assertEqual(sorted(os.listdir(self.game)), before)
        self.assertFalse(os.path.exists(os.path.join(self.pack, "synced")))
        self.assertFalse(os.path.exists(self.h("proton_args")))

    def test_first_play_installs_and_launches(self):
        r = self.run_sh("play.sh")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("初回の導入", r.stdout)
        self.assertInstalled()
        self.wait_for(self.h("proton_args"))
        self.assertNotIn("初回の導入", self.run_sh("play.sh").stdout)

    def test_foreign_file_is_not_replaced(self):
        for f in self.FILES:
            path = os.path.join(self.game, f)
            write(path, "other loader")
            with self.subTest(f):
                before = sorted(os.listdir(self.game))
                for args in ((), ("--dry-run",)):
                    r = self.run_sh("play.sh", *args)
                    self.assertEqual(r.returncode, 1)
                    self.assertIn(f"違う {f}", r.stderr)
                    self.assertIn("install.sh", r.stderr)
                self.assertEqual(read(path), "other loader")
                self.assertNothingDone(before)
            os.remove(path)

    def test_matching_winhttp_with_foreign_ini_is_not_replaced(self):
        # 手動 BepInExPack のように winhttp.dll だけ同一で ini が違う場合も止まる
        shutil.copyfile(os.path.join(PACK, "game_files", "winhttp.dll"),
                        os.path.join(self.game, "winhttp.dll"))
        write(os.path.join(self.game, "doorstop_config.ini"), "other loader")
        before = sorted(os.listdir(self.game))
        for args in ((), ("--dry-run",)):
            r = self.run_sh("play.sh", *args)
            self.assertEqual(r.returncode, 1)
            self.assertIn("違う doorstop_config.ini", r.stderr)
            self.assertIn("install.sh", r.stderr)
        self.assertEqual(read(os.path.join(self.game, "doorstop_config.ini")), "other loader")
        self.assertNothingDone(before)

    def test_matching_winhttp_with_missing_ini_installs_ini(self):
        shutil.copyfile(os.path.join(PACK, "game_files", "winhttp.dll"),
                        os.path.join(self.game, "winhttp.dll"))
        r = self.run_sh("play.sh")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("初回の導入", r.stdout)
        self.assertInstalled()
        self.wait_for(self.h("proton_args"))
        self.assertNotIn("初回の導入", self.run_sh("play.sh").stdout)

    def test_install_replaces_foreign_file_with_backup(self):
        write(os.path.join(self.game, "winhttp.dll"), "other loader")
        r = self.run_sh("install.sh")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertInstalled()
        baks = [f for f in os.listdir(self.game) if f.startswith("winhttp.dll.bak_")]
        self.assertEqual([read(os.path.join(self.game, f)) for f in baks], ["other loader"])

    def test_dry_run_does_not_install(self):
        before = sorted(os.listdir(self.game))
        self.assertIn("まだ", self.field(self.dry(), "導入"))
        self.assertNothingDone(before)

    def test_not_installed_while_game_is_running(self):
        self.set_running("steam", "ROUNDS.exe")
        before = sorted(os.listdir(self.game))
        self.assertEqual(self.run_sh("play.sh").returncode, 1)
        self.assertNothingDone(before)


class UninstallTest(Base):
    def uninstall(self, stdin="", code=0):
        r = self.run_sh("uninstall.sh", stdin=stdin)
        self.assertEqual(r.returncode, code, r.stderr)
        return r

    def test_removes_files_and_keeps_pack_by_default(self):
        for answer in ("", "\n", "n\n"):
            with self.subTest(answer):
                self.assertIn("フォルダは残しました", self.uninstall(answer).stdout)
                self.assertEqual(os.listdir(self.game), ["ROUNDS.exe"])
                self.assertTrue(os.path.isdir(self.pack))

    def test_yes_moves_pack_to_trash(self):
        self.assertIn("ゴミ箱に入れました", self.uninstall("y\n").stdout)
        self.assertFalse(os.path.exists(self.pack))
        self.assertTrue(os.path.exists(os.path.join(self.h("trash"), "pack/scripts/rwf.sh")))
        self.assertEqual(os.listdir(self.game), ["ROUNDS.exe"])

    def test_trash_failure_keeps_pack(self):
        write(self.h("trash_broken"))
        self.assertIn("手でゴミ箱に", self.uninstall("y\n").stderr)
        self.assertTrue(os.path.exists(os.path.join(self.pack, "scripts/rwf.sh")))

    def test_restores_newest_backup(self):
        dll = os.path.join(self.game, "winhttp.dll")
        write(dll + ".bak_20260101000000", "old")
        write(dll + ".bak_20260201000000", "new")
        r = self.uninstall()
        self.assertEqual(read(dll), "new")
        self.assertEqual(sorted(os.listdir(self.game)), ["ROUNDS.exe", "winhttp.dll", "winhttp.dll.bak_20260101000000"])
        self.assertIn("退避ファイルが残っています", r.stdout)

    def test_install_then_uninstall_is_a_round_trip(self):
        for f in ("winhttp.dll", "doorstop_config.ini"):
            write(os.path.join(self.game, f), "other " + f)
        self.assertEqual(self.run_sh("install.sh").returncode, 0)
        self.uninstall()
        self.assertEqual(sorted(os.listdir(self.game)), ["ROUNDS.exe", "doorstop_config.ini", "winhttp.dll"])
        for f in ("winhttp.dll", "doorstop_config.ini"):
            self.assertEqual(read(os.path.join(self.game, f)), "other " + f)

    def test_foreign_file_is_kept(self):
        dll = os.path.join(self.game, "winhttp.dll")
        write(dll, "other loader")
        write(dll + ".bak_20260101000000", "old")
        self.uninstall()
        self.assertEqual((read(dll), read(dll + ".bak_20260101000000")), ("other loader", "old"))

    def test_refuses_while_game_is_running(self):
        self.set_running("steam", "ROUNDS.exe")
        self.assertIn("起動しています", self.uninstall("y\n", code=1).stderr)
        self.assertTrue(os.path.exists(os.path.join(self.game, "winhttp.dll")))
        self.assertTrue(os.path.isdir(self.pack))


class FallbackTest(Base):
    def assertApplaunched(self, reason):
        self.assertIn("方式: Steam 経由", self.dry().stdout)
        r = self.run_sh("play.sh")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertFallback(r, reason)
        self.assertIn(f"-applaunch {APPID} --doorstop-enable true --doorstop-target Z:\\",
                      self.wait_for(self.h("steam_calls")))
        self.assertFalse(os.path.exists(self.h("proton_args")))

    def test_no_proton(self):
        self.assertApplaunched("Proton が見つかりません")

    def test_no_prefix(self):
        self.proton("Proton 9.0")
        shutil.rmtree(self.compat)
        self.assertApplaunched("Proton 環境がまだ作られていません")

    def test_steam_does_not_start(self):
        self.proton("Proton 9.0")
        self.set_running()
        write(self.h("steam_broken"))
        r = self.run_sh("play.sh")
        self.assertFallback(r, "2 秒待っても起動しませんでした")
        self.assertFalse(os.path.exists(self.h("proton_args")))


class FlatpakTest(FallbackTest):
    steam_rel = ".var/app/com.valvesoftware.Steam/.local/share/Steam"
    test_no_proton = test_no_prefix = test_steam_does_not_start = None

    def test_flatpak(self):
        self.proton("Proton 9.0")
        self.assertApplaunched("Flatpak")


if __name__ == "__main__":
    unittest.main()
