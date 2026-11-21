// RoundsJPSettings - ROUNDS v1.1.2 + Rounds With Friends (Bknibb fork) 向け
//  - 1回のピックで取れるカード枚数 (Pick N Cards 相当)
//  - 表示されるカード候補の枚数 (Draw N Cards 相当)
//  - ラウンド取得に必要なポイント数 / 試合に勝つのに必要なラウンド数
//  - RWF / UnboundLib の英語表示を日本語化
//
// Pick N Cards / Draw N Cards (Pykess, GPL-3.0, https://github.com/pdcook/PickNCards) の手法を参考にしています。
// このファイルも GPL-3.0 で配布します。
//
// csc (C# 5) でビルドするため、新しい C# 構文は使っていません。

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Photon.Pun;
using TMPro;
using UnboundLib;
using UnboundLib.GameModes;
using UnboundLib.Networking;
using UnboundLib.Utils.UI;
using UnityEngine;
using UnityEngine.UI;

namespace RoundsJPSettings
{
    [BepInDependency("com.willis.rounds.unbound", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("io.olavim.rounds.rwf", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInPlugin(ModId, ModName, Version)]
    [BepInProcess("Rounds.exe")]
    public class Plugin : BaseUnityPlugin
    {
        public const string ModId = "local.rounds.jpsettings";
        public const string ModName = "RoundsJPSettings";
        public const string Version = "1.0.0";

        internal const int MaxPicks = 5;
        internal const int MaxDraws = 20;

        internal static Plugin instance;

        internal static ConfigEntry<int> PicksConfig;
        internal static ConfigEntry<int> DrawsConfig;
        internal static ConfigEntry<int> PointsConfig;
        internal static ConfigEntry<int> RoundsConfig;
        internal static ConfigEntry<bool> TranslateConfig;
        internal static ConfigEntry<bool> FixedSidesConfig;

        // 実際に使う値 (オンラインではホストの値で上書きされる)
        internal static int picks = 1;
        internal static int draws = 5;
        internal static int points = 2;
        internal static int rounds = 5;
        internal static bool fixedSides = false;

        internal static ConfigEntry<bool> LobbyPanelConfig;
        internal static ConfigEntry<bool> HideLinksConfig;

        private void Awake()
        {
            instance = this;

            PicksConfig = Config.Bind("Game", "Picks", 1, "1回のピックで取れるカードの枚数 (0-5, 標準 1。0 でピックなし)");
            DrawsConfig = Config.Bind("Game", "Draws", 5, "表示されるカード候補の枚数 (1-20, 標準 5)");
            PointsConfig = Config.Bind("Game", "PointsToWinRound", 2, "1ラウンドを取るのに必要なポイント数 (1-10, 標準 2)");
            RoundsConfig = Config.Bind("Game", "RoundsToWinGame", 5, "試合に勝つのに必要なラウンド数 (1-20, 標準 5。RWF デスマッチの標準は 3)");
            FixedSidesConfig = Config.Bind("Game", "FixedSides", false, "毎ラウンドの開始サイドを固定する (チーム番号の小さい順に左から。RWF は標準ではランダム)");
            TranslateConfig = Config.Bind("Language", "TranslateToJapanese", true, "RWF / UnboundLib の英語表示を日本語にする");
            LobbyPanelConfig = Config.Bind("Lobby", "ShowRulesPanel", true, "ロビー (試合開始前) にルールパネルを出す。ホストはここで設定を変えられる");
            HideLinksConfig = Config.Bind("Lobby", "HideCommunityLinks", true, "UnboundLib が画面右下に出す Discord / Thunderstore のリンクを消す (変更は再起動後に反映)");

            LoadLocalValues();

            new Harmony(ModId).PatchAll(typeof(Plugin).Assembly);
        }

        private void Start()
        {
            Unbound.RegisterCredits(ModName, new string[] { "ROUNDS v1.1.2 向け設定 + 日本語化", "Pick/Draw N Cards の手法: Pykess" }, new string[0], new string[0]);
            Unbound.RegisterMenu("RWF JP SETTINGS", delegate { }, BuildMenu, null, true);
            Unbound.RegisterHandshake(ModId, OnHandshakeCompleted);

            GameModeManager.AddHook(GameModeHooks.HookInitStart, ApplyGameSettings, GameModeHooks.Priority.First);
            GameModeManager.AddHook(GameModeHooks.HookGameStart, ApplyGameSettings, GameModeHooks.Priority.First);
            GameModeManager.AddHook(GameModeHooks.HookPickStart, PickN.ResetPickQueue, GameModeHooks.Priority.First);
            GameModeManager.AddHook(GameModeHooks.HookPickEnd, PickN.ExtraPicks, GameModeHooks.Priority.First);
        }

        private void Update()
        {
            JP.RetryPending();
            JP.FallbackTick();
            MainMenuOrder.Fix();
            LobbyPanel.Tick();
        }

        internal static void LoadLocalValues()
        {
            // オンラインでホスト以外のときは、ホストから届いた値を自分の設定で上書きしない
            if (!IsHostOrOffline())
            {
                return;
            }
            picks = Mathf.Clamp(PicksConfig.Value, 0, MaxPicks);
            draws = Mathf.Clamp(DrawsConfig.Value, 1, MaxDraws);
            points = Mathf.Clamp(PointsConfig.Value, 1, 10);
            rounds = Mathf.Clamp(RoundsConfig.Value, 1, 20);
            fixedSides = FixedSidesConfig.Value;
        }

        internal static bool IsHostOrOffline()
        {
            return PhotonNetwork.OfflineMode || !PhotonNetwork.InRoom || PhotonNetwork.IsMasterClient;
        }

        // ---------- 同期 ----------
        private void OnHandshakeCompleted()
        {
            SendSettingsToOthers();
        }

        internal static void SendSettingsToOthers()
        {
            if (PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode && PhotonNetwork.IsMasterClient)
            {
                NetworkingManager.RPC_Others(typeof(Plugin), "SyncSettings", new object[] { picks, draws, points, rounds, fixedSides ? 1 : 0 });
            }
        }

        [UnboundRPC]
        private static void SyncSettings(int hostPicks, int hostDraws, int hostPoints, int hostRounds, int hostFixedSides)
        {
            picks = hostPicks;
            draws = hostDraws;
            points = hostPoints;
            rounds = hostRounds;
            fixedSides = hostFixedSides != 0;
        }

        // ---------- ラウンド/ポイント ----------
        private static IEnumerator ApplyGameSettings(IGameModeHandler gm)
        {
            if (gm != null && gm.Settings != null)
            {
                if (gm.Settings.ContainsKey("pointsToWinRound"))
                {
                    gm.ChangeSetting("pointsToWinRound", points);
                }
                if (gm.Settings.ContainsKey("roundsToWinGame"))
                {
                    gm.ChangeSetting("roundsToWinGame", rounds);
                }
            }
            yield break;
        }

        // ---------- 設定メニュー ----------
        private void BuildMenu(GameObject menu)
        {
            TextMeshProUGUI tmp;
            Slider slider;
            MenuHandler.CreateText("RWF JP SETTINGS", menu, out tmp, 60);
            MenuHandler.CreateText("Online games use the host's settings", menu, out tmp, 25);
            MenuHandler.CreateText(" ", menu, out tmp, 20);

            MenuHandler.CreateSlider("Cards to pick per round", menu, 30, 0f, MaxPicks, PicksConfig.Value, delegate (float v)
            {
                PicksConfig.Value = Mathf.RoundToInt(v);
                LoadLocalValues();
                SendSettingsToOthers();
            }, out slider, true);

            MenuHandler.CreateSlider("Cards to choose from", menu, 30, 1f, MaxDraws, DrawsConfig.Value, delegate (float v)
            {
                DrawsConfig.Value = Mathf.RoundToInt(v);
                LoadLocalValues();
                SendSettingsToOthers();
            }, out slider, true);

            MenuHandler.CreateSlider("Points to win a round", menu, 30, 1f, 10f, PointsConfig.Value, delegate (float v)
            {
                PointsConfig.Value = Mathf.RoundToInt(v);
                LoadLocalValues();
                SendSettingsToOthers();
            }, out slider, true);

            MenuHandler.CreateSlider("Rounds to win the game", menu, 30, 1f, 20f, RoundsConfig.Value, delegate (float v)
            {
                RoundsConfig.Value = Mathf.RoundToInt(v);
                LoadLocalValues();
                SendSettingsToOthers();
            }, out slider, true);

            MenuHandler.CreateText(" ", menu, out tmp, 20);
            MenuHandler.CreateToggle(FixedSidesConfig.Value, "Fixed starting sides", menu, delegate (bool b) { FixedSidesConfig.Value = b; LoadLocalValues(); SendSettingsToOthers(); }, 30);
            MenuHandler.CreateToggle(TranslateConfig.Value, "Translate to Japanese", menu, delegate (bool b) { TranslateConfig.Value = b; }, 30);
        }

        // ---------- ピック待ち合わせ ----------
        [UnboundRPC]
        public static void RPC_RequestSync(int requestingPlayer)
        {
            NetworkingManager.RPC(typeof(Plugin), "RPC_SyncResponse", new object[] { requestingPlayer, PhotonNetwork.LocalPlayer.ActorNumber });
        }

        [UnboundRPC]
        public static void RPC_SyncResponse(int requestingPlayer, int readyPlayer)
        {
            if (PhotonNetwork.LocalPlayer.ActorNumber == requestingPlayer)
            {
                instance.RemovePendingRequest(readyPlayer, "RPC_RequestSync");
            }
        }

        internal IEnumerator WaitForSyncUp()
        {
            if (PhotonNetwork.OfflineMode)
            {
                yield break;
            }
            yield return this.SyncMethod("RPC_RequestSync", null, new object[] { PhotonNetwork.LocalPlayer.ActorNumber });
        }
    }

    // =====================================================================
    //  メインメニューのボタン順を直す
    //  UnboundLib が MOD / クレジットを足したあと名前で並べ直そうとするが、
    //  今のゲームではうまく効かず「ローカル・MOD・クレジット・オンライン…」になる。
    //  ローカル → オンライン → オプション → MOD → クレジット → 終了 に揃える。
    // =====================================================================
    internal static class MainMenuOrder
    {
        private static readonly string[] order = { "local", "online", "options", "mods", "credits", "quit" };
        private static float nextCheck = 0f;
        private static int loggedCount = -1;

        internal static void Fix()
        {
            if (Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + 0.5f;
            try
            {
                if (MainMenuHandler.instance == null) return;
                Transform group = MainMenuHandler.instance.transform.Find("Canvas/ListSelector/Main/Group");
                if (group == null) return;

                if (group.childCount != loggedCount)
                {
                    // ボタンが増えたときにだけログに出す (MOD / クレジットは少し遅れて追加される)
                    loggedCount = group.childCount;
                    List<string> names = new List<string>();
                    foreach (Transform c in group) names.Add(c.name);
                    UnityEngine.Debug.Log("[RoundsJPSettings] メインメニューの並び: " + string.Join(", ", names.ToArray()));
                }

                // 並べたいボタンと、それらが今いる位置を集める
                List<Transform> buttons = new List<Transform>();
                List<int> slots = new List<int>();
                foreach (string key in order)
                {
                    foreach (Transform c in group)
                    {
                        if (string.Equals(c.name, key, StringComparison.OrdinalIgnoreCase))
                        {
                            buttons.Add(c);
                            slots.Add(c.GetSiblingIndex());
                            break;
                        }
                    }
                }
                if (buttons.Count < 2) return;
                slots.Sort();

                bool ok = true;
                for (int i = 0; i < buttons.Count; i++)
                {
                    if (buttons[i].GetSiblingIndex() != slots[i]) { ok = false; break; }
                }
                if (ok) return;

                // ほかの子 (タイトルなど) の位置は変えず、ボタン同士だけ入れ替える
                for (int i = 0; i < buttons.Count; i++)
                {
                    buttons[i].SetSiblingIndex(slots[i]);
                }
                List<string> after = new List<string>();
                foreach (Transform c in group) after.Add(c.name);
                UnityEngine.Debug.Log("[RoundsJPSettings] メインメニューを並べ直しました: " + string.Join(", ", after.ToArray()));
            }
            catch (Exception e)
            {
                nextCheck = float.MaxValue;
                UnityEngine.Debug.LogError("[RoundsJPSettings] メニュー順の修正を停止: " + e);
            }
        }
    }

    // =====================================================================
    //  ロビーのルールパネル
    //  RWF のロビー (ローカル / オンライン共通の、キャラ選択・準備OK の画面) が開いている間、
    //  画面右上に今のルールを出す。ホストは ◀ ▶ で変えられ、変えたら全員に送って準備OKを解除する。
    //  ロビー画面の部品構成に依存しないよう、自分専用の Canvas に作る。
    // =====================================================================
    internal static class LobbyPanel
    {
        private class Row
        {
            public string label;
            public Func<string> value;
            public Action<int> change; // -1 / +1
            public TextMeshProUGUI valueText;
            public GameObject buttons;
            public string shown;
        }

        private static GameObject canvasGo;
        private static TextMeshProUGUI hostNote;
        private static RectTransform panelRect;
        private static readonly List<Row> rows = new List<Row>();
        private static Type roomType;
        private static bool roomTypeSearched = false;
        private static float nextSync = 0f;
        private static bool failed = false;

        private static float nextLobbyCheck = 0f;
        private static bool lobbyOpenCached = false;

        // オンライン: RWF の PrivateRoomHandler / ローカル: ゲーム本体のキャラ選択 (CharacterSelectionInstance)
        private static bool LobbyOpen()
        {
            if (Time.unscaledTime < nextLobbyCheck) return lobbyOpenCached;
            nextLobbyCheck = Time.unscaledTime + 0.25f;
            lobbyOpenCached = OnlineLobbyOpen() || LocalLobbyOpen() || GameOverOpen();
            return lobbyOpenCached;
        }

        // 決着後の「続ける / リマッチ / 終了」を待っている間 (RWF.RoundEndHandler.waitingForHost)
        private static Type endType;
        private static bool endTypeSearched = false;
        private static bool GameOverOpen()
        {
            if (!endTypeSearched)
            {
                endTypeSearched = true;
                endType = AccessTools.TypeByName("RWF.RoundEndHandler");
            }
            if (endType == null) return false;
            object inst = AccessTools.Field(endType, "instance").GetValue(null);
            if (inst == null || (inst as UnityEngine.Object) == null) return false;
            return (bool)AccessTools.Field(endType, "waitingForHost").GetValue(inst);
        }

        private static bool OnlineLobbyOpen()
        {
            if (!roomTypeSearched)
            {
                roomTypeSearched = true;
                roomType = AccessTools.TypeByName("RWF.PrivateRoomHandler");
            }
            if (roomType == null) return false;
            object inst = AccessTools.Field(roomType, "instance").GetValue(null);
            if (inst == null || (inst as UnityEngine.Object) == null) return false;
            return (bool)AccessTools.Property(roomType, "IsOpen").GetValue(inst, null);
        }

        private static bool LocalLobbyOpen()
        {
            foreach (CharacterSelectionInstance c in UnityEngine.Object.FindObjectsOfType<CharacterSelectionInstance>())
            {
                if (c != null && c.isActiveAndEnabled) return true;
            }
            return false;
        }

        private static void UnreadyAll()
        {
            try
            {
                object inst = AccessTools.Field(roomType, "instance").GetValue(null);
                if (inst != null) AccessTools.Method(roomType, "UnreadyAllPlayers").Invoke(inst, null);
            }
            catch (Exception) { }
        }

        internal static void Tick()
        {
            if (failed) return;
            try
            {
                bool show = Plugin.LobbyPanelConfig.Value && LobbyOpen();
                if (!show)
                {
                    if (canvasGo != null && canvasGo.activeSelf) canvasGo.SetActive(false);
                    return;
                }
                if (canvasGo == null) Build();
                if (!canvasGo.activeSelf) canvasGo.SetActive(true);

                bool host = Plugin.IsHostOrOffline();
                if (host) Plugin.LoadLocalValues();
                foreach (Row r in rows)
                {
                    string v = r.value();
                    if (v != r.shown) { r.shown = v; r.valueText.text = v; }
                    if (r.buttons.activeSelf != host) r.buttons.SetActive(host);
                }
                if (hostNote.gameObject.activeSelf == host) { hostNote.gameObject.SetActive(!host); panelRect.sizeDelta = new Vector2(620f, host ? 330f : 360f); }

                // ホストは2秒おきに全員へ送り直す (あとから入った人にも確実に届くように)
                if (host && Time.unscaledTime > nextSync)
                {
                    nextSync = Time.unscaledTime + 2f;
                    Plugin.SendSettingsToOthers();
                }
            }
            catch (Exception e)
            {
                failed = true;
                if (canvasGo != null) canvasGo.SetActive(false);
                UnityEngine.Debug.LogError("[RoundsJPSettings] ロビーのルールパネルを停止: " + e);
            }
        }

        private static void Changed()
        {
            Plugin.LoadLocalValues();
            Plugin.SendSettingsToOthers();
            UnreadyAll();
        }

        private static TMP_FontAsset LatinFont()
        {
            foreach (TMP_FontAsset f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                try
                {
                    if (f != null && f.HasCharacter('A', true, false) && f.HasCharacter('<', true, false) && f.HasCharacter('0', true, false)) return f;
                }
                catch (Exception) { }
            }
            return null;
        }

        private static TextMeshProUGUI MakeText(Transform parent, string text, Vector2 pos, Vector2 size, float fontSize, TextAlignmentOptions align, TMP_FontAsset font)
        {
            GameObject go = new GameObject("Text", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            TextMeshProUGUI t = go.AddComponent<TextMeshProUGUI>();
            if (font != null) t.font = font;
            t.fontSize = fontSize;
            t.alignment = align;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Overflow;
            t.color = Color.white;
            t.raycastTarget = false;
            t.richText = false; // "<" ">" をタグとして解釈させない
            t.text = text;
            return t;
        }

        private static void MakeButton(Transform parent, string label, Vector2 pos, TMP_FontAsset font, UnityEngine.Events.UnityAction onClick)
        {
            GameObject go = new GameObject("Button", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = new Vector2(44f, 40f);
            Image img = go.AddComponent<Image>();
            img.color = new Color(1f, 1f, 1f, 0.15f);
            Button b = go.AddComponent<Button>();
            ColorBlock cb = b.colors;
            cb.highlightedColor = new Color(1f, 0.6f, 0.1f, 1f);
            cb.pressedColor = new Color(1f, 0.45f, 0f, 1f);
            b.colors = cb;
            b.onClick.AddListener(onClick);
            TextMeshProUGUI t = MakeText(go.transform, label, Vector2.zero, new Vector2(44f, 40f), 30f, TextAlignmentOptions.Center, font);
        }

        private static void AddRow(Transform panel, TMP_FontAsset latin, string label, Func<string> value, Action<int> change)
        {
            float y = -70f - rows.Count * 50f;
            Row r = new Row();
            r.label = label;
            r.value = value;
            r.change = change;
            TextMeshProUGUI lt = MakeText(panel, label, new Vector2(20f, y), new Vector2(400f, 40f), 26f, TextAlignmentOptions.MidlineLeft, latin);
            lt.enableAutoSizing = true; // 長い訳語はボタンに重ならないよう縮める
            lt.fontSizeMin = 16f;
            lt.fontSizeMax = 26f;
            lt.overflowMode = TextOverflowModes.Ellipsis;
            r.valueText = MakeText(panel, "", new Vector2(475f, y), new Vector2(80f, 40f), 30f, TextAlignmentOptions.Center, latin);
            r.buttons = new GameObject("Buttons", typeof(RectTransform));
            r.buttons.transform.SetParent(panel, false);
            RectTransform brt = r.buttons.GetComponent<RectTransform>();
            brt.anchorMin = brt.anchorMax = new Vector2(0f, 1f);
            brt.pivot = new Vector2(0f, 1f);
            brt.anchoredPosition = Vector2.zero;
            brt.sizeDelta = Vector2.zero;
            MakeButton(r.buttons.transform, "<", new Vector2(430f, y), latin, delegate { r.change(-1); Changed(); });
            MakeButton(r.buttons.transform, ">", new Vector2(555f, y), latin, delegate { r.change(+1); Changed(); });
            rows.Add(r);
        }

        private static void Build()
        {
            TMP_FontAsset latin = LatinFont();

            canvasGo = new GameObject("RoundsJPSettings_LobbyRules");
            UnityEngine.Object.DontDestroyOnLoad(canvasGo);
            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;
            CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<GraphicRaycaster>();

            GameObject panelGo = new GameObject("Panel", typeof(RectTransform));
            panelGo.transform.SetParent(canvasGo.transform, false);
            RectTransform prt = panelGo.GetComponent<RectTransform>();
            prt.anchorMin = prt.anchorMax = new Vector2(1f, 1f);
            prt.pivot = new Vector2(1f, 1f);
            prt.anchoredPosition = new Vector2(-24f, -24f);
            prt.sizeDelta = new Vector2(620f, 360f);
            panelRect = prt;
            Image bg = panelGo.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.6f);
            bg.raycastTarget = false;
            Transform panel = panelGo.transform;

            MakeText(panel, "RULES", new Vector2(20f, -14f), new Vector2(300f, 46f), 34f, TextAlignmentOptions.MidlineLeft, latin);
            hostNote = MakeText(panel, "Only the host can change these", new Vector2(20f, -318f), new Vector2(580f, 32f), 20f, TextAlignmentOptions.MidlineLeft, latin);

            AddRow(panel, latin, "Cards to pick per round", delegate { return Plugin.picks.ToString(); },
                delegate (int d) { Plugin.PicksConfig.Value = Mathf.Clamp(Plugin.PicksConfig.Value + d, 0, Plugin.MaxPicks); });
            AddRow(panel, latin, "Cards to choose from", delegate { return Plugin.draws.ToString(); },
                delegate (int d) { Plugin.DrawsConfig.Value = Mathf.Clamp(Plugin.DrawsConfig.Value + d, 1, Plugin.MaxDraws); });
            AddRow(panel, latin, "Points to win a round", delegate { return Plugin.points.ToString(); },
                delegate (int d) { Plugin.PointsConfig.Value = Mathf.Clamp(Plugin.PointsConfig.Value + d, 1, 10); });
            AddRow(panel, latin, "Rounds to win the game", delegate { return Plugin.rounds.ToString(); },
                delegate (int d) { Plugin.RoundsConfig.Value = Mathf.Clamp(Plugin.RoundsConfig.Value + d, 1, 20); });
            AddRow(panel, latin, "Fixed starting sides", delegate { return Plugin.fixedSides ? "ON" : "OFF"; },
                delegate (int d) { Plugin.FixedSidesConfig.Value = !Plugin.FixedSidesConfig.Value; });
        }
    }

    // =====================================================================
    //  開始サイドの固定
    //  RWF は GeneralizedSpawnPositions.GetSpawnDictionary で毎ラウンドチーム順をシャッフルするので、
    //  どのチームが左右どちらから始まるかが毎回変わる。
    //  RWF が決めたスポーン位置の「まとまり」はそのまま使い、チームの割り当てだけを
    //  チーム番号の小さい順に左から並べ直す。チーム内はプレイヤー番号の小さい順に左から。
    //  まとまりの人数とチームの人数が合わないときは RWF の結果をそのまま使う。
    //  この処理はホストだけで走り、結果は RWF が全員に送るので、オンラインではホストの設定になる。
    // =====================================================================
    [HarmonyPatch]
    internal class GeneralizedSpawnPositions_Patch
    {
        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static System.Reflection.MethodBase TargetMethod()
        {
            Type t = AccessTools.TypeByName("RWF.Algorithms.GeneralizedSpawnPositions");
            return t == null ? null : AccessTools.Method(t, "GetSpawnDictionary");
        }

        private static void Postfix(Dictionary<Player, Vector2> __result)
        {
            if (!Plugin.fixedSides || __result == null || __result.Count < 2)
            {
                return;
            }
            try
            {
                // RWF が作ったチームごとの位置のまとまり
                Dictionary<int, List<Vector2>> groupByTeam = new Dictionary<int, List<Vector2>>();
                foreach (KeyValuePair<Player, Vector2> kv in __result)
                {
                    if (kv.Key == null) return;
                    int team = kv.Key.TeamID;
                    if (!groupByTeam.ContainsKey(team)) groupByTeam[team] = new List<Vector2>();
                    groupByTeam[team].Add(kv.Value);
                }
                if (groupByTeam.Count < 2) return;

                // まとまりを左 (平均 x が小さい) から順に、チームを番号順に
                List<List<Vector2>> groupsLeftToRight = groupByTeam.Values.OrderBy(g => g.Average(v => v.x)).ToList();
                List<int> teamsById = groupByTeam.Keys.OrderBy(id => id).ToList();

                for (int k = 0; k < teamsById.Count; k++)
                {
                    if (groupsLeftToRight[k].Count != groupByTeam[teamsById[k]].Count) return; // 人数が合わない
                }

                Dictionary<Player, Vector2> fixedSpawns = new Dictionary<Player, Vector2>();
                for (int k = 0; k < teamsById.Count; k++)
                {
                    int team = teamsById[k];
                    List<Vector2> positions = groupsLeftToRight[k].OrderBy(v => v.x).ToList();
                    List<Player> players = __result.Keys.Where(p => p.TeamID == team).OrderBy(p => p.PlayerID).ToList();
                    for (int i = 0; i < players.Count; i++)
                    {
                        fixedSpawns[players[i]] = positions[i];
                    }
                }
                foreach (KeyValuePair<Player, Vector2> kv in fixedSpawns)
                {
                    __result[kv.Key] = kv.Value;
                }
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogError("[RoundsJPSettings] 開始サイドの固定に失敗 (RWF の配置をそのまま使います): " + e);
            }
        }
    }

    // =====================================================================
    //  Pick N Cards
    // =====================================================================
    internal static class PickN
    {
        internal static bool lockPickQueue = false;
        internal static List<int> playerIDsToPick = new List<int>();
        internal static bool extraPicksInProgress = false;

        internal static IEnumerator ResetPickQueue(IGameModeHandler gm)
        {
            if (!extraPicksInProgress)
            {
                playerIDsToPick = new List<int>();
                lockPickQueue = false;
            }
            yield break;
        }

        internal static IEnumerator ExtraPicks(IGameModeHandler gm)
        {
            if (extraPicksInProgress || Plugin.picks <= 1 || playerIDsToPick.Count < 1)
            {
                yield break;
            }

            lockPickQueue = true;
            extraPicksInProgress = true;
            yield return Plugin.instance.WaitForSyncUp();

            for (int n = 0; n < Plugin.picks - 1; n++)
            {
                yield return Plugin.instance.WaitForSyncUp();
                for (int i = 0; i < playerIDsToPick.Count; i++)
                {
                    yield return Plugin.instance.WaitForSyncUp();
                    int playerID = playerIDsToPick[i];
                    yield return GameModeManager.TriggerHook(GameModeHooks.HookPlayerPickStart);
                    CardChoiceVisuals.instance.Show(playerID, true);
                    yield return CardChoice.instance.DoPick(1, playerID, PickerType.Player);
                    yield return new WaitForSecondsRealtime(0.1f);
                    yield return GameModeManager.TriggerHook(GameModeHooks.HookPlayerPickEnd);
                    yield return new WaitForSecondsRealtime(0.1f);
                }
            }

            CardChoiceVisuals.instance.Hide();
            extraPicksInProgress = false;
        }
    }

    [HarmonyPatch(typeof(CardChoiceVisuals), "Show")]
    [HarmonyPriority(Priority.First)]
    internal class CardChoiceVisuals_Show_Patch
    {
        private static bool Prefix()
        {
            return Plugin.picks != 0;
        }
    }

    [HarmonyPatch(typeof(CardChoice), "DoPick")]
    [HarmonyPriority(Priority.First)]
    internal class CardChoice_DoPick_Patch
    {
        private static bool Prefix()
        {
            return Plugin.picks != 0;
        }

        private static void Postfix(int picketIDToSet)
        {
            if (!PickN.lockPickQueue && !PickN.playerIDsToPick.Contains(picketIDToSet))
            {
                PickN.playerIDsToPick.Add(picketIDToSet);
            }
        }
    }

    // =====================================================================
    //  Draw N Cards
    // =====================================================================
    internal static class DrawN
    {
        // 標準 (5枚) から一度でも変えたら true。標準のままならゲーム本来の配置を一切いじらない。
        internal static bool layoutModified = false;

        private const float arc_A = 0.2102040816f;
        private const float arc_B = 1.959183674f;
        private const float arc_C = -1.959183674f;
        private const float Harc_A = 1f;
        private const float Harc_B = 2f;
        private const float Harc_C = -1.7f;
        private const float xC = 0.5f;
        private const float yC = 0.5f;
        private const float absMaxX = 0.85f;
        private const float defMaxXWorld = 25f;
        internal const float z = -5f;
        private const float maxPhi = 15f;

        internal static bool Active
        {
            get { return Plugin.draws != 5 || layoutModified; }
        }

        private static float Arc(float x, float offset)
        {
            if (offset == 0f)
            {
                return arc_C * x * x + arc_B * x + arc_A + offset;
            }
            else if (offset < 0f)
            {
                return -Mathf.Sqrt(1 + (Harc_B * Harc_B) * Mathf.Pow(x - xC, 2f) / (Harc_A * Harc_A)) - Harc_C + offset;
            }
            else
            {
                return -Mathf.Sqrt(1 + (Harc_B * Harc_B) * Mathf.Pow(x - xC, 2f) / (2f * Harc_A * Harc_A)) - Harc_C + offset;
            }
        }

        internal static List<Vector3> GetPositions(int N, float offset)
        {
            if (N <= 1)
            {
                return new List<Vector3> { new Vector3(xC, yC, z) };
            }
            if (N == 3)
            {
                offset -= 0.025f;
            }
            else if (N > Plugin.MaxDraws / 2)
            {
                int N1 = Mathf.RoundToInt(N / 2);
                int N2 = N - N1;
                int k1 = Math.Max(N1, N2);
                int k2 = Math.Min(N1, N2);
                List<Vector3> p1 = GetPositions(k1, offset - 0.16f);
                List<Vector3> p2 = GetPositions(k2, offset + 0.125f);
                return p1.Concat(p2).ToList();
            }

            float maxX = absMaxX;
            if (N < 4)
            {
                maxX = 0.75f;
            }
            else
            {
                maxX = Mathf.Clamp(maxX + 0.025f * (N - 5), maxX, 0.925f);
            }

            List<float> xs = new List<float>();
            if (N % 2 != 0)
            {
                xs.Add(xC);
                int k = (N - 1) / 2;
                float step = (maxX - xC) / k;
                float x = xC;
                for (int i = 0; i < k; i++)
                {
                    x += step;
                    xs.Add(x);
                    xs.Add(2f * xC - x);
                }
            }
            else
            {
                float xInit = 1f - maxX;
                float step = (maxX - xInit) / (N - 1);
                float x = xInit;
                for (int i = 0; i < N; i++)
                {
                    xs.Add(x);
                    x += step;
                }
            }
            xs.Sort();

            List<Vector3> positions = new List<Vector3>();
            foreach (float x in xs)
            {
                positions.Add(new Vector3(x, Arc(x, offset), z));
            }
            return positions;
        }

        internal static Vector3 GetScale(int N)
        {
            float factor = 1.04f * XWorldPoint(absMaxX) / defMaxXWorld;
            if (N == 5)
            {
                return Vector3.one * factor;
            }
            else if (N < 5)
            {
                return Vector3.one * factor * (1f + 1f / (2f * N));
            }
            else if (N > Plugin.MaxDraws / 2)
            {
                return Vector3.one * factor * Mathf.Clamp(5f / (N / 2 + 2), 3f / 5f, 1f);
            }
            else
            {
                return Vector3.one * factor * Mathf.Clamp(5f / (N - 1), 3f / 5f, 1f);
            }
        }

        internal static List<Quaternion> GetRotations(List<Vector3> screenPositions)
        {
            List<Quaternion> rotations = new List<Quaternion>();
            foreach (Vector3 pos in screenPositions)
            {
                rotations.Add(Quaternion.Euler(0f, 0f, (-maxPhi / (absMaxX - xC)) * (pos.x - xC)));
            }
            return rotations;
        }

        private static Camera Cam()
        {
            return MainCam.instance.transform.GetComponent<Camera>();
        }

        internal static Vector3 WorldPoint(Vector3 v)
        {
            v.x *= Screen.width;
            v.y *= Screen.height;
            Vector3 w = Cam().ScreenToWorldPoint(v);
            w.z = z;
            return w;
        }

        private static float XWorldPoint(float x)
        {
            return WorldPoint(new Vector3(x, 0f, 0f)).x;
        }
    }

    // ピック開始ごとにカード置き場(children)を枚数に合わせて作り直す
    [HarmonyPatch(typeof(CardChoice), "StartPick")]
    internal class CardChoice_StartPick_Patch
    {
        private static GameObject cardVis = null;

        private static void Prefix(CardChoice __instance)
        {
            if (!DrawN.Active)
            {
                return;
            }
            DrawN.layoutModified = true;

            Transform[] current = (Transform[])AccessTools.Field(typeof(CardChoice), "children").GetValue(__instance);
            if (cardVis == null)
            {
                cardVis = current[0].gameObject;
            }
            foreach (Transform child in current)
            {
                if (child != null && child.gameObject != cardVis)
                {
                    UnityEngine.Object.Destroy(child.gameObject);
                }
            }

            int n = Plugin.draws;
            List<Vector3> screen = DrawN.GetPositions(n, 0f);
            List<Quaternion> rotations = DrawN.GetRotations(screen);
            Vector3 scale = DrawN.GetScale(n);

            List<Transform> children = new List<Transform>();
            cardVis.transform.position = DrawN.WorldPoint(screen[0]);
            cardVis.transform.rotation = rotations[0];
            cardVis.transform.localScale = scale;
            children.Add(cardVis.transform);

            for (int i = 1; i < n; i++)
            {
                GameObject newChild = UnityEngine.Object.Instantiate(cardVis, DrawN.WorldPoint(screen[i]), rotations[i], __instance.transform);
                newChild.name = children.Count.ToString();
                children.Add(newChild.transform);
            }

            AccessTools.Field(typeof(CardChoice), "children").SetValue(__instance, children.ToArray());
        }
    }

    // 出てきたカードの大きさを枚数に合わせる
    [HarmonyPatch(typeof(CardChoice), "Spawn")]
    internal class CardChoice_Spawn_Patch
    {
        private static void Postfix(GameObject __result)
        {
            if (!DrawN.Active || __result == null)
            {
                return;
            }
            __result.transform.localScale = DrawN.GetScale(Plugin.draws);
            PhotonView view = __result.GetComponent<PhotonView>();
            if (view != null)
            {
                NetworkingManager.RPC_Others(typeof(CardChoice_Spawn_Patch), "RPCO_ScaleCard", new object[] { view.ViewID });
            }
        }

        [UnboundRPC]
        private static void RPCO_ScaleCard(int viewID)
        {
            PhotonView view = PhotonView.Find(viewID);
            if (view != null)
            {
                view.gameObject.transform.localScale = DrawN.GetScale(Plugin.draws);
            }
        }
    }

    // カードが画面左側にあるときに腕の向きが崩れないようにする (Draw N Cards と同じ修正)
    [HarmonyPatch(typeof(CardChoiceVisuals), "Update")]
    internal class CardChoiceVisuals_Update_Patch
    {
        private static bool Prefix(CardChoiceVisuals __instance, bool ___isShowinig,
            ref Vector3 ___leftHandVel, ref Vector3 ___rightHandVel, Vector3 ___leftHandRestPos, Vector3 ___rightHandRestPos)
        {
            if (!DrawN.Active)
            {
                return true;
            }
            if (!___isShowinig || Time.unscaledDeltaTime > 0.1f)
            {
                return false;
            }
            if (__instance.currentCardSelected >= __instance.cardParent.transform.childCount || __instance.currentCardSelected < 0)
            {
                return false;
            }
            if (float.IsNaN(__instance.rightHandTarget.position.x) || float.IsNaN(__instance.rightHandTarget.position.y))
            {
                __instance.rightHandTarget.position = Vector3.zero;
                ___rightHandVel = Vector3.zero;
            }
            if (float.IsNaN(__instance.leftHandTarget.position.x) || float.IsNaN(__instance.leftHandTarget.position.y))
            {
                __instance.leftHandTarget.position = Vector3.zero;
                ___leftHandVel = Vector3.zero;
            }

            GameObject selected = __instance.cardParent.transform.GetChild(__instance.currentCardSelected).gameObject;
            Vector3 target = selected.transform.GetChild(0).position;
            float dt = Time.unscaledDeltaTime;
            if (target.x < 0f)
            {
                ___leftHandVel += (target - __instance.leftHandTarget.position) * __instance.spring * dt;
                ___leftHandVel -= ___leftHandVel * dt * __instance.drag;
                ___rightHandVel += (___rightHandRestPos - __instance.rightHandTarget.position) * __instance.spring * dt * 0.5f;
                ___rightHandVel -= ___rightHandVel * dt * __instance.drag * 0.5f;
                ___rightHandVel += __instance.sway * new Vector3(-0.5f + Mathf.PerlinNoise(Time.unscaledTime * __instance.swaySpeed, 0f), -0.5f + Mathf.PerlinNoise(Time.unscaledTime * __instance.swaySpeed + 100f, 0f), 0f) * dt;
                __instance.shieldGem.transform.position = __instance.rightHandTarget.position;
                if (__instance.framesToSnap > 0)
                {
                    __instance.leftHandTarget.position = target;
                }
            }
            else
            {
                ___rightHandVel += (target - __instance.rightHandTarget.position) * __instance.spring * dt;
                ___rightHandVel -= ___rightHandVel * dt * __instance.drag;
                ___leftHandVel += (___leftHandRestPos - __instance.leftHandTarget.position) * __instance.spring * dt * 0.5f;
                ___leftHandVel -= ___leftHandVel * dt * __instance.drag * 0.5f;
                ___leftHandVel += __instance.sway * new Vector3(-0.5f + Mathf.PerlinNoise(Time.unscaledTime * __instance.swaySpeed, Time.unscaledTime * __instance.swaySpeed), -0.5f + Mathf.PerlinNoise(Time.unscaledTime * __instance.swaySpeed + 100f, Time.unscaledTime * __instance.swaySpeed + 100f), 0f) * dt;
                __instance.shieldGem.transform.position = __instance.leftHandTarget.position;
                if (__instance.framesToSnap > 0)
                {
                    __instance.rightHandTarget.position = target;
                }
            }
            __instance.framesToSnap--;
            __instance.leftHandTarget.position += ___leftHandVel * dt;
            __instance.rightHandTarget.position += ___rightHandVel * dt;
            return false;
        }
    }

    // =====================================================================
    //  決着後の「続ける」
    //  RWF は「続ける」で勝利までのラウンド数を +2 するだけで、ゲームの開始処理を通らない。
    //  決着画面のルールパネルで変えた値を使うため、
    //    - 勝利までのラウンド数: 今の値 + パネルの値 (もう1試合分続ける)
    //    - ラウンド勝利のポイント数: パネルの値
    //  にする。カードの枚数・候補の数・開始サイドは次のピック/ラウンドからそのまま効く。
    //  「リマッチ」はゲームの開始処理 (GameStart) を通るので、そこで普通に反映される。
    //  この RPC は全員で走り、値はホストから同期済みのものを使う。
    // =====================================================================
    [HarmonyPatch]
    internal class RoundEndHandler_Continue_Patch
    {
        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static System.Reflection.MethodBase TargetMethod()
        {
            Type t = AccessTools.TypeByName("RWF.RoundEndHandler");
            return t == null ? null : AccessTools.Method(t, "Continue");
        }

        private static void Prefix(out int __state)
        {
            __state = -1;
            try
            {
                IGameModeHandler gm = GameModeManager.CurrentHandler;
                if (gm != null && gm.Settings != null && gm.Settings.ContainsKey("roundsToWinGame"))
                {
                    __state = (int)gm.Settings["roundsToWinGame"];
                }
            }
            catch (Exception) { }
        }

        private static void Postfix(int __state)
        {
            try
            {
                IGameModeHandler gm = GameModeManager.CurrentHandler;
                if (gm == null || gm.Settings == null) return;
                if (__state > 0 && gm.Settings.ContainsKey("roundsToWinGame"))
                {
                    gm.ChangeSetting("roundsToWinGame", __state + Plugin.rounds);
                }
                if (gm.Settings.ContainsKey("pointsToWinRound"))
                {
                    gm.ChangeSetting("pointsToWinRound", Plugin.points);
                }
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogError("[RoundsJPSettings] 「続ける」の設定反映に失敗: " + e);
            }
        }
    }

    // =====================================================================
    //  UnboundLib のコミュニティリンク (画面右下の Discord / Thunderstore) を出さない
    //  メインメニューを開くたびに MainMenuLinks.AddLinks がリンクを作って表示するので、
    //  それを止める。リンクは案内用で、mod の動作には関係しない。
    // =====================================================================
    [HarmonyPatch]
    internal class MainMenuLinks_AddLinks_Patch
    {
        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static System.Reflection.MethodBase TargetMethod()
        {
            Type t = AccessTools.TypeByName("UnboundLib.Utils.UI.MainMenuLinks");
            return t == null ? null : AccessTools.Method(t, "AddLinks");
        }

        private static bool Prefix()
        {
            return Plugin.HideLinksConfig == null || !Plugin.HideLinksConfig.Value;
        }
    }

    // =====================================================================
    //  バニラのバグ修正: 1文字のカード名 (日本語の「毒」など) を取ると止まる
    //
    //  CardBar.AddCard は画面上部の取得カード一覧の略称を作るため
    //  CardName.Substring(0, 2) を無条件に呼ぶ。名前が1文字だと例外になり、
    //  CardChoice.Pick がピック終了の RPC を送る前に中断される。
    //  その結果カード効果だけ付いてピックが終わらず、もう1枚選べてしまう。
    //  Substring を、長さが足りなければ短く切る安全版に差し替える。
    // =====================================================================
    [HarmonyPatch(typeof(CardBar), "AddCard")]
    internal class CardBar_AddCard_Patch
    {
        public static string SafeSubstring(string s, int start, int length)
        {
            if (s == null)
            {
                return "?";
            }
            if (start >= s.Length)
            {
                return s.Length > 0 ? s : "?";
            }
            return s.Substring(start, Math.Min(length, s.Length - start));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            System.Reflection.MethodInfo substring = AccessTools.Method(typeof(string), "Substring", new Type[] { typeof(int), typeof(int) });
            System.Reflection.MethodInfo safe = AccessTools.Method(typeof(CardBar_AddCard_Patch), "SafeSubstring");
            foreach (CodeInstruction ins in instructions)
            {
                if (ins.Calls(substring))
                {
                    yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call, safe);
                }
                else
                {
                    yield return ins;
                }
            }
        }
    }

    // =====================================================================
    //  日本語化
    // =====================================================================
    internal static class JP
    {
        private static readonly Dictionary<string, string> exact = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // ゲームモード
            { "Team Deathmatch", "チームデスマッチ" },
            { "Deathmatch", "デスマッチ" },
            { "Team Deathmatch. Last team standing wins.", "チームデスマッチ：最後まで残ったチームの勝ち|チームデスマッチ：最後のチームが勝利" },
            { "Free For All Deathmatch. Last player standing wins.", "バトルロイヤル：最後まで残ったプレイヤーの勝ち|バトルロイヤル：最後のプレイヤーが勝利" },
            { "GAMEMODE", "ゲームモード" },
            { "ROUNDS WITH FRIENDS", "ROUNDS WITH FRIENDS" },
            // 試合
            { "VICTORY!", "勝利！" },
            { "REMATCH?", "リマッチ？|リマッチ" },
            { "REMATCH", "リマッチ" },
            { "CONTINUE", "続ける" },
            { "EXIT", "やめる" },
            { "LETS GOO!", "いくぞ！|ファイト！" },
            { "FIGHT", "ファイト" },
            { "POINT TO", "ポイント獲得|ポイント" },
            // ロビー
            { "READY", "準備OK" },
            { "JOIN/READY", "参加 / 準備OK" },
            { "UNREADY/LEAVE", "準備解除 / 退出" },
            { "LOCKED", "ロック中" },
            { "CHANGE TEAM", "チーム変更|チームを選ぶ" },
            { "CHANGE FACE", "顔を変更|フェイスを選ぶ" },
            { "Select face", "顔を選ぶ|フェイスを選ぶ" },
            { "EDITING", "編集中" },
            { "TO EDIT", "で編集" },
            { "[E] TO EDIT", "[E] で編集" },
            { "INVITE", "招待" },
            { "Invite friend", "フレンドを招待" },
            { "IN GAME", "ゲーム中" },
            { "CONNECTING...", "接続中..." },
            { "BACK", "戻る" },
            { "Keybinds", "操作" },
            { "Move", "移動" },
            { "Left/right", "左右" },
            { "Switch", "切り替え|スイッチ" },
            { "Interact", "決定|OK" },
            { "Increase Team ID", "チーム番号 +|次のチーム" },
            { "Descrease Team ID", "チーム番号 -|前のチーム" },
            { "Exit Player Menu", "プレイヤーメニューを閉じる|プレイヤーメニューから戻る|戻る" },
            { "Show keybind hints in menus", "メニューに操作ヒントを表示" },
            // この mod の設定メニュー
            { "RWF JP SETTINGS", "RWF 日本語設定|RWF 日本語オプション" },
            { "Online games use the host's settings", "オンラインではホストの設定が使われます|オンラインではホストのオプション" },
            { "Cards to pick per round", "1回に取れるカードの枚数|1回に取れるカードの数" },
            { "Cards to choose from", "カード候補の枚数|表示するカードの数" },
            { "Points to win a round", "ラウンドを取るのに必要なポイント|ラウンド勝利のポイント数" },
            { "Rounds to win the game", "勝利に必要なラウンド数|勝利までのラウンド数" },
            { "Translate to Japanese", "英語表示を日本語にする|日本語で表示する" },
            { "Fixed starting sides", "開始サイドを固定する|チームの左右を固定|毎ラウンド同じ左右から始める|チームの左右を入れかえない|左右を入れかえない|チームの左右：ランダムをオフ" },
            { "RULES", "ゲーム設定|ルール" },
            { "Only the host can change these", "ホストだけが変えられます|ホストのオプション" },
            { "ON", "オン" },
            { "OFF", "オフ" },
            // UnboundLib
            { "MODS", "MOD" },
            { "LOCAL", "ローカル" },
            { "Toggle Cards", "カードのオン/オフ" },
            { "Toggle Levels", "マップのオン/オフ" },
            { "CREDITS", "クレジット" },
        };

        private static readonly Dictionary<string, string> colors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Orange", "オレンジ" }, { "Blue", "ブルー" }, { "Red", "レッド" }, { "Green", "グリーン" },
            { "Yellow", "イエロー" }, { "Purple", "パープル" }, { "Magenta", "マゼンタ" }, { "Cyan", "シアン" },
            { "Tangerine", "タンジェリン" }, { "Light Blue", "ライトブルー" }, { "Peach", "ピーチ" }, { "Lime", "ライム" },
            { "Light Yellow", "ライトイエロー" }, { "Orchid", "オーキッド" }, { "Aquamarine", "アクアマリン" },
            { "Dark Orange", "ダークオレンジ" }, { "Pink", "ピンク" },
        };

        private static readonly Regex missingTranslation = new Regex(@"^No translation found for '(.+)' in (\S+)$", RegexOptions.Compiled);
        private static readonly Regex waitingFor = new Regex(@"^WAITING FOR (.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex pointTo = new Regex(@"^POINT TO ?(TEAMS?)? ?(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex teamColor = new Regex(@"^TEAM (.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex keyHint = new Regex(@"^(.+?) TO (.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Dictionary<string, string> hintActions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "JOIN/READY", "参加 / 準備OK" },
            { "SELECT FACE", "顔を選ぶ|フェイスを選ぶ" },
            { "SELECT TEAM", "チームを選ぶ" },
            { "INTERACT", "決定|OK" },
            { "EXIT PLAYER MENU", "プレイヤーメニューを閉じる|プレイヤーメニューから戻る|戻る" },
            { "EDIT", "編集" },
        };
        private static readonly Dictionary<string, string> hintKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "LEFT/RIGHT", "左右" },
        };
        private static readonly Regex teamNumber =new Regex(@"^Team (\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static string Color(string name)
        {
            string jp;
            return colors.TryGetValue(name.Trim(), out jp) ? jp : name;
        }

        internal static string Translate(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 120)
            {
                return s;
            }
            string trimmed = s.Trim();
            string jp;
            if (exact.TryGetValue(trimmed, out jp))
            {
                return jp;
            }

            Match m = missingTranslation.Match(trimmed);
            if (m.Success)
            {
                return Translate(m.Groups[1].Value);
            }
            m = waitingFor.Match(trimmed);
            if (m.Success)
            {
                return m.Groups[1].Value + " を待っています";
            }
            m = pointTo.Match(trimmed);
            if (m.Success && trimmed.StartsWith("POINT TO", StringComparison.OrdinalIgnoreCase))
            {
                string who = m.Groups[2].Value;
                if (who.Length == 0)
                {
                    return m.Groups[1].Success && m.Groups[1].Value.Length > 0 ? "チームにポイント" : "ポイント獲得|ポイント";
                }
                return (m.Groups[1].Value.Length > 0 ? "チーム " : "") + Color(who) + " にポイント";
            }
            // RWF の操作ヒント「[W/S] TO SELECT TEAM」→「[W/S]：チームを選ぶ」
            m = keyHint.Match(trimmed);
            if (m.Success)
            {
                string action;
                if (hintActions.TryGetValue(m.Groups[2].Value.Trim(), out action))
                {
                    string key = m.Groups[1].Value.Trim();
                    string keyJp;
                    if (hintKeys.TryGetValue(key, out keyJp)) key = keyJp;
                    List<string> outs = new List<string>();
                    foreach (string a in action.Split('|')) outs.Add(key + "：" + a);
                    return string.Join("|", outs.ToArray());
                }
            }
            m = teamNumber.Match(trimmed);
            if (m.Success)
            {
                return "チーム " + m.Groups[1].Value;
            }
            m = teamColor.Match(trimmed);
            if (m.Success && colors.ContainsKey(m.Groups[1].Value.Trim()))
            {
                return "チーム " + Color(m.Groups[1].Value);
            }
            if (colors.ContainsKey(trimmed))
            {
                return Color(trimmed);
            }
            return s;
        }

        // ---------- フォント ----------
        // ゲームは言語ごとにフォントを切り替えていて、日本語は NotoSansJP-Light SDF を使う。
        // このフォントはゲーム内で使う字だけを収めた部分フォントなので、訳語に使えない漢字がある。
        //  - 日本語にした文字は、フォントをゲーム標準の日本語フォントに差し替えて見た目を揃える
        //  - 訳語にフォントにない字が混ざっていたら、□ にせず英語のまま出す
        //  - 起動直後はフォントがまだ読み込まれていないので、見つかるまで1秒おきに探し直す
        internal static TMP_FontAsset japaneseFont = null;
        private static float nextSearchTime = 0f;
        private static int searchCount = 0;
        private static readonly List<TMP_Text> pending = new List<TMP_Text>();
        private static readonly Dictionary<string, bool> coverCache = new Dictionary<string, bool>();

        internal static bool HasJapanese(string s)
        {
            if (s == null) return false;
            foreach (char c in s)
            {
                if ((c >= '぀' && c <= 'ヿ') || (c >= '一' && c <= '鿿')) return true;
            }
            return false;
        }

        private static char FirstJapanese(string s)
        {
            if (s == null) return '\0';
            foreach (char c in s)
            {
                if ((c >= '぀' && c <= 'ヿ') || (c >= '一' && c <= '鿿')) return c;
            }
            return '\0';
        }

        private static bool FontHas(TMP_FontAsset f, char c)
        {
            try { return f != null && f.HasCharacter(c, true, true); }
            catch (Exception) { return false; }
        }

        private static string MissingChars(TMP_FontAsset f, string s)
        {
            string missing = "";
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c) || missing.IndexOf(c) >= 0) continue;
                if (!FontHas(f, c)) missing += c;
            }
            return missing;
        }

        private static bool JapaneseFontCovers(string s)
        {
            bool ok;
            if (!coverCache.TryGetValue(s, out ok))
            {
                ok = MissingChars(japaneseFont, s).Length == 0;
                coverCache[s] = ok;
            }
            return ok;
        }

        private static TMP_FontAsset FindJapaneseFont()
        {
            // 1) 名前に JP を含む読み込み済みフォント (ゲーム本体の NotoSansJP-Light SDF など)
            foreach (TMP_FontAsset f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (f != null && f.name.IndexOf("JP", StringComparison.OrdinalIgnoreCase) >= 0 && FontHas(f, 'ン'))
                {
                    return f;
                }
            }
            // 2) 画面上で日本語が出ている文字のフォント
            foreach (TMP_Text t in Resources.FindObjectsOfTypeAll<TMP_Text>())
            {
                if (t == null || t.font == null || pending.Contains(t)) continue;
                string s = t.text;
                char first = FirstJapanese(s);
                if (first != '\0' && FontHas(t.font, first) && FontHas(t.font, 'ン'))
                {
                    return t.font;
                }
            }
            return null;
        }

        // 訳語ごとに、ゲームの日本語フォントで出せない字をログに書き出す (訳語の調整用)
        private static void ReportMissing()
        {
            List<string> all = new List<string>(exact.Values);
            all.AddRange(colors.Values);
            all.Add("を待っています");
            all.Add("チームにポイント");
            int bad = 0;
            foreach (string entry in all.Distinct())
            {
                // 「第1候補|第2候補|...」のうち出せるものがあれば OK
                string[] candidates = entry.Split('|');
                bool any = false;
                foreach (string c in candidates)
                {
                    if (MissingChars(japaneseFont, c).Length == 0) { any = true; break; }
                }
                if (!any)
                {
                    bad++;
                    UnityEngine.Debug.Log("[RoundsJPSettings] フォントにない字: 「" + MissingChars(japaneseFont, entry.Replace("|", "")) + "」 in 「" + entry + "」");
                }
            }
            UnityEngine.Debug.Log("[RoundsJPSettings] 日本語フォント: " + japaneseFont.name + " / 英語のまま出す訳語: " + bad + " 件");
        }

        // set_text の直前に呼ぶ。表示する文字列を返し、必要ならフォントを差し替える。
        internal static string Process(TMP_Text text, string original)
        {
            string translated = Translate(original);
            if (translated == original)
            {
                return original; // 訳さない文字 (ゲーム本体の日本語表示など) には一切触らない
            }
            string[] candidates = translated.Split('|');
            if (!HasJapanese(candidates[0]))
            {
                return candidates[0];
            }
            if (japaneseFont == null)
            {
                // フォントが見つかるまでは英語のまま出し、あとで出し直す
                if (!pending.Contains(text)) pending.Add(text);
                return original;
            }
            // 候補を順に試し、ゲームの日本語フォントで全部出せる最初のものを使う
            foreach (string c in candidates)
            {
                if (JapaneseFontCovers(c))
                {
                    if (text.font != japaneseFont)
                    {
                        text.font = japaneseFont; // 見た目をゲーム標準の日本語フォントに揃える
                    }
                    return c;
                }
            }
            return original; // □ になるくらいなら英語のまま
        }

        // Plugin.Update から呼ぶ
        internal static void RetryPending()
        {
            if (pending.Count == 0 || Time.unscaledTime < nextSearchTime)
            {
                return;
            }
            nextSearchTime = Time.unscaledTime + 1f;
            try
            {
                if (japaneseFont == null)
                {
                    japaneseFont = FindJapaneseFont();
                    if (japaneseFont == null)
                    {
                        searchCount++;
                        if (searchCount == 10)
                        {
                            List<string> names = new List<string>();
                            foreach (TMP_FontAsset f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                            {
                                if (f != null) names.Add(f.name + (FontHas(f, 'ン') ? "(ン有)" : ""));
                            }
                            UnityEngine.Debug.LogWarning("[RoundsJPSettings] 日本語フォントが見つかりません。読み込み済みフォント: " + string.Join(", ", names.ToArray()));
                        }
                        return;
                    }
                    ReportMissing();
                }
                List<TMP_Text> list = new List<TMP_Text>(pending);
                pending.Clear();
                foreach (TMP_Text t in list)
                {
                    if (t == null) continue;
                    t.text = t.text; // set_text を通して翻訳とフォント差し替えをやり直す
                }
            }
            catch (Exception e)
            {
                pending.Clear();
                UnityEngine.Debug.LogError("[RoundsJPSettings] フォント調整に失敗: " + e);
            }
        }

        // ---------- 英字フォントの代わりのフォント ----------
        // 英字用フォント (Gravity など) の部品に、訳していない日本語が入ることがある。
        //   - ゲーム本体の日本語表示が英字フォントの部品に入る (オンラインの「招待」「戻る」など)
        //   - 日本語のプレイヤー名
        // 英字フォントには日本語の字がないので □ になる。
        // そこで英字フォントの代わりのフォント (fallback) に、
        //   1) ゲームの日本語フォント (見た目をそろえるため先に使う)
        //   2) OS の日本語フォント (部分フォントにない漢字用。プレイヤー名など)
        // を足す。日本語フォント自身には足さない (訳語の「出せる字か」の判定が変わらないように)。
        private static TMP_FontAsset osFont = null;
        private static bool osFontTried = false;
        private static readonly HashSet<int> patchedFonts = new HashSet<int>();
        private static float nextFallbackTime = 0f;
        private static bool fallbackBroken = false;

        private static readonly string[] osFontNames = {
            "YuGothM", "YuGothR", "meiryo", "msgothic", "BIZ-UDGothicR", "UDDigiKyokashoN-R",
            "NotoSansCJK-Regular", "NotoSansCJKjp-Regular", "NotoSansJP-Regular", "NotoSansCJK", "NotoSansJP",
            "SourceHanSans", "ipaexg", "ipag", "TakaoPGothic", "VL-PGothic", "VL-Gothic", "DroidSansFallback", "wqy-zenhei"
        };

        private static List<string> OsFontPaths()
        {
            List<string> paths = new List<string>();
            try { paths.AddRange(Font.GetPathsToOSFonts()); } catch (Exception) { }
            // Proton (Wine) では Linux 側のフォントが Z: から見える
            string[] linuxDirs = { @"Z:\usr\share\fonts", @"Z:\usr\local\share\fonts" };
            foreach (string d in linuxDirs)
            {
                try
                {
                    if (System.IO.Directory.Exists(d))
                    {
                        paths.AddRange(System.IO.Directory.GetFiles(d, "*.tt?", System.IO.SearchOption.AllDirectories));
                        paths.AddRange(System.IO.Directory.GetFiles(d, "*.otf", System.IO.SearchOption.AllDirectories));
                    }
                }
                catch (Exception) { }
            }
            return paths;
        }

        private static TMP_FontAsset LoadOsFont()
        {
            List<string> paths = OsFontPaths();
            foreach (string want in osFontNames)
            {
                foreach (string p in paths)
                {
                    string file = System.IO.Path.GetFileNameWithoutExtension(p);
                    if (file.IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try
                    {
                        Font f = new Font(p); // フルパスを渡すとファイルから読み込む
                        TMP_FontAsset a = TMP_FontAsset.CreateFontAsset(f);
                        if (a != null && FontHas(a, '漢') && FontHas(a, 'ン'))
                        {
                            a.name = "RoundsJPSettings OS JP (" + file + ")";
                            UnityEngine.Object.DontDestroyOnLoad(a);
                            UnityEngine.Debug.Log("[RoundsJPSettings] OS の日本語フォントを読み込みました: " + p);
                            return a;
                        }
                    }
                    catch (Exception e)
                    {
                        UnityEngine.Debug.LogWarning("[RoundsJPSettings] フォントを読み込めません: " + p + " (" + e.Message + ")");
                    }
                }
            }
            UnityEngine.Debug.LogWarning("[RoundsJPSettings] OS の日本語フォントが見つかりません (ゲームの日本語フォントにない漢字は □ のまま)");
            return null;
        }

        private static void AddFallback(TMP_FontAsset font, TMP_FontAsset fallback)
        {
            if (fallback == null || font == fallback) return;
            if (font.fallbackFontAssetTable == null) font.fallbackFontAssetTable = new List<TMP_FontAsset>();
            if (!font.fallbackFontAssetTable.Contains(fallback)) font.fallbackFontAssetTable.Add(fallback);
        }

        // Plugin.Update から呼ぶ。読み込まれた英字フォントに代わりのフォントを足す
        internal static void FallbackTick()
        {
            if (fallbackBroken || japaneseFont == null || Time.unscaledTime < nextFallbackTime) return;
            nextFallbackTime = Time.unscaledTime + 2f;
            try
            {
                if (!osFontTried)
                {
                    osFontTried = true;
                    osFont = LoadOsFont();
                }
                bool changed = false;
                foreach (TMP_FontAsset f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                {
                    if (f == null || f == japaneseFont || f == osFont) continue;
                    if (!patchedFonts.Add(f.GetInstanceID())) continue;
                    if (f.name.IndexOf("JP", StringComparison.OrdinalIgnoreCase) >= 0) continue; // 日本語フォントには足さない
                    AddFallback(f, japaneseFont);
                    AddFallback(f, osFont);
                    changed = true;
                }
                if (changed)
                {
                    // すでに □ で出ている文字を描き直す
                    foreach (TMP_Text t in UnityEngine.Object.FindObjectsOfType<TMP_Text>())
                    {
                        if (t != null && HasJapanese(t.text)) t.ForceMeshUpdate();
                    }
                }
            }
            catch (Exception e)
            {
                fallbackBroken = true;
                UnityEngine.Debug.LogError("[RoundsJPSettings] 代わりのフォントの設定に失敗: " + e);
            }
        }
    }

    [HarmonyPatch(typeof(TMP_Text), "text", MethodType.Setter)]
    internal class TMP_Text_SetText_Patch
    {
        private static bool broken = false;

        private static void Prefix(TMP_Text __instance, ref string value)
        {
            if (broken || Plugin.TranslateConfig == null || !Plugin.TranslateConfig.Value || value == null)
            {
                return;
            }
            // 翻訳で何か起きても、ゲームの文字表示は絶対に壊さない
            try
            {
                value = JP.Process(__instance, value);
            }
            catch (Exception e)
            {
                broken = true;
                UnityEngine.Debug.LogError("[RoundsJPSettings] 日本語化を停止しました: " + e);
            }
        }
    }
}
