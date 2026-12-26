// RoundsJPSettings - ROUNDS v1.1.2 + Rounds With Friends (Bknibb fork) 向け
//  - 1回のピックで取れるカード枚数 (Pick N Cards 相当)
//  - 表示されるカード候補の枚数 (Draw N Cards 相当)
//  - ラウンド取得に必要なポイント数 / 試合に勝つのに必要なラウンド数
//  - 上の4つをチームごとに上書きする非対称ルール (詳しくは DESIGN.md)
//  - 初心者向けの弾道予測線 (チームごとに ON/OFF できる)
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
using UnboundLib.Extensions;
using UnboundLib.GameModes;
using UnboundLib.Networking;
using UnboundLib.Utils.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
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
        public const string Version = "1.2.2";

        internal const int MaxPicks = 5;
        internal const int MaxDraws = 20;

        internal static Plugin instance;

        internal static ConfigEntry<int> PicksConfig;
        internal static ConfigEntry<int> DrawsConfig;
        internal static ConfigEntry<int> PointsConfig;
        internal static ConfigEntry<int> RoundsConfig;
        internal static ConfigEntry<bool> TranslateConfig;
        internal static ConfigEntry<bool> FixedSidesConfig;
        internal static ConfigEntry<int> TrajectoryGuideConfig;

        // 実際に使う値 (オンラインではホストの値で上書きされる)
        internal static int picks = 1;
        internal static int draws = 5;
        internal static int points = 2;
        internal static int rounds = 5;
        internal static bool fixedSides = false;
        internal static int trajectoryGuide = 0; // 弾道予測線の共通値 (0=OFF, 1=ON。オンラインではホストの値)

        internal static ConfigEntry<bool> LobbyPanelConfig;
        internal static ConfigEntry<bool> HideLinksConfig;

        // チーム別ルールを使うか (false = 全チーム共通ルール)
        internal static ConfigEntry<bool> UseTeamRulesConfig;
        // チームごとのルール (形式は TeamRules.Encode を参照)
        internal static ConfigEntry<string> TeamOverridesConfig;

        private void Awake()
        {
            instance = this;

            PicksConfig = Config.Bind("Game", "Picks", 1, "1回のピックで取れるカードの枚数 (0-5, 標準 1。0 でピックなし)");
            DrawsConfig = Config.Bind("Game", "Draws", 5, "表示されるカード候補の枚数 (1-20, 標準 5)");
            PointsConfig = Config.Bind("Game", "PointsToWinRound", 2, "1ラウンドを取るのに必要なポイント数 (1-10, 標準 2)");
            RoundsConfig = Config.Bind("Game", "RoundsToWinGame", 5, "試合に勝つのに必要なラウンド数 (1-20, 標準 5。RWF デスマッチの標準は 3)");
            FixedSidesConfig = Config.Bind("Game", "FixedSides", false, "毎ラウンドの開始サイドを固定する (チーム番号の小さい順に左から。RWF は標準ではランダム)");
            TrajectoryGuideConfig = Config.Bind("Game", "TrajectoryGuide", 0, "初心者向けの弾道予測線。自分の弾の軌道を線で表示する (0=OFF, 1=ON)。チーム別ルールではチームごとに変えられる");
            TranslateConfig = Config.Bind("Language", "TranslateToJapanese", true, "RWF / UnboundLib の英語表示を日本語にする");
            LobbyPanelConfig = Config.Bind("Lobby", "ShowRulesPanel", true, "ロビー (試合開始前) にルールパネルを出す。ホストはここで設定を変えられる");
            HideLinksConfig = Config.Bind("Lobby", "HideCommunityLinks", true, "UnboundLib が画面右下に出す Discord / Thunderstore のリンクを消す (変更は再起動後に反映)");
            UseTeamRulesConfig = Config.Bind("Game", "UseTeamRules", false, "チーム別ルールを使う (false = 全チーム共通ルール)");
            TeamOverridesConfig = Config.Bind("Game", "TeamOverrides", "", "チームごとのルール。「チーム色の番号:カード枚数,候補の枚数,ポイント数,ラウンド数,弾道予測線(0/1)」を ; で区切る (例 0:2,5,2,3,1;1:1,5,2,5,0)。ふつうはロビーのルールパネルで変える");

            LoadLocalValues();

            Harmony harmony = new Harmony(ModId);
            harmony.PatchAll(typeof(Plugin).Assembly);
            TeamRulesPatches.Apply(harmony);
            FixPatches.Apply(harmony);

            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            LobbyPanel.HideImmediately();
            FixPatches.ResetStaleGameOverState();
        }

        private void Start()
        {
            Unbound.RegisterCredits(ModName, new string[] { "ROUNDS v1.1.2 向け設定 + 日本語化", "Pick/Draw N Cards の手法: Pykess" }, new string[0], new string[0]);
            Unbound.RegisterMenu("RWF JP SETTINGS", delegate { }, BuildMenu, null, true);
            Unbound.RegisterHandshake(ModId, OnHandshakeCompleted);

            GameModeManager.AddHook(GameModeHooks.HookInitStart, ApplyGameSettings, GameModeHooks.Priority.First);
            GameModeManager.AddHook(GameModeHooks.HookGameStart, ApplyGameSettings, GameModeHooks.Priority.First);
            GameModeManager.AddHook(GameModeHooks.HookGameStart, HideLobbyPanelHook, GameModeHooks.Priority.First);
            GameModeManager.AddHook(GameModeHooks.HookBattleStart, HideLobbyPanelHook, GameModeHooks.Priority.First);
            GameModeManager.AddHook(GameModeHooks.HookPickStart, HideLobbyPanelHook, GameModeHooks.Priority.First);
            GameModeManager.AddHook(GameModeHooks.HookPickStart, PickN.ResetPickQueue, GameModeHooks.Priority.First);
            GameModeManager.AddHook(GameModeHooks.HookPickEnd, PickN.ExtraPicks, GameModeHooks.Priority.First);
        }

        private static IEnumerator HideLobbyPanelHook(IGameModeHandler gm)
        {
            LobbyPanel.HideImmediately();
            yield break;
        }

        private void Update()
        {
            JP.RetryPending();
            JP.FallbackTick();
            JP.ToggleMenuTick();
            MainMenuOrder.Fix();
            TeamRules.Tick();
            LobbyPanel.Tick();
            TrajectoryGuide.Tick();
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
            trajectoryGuide = Mathf.Clamp(TrajectoryGuideConfig.Value, 0, 1);
            TeamRules.LoadFromConfig();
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
                // この RPC の引数は変えないこと (引数の数が違うと旧バージョンの人が受け取れない)。
                // チームごとの値は長さが変わるので、ルームのプロパティに文字列で載せる (TeamRules.Publish)。
                NetworkingManager.RPC_Others(typeof(Plugin), "SyncSettings", new object[] { picks, draws, points, rounds, fixedSides ? 1 : 0 });
                TeamRules.Publish();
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
                // チームごとの上書きがあるときは、RWF には全チームの最大値を渡す
                // (スコア表示の丸の数に使われる)。チームごとの判定は TeamRulesPatches で行う。
                // 上書きがなければ最大値 = 共通値なので、従来と同じになる。
                TeamRules.BeginMatch();
                if (gm.Settings.ContainsKey("pointsToWinRound"))
                {
                    gm.ChangeSetting("pointsToWinRound", TeamRules.MaxPoints());
                }
                if (gm.Settings.ContainsKey("roundsToWinGame"))
                {
                    gm.ChangeSetting("roundsToWinGame", TeamRules.MaxRounds());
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
            MenuHandler.CreateText("Team rules can be set in the lobby", menu, out tmp, 25);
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
            MenuHandler.CreateToggle(TrajectoryGuideConfig.Value != 0, "Trajectory guide", menu, delegate (bool b) { TrajectoryGuideConfig.Value = b ? 1 : 0; LoadLocalValues(); SendSettingsToOthers(); }, 30);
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
    //  ロビーのルールパネル (v1.2.0 改修 / v1.2.1 描画カメラ統一)
    //  RWF のロビー (ローカル / オンライン) および決着画面が開いている間だけ画面右上に表示する。
    //  ROUNDS 本体の ForceCameraAspectRatio (16:9 レターボックス) 外帯へ描画して
    //  バックバッファ焼き付きが残るのを防ぐため、本体 UI と同じ ScreenSpaceCamera で描画する。
    //  上部タブで「共通ルール／チーム別ルール」を切り替え、チーム別では全チームを列で一覧表示する。
    //  各チームの値は独立してそのまま使い、共通値と同じにしても上書き解除にならない。
    // =====================================================================
    internal static class LobbyPanel
    {
        private class CommonRow
        {
            public int rule;
            public TextMeshProUGUI valueText;
            public GameObject buttons;
            public string shown;
        }

        private class TeamCell
        {
            public int color;
            public int rule;
            public TextMeshProUGUI valueText;
            public GameObject buttons;
            public string shown;
            public bool diffShown;
        }

        private static readonly Color normalColor = Color.white;
        private static readonly Color diffColor = new Color(1f, 0.78f, 0.3f, 1f);
        private static readonly Color tabActiveColor = new Color(0.9f, 0.5f, 0.1f, 0.9f);
        private static readonly Color tabInactiveColor = new Color(1f, 1f, 1f, 0.14f);
        private static readonly Color tabDisabledColor = new Color(1f, 1f, 1f, 0.06f);
        private static readonly Color warningColor = new Color(1f, 0.42f, 0.25f, 1f);
        private static readonly Color warningFlashColor = new Color(1f, 0.85f, 0.25f, 1f);

        private const float TabTop = 58f;
        private const float BodyTop = 108f;
        private const float RowHeight = 46f;
        private const float TeamHeaderHeight = 44f;
        private const float MinPanelWidth = 560f;
        private const float TeamLabelWidth = 250f;

        private static readonly string[] RuleLabels =
        {
            "Cards to pick per round",
            "Cards to choose from",
            "Points to win a round",
            "Rounds to win the game",
            "Trajectory guide"
        };

        private static GameObject canvasGo;
        private static Canvas canvasComp;
        private static CanvasGroup canvasGroup;
        private static RectTransform panelRect;
        private static TMP_FontAsset cachedLatin;
        private static Camera boundCamera;
        private static int panelLayer = 0;
        private static int loggedCameraId = 0;

        private static Button commonTabBtn;
        private static Image commonTabBg;
        private static RectTransform commonTabRect;
        private static TextMeshProUGUI commonTabText;

        private static Button teamTabBtn;
        private static Image teamTabBg;
        private static RectTransform teamTabRect;
        private static TextMeshProUGUI teamTabText;

        private static GameObject commonBodyGo;
        private static readonly List<CommonRow> commonRows = new List<CommonRow>();

        private static GameObject teamBodyGo;
        private static GameObject teamGridGo;
        private static TextMeshProUGUI emptyTeamsText;
        private static readonly List<TeamCell> teamCells = new List<TeamCell>();
        private static string builtTeamsKey = null;

        private static GameObject fixedSidesRowGo;
        private static RectTransform fixedSidesLabelRect;
        private static RectTransform fixedSidesValueRect;
        private static TextMeshProUGUI fixedSidesValue;
        private static GameObject fixedSidesButtons;
        private static RectTransform fixedSidesLeftRect;
        private static RectTransform fixedSidesRightRect;
        private static string fixedSidesShown = "";

        private static GameObject resetBtnGo;
        private static RectTransform resetBtnRect;

        private static TextMeshProUGUI singleTeamNote;
        private static TextMeshProUGUI teamNote;
        private static string teamNoteShown = "";
        private static TextMeshProUGUI hostNote;

        private static List<int> teams = new List<int>();
        private static int lobbyPlayerCount = 0;
        private static float nextTeams = 0f;
        private static float nextSync = 0f;
        private static float singleTeamFlashUntil = 0f;
        private static bool failed = false;

        private static Type roomType;
        private static bool roomTypeSearched = false;
        private static System.Reflection.FieldInfo roomInstanceField;
        private static System.Reflection.FieldInfo roomGridField;
        private static System.Reflection.PropertyInfo roomCharsProp;

        private static Type endType;
        private static bool endTypeSearched = false;
        private static System.Reflection.FieldInfo endInstanceField;
        private static System.Reflection.FieldInfo endWaitingField;
        private static Type popupType;
        private static System.Reflection.FieldInfo popupInstanceField;
        private static System.Reflection.FieldInfo popupIsOpenField;

        internal static void NotifySingleTeamBlocked()
        {
            singleTeamFlashUntil = Time.unscaledTime + 2f;
        }

        internal static void HideImmediately()
        {
            if (canvasGo != null)
            {
                SetVisible(false);
            }
        }

        private static Canvas FindReferenceCanvas()
        {
            if (MainMenuHandler.instance != null)
            {
                Transform t = MainMenuHandler.instance.transform.Find("Canvas");
                if (t != null)
                {
                    Canvas c = t.GetComponent<Canvas>();
                    if (c != null && c.renderMode == RenderMode.ScreenSpaceCamera && c.worldCamera != null)
                    {
                        return c;
                    }
                }
            }
            if (UIHandler.instance != null)
            {
                Canvas c = UIHandler.instance.GetComponentInParent<Canvas>();
                if (c != null && c.renderMode == RenderMode.ScreenSpaceCamera && c.worldCamera != null)
                {
                    return c;
                }
            }
            return null;
        }

        private static Camera FindUiCamera(out Canvas refCanvas)
        {
            refCanvas = FindReferenceCanvas();
            if (refCanvas != null && refCanvas.worldCamera != null && refCanvas.worldCamera.isActiveAndEnabled)
            {
                return refCanvas.worldCamera;
            }
            if (MainCam.instance != null)
            {
                Camera c = MainCam.instance.cam != null ? MainCam.instance.cam : MainCam.instance.GetComponent<Camera>();
                if (c != null && c.isActiveAndEnabled) return c;
            }
            GameObject camGo = GameObject.Find("MainCamera");
            if (camGo != null)
            {
                Camera c = camGo.GetComponent<Camera>();
                if (c != null && c.isActiveAndEnabled) return c;
            }
            if (Camera.main != null && Camera.main.isActiveAndEnabled)
            {
                return Camera.main;
            }
            return null;
        }

        private static int ChooseLayer(Camera cam, Canvas refCanvas)
        {
            if (refCanvas != null)
            {
                int refLayer = refCanvas.gameObject.layer;
                if (refLayer >= 0 && refLayer < 32 && (cam.cullingMask & (1 << refLayer)) != 0)
                {
                    return refLayer;
                }
            }
            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0 && uiLayer < 32 && (cam.cullingMask & (1 << uiLayer)) != 0)
            {
                return uiLayer;
            }
            if ((cam.cullingMask & 1) != 0) return 0;
            for (int i = 0; i < 32; i++)
            {
                if ((cam.cullingMask & (1 << i)) != 0) return i;
            }
            return 0;
        }

        private static void SetLayerRecursively(Transform root, int layer)
        {
            if (root == null) return;
            root.gameObject.layer = layer;
            for (int i = 0; i < root.childCount; i++)
            {
                SetLayerRecursively(root.GetChild(i), layer);
            }
        }

        private static void BindCamera(Camera cam, Canvas refCanvas)
        {
            if (canvasComp == null || cam == null) return;
            if (canvasComp.renderMode != RenderMode.ScreenSpaceCamera)
            {
                canvasComp.renderMode = RenderMode.ScreenSpaceCamera;
            }
            if (canvasComp.worldCamera != cam)
            {
                canvasComp.worldCamera = cam;
            }
            float minDist = cam.nearClipPlane + 0.5f;
            float maxDist = cam.farClipPlane - 0.5f;
            float desiredDist = refCanvas != null ? refCanvas.planeDistance : 100f;
            float dist = maxDist > minDist ? Mathf.Clamp(desiredDist, minDist, maxDist) : (cam.nearClipPlane + cam.farClipPlane) * 0.5f;
            if (!Mathf.Approximately(canvasComp.planeDistance, dist))
            {
                canvasComp.planeDistance = dist;
            }
            string targetSorting = SortingLayer.NameToID("MostFront") != 0
                ? "MostFront"
                : (refCanvas != null ? refCanvas.sortingLayerName : "Default");
            if (canvasComp.sortingLayerName != targetSorting)
            {
                canvasComp.sortingLayerName = targetSorting;
            }
            if (canvasComp.sortingOrder != 500)
            {
                canvasComp.sortingOrder = 500;
            }
            AdditionalCanvasShaderChannels need = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.TexCoord2;
            if ((canvasComp.additionalShaderChannels & need) != need)
            {
                canvasComp.additionalShaderChannels |= need;
            }

            int targetLayer = ChooseLayer(cam, refCanvas);
            if (boundCamera != cam || panelLayer != targetLayer)
            {
                boundCamera = cam;
                panelLayer = targetLayer;
                SetLayerRecursively(canvasGo.transform, panelLayer);
                int camId = cam.GetInstanceID();
                if (camId != loggedCameraId)
                {
                    loggedCameraId = camId;
                    UnityEngine.Debug.Log("[RoundsJPSettings] ルールパネル描画カメラ設定: " + cam.name
                        + " rect=" + cam.rect + " layer=" + panelLayer
                        + " sortingLayer=" + canvasComp.sortingLayerName + " order=" + canvasComp.sortingOrder
                        + " planeDistance=" + canvasComp.planeDistance);
                }
            }
        }

        private static void SetVisible(bool visible)
        {
            if (canvasGo == null) return;
            if (!visible)
            {
                if (canvasGroup != null)
                {
                    canvasGroup.alpha = 0f;
                    canvasGroup.interactable = false;
                    canvasGroup.blocksRaycasts = false;
                }
                if (canvasComp != null && canvasComp.enabled) canvasComp.enabled = false;
                if (canvasGo.activeSelf) canvasGo.SetActive(false);
            }
            else
            {
                // worldCamera が未設定だと Unity が ScreenSpaceOverlay にフォールバックし、
                // ForceCameraAspectRatio のレターボックス外帯に焼き付きが残るため表示しない
                if (canvasComp == null || canvasComp.renderMode != RenderMode.ScreenSpaceCamera
                    || canvasComp.worldCamera == null || !canvasComp.worldCamera.isActiveAndEnabled)
                {
                    SetVisible(false);
                    return;
                }
                if (!canvasGo.activeSelf) canvasGo.SetActive(true);
                if (!canvasComp.enabled) canvasComp.enabled = true;
                if (canvasGroup != null)
                {
                    canvasGroup.alpha = 1f;
                    canvasGroup.interactable = true;
                    canvasGroup.blocksRaycasts = true;
                }
            }
        }

        // ローカルのキャラ選択画面が開いているか (モード選択や試合中・メインメニューでは必ず false)
        internal static bool IsLocalCharacterSelectOpen()
        {
            if (PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode) return false;
            if (GameManager.instance != null && GameManager.instance.isPlaying) return false;
            if (EscapeMenuHandler.isEscMenu) return false;
            if (CharacterCreatorHandler.instance != null && CharacterCreatorHandler.instance.SomeoneIsEditing()) return false;
            MainMenuHandler mm = MainMenuHandler.instance;
            if (mm == null || !mm.isOpen || mm.CharacterSelect == null) return false;
            Transform grid = mm.CharacterSelect.transform.childCount > 0 ? mm.CharacterSelect.transform.GetChild(0) : null;
            return grid != null && grid.gameObject.activeInHierarchy;
        }

        private static bool OnlineLobbyOpen()
        {
            if (!PhotonNetwork.InRoom || PhotonNetwork.OfflineMode) return false;
            if (GameManager.instance != null && GameManager.instance.isPlaying) return false;
            if (EscapeMenuHandler.isEscMenu) return false;
            if (CharacterCreatorHandler.instance != null && CharacterCreatorHandler.instance.SomeoneIsEditing()) return false;
            if (!roomTypeSearched)
            {
                roomTypeSearched = true;
                roomType = AccessTools.TypeByName("RWF.PrivateRoomHandler");
                if (roomType != null)
                {
                    roomInstanceField = AccessTools.Field(roomType, "instance");
                    roomGridField = AccessTools.Field(roomType, "grid");
                    roomCharsProp = AccessTools.Property(roomType, "PrivateRoomCharacters");
                }
            }
            if (roomType == null || roomInstanceField == null) return false;
            object inst = roomInstanceField.GetValue(null);
            if (inst == null || (inst as UnityEngine.Object) == null) return false;
            GameObject gridGo = roomGridField != null ? roomGridField.GetValue(inst) as GameObject : null;
            if (gridGo == null || !gridGo.activeInHierarchy) return false;
            // オンラインのゲームモード選択画面が開いている間は隠す
            Transform mainPage = gridGo.transform.parent;
            if (mainPage != null)
            {
                for (int i = 0; i < mainPage.childCount; i++)
                {
                    Transform child = mainPage.GetChild(i);
                    if (child != null && child.gameObject != gridGo && child.gameObject.activeInHierarchy
                        && child.name.IndexOf("GamemodeMenu", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        // 決着後の「続ける / リマッチ / やめる」待ちの間だけ表示する
        private static bool GameOverOpen()
        {
            if (GameManager.instance == null || !GameManager.instance.isPlaying || GameManager.instance.battleOngoing) return false;
            if (MainMenuHandler.instance != null && MainMenuHandler.instance.isOpen) return false;
            if (EscapeMenuHandler.isEscMenu) return false;
            if (!endTypeSearched)
            {
                endTypeSearched = true;
                endType = AccessTools.TypeByName("RWF.RoundEndHandler");
                if (endType != null)
                {
                    endInstanceField = AccessTools.Field(endType, "instance");
                    endWaitingField = AccessTools.Field(endType, "waitingForHost");
                }
                popupType = AccessTools.TypeByName("RWF.UI.PopUpMenu");
                if (popupType != null)
                {
                    popupInstanceField = AccessTools.Field(popupType, "instance");
                    popupIsOpenField = AccessTools.Field(popupType, "isOpen");
                }
            }
            if (endType == null || endInstanceField == null || endWaitingField == null) return false;
            object inst = endInstanceField.GetValue(null);
            if (inst == null || (inst as UnityEngine.Object) == null) return false;
            if (!(bool)endWaitingField.GetValue(inst)) return false;
            if (PhotonNetwork.OfflineMode || PhotonNetwork.IsMasterClient)
            {
                if (popupType != null && popupInstanceField != null && popupIsOpenField != null)
                {
                    object pop = popupInstanceField.GetValue(null);
                    if (pop == null || (pop as UnityEngine.Object) == null || !(bool)popupIsOpenField.GetValue(pop))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private static bool LobbyOpen()
        {
            return OnlineLobbyOpen() || IsLocalCharacterSelectOpen() || GameOverOpen();
        }

        // ロビーにいるチーム (色の番号、小さい順) と参加人数を集める
        private static void RefreshTeams()
        {
            if (Time.unscaledTime < nextTeams) return;
            nextTeams = Time.unscaledTime + 0.2f;
            try
            {
                List<int> found = new List<int>();
                int count = 0;
                if (PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode && OnlineLobbyOpen())
                {
                    object inst = roomInstanceField.GetValue(null);
                    IEnumerable characters = roomCharsProp != null ? roomCharsProp.GetValue(inst, null) as IEnumerable : null;
                    if (characters != null)
                    {
                        foreach (object c in characters)
                        {
                            if (c != null)
                            {
                                count++;
                                found.Add((int)AccessTools.Field(c.GetType(), "colorID").GetValue(c));
                            }
                        }
                    }
                }
                else if (PlayerManager.instance != null && PlayerManager.instance.players != null)
                {
                    foreach (Player p in PlayerManager.instance.players)
                    {
                        if (p == null) continue;
                        count++;
                        found.Add(p.colorID());
                    }
                }
                lobbyPlayerCount = count;
                teams = found.Distinct().OrderBy(c => c).ToList();
            }
            catch (Exception)
            {
                // 人が入った直後の数フレームは RWF 側の情報がそろっておらず例外になる。前の一覧のまま次を待つ
            }
        }

        private static string TeamNoteText()
        {
            if (!TeamRules.ModeAllowsTeams()) return "Team rules are off in this mode";
            if (!TeamRules.Usable) return TeamRules.Blocked ? "Team rules are off: someone has an older mod version" : "";
            return "";
        }

        private static void UnreadyAll()
        {
            try
            {
                if (roomType == null || roomInstanceField == null) return;
                object inst = roomInstanceField.GetValue(null);
                if (inst != null) AccessTools.Method(roomType, "UnreadyAllPlayers").Invoke(inst, null);
            }
            catch (Exception) { }
        }

        private static void Changed()
        {
            Plugin.LoadLocalValues();
            Plugin.SendSettingsToOthers();
            UnreadyAll();
        }

        private static void SelectMode(bool useTeams)
        {
            if (!Plugin.IsHostOrOffline()) return;
            if (useTeams && !TeamRules.Usable) return;
            Plugin.UseTeamRulesConfig.Value = useTeams;
            if (useTeams && teams.Count > 0)
            {
                TeamRules.EnsureTeamsInitialized(teams);
            }
            Changed();
        }

        private static void ChangeCommonRule(int rule, int d)
        {
            if (!Plugin.IsHostOrOffline()) return;
            ConfigEntry<int> entry = TeamRules.CommonConfig(rule);
            // 弾道予測線は ON/OFF なので、どちらのボタンでも切り替える
            entry.Value = rule == TeamRules.Trajectory
                ? 1 - Mathf.Clamp(entry.Value, 0, 1)
                : Mathf.Clamp(entry.Value + d, TeamRules.Min[rule], TeamRules.Max[rule]);
            Changed();
        }

        private static string FormatRuleValue(int rule, int value)
        {
            return rule == TeamRules.Trajectory ? (value != 0 ? "ON" : "OFF") : value.ToString();
        }

        private static void ChangeTeamRule(int color, int rule, int d)
        {
            if (!Plugin.IsHostOrOffline()) return;
            int value = rule == TeamRules.Trajectory
                ? 1 - TeamRules.ForColor(color, rule)
                : TeamRules.ForColor(color, rule) + d;
            TeamRules.SetTeamValue(color, rule, value);
            Changed();
        }

        private static void ResetAllTeamsClicked()
        {
            if (!Plugin.IsHostOrOffline()) return;
            TeamRules.ResetAllTeams(teams);
            Changed();
        }

        internal static void Tick()
        {
            if (failed) return;
            try
            {
                bool show = Plugin.LobbyPanelConfig.Value && LobbyOpen();
                if (!show)
                {
                    if (canvasGo != null && (canvasGo.activeSelf || (canvasComp != null && canvasComp.enabled)))
                    {
                        SetVisible(false);
                    }
                    return;
                }
                Canvas refCanvas;
                Camera cam = FindUiCamera(out refCanvas);
                if (cam == null)
                {
                    SetVisible(false);
                    return;
                }
                if (canvasGo == null) Build(cam, refCanvas);
                else BindCamera(cam, refCanvas);
                SetVisible(true);

                bool host = Plugin.IsHostOrOffline();
                RefreshTeams();

                bool usable = TeamRules.Usable;
                bool showingTeamMode = usable && (host ? Plugin.UseTeamRulesConfig.Value : TeamRules.RemoteTeamMode);

                if (host)
                {
                    if (showingTeamMode && teams.Count > 0)
                    {
                        TeamRules.EnsureTeamsInitialized(teams);
                    }
                    Plugin.LoadLocalValues();
                }

                // タブ状態の更新
                commonTabBtn.interactable = host;
                teamTabBtn.interactable = host && usable;
                commonTabBg.color = !showingTeamMode ? tabActiveColor : tabInactiveColor;
                teamTabBg.color = showingTeamMode ? tabActiveColor : (usable ? tabInactiveColor : tabDisabledColor);
                commonTabText.color = !showingTeamMode ? Color.white : new Color(1f, 1f, 1f, 0.72f);
                teamTabText.color = showingTeamMode ? Color.white : (usable ? new Color(1f, 1f, 1f, 0.72f) : new Color(1f, 1f, 1f, 0.35f));

                if (commonBodyGo.activeSelf == showingTeamMode) commonBodyGo.SetActive(!showingTeamMode);
                if (teamBodyGo.activeSelf != showingTeamMode) teamBodyGo.SetActive(showingTeamMode);

                float panelWidth = MinPanelWidth;
                float bodyHeight;

                if (!showingTeamMode)
                {
                    foreach (CommonRow r in commonRows)
                    {
                        string v = FormatRuleValue(r.rule, TeamRules.Common(r.rule));
                        if (v != r.shown)
                        {
                            r.shown = v;
                            r.valueText.text = v;
                        }
                        if (r.buttons.activeSelf != host) r.buttons.SetActive(host);
                    }
                    bodyHeight = TeamRules.RuleCount * RowHeight;
                }
                else
                {
                    string key = string.Join(",", teams.Select(c => c.ToString()).ToArray());
                    if (key != builtTeamsKey)
                    {
                        RebuildTeamGrid();
                        builtTeamsKey = key;
                    }

                    if (teams.Count == 0)
                    {
                        if (!emptyTeamsText.gameObject.activeSelf) emptyTeamsText.gameObject.SetActive(true);
                        if (teamGridGo.activeSelf) teamGridGo.SetActive(false);
                        bodyHeight = 52f;
                    }
                    else
                    {
                        if (emptyTeamsText.gameObject.activeSelf) emptyTeamsText.gameObject.SetActive(false);
                        if (!teamGridGo.activeSelf) teamGridGo.SetActive(true);

                        float colWidth = TeamColumnWidth(teams.Count);
                        panelWidth = Mathf.Max(MinPanelWidth, 20f + TeamLabelWidth + teams.Count * colWidth + 20f);

                        // 行ごとにチーム間で値が違うか調べて色分けする
                        bool[] rowDiffers = new bool[TeamRules.RuleCount];
                        if (teams.Count >= 2)
                        {
                            for (int rule = 0; rule < TeamRules.RuleCount; rule++)
                            {
                                int first = TeamRules.ForColor(teams[0], rule);
                                for (int i = 1; i < teams.Count; i++)
                                {
                                    if (TeamRules.ForColor(teams[i], rule) != first)
                                    {
                                        rowDiffers[rule] = true;
                                        break;
                                    }
                                }
                            }
                        }

                        foreach (TeamCell cell in teamCells)
                        {
                            string v = FormatRuleValue(cell.rule, TeamRules.ForColor(cell.color, cell.rule));
                            bool diff = rowDiffers[cell.rule];
                            if (v != cell.shown || diff != cell.diffShown)
                            {
                                cell.shown = v;
                                cell.diffShown = diff;
                                cell.valueText.text = v;
                                cell.valueText.color = diff ? diffColor : normalColor;
                            }
                            bool can = host && TeamRules.RuleAvailable(cell.rule);
                            if (cell.buttons.activeSelf != can) cell.buttons.SetActive(can);
                        }
                        bodyHeight = TeamHeaderHeight + TeamRules.RuleCount * RowHeight;
                    }
                }

                LayoutPanel(panelWidth, bodyHeight, host, showingTeamMode);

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
                SetVisible(false);
                UnityEngine.Debug.LogError("[RoundsJPSettings] ロビーのルールパネルを停止: " + e);
            }
        }

        private static float TeamColumnWidth(int teamCount)
        {
            if (teamCount <= 4) return 128f;
            if (teamCount <= 6) return 110f;
            return 96f;
        }

        private static void LayoutPanel(float panelWidth, float bodyHeight, bool host, bool showingTeamMode)
        {
            float halfTab = (panelWidth - 48f) * 0.5f;
            commonTabRect.anchoredPosition = new Vector2(20f, -TabTop);
            commonTabRect.sizeDelta = new Vector2(halfTab, 40f);
            teamTabRect.anchoredPosition = new Vector2(28f + halfTab, -TabTop);
            teamTabRect.sizeDelta = new Vector2(halfTab, 40f);

            float y = BodyTop + bodyHeight + 6f;

            // 開始サイドを固定 (共通・チーム別どちらでも操作可能)
            fixedSidesRowGo.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, -y);
            fixedSidesLabelRect.sizeDelta = new Vector2(panelWidth - 210f, 38f);
            fixedSidesLeftRect.anchoredPosition = new Vector2(panelWidth - 180f, 0f);
            fixedSidesValueRect.anchoredPosition = new Vector2(panelWidth - 138f, 0f);
            fixedSidesRightRect.anchoredPosition = new Vector2(panelWidth - 60f, 0f);
            string fs = Plugin.fixedSides ? "ON" : "OFF";
            if (fs != fixedSidesShown)
            {
                fixedSidesShown = fs;
                fixedSidesValue.text = fs;
            }
            if (fixedSidesButtons.activeSelf != host) fixedSidesButtons.SetActive(host);
            y += RowHeight;

            // 「全チームの設定をリセット」ボタン (チーム別タブでホストに明示表示)
            bool showReset = showingTeamMode && host;
            if (resetBtnGo.activeSelf != showReset) resetBtnGo.SetActive(showReset);
            if (showReset)
            {
                resetBtnRect.anchoredPosition = new Vector2(20f, -y);
                resetBtnRect.sizeDelta = new Vector2(panelWidth - 40f, 38f);
                y += 46f;
            }

            // 1チーム警告 (チームモードで2人以上参加しているが1色しかいない)
            bool singleTeam = TeamRules.ModeAllowsTeams() && lobbyPlayerCount >= 2 && teams.Count < 2;
            if (singleTeamNote.gameObject.activeSelf != singleTeam) singleTeamNote.gameObject.SetActive(singleTeam);
            if (singleTeam)
            {
                singleTeamNote.rectTransform.anchoredPosition = new Vector2(20f, -y);
                singleTeamNote.rectTransform.sizeDelta = new Vector2(panelWidth - 40f, 32f);
                singleTeamNote.color = Time.unscaledTime < singleTeamFlashUntil ? warningFlashColor : warningColor;
                y += 32f;
            }

            // モード/バージョン補足
            string note = TeamNoteText();
            bool showNote = note.Length > 0;
            if (teamNote.gameObject.activeSelf != showNote) teamNote.gameObject.SetActive(showNote);
            if (showNote)
            {
                if (note != teamNoteShown) { teamNoteShown = note; teamNote.text = note; }
                teamNote.rectTransform.anchoredPosition = new Vector2(20f, -y);
                teamNote.rectTransform.sizeDelta = new Vector2(panelWidth - 40f, 30f);
                y += 30f;
            }

            // ホスト以外への案内
            if (hostNote.gameObject.activeSelf == host) hostNote.gameObject.SetActive(!host);
            if (!host)
            {
                hostNote.rectTransform.anchoredPosition = new Vector2(20f, -y);
                hostNote.rectTransform.sizeDelta = new Vector2(panelWidth - 40f, 30f);
                y += 30f;
            }

            panelRect.sizeDelta = new Vector2(panelWidth, y + 12f);
        }

        private static void RebuildTeamGrid()
        {
            teamCells.Clear();
            for (int i = teamGridGo.transform.childCount - 1; i >= 0; i--)
            {
                UnityEngine.Object.Destroy(teamGridGo.transform.GetChild(i).gameObject);
            }
            if (teams.Count == 0) return;

            TMP_FontAsset latin = cachedLatin != null ? cachedLatin : LatinFont();
            float colWidth = TeamColumnWidth(teams.Count);
            float btnW = colWidth <= 100f ? 28f : 32f;

            // チーム列ヘッダー (色バー + チーム色名)
            for (int i = 0; i < teams.Count; i++)
            {
                int color = teams[i];
                float colX = 20f + TeamLabelWidth + i * colWidth;

                GameObject barGo = new GameObject("TeamColorBar", typeof(RectTransform));
                barGo.transform.SetParent(teamGridGo.transform, false);
                RectTransform brt = barGo.GetComponent<RectTransform>();
                brt.anchorMin = brt.anchorMax = new Vector2(0f, 1f);
                brt.pivot = new Vector2(0f, 1f);
                brt.anchoredPosition = new Vector2(colX + 6f, -BodyTop - 34f);
                brt.sizeDelta = new Vector2(colWidth - 12f, 5f);
                Image barImg = barGo.AddComponent<Image>();
                barImg.color = TeamRules.TeamColor(color);
                barImg.raycastTarget = false;

                TextMeshProUGUI ht = MakeText(teamGridGo.transform, TeamRules.ShortTeamName(color),
                    new Vector2(colX + 4f, -BodyTop), new Vector2(colWidth - 8f, 32f), 22f, TextAlignmentOptions.Center, latin);
                Shrink(ht, 22f);
            }

            // ルールの行
            for (int rule = 0; rule < TeamRules.RuleCount; rule++)
            {
                float y = -BodyTop - TeamHeaderHeight - rule * RowHeight;
                TextMeshProUGUI lt = MakeText(teamGridGo.transform, RuleLabels[rule],
                    new Vector2(20f, y), new Vector2(TeamLabelWidth - 12f, 38f), 23f, TextAlignmentOptions.MidlineLeft, latin);
                Shrink(lt, 23f);

                for (int i = 0; i < teams.Count; i++)
                {
                    int c = teams[i];
                    int r = rule;
                    float colX = 20f + TeamLabelWidth + i * colWidth;

                    TeamCell cell = new TeamCell();
                    cell.color = c;
                    cell.rule = r;
                    cell.valueText = MakeText(teamGridGo.transform, "",
                        new Vector2(colX + btnW + 2f, y), new Vector2(colWidth - btnW * 2f - 4f, 38f), 26f, TextAlignmentOptions.Center, latin);
                    Shrink(cell.valueText, 26f);
                    cell.buttons = MakeGroup(teamGridGo.transform, "CellBtns");
                    MakeSizedButton(cell.buttons.transform, "<", new Vector2(colX + 2f, y), new Vector2(btnW, 36f), 24f, latin,
                        delegate { ChangeTeamRule(c, r, -1); });
                    MakeSizedButton(cell.buttons.transform, ">", new Vector2(colX + colWidth - btnW - 2f, y), new Vector2(btnW, 36f), 24f, latin,
                        delegate { ChangeTeamRule(c, r, +1); });
                    teamCells.Add(cell);
                }
            }
            SetLayerRecursively(teamGridGo.transform, panelLayer);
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

        private static RectTransform MakeSizedButton(Transform parent, string label, Vector2 pos, Vector2 size, float fontSize, TMP_FontAsset font, UnityEngine.Events.UnityAction onClick)
        {
            GameObject go = new GameObject("Button", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            Image img = go.AddComponent<Image>();
            img.color = new Color(1f, 1f, 1f, 0.16f);
            Button b = go.AddComponent<Button>();
            ColorBlock cb = b.colors;
            cb.highlightedColor = new Color(1f, 0.6f, 0.1f, 1f);
            cb.pressedColor = new Color(1f, 0.45f, 0f, 1f);
            b.colors = cb;
            b.onClick.AddListener(onClick);
            MakeText(go.transform, label, Vector2.zero, size, fontSize, TextAlignmentOptions.Center, font);
            return rt;
        }

        private static Button MakeWideButton(Transform parent, string name, string label, Vector2 pos, Vector2 size, Color bgColor, float fontSize, TMP_FontAsset font, UnityEngine.Events.UnityAction onClick, out Image bgOut, out RectTransform rtOut, out TextMeshProUGUI textOut)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            rtOut = go.GetComponent<RectTransform>();
            rtOut.anchorMin = rtOut.anchorMax = new Vector2(0f, 1f);
            rtOut.pivot = new Vector2(0f, 1f);
            rtOut.anchoredPosition = pos;
            rtOut.sizeDelta = size;
            bgOut = go.AddComponent<Image>();
            bgOut.color = bgColor;
            Button b = go.AddComponent<Button>();
            ColorBlock cb = b.colors;
            cb.highlightedColor = new Color(1f, 0.72f, 0.35f, 1f);
            cb.pressedColor = new Color(1f, 0.5f, 0.1f, 1f);
            cb.disabledColor = new Color(0.6f, 0.6f, 0.6f, 0.7f);
            b.colors = cb;
            b.onClick.AddListener(onClick);

            GameObject textGo = new GameObject("Label", typeof(RectTransform));
            textGo.transform.SetParent(go.transform, false);
            RectTransform trt = textGo.GetComponent<RectTransform>();
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(8f, 0f);
            trt.offsetMax = new Vector2(-8f, 0f);
            textOut = textGo.AddComponent<TextMeshProUGUI>();
            if (font != null) textOut.font = font;
            textOut.fontSize = fontSize;
            textOut.alignment = TextAlignmentOptions.Center;
            textOut.enableWordWrapping = false;
            textOut.color = Color.white;
            textOut.raycastTarget = false;
            textOut.richText = false;
            textOut.text = label;
            Shrink(textOut, fontSize);
            return b;
        }

        // 長い訳語がほかの部品に重ならないよう、枠に合わせて縮める
        private static void Shrink(TextMeshProUGUI t, float max)
        {
            t.enableAutoSizing = true;
            t.fontSizeMin = 14f;
            t.fontSizeMax = max;
            t.overflowMode = TextOverflowModes.Ellipsis;
        }

        // 部品をまとめて出し入れするための、大きさのない入れ物
        private static GameObject MakeGroup(Transform panel, string name)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(panel, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = Vector2.zero;
            return go;
        }

        private static void Build(Camera cam, Canvas refCanvas)
        {
            TMP_FontAsset latin = LatinFont();
            cachedLatin = latin;

            canvasGo = new GameObject("RoundsJPSettings_LobbyRules");
            canvasGo.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(canvasGo);
            canvasComp = canvasGo.AddComponent<Canvas>();
            canvasComp.renderMode = RenderMode.ScreenSpaceCamera;
            canvasComp.worldCamera = cam;
            canvasComp.sortingOrder = 500;
            CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<GraphicRaycaster>();
            canvasGroup = canvasGo.AddComponent<CanvasGroup>();

            GameObject panelGo = new GameObject("Panel", typeof(RectTransform));
            panelGo.transform.SetParent(canvasGo.transform, false);
            RectTransform prt = panelGo.GetComponent<RectTransform>();
            prt.anchorMin = prt.anchorMax = new Vector2(1f, 1f);
            prt.pivot = new Vector2(1f, 1f);
            prt.anchoredPosition = new Vector2(-24f, -24f);
            prt.sizeDelta = new Vector2(MinPanelWidth, 380f);
            panelRect = prt;
            Image bg = panelGo.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.68f);
            bg.raycastTarget = false;
            Transform panel = panelGo.transform;

            // タイトル
            MakeText(panel, "RULES", new Vector2(20f, -12f), new Vector2(360f, 40f), 32f, TextAlignmentOptions.MidlineLeft, latin);

            // 上部モード切り替えタブ (共通ルール / チーム別ルール)
            commonTabBtn = MakeWideButton(panel, "CommonTab", "Common rules", new Vector2(20f, -TabTop), new Vector2(256f, 40f),
                tabActiveColor, 22f, latin, delegate { SelectMode(false); }, out commonTabBg, out commonTabRect, out commonTabText);
            teamTabBtn = MakeWideButton(panel, "TeamTab", "Team rules", new Vector2(284f, -TabTop), new Vector2(256f, 40f),
                tabInactiveColor, 22f, latin, delegate { SelectMode(true); }, out teamTabBg, out teamTabRect, out teamTabText);

            // 共通ルール本体 (1列)
            commonBodyGo = MakeGroup(panel, "CommonBody");
            commonRows.Clear();
            for (int rule = 0; rule < TeamRules.RuleCount; rule++)
            {
                int r = rule;
                float y = -BodyTop - rule * RowHeight;
                CommonRow row = new CommonRow();
                row.rule = r;
                TextMeshProUGUI lt = MakeText(commonBodyGo.transform, RuleLabels[rule],
                    new Vector2(20f, y), new Vector2(350f, 38f), 24f, TextAlignmentOptions.MidlineLeft, latin);
                Shrink(lt, 24f);
                row.valueText = MakeText(commonBodyGo.transform, "",
                    new Vector2(422f, y), new Vector2(76f, 38f), 28f, TextAlignmentOptions.Center, latin);
                row.buttons = MakeGroup(commonBodyGo.transform, "Buttons");
                MakeSizedButton(row.buttons.transform, "<", new Vector2(380f, y), new Vector2(40f, 38f), 28f, latin,
                    delegate { ChangeCommonRule(r, -1); });
                MakeSizedButton(row.buttons.transform, ">", new Vector2(500f, y), new Vector2(40f, 38f), 28f, latin,
                    delegate { ChangeCommonRule(r, +1); });
                commonRows.Add(row);
            }

            // チーム別ルール本体 (全チーム一覧)
            teamBodyGo = MakeGroup(panel, "TeamBody");
            teamGridGo = MakeGroup(teamBodyGo.transform, "TeamGrid");
            emptyTeamsText = MakeText(teamBodyGo.transform, "Join to configure teams",
                new Vector2(20f, -BodyTop), new Vector2(520f, 44f), 22f, TextAlignmentOptions.MidlineLeft, latin);
            emptyTeamsText.color = new Color(1f, 1f, 1f, 0.78f);
            Shrink(emptyTeamsText, 22f);

            // 開始サイド固定 (共通・チーム別共通フッター)
            fixedSidesRowGo = MakeGroup(panel, "FixedSidesRow");
            TextMeshProUGUI fsl = MakeText(fixedSidesRowGo.transform, "Fixed starting sides",
                new Vector2(20f, 0f), new Vector2(350f, 38f), 24f, TextAlignmentOptions.MidlineLeft, latin);
            Shrink(fsl, 24f);
            fixedSidesLabelRect = fsl.rectTransform;
            fixedSidesValue = MakeText(fixedSidesRowGo.transform, "",
                new Vector2(422f, 0f), new Vector2(76f, 38f), 26f, TextAlignmentOptions.Center, latin);
            fixedSidesValueRect = fixedSidesValue.rectTransform;
            fixedSidesButtons = MakeGroup(fixedSidesRowGo.transform, "Buttons");
            fixedSidesLeftRect = MakeSizedButton(fixedSidesButtons.transform, "<", new Vector2(380f, 0f), new Vector2(40f, 38f), 28f, latin,
                delegate { Plugin.FixedSidesConfig.Value = !Plugin.FixedSidesConfig.Value; Changed(); });
            fixedSidesRightRect = MakeSizedButton(fixedSidesButtons.transform, ">", new Vector2(500f, 0f), new Vector2(40f, 38f), 28f, latin,
                delegate { Plugin.FixedSidesConfig.Value = !Plugin.FixedSidesConfig.Value; Changed(); });

            // 「全チームの設定をリセット」ボタン
            Image resetBg;
            TextMeshProUGUI resetText;
            Button resetBtn = MakeWideButton(panel, "ResetAllTeamsBtn", "Reset all team rules", new Vector2(20f, -BodyTop), new Vector2(520f, 38f),
                new Color(0.72f, 0.22f, 0.16f, 0.55f), 22f, latin, ResetAllTeamsClicked, out resetBg, out resetBtnRect, out resetText);
            resetBtnGo = resetBtn.gameObject;

            // 警告・補足
            singleTeamNote = MakeText(panel, "Need at least 2 teams to start", new Vector2(20f, -BodyTop), new Vector2(520f, 32f), 20f, TextAlignmentOptions.MidlineLeft, latin);
            singleTeamNote.color = warningColor;
            Shrink(singleTeamNote, 20f);
            singleTeamNote.gameObject.SetActive(false);

            teamNote = MakeText(panel, "", new Vector2(20f, -BodyTop), new Vector2(520f, 30f), 19f, TextAlignmentOptions.MidlineLeft, latin);
            teamNote.color = new Color(1f, 0.85f, 0.55f, 0.9f);
            Shrink(teamNote, 19f);
            teamNote.gameObject.SetActive(false);

            hostNote = MakeText(panel, "Only the host can change these", new Vector2(20f, -BodyTop), new Vector2(520f, 30f), 19f, TextAlignmentOptions.MidlineLeft, latin);
            hostNote.color = new Color(0.85f, 0.85f, 0.85f, 0.85f);
            Shrink(hostNote, 19f);
            hostNote.gameObject.SetActive(false);

            boundCamera = null;
            BindCamera(cam, refCanvas);
        }
    }

    // =====================================================================
    //  チームごとのルール (非対称ルール)
    //
    //  共通ルールモード時は全チームが Plugin.picks 等の共通値を使う。
    //  チーム別ルールモード時は各チーム (colorID) が全項目の値を独立して持ち、
    //  共通値と同じ値に設定しても上書き解除にならない。
    //
    //  オンラインではホストのチーム別ルール文字列をルームのプロパティに載せ、全員がそれを読む。
    //  対応版でない人 (1.0.0等) が1人でもいると勝敗判定がずれて試合が止まるので、
    //  全員が対応版のときだけ有効にする。1.1.0 との互換も保つ。
    // =====================================================================
    internal static class TeamRules
    {
        internal const int Picks = 0;
        internal const int Draws = 1;
        internal const int Points = 2;
        internal const int Rounds = 3;
        internal const int Trajectory = 4; // 弾道予測線 (0=OFF, 1=ON)
        internal const int RuleCount = 5;
        private const int Inherit = -1; // 旧1.1.0形式の "-" 読み込み互換用

        internal static readonly int[] Min = { 0, 1, 1, 1, 0 };
        internal static readonly int[] Max = { Plugin.MaxPicks, Plugin.MaxDraws, 10, 20, 1 };

        private const string RoomKey = "RoundsJPSettings.TeamOverrides"; // ルーム: チーム別ルールの文字列 (空 = 共通ルール)
        private const string PlayerKey = "RoundsJPSettings.TeamRules";   // 各プレイヤー: 対応版の印
        private const string TrajectoryKey = "RoundsJPSettings.TrajectoryGuide"; // ルーム: 弾道予測線の共通値 (0/1)。RPC の引数を変えられないのでこちらで配る

        // 今有効なチーム別の値。色の番号 → ルールごとの値 (Inherit は旧ホスト互換で共通値扱い)
        private static Dictionary<int, int[]> current = new Dictionary<int, int[]>();
        private static string currentText = "";
        private static bool remoteTeamMode = false;

        internal static bool RemoteTeamMode
        {
            get { return remoteTeamMode; }
        }

        // 今まさにチーム別ルールを使う状態か
        internal static bool Active
        {
            get
            {
                if (!Usable) return false;
                return Plugin.IsHostOrOffline() ? Plugin.UseTeamRulesConfig.Value : remoteTeamMode;
            }
        }

        // ---------- 参照 ----------
        internal static int Common(int rule)
        {
            switch (rule)
            {
                case Picks: return Plugin.picks;
                case Draws: return Plugin.draws;
                case Points: return Plugin.points;
                case Trajectory: return Plugin.trajectoryGuide;
                default: return Plugin.rounds;
            }
        }

        internal static ConfigEntry<int> CommonConfig(int rule)
        {
            switch (rule)
            {
                case Picks: return Plugin.PicksConfig;
                case Draws: return Plugin.DrawsConfig;
                case Points: return Plugin.PointsConfig;
                case Trajectory: return Plugin.TrajectoryGuideConfig;
                default: return Plugin.RoundsConfig;
            }
        }

        // 全員別チームのモード (デスマッチ) では使わない
        internal static bool ModeAllowsTeams()
        {
            IGameModeHandler gm = GameModeManager.CurrentHandler;
            return gm != null && gm.AllowTeams;
        }

        // 対応版でない人がいるので止めている。
        // 入ったばかりの人の印は少し遅れて届くので、3秒続いたときだけ「旧バージョンの人がいる」とみなす
        internal static bool Blocked
        {
            get { return Online() && !everyoneSupports && unsupportedSince >= 0f && Time.unscaledTime - unsupportedSince > 3f; }
        }

        internal static bool Usable
        {
            get { return ModeAllowsTeams() && (!Online() || everyoneSupports); }
        }

        // 判定のパッチが当たらなかったルールは、共通値のまま使う
        internal static bool RuleAvailable(int rule)
        {
            if (rule == Rounds) return TeamRulesPatches.RoundsReady;
            if (rule == Points) return TeamRulesPatches.PointsReady;
            return true;
        }

        internal static int ForColor(int color, int rule)
        {
            if (!Active || color < 0 || !RuleAvailable(rule)) return Common(rule);
            int[] values;
            if (current.TryGetValue(color, out values) && values[rule] != Inherit)
            {
                return values[rule];
            }
            return Common(rule);
        }

        internal static int ForPlayer(int playerID, int rule)
        {
            if (!Active || current.Count == 0) return Common(rule);
            try
            {
                foreach (Player p in PlayerManager.instance.players)
                {
                    if (p != null && p.PlayerID == playerID) return ForColor(p.colorID(), rule);
                }
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogError("[RoundsJPSettings] チームごとの値を調べられません (共通値を使います): " + e);
            }
            return Common(rule);
        }

        // 試合にいるチームの色
        internal static List<int> ColorsInGame()
        {
            List<int> colors = new List<int>();
            if (PlayerManager.instance == null || PlayerManager.instance.players == null) return colors;
            foreach (Player p in PlayerManager.instance.players)
            {
                if (p == null) continue;
                int c = p.colorID();
                if (!colors.Contains(c)) colors.Add(c);
            }
            return colors;
        }

        private static int ColorOfTeam(int teamID)
        {
            foreach (Player p in PlayerManager.instance.players)
            {
                if (p != null && p.TeamID == teamID) return p.colorID();
            }
            return -1;
        }

        // 列見出し用の短い色名 ("Orange" → 日本語辞書で「オレンジ」)
        internal static string ShortTeamName(int color)
        {
            try
            {
                string name = UnboundLib.Utils.ExtraPlayerSkins.GetTeamColorName(color);
                if (!string.IsNullOrEmpty(name)) return name;
            }
            catch (Exception) { }
            return "Team " + (color + 1);
        }

        internal static Color TeamColor(int color)
        {
            try
            {
                PlayerSkin skin = PlayerSkinBank.GetPlayerSkinColors(color);
                if (skin != null) return skin.color;
            }
            catch (Exception) { }
            return Color.white;
        }

        // ---------- 文字列との変換 ----------
        // 「色の番号:カード枚数,候補の枚数,ポイント数,ラウンド数,弾道予測線」を ; で区切る。
        // 例: 0:2,5,2,3,1;1:1,5,2,5,0 (1.1.0 との互換のため "-" も読み込み時は共通値として解釈。
        // 旧版は5項目目を知らないので読み飛ばし、旧版の文字列では5項目目が共通値になる)
        private static string Encode(Dictionary<int, int[]> data)
        {
            List<string> entries = new List<string>();
            foreach (int color in data.Keys.OrderBy(c => c))
            {
                int[] values = data[color];
                if (values.All(v => v == Inherit)) continue;
                entries.Add(color + ":" + string.Join(",", values.Select(v => v == Inherit ? "-" : v.ToString()).ToArray()));
            }
            return string.Join(";", entries.ToArray());
        }

        // 読めない部分は飛ばす。項目が足りなければ Inherit (共通値)、知らない項目が後ろにあれば無視する
        private static Dictionary<int, int[]> Decode(string text)
        {
            Dictionary<int, int[]> data = new Dictionary<int, int[]>();
            if (string.IsNullOrEmpty(text)) return data;
            foreach (string entry in text.Split(';'))
            {
                string[] pair = entry.Split(':');
                int color;
                if (pair.Length != 2 || !int.TryParse(pair[0].Trim(), out color) || color < 0) continue;
                string[] parts = pair[1].Split(',');
                int[] values = new int[RuleCount];
                for (int rule = 0; rule < RuleCount; rule++)
                {
                    int v;
                    values[rule] = rule < parts.Length && int.TryParse(parts[rule].Trim(), out v) && v >= 0
                        ? Mathf.Clamp(v, Min[rule], Max[rule]) : Inherit;
                }
                if (values.Any(v => v != Inherit)) data[color] = values;
            }
            return data;
        }

        private static void SetCurrent(string text)
        {
            if (text == null) text = "";
            if (text == currentText) return;
            current = Decode(text);
            currentText = text;
        }

        // ---------- 変更 (ホスト / オフライン) ----------
        // 指定したチームに全項目の明示値がなければ、現在の共通値から初期化する (既存の明示値は変えない)
        internal static void EnsureTeamsInitialized(IEnumerable<int> colors)
        {
            if (!Plugin.IsHostOrOffline() || colors == null) return;
            Dictionary<int, int[]> data = Decode(Plugin.TeamOverridesConfig.Value);
            bool dirty = false;
            foreach (int color in colors)
            {
                if (color < 0) continue;
                int[] values;
                if (!data.TryGetValue(color, out values))
                {
                    values = new int[RuleCount];
                    for (int r = 0; r < RuleCount; r++) values[r] = Common(r);
                    data[color] = values;
                    dirty = true;
                }
                else
                {
                    for (int r = 0; r < RuleCount; r++)
                    {
                        if (values[r] == Inherit)
                        {
                            values[r] = Common(r);
                            dirty = true;
                        }
                    }
                }
            }
            if (dirty)
            {
                Plugin.TeamOverridesConfig.Value = Encode(data);
            }
        }

        // チームの値をそのまま保存する。共通値と同じ値になっても上書き解除にはしない。
        internal static void SetTeamValue(int color, int rule, int value)
        {
            if (!RuleAvailable(rule) || color < 0) return;
            Dictionary<int, int[]> data = Decode(Plugin.TeamOverridesConfig.Value);
            int[] values;
            if (!data.TryGetValue(color, out values))
            {
                values = new int[RuleCount];
                for (int r = 0; r < RuleCount; r++) values[r] = Common(r);
                data[color] = values;
            }
            else
            {
                for (int r = 0; r < RuleCount; r++)
                {
                    if (values[r] == Inherit) values[r] = Common(r);
                }
            }
            values[rule] = Mathf.Clamp(value, Min[rule], Max[rule]);
            Plugin.TeamOverridesConfig.Value = Encode(data);
        }

        // 全チームの保存済み設定をリセットし、チーム別モード中なら現在の共通値で揃え直す
        internal static void ResetAllTeams(IEnumerable<int> presentColors)
        {
            Dictionary<int, int[]> data = new Dictionary<int, int[]>();
            if (Plugin.UseTeamRulesConfig.Value && presentColors != null)
            {
                foreach (int color in presentColors)
                {
                    if (color < 0 || data.ContainsKey(color)) continue;
                    int[] values = new int[RuleCount];
                    for (int r = 0; r < RuleCount; r++) values[r] = Common(r);
                    data[color] = values;
                }
            }
            Plugin.TeamOverridesConfig.Value = Encode(data);
        }

        // ホスト / オフラインのときだけ Plugin.LoadLocalValues から呼ばれる
        internal static void LoadFromConfig()
        {
            string before = currentText;
            bool useTeam = Plugin.UseTeamRulesConfig != null && Plugin.UseTeamRulesConfig.Value && ModeAllowsTeams() && (!Online() || everyoneSupports);
            SetCurrent(useTeam ? Plugin.TeamOverridesConfig.Value : "");
            // 自分で使う値と配った値がずれている時間を作らないよう、変わったらすぐ配る
            if (currentText != before) Publish();
        }

        // ---------- 同期 ----------
        // 上書きは RPC ではなくルームのプロパティで配る。
        //   - 長さが変わってもよい
        //   - あとから入った人にも Photon が自動で届ける
        //   - 旧バージョンは知らないプロパティを無視するだけで、知らない RPC を受けてエラーになることがない
        // Photon の Hashtable の DLL を参照に足さなくて済むよう、リフレクションで触る。
        private static bool everyoneSupports = false;
        private static float unsupportedSince = -1f; // 全員が対応版でない状態が始まった時刻 (-1 = そうでない)
        private static float nextTick = 0f;
        private static bool syncErrorLogged = false;

        private static bool Online()
        {
            return PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode;
        }

        private static object GetProperty(object owner, string key)
        {
            IDictionary props = AccessTools.Property(owner.GetType(), "CustomProperties").GetValue(owner, null) as IDictionary;
            return props != null && props.Contains(key) ? props[key] : null;
        }

        private static void SetProperty(object owner, string key, object value)
        {
            System.Reflection.MethodInfo set = AccessTools.Method(owner.GetType(), "SetCustomProperties");
            System.Reflection.ParameterInfo[] ps = set.GetParameters();
            IDictionary props = (IDictionary)Activator.CreateInstance(ps[0].ParameterType);
            props[key] = value;
            object[] args = new object[ps.Length]; // 2つ目以降 (期待値など) は省略時と同じ null
            args[0] = props;
            set.Invoke(owner, args);
        }

        private static void SyncFailed(Exception e)
        {
            everyoneSupports = false;
            if (syncErrorLogged) return;
            syncErrorLogged = true;
            UnityEngine.Debug.LogError("[RoundsJPSettings] チームごとの設定を同期できません (共通値を使います): " + e);
        }

        // Plugin.Update から呼ぶ
        internal static void Tick()
        {
            if (Time.unscaledTime < nextTick) return;
            nextTick = Time.unscaledTime + 0.5f;
            if (!Online())
            {
                everyoneSupports = false; // 次の部屋で確かめ直す
                unsupportedSince = -1f;
                remoteTeamMode = false;
                // 前の部屋でホストから受け取った共通値を、自分の設定に戻す
                if (Plugin.TrajectoryGuideConfig != null)
                {
                    Plugin.trajectoryGuide = Mathf.Clamp(Plugin.TrajectoryGuideConfig.Value, 0, 1);
                }
                LoadFromConfig();
                return;
            }
            try
            {
                object me = PhotonNetwork.LocalPlayer;
                // 判定のパッチに失敗していたら名乗らない (自分だけ違うルールで判定してしまうため)
                if (TeamRulesPatches.RoundsReady && TeamRulesPatches.PointsReady && GetProperty(me, PlayerKey) == null)
                {
                    SetProperty(me, PlayerKey, 1);
                }

                bool all = true;
                foreach (object p in PhotonNetwork.PlayerList)
                {
                    if (GetProperty(p, PlayerKey) == null) { all = false; break; }
                }
                everyoneSupports = all;
            }
            catch (Exception e)
            {
                SyncFailed(e);
            }
            if (everyoneSupports) unsupportedSince = -1f;
            else if (unsupportedSince < 0f) unsupportedSince = Time.unscaledTime;

            if (PhotonNetwork.IsMasterClient)
            {
                LoadFromConfig();
                Publish();
            }
            else
            {
                ReadFromRoom();
            }
        }

        // ホスト: 今の上書きをルームに載せる (もう同じものが載っていれば何もしない)
        internal static void Publish()
        {
            if (!Online() || !PhotonNetwork.IsMasterClient) return;
            try
            {
                object room = PhotonNetwork.CurrentRoom;
                string published = GetProperty(room, RoomKey) as string;
                if ((published ?? "") != currentText) SetProperty(room, RoomKey, currentText);
                object publishedTrajectory = GetProperty(room, TrajectoryKey);
                if (!(publishedTrajectory is int) || (int)publishedTrajectory != Plugin.trajectoryGuide)
                {
                    SetProperty(room, TrajectoryKey, Plugin.trajectoryGuide);
                }
            }
            catch (Exception e)
            {
                SyncFailed(e);
            }
        }

        // ホスト以外: ルームに載っているチーム別ルールを使う。空または未設定なら共通ルール
        internal static void ReadFromRoom()
        {
            if (!Online() || PhotonNetwork.IsMasterClient) return;
            try
            {
                object room = PhotonNetwork.CurrentRoom;
                string text = GetProperty(room, RoomKey) as string;
                remoteTeamMode = !string.IsNullOrEmpty(text);
                SetCurrent(text);
                // 旧バージョンのホストは載せていないので、その場合は OFF
                object trajectory = GetProperty(room, TrajectoryKey);
                Plugin.trajectoryGuide = trajectory is int ? Mathf.Clamp((int)trajectory, 0, 1) : 0;
            }
            catch (Exception e)
            {
                remoteTeamMode = false;
                SetCurrent("");
                Plugin.trajectoryGuide = 0;
                SyncFailed(e);
            }
        }

        // ---------- 試合中の目標 ----------
        // ポイント数 / ラウンド数の目標は、試合開始と「続ける」の時点で決めて試合中は動かさない。
        private class Targets
        {
            public int common;
            public readonly Dictionary<int, int> byColor = new Dictionary<int, int>(); // common と違うチームだけ

            public Targets(int common) { this.common = common; }

            public int Get(int color)
            {
                int v;
                return byColor.TryGetValue(color, out v) ? v : common;
            }

            public void Set(int color, int value)
            {
                if (value != common) byColor[color] = value;
            }

            // 試合にいるチームの目標の最大値。まだ誰もいなければ共通値
            public int Highest()
            {
                if (byColor.Count == 0) return common;
                List<int> colors = ColorsInGame();
                return colors.Count == 0 ? common : colors.Max(c => Get(c));
            }
        }

        private static Targets matchPoints = new Targets(2);
        private static Targets matchRounds = new Targets(5);

        internal static bool PointsDiffer { get { return matchPoints.byColor.Count > 0; } }
        internal static bool RoundsDiffer { get { return matchRounds.byColor.Count > 0; } }

        internal static int PointsTarget(int teamID) { return matchPoints.Get(ColorOfTeam(teamID)); }
        internal static int RoundsTarget(int teamID) { return matchRounds.Get(ColorOfTeam(teamID)); }

        internal static int MaxPoints() { return matchPoints.Highest(); }
        internal static int MaxRounds() { return matchRounds.Highest(); }

        private static Targets Build(int rule)
        {
            Targets t = new Targets(Common(rule));
            foreach (int color in ColorsInGame()) t.Set(color, ForColor(color, rule));
            return t;
        }

        internal static void BeginMatch()
        {
            try
            {
                ReadFromRoom();
                matchPoints = Build(Points);
                matchRounds = Build(Rounds);
                if (PointsDiffer || RoundsDiffer)
                {
                    UnityEngine.Debug.Log("[RoundsJPSettings] チームごとのルールで開始: " + currentText);
                }
            }
            catch (Exception e)
            {
                matchPoints = new Targets(Plugin.points);
                matchRounds = new Targets(Plugin.rounds);
                UnityEngine.Debug.LogError("[RoundsJPSettings] チームごとの目標を決められません (共通値を使います): " + e);
            }
        }

        // 決着後の「続ける」。roundsBefore = それまでの roundsToWinGame
        // 勝ったチームも新しい目標は必ず今のラウンド数より大きくなるので、すぐにまた決着することはない
        internal static void ContinueMatch(int roundsBefore)
        {
            Targets old = matchRounds;
            if (!RoundsDiffer) old = new Targets(roundsBefore);
            try
            {
                ReadFromRoom();
                matchPoints = Build(Points);
                Targets next = new Targets(old.common + Plugin.rounds);
                foreach (int color in ColorsInGame()) next.Set(color, old.Get(color) + ForColor(color, Rounds));
                matchRounds = next;
            }
            catch (Exception e)
            {
                matchPoints = new Targets(Plugin.points);
                matchRounds = new Targets(roundsBefore + Plugin.rounds);
                UnityEngine.Debug.LogError("[RoundsJPSettings] 「続ける」のチームごとの目標を決められません (共通値を使います): " + e);
            }
        }
    }

    // =====================================================================
    //  弾道予測線 (初心者向けオプション)
    //
    //  ルールで ON になっているチームのローカルプレイヤーにだけ、自分の弾の
    //  軌道を半透明の線で出す。他人の照準は見えない。弾の動きは MoveTransform
    //  と同じ計算 (初速・重力・ドラッグ) を銃のステータスから再現し、壁に
    //  当たるところで止める。反射カードがあれば反射先も続けて描く。
    //  散布 (spread) やホーミング等の特殊な弾の動きまでは再現しない。
    // =====================================================================
    internal static class TrajectoryGuide
    {
        private const float StepSeconds = 1f / 60f;
        private const float MaxSeconds = 1.6f;
        private const int MaxReflects = 8;
        private const float LineZ = -1f; // プレイヤーより手前に描く

        private static readonly Dictionary<int, LineRenderer> lines = new Dictionary<int, LineRenderer>();
        private static readonly RaycastHit2D[] hitCache = new RaycastHit2D[64];
        private static readonly List<Vector3> points = new List<Vector3>();
        private static readonly HashSet<int> active = new HashSet<int>();
        private static readonly Dictionary<int, Color> lineColors = new Dictionary<int, Color>();
        private static Material lineMaterial;
        private static bool failed = false;

        // Plugin.Update から呼ぶ
        internal static void Tick()
        {
            if (failed) return;
            try
            {
                UpdateLines();
            }
            catch (Exception e)
            {
                failed = true;
                HideAll();
                UnityEngine.Debug.LogError("[RoundsJPSettings] 弾道予測線を停止: " + e);
            }
        }

        private static void UpdateLines()
        {
            active.Clear();
            bool battle = GameManager.instance != null && GameManager.instance.isPlaying && GameManager.instance.battleOngoing;
            if (battle && PlayerManager.instance != null && PlayerManager.instance.players != null)
            {
                foreach (Player player in PlayerManager.instance.players)
                {
                    if (player == null || player.data == null || player.data.view == null || !player.IsLocal) continue;
                    if (player.data.input != null && player.data.input.controlledElseWhere) continue; // サンドボックスのAI
                    if (!player.data.isPlaying || player.data.dead) continue;
                    if (TeamRules.ForPlayer(player.PlayerID, TeamRules.Trajectory) == 0) continue;
                    if (Draw(player)) active.Add(player.PlayerID);
                }
            }
            foreach (KeyValuePair<int, LineRenderer> pair in lines)
            {
                if (pair.Value != null && pair.Value.gameObject.activeSelf != active.Contains(pair.Key))
                {
                    pair.Value.gameObject.SetActive(active.Contains(pair.Key));
                }
            }
        }

        private static void HideAll()
        {
            foreach (KeyValuePair<int, LineRenderer> pair in lines)
            {
                if (pair.Value != null) pair.Value.gameObject.SetActive(false);
            }
        }

        private static LineRenderer LineFor(int playerID)
        {
            LineRenderer line;
            if (lines.TryGetValue(playerID, out line) && line != null) return line;
            if (lineMaterial == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) return null;
                lineMaterial = new Material(shader);
            }
            GameObject go = new GameObject("RoundsJPSettings_TrajectoryGuide");
            UnityEngine.Object.DontDestroyOnLoad(go);
            line = go.AddComponent<LineRenderer>();
            line.material = lineMaterial;
            line.useWorldSpace = true;
            line.widthMultiplier = 0.07f;
            line.numCapVertices = 2;
            line.sortingOrder = 100;
            lines[playerID] = line;
            return line;
        }

        // 1人分の予測線を描く。描けたら true
        private static bool Draw(Player player)
        {
            Gun gun = player.data.weaponHandler != null ? player.data.weaponHandler.gun : null;
            if (gun == null || gun.projectiles == null || gun.projectiles.Length == 0) return false;
            GameObject prefab = gun.projectiles[0] != null ? gun.projectiles[0].objectToSpawn : null;
            if (prefab == null) return false;
            MoveTransform move = prefab.GetComponent<MoveTransform>();
            if (move == null) return false;
            RayCastTrail trail = prefab.GetComponent<RayCastTrail>();
            LayerMask mask = trail != null ? (gun.ignoreWalls ? trail.ignoreWallsMask : trail.mask) : (LayerMask)0;

            Vector3 dir = gun.shootPosition != null ? gun.shootPosition.forward : player.data.aimDirection;
            dir.z = 0f;
            if (dir.sqrMagnitude < 0.0001f) return false;
            dir.Normalize();

            // 弾の初速 (Gun.ApplyProjectileStats と PlayerAPI.GetMyBullet の計算に合わせる)
            Vector3 velocity = dir * (move.localForce.magnitude * gun.projectileSpeed) + move.worldForce * gun.gravity;
            velocity.z = 0f;
            float gravity = move.gravity * gun.gravity;
            float simSpeed = Mathf.Max(0.01f, gun.projectielSimulatonSpeed);
            float seconds = MaxSeconds;
            if (gun.destroyBulletAfter > 0f) seconds = Mathf.Min(seconds, gun.destroyBulletAfter);
            int reflectsLeft = Mathf.Clamp(gun.reflects, 0, MaxReflects);

            // 実弾と同じく自機中心から計算する (壁際で開始点が壁の中に入らないように)
            Vector3 pos = player.transform.position;
            pos.z = LineZ;
            points.Clear();
            points.Add(pos);

            float elapsed = 0f;
            while (elapsed < seconds)
            {
                elapsed += StepSeconds;
                // MoveTransform.Update と同じ順序で速度を更新する
                velocity += gravity * Vector3.down * StepSeconds * simSpeed;
                if ((velocity.magnitude > 2f || move.allowStop) && velocity.magnitude > gun.dragMinSpeed)
                {
                    float dragStep = Mathf.Min(StepSeconds, 0.02f) * simSpeed;
                    velocity -= velocity * Mathf.Clamp(Mathf.Clamp(gun.drag, 0f, 45f) * dragStep, 0f, 1f);
                }
                Vector3 next = pos + velocity * StepSeconds * simSpeed;
                next.z = LineZ;

                RaycastHit2D hit;
                if (mask != 0 && SegmentHit(pos, next, mask, player.transform.root, out hit))
                {
                    Vector3 hitPoint = hit.point;
                    hitPoint.z = LineZ;
                    points.Add(hitPoint);
                    bool hitPlayer = hit.transform != null && hit.transform.root.GetComponent<Player>() != null;
                    if (reflectsLeft <= 0 || hitPlayer) break;
                    reflectsLeft--;
                    velocity = Vector2.Reflect(velocity, hit.normal) * gun.speedMOnBounce;
                    velocity.z = 0f;
                    pos = hitPoint + (Vector3)hit.normal * 0.02f + velocity.normalized * 0.05f;
                    pos.z = LineZ;
                    continue;
                }
                pos = next;
                points.Add(pos);
            }
            if (points.Count < 2) return false;
            // 見た目だけ先頭を少し進める (最初の線分が短いときはそのまま)
            Vector3 first = points[1] - points[0];
            if (first.magnitude > 0.55f) points[0] = points[0] + first.normalized * 0.55f;

            LineRenderer line = LineFor(player.PlayerID);
            if (line == null) return false;
            Color color = TeamRules.TeamColor(player.colorID());
            Color shownColor;
            if (!lineColors.TryGetValue(player.PlayerID, out shownColor) || shownColor != color)
            {
                lineColors[player.PlayerID] = color;
                Gradient gradient = new Gradient();
                gradient.SetKeys(
                    new GradientColorKey[] { new GradientColorKey(color, 0f), new GradientColorKey(color, 1f) },
                    new GradientAlphaKey[] { new GradientAlphaKey(0.65f, 0f), new GradientAlphaKey(0.08f, 1f) });
                line.colorGradient = gradient;
            }
            line.positionCount = points.Count;
            line.SetPositions(points.ToArray());
            if (!line.gameObject.activeSelf) line.gameObject.SetActive(true);
            return true;
        }

        // 線分 pos→next で最初に当たる壁を探す。自分の体とトリガーは無視する
        private static bool SegmentHit(Vector3 pos, Vector3 next, LayerMask mask, Transform ownRoot, out RaycastHit2D best)
        {
            best = new RaycastHit2D();
            Vector3 delta = next - pos;
            float distance = delta.magnitude;
            if (distance < 0.0001f) return false;
            int count = Physics2D.RaycastNonAlloc(pos, delta, hitCache, distance, mask);
            bool found = false;
            float bestDistance = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                RaycastHit2D hit = hitCache[i];
                if (hit.transform == null || hit.collider == null || hit.collider.isTrigger) continue;
                if (hit.transform.root == ownRoot) continue;
                if (hit.distance < bestDistance)
                {
                    bestDistance = hit.distance;
                    best = hit;
                    found = true;
                }
            }
            return found;
        }
    }

    // =====================================================================
    //  チームごとの勝敗判定 (RWF への割り込み)
    //
    //  RWF の判定は3か所。
    //    1) RoundEndHandler.OnRoundEnd     … ラウンド終了時に勝者を探し、「続ける / リマッチ / 終了」を出す
    //    2) RWFGameModeHandler.GetGameWinners … 1) のあとで念のため見る
    //    3) RWFGameMode.RPCA_NextRound     … ポイントが貯まったらラウンド取得にする
    //  1) と 3) に割り込む。2) はジェネリック型のメソッドで Harmony では安全に差し替えられないが、
    //  RWF の roundsToWinGame には全チームの最大値を入れてあるので、そのままで矛盾しない
    //  (最大値に届いたチームがいれば、必ず 1) で先に決着している)。
    //
    //  パッチに失敗したルールは RuleAvailable が false になり、全チーム共通値に戻る。
    //  ほかの機能を巻き込まないよう、PatchAll ではなくここで1つずつ当てる。
    // =====================================================================
    internal static class TeamRulesPatches
    {
        internal static bool RoundsReady = false;
        internal static bool PointsReady = false;

        private static Type gameModeType;
        private static System.Reflection.MethodInfo counterData;
        private static readonly HashSet<string> loggedErrors = new HashSet<string>();

        // 同じ所で毎フレーム失敗してもログがあふれないよう、場所ごとに1回だけ出す
        private static void LogOnce(string where, Exception e)
        {
            if (loggedErrors.Add(where))
            {
                UnityEngine.Debug.LogError("[RoundsJPSettings] " + where + "に失敗: " + e);
            }
        }

        private static HarmonyMethod Mine(string name)
        {
            return new HarmonyMethod(AccessTools.Method(typeof(TeamRulesPatches), name));
        }

        internal static void Apply(Harmony harmony)
        {
            Type endHandler = AccessTools.TypeByName("RWF.RoundEndHandler");
            gameModeType = AccessTools.TypeByName("RWF.GameModes.RWFGameMode");
            if (endHandler == null || gameModeType == null)
            {
                UnityEngine.Debug.Log("[RoundsJPSettings] RWF がないので、ポイント数 / ラウンド数のチームごとの設定は使いません");
                return;
            }

            try
            {
                System.Reflection.MethodBase check = FindWinnerCheck(endHandler);
                if (check == null) throw new MissingMethodException("RoundEndHandler.OnRoundEnd の勝者判定が見つかりません");
                harmony.Patch(check, Mine("WinnerCheck_Prefix"));
                RoundsReady = true;
            }
            catch (Exception e) { LogOnce("ラウンド数のチームごとの判定の準備", e); }

            try
            {
                System.Reflection.MethodBase nextRound = AccessTools.Method(gameModeType, "RPCA_NextRound");
                if (nextRound == null) throw new MissingMethodException("RWFGameMode.RPCA_NextRound が見つかりません");
                // 名前付き引数で渡す (HarmonyX には引数5個ちょうどの古い Patch があり、そちらを選ぶとビルドエラーになる)
                harmony.Patch(nextRound, prefix: Mine("NextRound_Prefix"), finalizer: Mine("NextRound_Finalizer"));
                PointsReady = true;
            }
            catch (Exception e) { LogOnce("ポイント数のチームごとの判定の準備", e); }

            // ここから下は見た目だけ。失敗しても判定には影響しない
            try
            {
                counterData = AccessTools.Method(AccessTools.TypeByName("RWF.RoundCounterExtensions"), "GetData");
                HarmonyMethod post = Mine("RoundCounter_Postfix");
                post.priority = Priority.Last; // RWF がチーム分の丸を並べたあとに直す
                harmony.Patch(AccessTools.Method(typeof(RoundCounter), "ReDraw"), null, post);
            }
            catch (Exception e) { LogOnce("スコア表示の調整の準備", e); }

            try
            {
                System.Reflection.MethodBase show = AccessTools.Method(AccessTools.TypeByName("RWF.PointVisualizerExtensions"), "DoShowPoints",
                    new Type[] { typeof(PointVisualizer), typeof(Dictionary<int, int>), typeof(int[]) });
                harmony.Patch(show, null, Mine("ShowPoints_Postfix"));
            }
            catch (Exception e) { LogOnce("ポイント表示の調整の準備", e); }
        }

        // OnRoundEnd の中のラムダ式「id => gm.GetTeamScore(id.Value).rounds >= maxRounds」を探す。
        // コンパイラが付ける名前 (<OnRoundEnd>b__1 など) の番号には頼らず、int? を受けて bool を返すものを選ぶ
        private static System.Reflection.MethodBase FindWinnerCheck(Type type)
        {
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
            foreach (System.Reflection.MethodInfo m in type.GetMethods(all))
            {
                if (m.Name.IndexOf("<OnRoundEnd>", StringComparison.Ordinal) < 0 || m.ReturnType != typeof(bool)) continue;
                System.Reflection.ParameterInfo[] ps = m.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == typeof(int?)) return m;
            }
            foreach (Type nested in type.GetNestedTypes(all))
            {
                System.Reflection.MethodBase found = FindWinnerCheck(nested);
                if (found != null) return found;
            }
            return null;
        }

        // ---------- ラウンド数 ----------
        private static bool WinnerCheck_Prefix(int? __0, ref bool __result)
        {
            if (!TeamRules.RoundsDiffer || !__0.HasValue) return true;
            try
            {
                int teamID = __0.Value;
                __result = GameModeManager.CurrentHandler.GetTeamScore(teamID).rounds >= TeamRules.RoundsTarget(teamID);
                return false;
            }
            catch (Exception e)
            {
                LogOnce("ラウンド数のチームごとの判定", e);
                return true;
            }
        }

        // ---------- ポイント数 ----------
        // RPCA_NextRound は pointsToWinRound だけを見て「ポイント獲得」か「ラウンド獲得」かを決める。
        // 処理の間だけ pointsToWinRound を、ポイントを取ったチームの目標に差し替える。
        // __0 = ポイントを取ったチーム, __1 = それまでのポイント
        private static void NextRound_Prefix(int[] __0, Dictionary<int, int> __1, out int __state)
        {
            __state = -1; // 差し替える前の値 (-1 = 差し替えていない)
            if (!TeamRules.PointsDiffer || __0 == null || __0.Length == 0) return;
            try
            {
                IGameModeHandler gm = GameModeManager.CurrentHandler;
                if (gm == null || gm.Settings == null || !gm.Settings.ContainsKey("pointsToWinRound")) return;

                // 二重に届いた分は RWF が捨てるので、こちらも何もしない
                object inst = AccessTools.Field(gameModeType, "instance").GetValue(null);
                if (inst == null || (bool)AccessTools.Field(gameModeType, "isTransitioning").GetValue(inst)) return;

                int limit = TeamRules.PointsTarget(__0[0]);
                if (__0.Any(t => TeamRules.PointsTarget(t) != limit))
                {
                    // 目標の違うチームが同時にポイントを取った (RWF 標準のモードでは起きない)。
                    // 先に判定してから、1つの値で同じ結果になるように渡す
                    List<int> notYet = __0.Where(t => __1[t] + 1 < TeamRules.PointsTarget(t)).ToList();
                    if (notYet.Count == __0.Length)
                    {
                        limit = int.MaxValue; // 誰も届いていない
                    }
                    else
                    {
                        limit = 1;
                        // 届いていないチームは +1 されても 0 になるようにして外す。
                        // ラウンドが決まると全チームのポイントは 0 に戻るので、ここで変えても残らない
                        foreach (int t in notYet) __1[t] = -1;
                    }
                }
                __state = (int)gm.Settings["pointsToWinRound"];
                gm.ChangeSetting("pointsToWinRound", limit);
            }
            catch (Exception e)
            {
                LogOnce("ポイント数のチームごとの判定", e);
            }
        }

        // 途中で例外が出ても必ず元に戻す (例外はそのまま通す)
        private static void NextRound_Finalizer(int __state)
        {
            if (__state < 0) return;
            try
            {
                GameModeManager.CurrentHandler.ChangeSetting("pointsToWinRound", __state);
            }
            catch (Exception e)
            {
                LogOnce("ポイント数の設定の復元", e);
            }
        }

        // ---------- 表示 ----------
        private static bool counterTouched = false;

        // 画面左上のスコア。RWF は全チームに最大値ぶんの丸を並べるので、
        // そのチームの目標より先の丸を隠し、ポイントの溜まり具合もチームの目標で塗り直す
        private static void RoundCounter_Postfix(RoundCounter __instance)
        {
            if (!TeamRules.RoundsDiffer && !TeamRules.PointsDiffer && !counterTouched) return;
            try
            {
                object data = counterData.Invoke(null, new object[] { __instance });
                Dictionary<int, int> points = AccessTools.Field(data.GetType(), "teamPoints").GetValue(data) as Dictionary<int, int>;
                Dictionary<int, int> rounds = AccessTools.Field(data.GetType(), "teamRounds").GetValue(data) as Dictionary<int, int>;
                if (points == null || rounds == null) return;
                counterTouched = true; // 隠した丸を次の試合で元に戻すため、以後は毎回通す

                Transform parent = __instance.p1Parent.parent;
                foreach (int team in points.Keys)
                {
                    if (!rounds.ContainsKey(team) || team + 1 >= parent.childCount) continue;
                    Transform row = parent.GetChild(team + 1); // RWF の GetPointPos と同じ並び
                    int target = TeamRules.RoundsTarget(team);
                    for (int j = 0; j < row.childCount; j++)
                    {
                        Image img = row.GetChild(j).GetComponentInChildren<Image>();
                        if (img == null) continue;
                        img.enabled = j < target || j < rounds[team]; // 消さずに隠すだけ (丸の並びと数は RWF が使う)
                        if (j == rounds[team] && points[team] > 0)
                        {
                            img.fillAmount = (float)points[team] / TeamRules.PointsTarget(team);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                LogOnce("スコア表示の調整", e);
            }
        }

        // ポイント獲得の演出。円の塗り具合をチームの目標に合わせる
        // __0 = PointVisualizer, __1 = ポイント, __2 = ポイントを取ったチーム
        private static void ShowPoints_Postfix(PointVisualizer __0, Dictionary<int, int> __1, int[] __2)
        {
            if (!TeamRules.PointsDiffer) return;
            try
            {
                Transform balls = __0.transform.GetChild(1);
                foreach (KeyValuePair<int, int> kv in __1)
                {
                    if (kv.Key >= balls.childCount) continue;
                    Image fill = balls.GetChild(kv.Key).Find("Fill").GetComponent<Image>();
                    // ラウンドを取った直後はポイントが 0 に戻っているので、満タンで見せる (RWF と同じ)
                    fill.fillAmount = kv.Value == 0 && __2.Contains(kv.Key) ? 1f : (float)kv.Value / TeamRules.PointsTarget(kv.Key);
                }
            }
            catch (Exception e)
            {
                LogOnce("ポイント表示の調整", e);
            }
        }
    }

    // =====================================================================
    //  バグ修正パッチ (v1.2.0)
    //  1) 1チーム開始での RWF RoundRobinStrategy.RefreshOrder 例外防止 + ローカル1チーム開始ブロック
    //  2) シーン復帰時の RoundEndHandler.waitingForHost 残留リセット
    //  3) キャラ選択画面の B キー (AI生成) ブロック + RWF CharacterSelectionInstance_Patch_Update / GoBack NRE ガード
    // =====================================================================
    internal static class FixPatches
    {
        private static readonly HashSet<string> loggedErrors = new HashSet<string>();
        private static System.Reflection.FieldInfo playerOrdersField;
        private static System.Reflection.FieldInfo teamOrderField;

        private static void LogOnce(string where, Exception e)
        {
            if (loggedErrors.Add(where))
            {
                UnityEngine.Debug.LogError("[RoundsJPSettings] " + where + "に失敗: " + e);
            }
        }

        private static HarmonyMethod Mine(string name)
        {
            return new HarmonyMethod(AccessTools.Method(typeof(FixPatches), name));
        }

        internal static void Apply(Harmony harmony)
        {
            // Bug 1: RWF RoundRobinStrategy.RefreshOrder / GetPlayers の配列外参照防止
            try
            {
                Type rrType = AccessTools.TypeByName("RWF.Algorithms.RoundRobinStrategy");
                if (rrType != null)
                {
                    playerOrdersField = AccessTools.Field(rrType, "playerOrders");
                    teamOrderField = AccessTools.Field(rrType, "teamOrder");

                    System.Reflection.MethodBase refresh = AccessTools.Method(rrType, "RefreshOrder", new Type[] { typeof(int[]) });
                    if (refresh != null)
                    {
                        harmony.Patch(refresh, prefix: Mine("RoundRobin_RefreshOrder_Prefix"));
                    }

                    System.Reflection.MethodBase getPlayers = AccessTools.Method(rrType, "GetPlayers", new Type[] { typeof(int[]) });
                    if (getPlayers != null)
                    {
                        harmony.Patch(getPlayers, prefix: Mine("RoundRobin_GetPlayers_Prefix"));
                    }
                }
            }
            catch (Exception e) { LogOnce("RoundRobinStrategy の保護パッチ", e); }

            // Bug 3: RWF CharacterSelectionInstance_Patch_Update.Prefix への直接ガード
            try
            {
                Type csiPatchType = AccessTools.TypeByName("RWF.Patches.CharacterSelectionInstance_Patch_Update");
                if (csiPatchType != null)
                {
                    System.Reflection.MethodBase rwfPrefix = AccessTools.Method(csiPatchType, "Prefix");
                    if (rwfPrefix != null)
                    {
                        harmony.Patch(rwfPrefix, prefix: Mine("RwfCharSelectUpdate_Guard_Prefix"));
                    }
                }
            }
            catch (Exception e) { LogOnce("CharacterSelectionInstance_Patch_Update の保護パッチ", e); }
        }

        // Bug 2 補助: Main シーンへ戻ったときに RoundEndHandler.waitingForHost が true のまま残っていれば解除する
        internal static void ResetStaleGameOverState()
        {
            try
            {
                if (GameManager.instance != null && GameManager.instance.isPlaying) return;
                Type endType = AccessTools.TypeByName("RWF.RoundEndHandler");
                if (endType == null) return;
                System.Reflection.FieldInfo instField = AccessTools.Field(endType, "instance");
                System.Reflection.FieldInfo waitField = AccessTools.Field(endType, "waitingForHost");
                if (instField == null || waitField == null) return;
                object inst = instField.GetValue(null);
                if (inst != null && (inst as UnityEngine.Object) != null)
                {
                    waitField.SetValue(inst, false);
                }
            }
            catch (Exception) { }
        }

        // Bug 1: teamOrder が空や1件だけのときに ArgumentOutOfRangeException で落ちない安全な RefreshOrder
        private static bool RoundRobin_RefreshOrder_Prefix(object __instance, int[] winningTeamIDs)
        {
            try
            {
                int[] winners = winningTeamIDs ?? new int[0];
                Dictionary<int, List<Player>> playerOrders = playerOrdersField != null
                    ? playerOrdersField.GetValue(__instance) as Dictionary<int, List<Player>> : null;
                List<int> teamOrder = teamOrderField != null
                    ? teamOrderField.GetValue(__instance) as List<int> : null;

                if (playerOrders != null)
                {
                    foreach (int key in playerOrders.Keys)
                    {
                        if (!winners.Contains(key))
                        {
                            List<Player> list = playerOrders[key];
                            if (list != null && list.Count > 1)
                            {
                                list.Add(list[0]);
                                list.RemoveAt(0);
                            }
                        }
                    }
                }

                if (teamOrder != null && teamOrder.Count > 1)
                {
                    foreach (int winningTeamID in winners)
                    {
                        int winningTeamIndex = teamOrder.IndexOf(winningTeamID);
                        if (winningTeamIndex != -1)
                        {
                            teamOrder.RemoveAt(winningTeamIndex);
                            if (teamOrder.Count > 0)
                            {
                                teamOrder.Add(teamOrder[0]);
                                teamOrder.RemoveAt(0);
                            }
                            teamOrder.Insert(winningTeamIndex, winningTeamID);
                        }
                        else if (teamOrder.Count > 0)
                        {
                            teamOrder.Add(teamOrder[0]);
                            teamOrder.RemoveAt(0);
                        }
                    }
                }
                return false;
            }
            catch (Exception e)
            {
                LogOnce("RoundRobinStrategy.RefreshOrder の安全実行", e);
                return false;
            }
        }

        private static bool RoundRobin_GetPlayers_Prefix(object __instance, ref IEnumerable<Player> __result)
        {
            try
            {
                Dictionary<int, List<Player>> playerOrders = playerOrdersField != null
                    ? playerOrdersField.GetValue(__instance) as Dictionary<int, List<Player>> : null;
                if (playerOrders == null || playerOrders.Count == 0)
                {
                    __result = new List<Player>();
                    return false;
                }
            }
            catch (Exception) { }
            return true;
        }

        // Bug 3: RWF の CharacterSelectionInstance_Patch_Update.Prefix が null 参照で落ちないように止める
        private static bool RwfCharSelectUpdate_Guard_Prefix(CharacterSelectionInstance __0, ref HoverEvent[] __1, ref bool __result)
        {
            if (__0 == null || __0.currentPlayer == null) return true;
            if (__0.currentPlayer.data == null || __0.currentPlayer.data.playerActions == null || __1 == null || __1.Length == 0)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    // Bug 1: ローカルのチーム戦で全員が1チーム (同色) のまま開始してしまうのを防ぐ
    [HarmonyPatch(typeof(CharacterSelectionInstance), "ReadyUp")]
    [HarmonyPriority(Priority.First)]
    internal class CharacterSelectionInstance_ReadyUp_Guard_Patch
    {
        private static bool Prefix(CharacterSelectionInstance __instance, CharacterSelectionInstance[] ___selectors, bool ___isReady)
        {
            try
            {
                // 準備解除は常に通す
                if (___isReady) return true;
                IGameModeHandler gm = GameModeManager.CurrentHandler;
                if (gm == null || !gm.AllowTeams) return true;
                if (___selectors == null) return true;

                int numReady = 1; // この呼び出しで自分も準備OKになる想定
                int numPlayers = 0;
                HashSet<int> colors = new HashSet<int>();

                for (int i = 0; i < ___selectors.Length; i++)
                {
                    CharacterSelectionInstance s = ___selectors[i];
                    if (s == null) continue;
                    if (s != __instance && (bool)AccessTools.Field(typeof(CharacterSelectionInstance), "isReady").GetValue(s))
                    {
                        numReady++;
                    }
                    if (s.currentPlayer != null)
                    {
                        numPlayers++;
                        colors.Add(s.currentPlayer.colorID());
                    }
                }

                if (numPlayers >= 2 && numReady >= numPlayers && colors.Count < 2)
                {
                    LobbyPanel.NotifySingleTeamBlocked();
                    UnityEngine.Debug.Log("[RoundsJPSettings] チームが1色だけのため開始を保留しました (2チーム以上に分けてください)");
                    return false;
                }
            }
            catch (Exception) { }
            return true;
        }
    }

    // Bug 3: ローカルのキャラ選択画面で B キーによる AI プレイヤー追加を止める (サンドボックスのテストAIは維持)
    [HarmonyPatch(typeof(PlayerAssigner), "CreatePlayer")]
    [HarmonyPriority(Priority.First)]
    internal class PlayerAssigner_CreatePlayer_Guard_Patch
    {
        private static bool Prefix(bool isAI)
        {
            if (!isAI) return true;
            try
            {
                bool inSandbox = GM_Test.instance != null && GM_Test.instance.gameObject.activeInHierarchy;
                if (!inSandbox && (LobbyPanel.IsLocalCharacterSelectOpen() || (MainMenuHandler.instance != null && MainMenuHandler.instance.isOpen)))
                {
                    UnityEngine.Debug.Log("[RoundsJPSettings] キャラ選択画面での AI 追加 (B キー) を無効化しました");
                    return false;
                }
            }
            catch (Exception) { }
            return true;
        }
    }

    // Bug 3: CharacterSelectionInstance.Update 自体の安全ガード (playerActions が null のプレイヤー等)
    [HarmonyPatch(typeof(CharacterSelectionInstance), "Update")]
    [HarmonyPriority(Priority.First)]
    internal class CharacterSelectionInstance_Update_Guard_Patch
    {
        private static bool Prefix(CharacterSelectionInstance __instance, HoverEvent[] ___buttons)
        {
            if (__instance == null || __instance.currentPlayer == null) return true;
            if (__instance.currentPlayer.data == null || __instance.currentPlayer.data.playerActions == null
                || ___buttons == null || ___buttons.Length == 0)
            {
                return false;
            }
            return true;
        }
    }

    // Bug 3: GoBack.Update で playerActions が null のキャラ選択枠が残っていても NRE で止まらずリセットする
    [HarmonyPatch(typeof(GoBack), "Update")]
    [HarmonyPriority(Priority.First)]
    internal class GoBack_Update_Guard_Patch
    {
        private static void Prefix(GoBack __instance)
        {
            if (__instance == null) return;
            try
            {
                if (!Input.GetKeyDown(KeyCode.Escape)) return;
                CharacterSelectionInstance[] list = __instance.GetComponentsInChildren<CharacterSelectionInstance>(true);
                for (int i = 0; i < list.Length; i++)
                {
                    CharacterSelectionInstance csi = list[i];
                    if (csi != null && csi.currentPlayer != null
                        && (csi.currentPlayer.data == null || csi.currentPlayer.data.playerActions == null))
                    {
                        csi.ResetMenu();
                    }
                }
            }
            catch (Exception) { }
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
            if (extraPicksInProgress || playerIDsToPick.Count < 1)
            {
                yield break;
            }

            // 追加で引く回数はチームごとに違うことがある。途中で設定が変わってもずれないよう最初に決める
            List<int> extraCounts = new List<int>();
            int maxExtra = 0;
            foreach (int id in playerIDsToPick)
            {
                int extra = TeamRules.ForPlayer(id, TeamRules.Picks) - 1;
                extraCounts.Add(extra);
                maxExtra = Math.Max(maxExtra, extra);
            }
            if (maxExtra < 1)
            {
                yield break;
            }

            lockPickQueue = true;
            extraPicksInProgress = true;
            yield return Plugin.instance.WaitForSyncUp();

            for (int n = 0; n < maxExtra; n++)
            {
                yield return Plugin.instance.WaitForSyncUp();
                for (int i = 0; i < playerIDsToPick.Count; i++)
                {
                    if (n >= extraCounts[i]) continue; // このチームはもう引き終わった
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
        // __0 = 引く人のプレイヤー番号
        private static bool Prefix(int __0)
        {
            return TeamRules.ForPlayer(__0, TeamRules.Picks) != 0;
        }
    }

    [HarmonyPatch(typeof(CardChoice), "DoPick")]
    [HarmonyPriority(Priority.First)]
    internal class CardChoice_DoPick_Patch
    {
        private static bool Prefix(int picketIDToSet)
        {
            DrawN.currentDraws = TeamRules.ForPlayer(picketIDToSet, TeamRules.Draws); // このあとの StartPick / Spawn で使う
            return TeamRules.ForPlayer(picketIDToSet, TeamRules.Picks) != 0;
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

        // 今引いている人のチームの候補枚数。DoPick のたびに決め直す (0 = まだ誰も引いていない)
        internal static int currentDraws = 0;

        internal static int Count
        {
            get { return currentDraws > 0 ? currentDraws : Plugin.draws; }
        }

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
            get { return Count != 5 || layoutModified; }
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

            int n = DrawN.Count;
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
            int n = DrawN.Count;
            __result.transform.localScale = DrawN.GetScale(n);
            PhotonView view = __result.GetComponent<PhotonView>();
            if (view != null)
            {
                if (n == Plugin.draws)
                {
                    NetworkingManager.RPC_Others(typeof(CardChoice_Spawn_Patch), "RPCO_ScaleCard", new object[] { view.ViewID });
                }
                else
                {
                    // チームごとの枚数のときだけ枚数も送る。チームごとの値は全員が対応版のときしか
                    // 有効にならないので、この RPC が旧バージョンの人に届くことはない
                    NetworkingManager.RPC_Others(typeof(CardChoice_Spawn_Patch), "RPCO_ScaleCardN", new object[] { view.ViewID, n });
                }
            }
        }

        [UnboundRPC]
        private static void RPCO_ScaleCardN(int viewID, int n)
        {
            PhotonView view = PhotonView.Find(viewID);
            if (view != null)
            {
                view.gameObject.transform.localScale = DrawN.GetScale(n);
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
    //  チームごとの上書きがあるときは、チームごとに同じ計算をする (TeamRules.ContinueMatch)。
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
                // チームごとの目標も「そのチームの今の目標 + そのチームの設定値」に伸ばす。
                // 上書きがなければ MaxRounds = __state + Plugin.rounds / MaxPoints = Plugin.points で従来と同じ
                TeamRules.ContinueMatch(__state);
                if (__state > 0 && gm.Settings.ContainsKey("roundsToWinGame"))
                {
                    gm.ChangeSetting("roundsToWinGame", TeamRules.MaxRounds());
                }
                if (gm.Settings.ContainsKey("pointsToWinRound"))
                {
                    gm.ChangeSetting("pointsToWinRound", TeamRules.MaxPoints());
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
            { "Trajectory guide", "弾道予測線（初心者向け）|弾道予測線|弾の軌道ガイド" },
            { "Fixed starting sides", "開始サイドを固定する|チームの左右を固定|毎ラウンド同じ左右から始める|チームの左右を入れかえない|左右を入れかえない|チームの左右：ランダムをオフ" },
            { "RULES", "ゲーム設定|ルール" },
            { "Only the host can change these", "ホストだけが変えられます|ホストのオプション" },
            // チームごとのルール / パネル改修 (v1.2.0)
            { "Common rules", "共通ルール|ぜんたいルール" },
            { "Team rules", "チーム別ルール|チームルール" },
            { "Applies to", "対象のチーム|チームを選ぶ|チーム" },
            { "All teams", "全チーム共通|すべてのチーム" },
            { "Reset this team's rules", "このチームの設定を消す|このチームをリセット|チームをリセット" },
            { "Reset all team rules", "全チームの設定をリセット|すべてのチームをリセット" },
            { "Need at least 2 teams to start", "2チーム以上に分けてください|2チーム以上でかいしできます" },
            { "Join to configure teams", "参加するとチームが表示されます|プレイヤーがはいったらチームが出ます" },
            { "* Some teams have their own value", "* チームごとに違う値があります|* チームで数がちがう" },
            { "* Set for this team only", "* このチームだけの値|* このチームだけ" },
            { "Team rules are off in this mode", "このモードではチーム別ルールは使えません|このモードはすべてのプレイヤーが同じルール" },
            { "Team rules are off: someone has an older mod version", "古い MOD の人がいるのでチーム別ルールはオフ|MOD のバージョンがちがうのでチームのルールはオフ" },
            { "Team rules can be set in the lobby", "チーム別ルールはロビーのルールパネルで変えられます|チームのルールはロビーで変えられます|チームのルールはロビーで" },
            { "select game mode", "ゲームモードを選ぶ|ゲームモード" },
            { "select team", "チームを選ぶ" },
            { "ON", "オン" },
            { "OFF", "オフ" },
            // UnboundLib StatsViewer (カード選択画面のステータス表示)
            { "Gun Stats", "銃ステータス|じゅうステータス" },
            { "Other Stats", "その他ステータス|そのたステータス" },
            { "Character Stats", "キャラステータス|キャラクター" },
            { "Block Stats", "ブロックステータス|ブロック" },
            { "Ammo Regen", "弾薬回復|たまかいふく" },
            { "Max Ammo", "最大弾数|さいだいだんすう" },
            { "Reload Time Mult", "リロード倍率|リロードばいりつ" },
            { "Reload Time Add", "リロード加算|リロードかさん" },
            { "Reload Time", "リロード時間|リロードじかん" },
            { "Calculated Reload Time", "計算リロード時間|リロードじかん(けいさん)" },
            { "Default Cooldown", "基本クールダウン|きほんクールダウン" },
            { "Lock Gun To Default", "銃を初期値で固定|じゅうをしょきちでこてい" },
            { "Unblockable", "ブロック不可|ブロックふか" },
            { "Ignore Walls", "壁貫通|かべかんつう" },
            { "Number Of Projectiles", "弾数|だんすう" },
            { "Damage", "ダメージ" },
            { "Bullet Damage Mult", "弾ダメージ倍率|ダメージばいりつ" },
            { "Calculated Damage", "計算ダメージ|ダメージ(けいさん)" },
            { "Percentage Damage (Of Target Health)", "割合ダメージ|わりあいダメージ" },
            { "Size", "サイズ" },
            { "Knockback", "ノックバック" },
            { "Projectile Speed", "弾速|たまのスピード" },
            { "Projectile Sim Speed", "弾シミュレーション速度|たまシミュレーションそくど" },
            { "Gravity", "重力|じゅうりょく" },
            { "Attack Speed", "連射速度|れんしゃそくど" },
            { "Speed Mult On Bounce", "バウンド時速度倍率|バウンドじそくどばいりつ" },
            { "Damage Mult On Bounce", "バウンド時ダメージ倍率|バウンドじダメージばいりつ" },
            { "Spread", "拡散|かくさん" },
            { "Spread Mult", "拡散倍率|かくさんばいりつ" },
            { "Calculated Spread", "計算拡散|かくさん(けいさん)" },
            { "Drag", "空気抵抗|くうきていこう" },
            { "Drag Min Speed", "最低減速速度|さいていげんそくそくど" },
            { "Time Between Bullets", "弾間隔|たまかんかく" },
            { "Reflects", "反射回数|はんしゃかいすう" },
            { "Bursts", "バースト数|バーストすう" },
            { "Slow", "スロウ" },
            { "Damage After Distance Mult", "距離減衰倍率|きょりげんすいばいりつ" },
            { "Don't Allow Auto Fire", "オート連射不可|オートれんしゃふか" },
            { "Destroy Bullet After", "弾の消滅時間|たまのしょうめつじかん" },
            { "Use Charge", "チャージ使用|チャージしよう" },
            { "Charge Number Of Projectiles To", "チャージ時弾数|チャージじだんすう" },
            { "Charge Damage Mult", "チャージ時ダメージ倍率|チャージじダメージばいりつ" },
            { "Charge Spread To", "チャージ時拡散|チャージじかくさん" },
            { "Charge Recoil To", "チャージ時反動|チャージじはんどう" },
            { "Projectile Color", "弾の色|たまのいろ" },
            { "Size Mult", "サイズ倍率|サイズばいりつ" },
            { "Max Health", "最大体力|さいだいたいりょく" },
            { "Calculated Scale", "計算サイズ|サイズ(けいさん)" },
            { "Calculated Mass", "計算質量|しつりょう(けいさん)" },
            { "Movement Speed", "移動速度|いどうそくど" },
            { "Jump", "ジャンプ力|ジャンプりょく" },
            { "Jumps", "ジャンプ回数|ジャンプかいすう" },
            { "Gravity Force", "重力強度|じゅうりょくきょうど" },
            { "Regeneration", "自然回復|しぜんかいふく" },
            { "Life Steal", "ライフスティール" },
            { "Respawns", "リスポーン数|リスポーンすう" },
            { "Seconds To Take Damage Over", "継続ダメージ時間|けいぞくダメージじかん" },
            { "Refresh On Damage", "被弾時リセット|ひだんじリセット" },
            { "Automatic Reload", "自動リロード|じどうリロード" },
            { "Cooldown Mult", "クールダウン倍率|クールダウンばいりつ" },
            { "Cooldown Add", "クールダウン加算|クールダウンかさん" },
            { "Cooldown", "クールダウン" },
            { "Calculated Cooldown", "計算クールダウン|クールダウン(けいさん)" },
            { "Force To Add", "追加ノックバック|ついかノックバック" },
            { "Force To Add Up", "上方向ノックバック|うえほうこうノックバック" },
            { "Additional Blocks", "追加ブロック数|ついかブロックすう" },
            { "Healing", "回復量|かいふくりょう" },
            { "Auto Block", "自動ブロック|じどうブロック" },
            // UnboundLib
            { "MODS", "MOD" },
            { "LOCAL", "ローカル" },
            { "Toggle Cards", "カードのオン/オフ" },
            { "Toggle Levels", "マップのオン/オフ" },
            { "CREDITS", "クレジット" },
            { "ROUNDS UNBOUND", "ROUNDS UNBOUND 設定|ROUNDS UNBOUND オプション" },
            { "Rounds Unbound Options", "ROUNDS UNBOUND の設定|ROUNDS UNBOUND のオプション" },
            { "Lock mouse to the game window (normally the game only does this for exclusive fullscreen)", "マウスをゲーム画面に固定する|マウスをゲームの外に出さない|マウスをロックする" },
            { "Sync art with host in multiplayer games", "マルチプレイでホストと絵を同期する|ホストと見た目を合わせる" },
            // カード/マップのオン・オフ画面 (UnboundLib)
            { "Toggle All", "全部オン/オフ|すべてオン/オフ" },
            { "Search...", "検索...|さがす..." },
            { "Search", "検索|さがす" },
            { "Help", "ヘルプ" },
            { "Vanilla", "バニラ" },
            { "Modded", "MOD のみ" },
            { "Default physics", "標準の物理|デフォルト物理" },
            // "Draw Thumbnails" / "Redraw All" は UnboundLib が表示文字を読み戻して
            // 状態判定に使うため訳さない (訳すとボタンの動作が変わる)
            { "Redraw Selected Map Thumbnails", "選んだマップの画像を描き直す|マップの画像を作りなおす" },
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
        private static readonly Regex sortBy = new Regex(@"^Sort By:\s*(Name|Rarity)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex viewing = new Regex(@"^Viewing:\s*(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex perLine = new Regex(@"^(?:Cards|Maps) Per Line:\s*(\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static string Color(string name)
        {
            string jp;
            return colors.TryGetValue(name.Trim(), out jp) ? jp : name;
        }

        internal static string Translate(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return s;
            }
            string trimmed = s.Trim();
            string jp;
            if (exact.TryGetValue(trimmed, out jp))
            {
                return jp;
            }
            if (s.Length > 120)
            {
                return s;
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
            // カード/マップのオン・オフ画面の表示
            m = sortBy.Match(trimmed);
            if (m.Success)
            {
                return string.Equals(m.Groups[1].Value, "Name", StringComparison.OrdinalIgnoreCase)
                    ? "並び順：名前|ソート：名前" : "並び順：レア度|ソート：レアリティ";
            }
            m = viewing.Match(trimmed);
            if (m.Success)
            {
                string cat = m.Groups[1].Value.Trim();
                string catJp;
                if (exact.TryGetValue(cat, out catJp) &&
                    (string.Equals(cat, "Vanilla", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(cat, "Modded", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(cat, "Default physics", StringComparison.OrdinalIgnoreCase)))
                {
                    List<string> outs = new List<string>();
                    foreach (string c in catJp.Split('|')) outs.Add("表示中：" + c);
                    return string.Join("|", outs.ToArray());
                }
                return "表示中：" + cat;
            }
            m = perLine.Match(trimmed);
            if (m.Success)
            {
                bool cards = trimmed.StartsWith("Cards", StringComparison.OrdinalIgnoreCase);
                return (cards ? "1行のカード数：" : "1行のマップ数：") + m.Groups[1].Value;
            }
            return s;
        }

        // ---------- フォント ----------
        // ゲームは言語ごとにフォントを切り替えていて、日本語は NotoSansJP-Light SDF を使う。
        // このフォントはゲーム内で使う字だけを収めた部分フォントなので、訳語に使えない漢字がある。
        //  - まずゲーム標準の日本語フォント単体で全部出せる候補を優先して見た目を揃える
        //  - 部分フォントにない漢字を含む訳語は、OS の日本語フォントをフォールバックに足して表示する
        //  - それでも出せない字がある場合だけ、□ にせず英語のまま出す
        internal static TMP_FontAsset japaneseFont = null;
        private static float nextSearchTime = 0f;
        private static int searchCount = 0;
        private static readonly List<TMP_Text> pending = new List<TMP_Text>();
        private static readonly Dictionary<string, bool> nativeCoverCache = new Dictionary<string, bool>();
        private static readonly Dictionary<string, bool> fallbackCoverCache = new Dictionary<string, bool>();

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

        private static bool FontHasDirect(TMP_FontAsset f, char c)
        {
            try { return f != null && f.HasCharacter(c, false, false); }
            catch (Exception) { return false; }
        }

        private static bool FontHas(TMP_FontAsset f, char c)
        {
            try { return f != null && f.HasCharacter(c, true, true); }
            catch (Exception) { return false; }
        }

        private static string MissingCharsDirect(TMP_FontAsset f, string s)
        {
            string missing = "";
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c) || missing.IndexOf(c) >= 0) continue;
                if (!FontHasDirect(f, c)) missing += c;
            }
            return missing;
        }

        private static string MissingCharsWithFallback(TMP_FontAsset f, string s)
        {
            string missing = "";
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c) || missing.IndexOf(c) >= 0) continue;
                if (!FontHas(f, c)) missing += c;
            }
            return missing;
        }

        private static bool JapaneseFontCoversNative(string s)
        {
            bool ok;
            if (!nativeCoverCache.TryGetValue(s, out ok))
            {
                ok = MissingCharsDirect(japaneseFont, s).Length == 0;
                nativeCoverCache[s] = ok;
            }
            return ok;
        }

        private static bool JapaneseFontCoversAny(string s)
        {
            bool ok;
            if (!fallbackCoverCache.TryGetValue(s, out ok))
            {
                ok = MissingCharsWithFallback(japaneseFont, s).Length == 0;
                fallbackCoverCache[s] = ok;
            }
            return ok;
        }

        private static void EnsureOsFontLoaded()
        {
            if (!osFontTried)
            {
                osFontTried = true;
                osFont = LoadOsFont();
            }
            if (japaneseFont != null && osFont != null && AddFallback(japaneseFont, osFont))
            {
                fallbackCoverCache.Clear();
            }
        }

        private static TMP_FontAsset FindJapaneseFont()
        {
            // 1) 名前に JP を含む読み込み済みフォント (ゲーム本体の NotoSansJP-Light SDF など)
            foreach (TMP_FontAsset f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (f != null && f.name.IndexOf("JP", StringComparison.OrdinalIgnoreCase) >= 0 && FontHasDirect(f, 'ン'))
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
                if (first != '\0' && FontHasDirect(t.font, first) && FontHasDirect(t.font, 'ン'))
                {
                    return t.font;
                }
            }
            return null;
        }

        // 訳語ごとに、ゲームの日本語フォント (および OS フォールバック) で出せない字をログに書き出す
        private static void ReportMissing()
        {
            List<string> all = new List<string>(exact.Values);
            all.AddRange(colors.Values);
            all.Add("を待っています");
            all.Add("チームにポイント");
            all.Add("並び順：名前|ソート：名前");
            all.Add("並び順：レア度|ソート：レアリティ");
            all.Add("表示中：バニラ");
            all.Add("1行のカード数：0123456789");
            all.Add("1行のマップ数：0123456789");
            int fallbackUsed = 0;
            int bad = 0;
            foreach (string entry in all.Distinct())
            {
                // 「第1候補|第2候補|...」のうちゲーム標準フォント単体で出せるものがあるか
                string[] candidates = entry.Split('|');
                bool nativeOk = false;
                foreach (string c in candidates)
                {
                    if (MissingCharsDirect(japaneseFont, c).Length == 0) { nativeOk = true; break; }
                }
                if (nativeOk) continue;

                bool fallbackOk = false;
                if (osFont != null)
                {
                    foreach (string c in candidates)
                    {
                        if (MissingCharsWithFallback(japaneseFont, c).Length == 0) { fallbackOk = true; break; }
                    }
                }
                if (fallbackOk)
                {
                    fallbackUsed++;
                }
                else
                {
                    bad++;
                    UnityEngine.Debug.Log("[RoundsJPSettings] フォントにない字: 「" + MissingCharsWithFallback(japaneseFont, entry.Replace("|", "")) + "」 in 「" + entry + "」");
                }
            }
            UnityEngine.Debug.Log("[RoundsJPSettings] 日本語フォント: " + japaneseFont.name
                + " / OSフォールバック使用訳語: " + fallbackUsed + " 件 / 英語のまま出す訳語: " + bad + " 件");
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
            // 1) ゲーム標準の日本語フォント単体で全部出せる最初の候補を使う
            foreach (string c in candidates)
            {
                if (JapaneseFontCoversNative(c))
                {
                    if (text.font != japaneseFont)
                    {
                        text.font = japaneseFont;
                    }
                    return c;
                }
            }
            // 2) OS 日本語フォントがまだなら読み込んでフォールバックに足す
            if (!osFontTried)
            {
                EnsureOsFontLoaded();
            }
            // 3) OS フォールバック込みで出せる最初の候補 (最も自然な第1候補優先) を使う
            if (osFont != null)
            {
                foreach (string c in candidates)
                {
                    if (JapaneseFontCoversAny(c))
                    {
                        if (text.font != japaneseFont)
                        {
                            text.font = japaneseFont;
                        }
                        return c;
                    }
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
                                if (f != null) names.Add(f.name + (FontHasDirect(f, 'ン') ? "(ン有)" : ""));
                            }
                            UnityEngine.Debug.LogWarning("[RoundsJPSettings] 日本語フォントが見つかりません。読み込み済みフォント: " + string.Join(", ", names.ToArray()));
                        }
                        return;
                    }
                    EnsureOsFontLoaded();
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

        private static bool AddFallback(TMP_FontAsset font, TMP_FontAsset fallback)
        {
            if (fallback == null || font == fallback) return false;
            if (font.fallbackFontAssetTable == null) font.fallbackFontAssetTable = new List<TMP_FontAsset>();
            if (!font.fallbackFontAssetTable.Contains(fallback))
            {
                font.fallbackFontAssetTable.Add(fallback);
                return true;
            }
            return false;
        }

        // ---------- カード/マップのオン・オフ画面 ----------
        // この画面のボタンや説明文は UnboundLib のプレハブに焼き込まれていて、
        // text への代入を通らないので上のパッチで訳せない。画面が開いている間だけ
        // 上部 (Top) と説明 (InfoMenu) の文字を見て、辞書にあるものは入れ直して訳す。
        // 辞書にない英語は1回だけログに出す (訳語追加の材料にする)。
        private static float nextToggleMenuTime = 0f;
        private static readonly HashSet<string> loggedUntranslated = new HashSet<string>();

        internal static void ToggleMenuTick()
        {
            if (Plugin.TranslateConfig == null || !Plugin.TranslateConfig.Value) return;
            if (Time.unscaledTime < nextToggleMenuTime) return;
            nextToggleMenuTime = Time.unscaledTime + 1f;
            try
            {
                foreach (Canvas canvas in UnityEngine.Object.FindObjectsOfType<Canvas>())
                {
                    if (canvas == null || !canvas.gameObject.activeInHierarchy) continue;
                    string menuName = null;
                    if (canvas.name.StartsWith("CardMenuCanvas", StringComparison.Ordinal)) menuName = "CardMenu";
                    else if (canvas.name.StartsWith("MapMenuCanvas", StringComparison.Ordinal)) menuName = "MapMenu";
                    else continue;
                    foreach (string part in new string[] { "Top", "InfoMenu" })
                    {
                        Transform root = canvas.transform.Find(menuName + "/" + part);
                        if (root == null) continue;
                        foreach (TMP_Text t in root.GetComponentsInChildren<TMP_Text>(true))
                        {
                            if (t == null || !t.gameObject.activeInHierarchy) continue;
                            TMP_InputField input = t.GetComponentInParent<TMP_InputField>();
                            if (input != null && t != input.placeholder) continue;
                            string s = t.text;
                            if (string.IsNullOrEmpty(s) || HasJapanese(s)) continue;
                            string trimmed = s.Trim();
                            if (Translate(trimmed) != trimmed)
                            {
                                t.text = s; // set_text のパッチで訳される
                            }
                            else if (trimmed.Length > 1 && loggedUntranslated.Add(trimmed))
                            {
                                UnityEngine.Debug.Log("[RoundsJPSettings] 未訳 (カード/マップ画面): " + trimmed.Replace("\r", "\\r").Replace("\n", "\\n"));
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                nextToggleMenuTime = float.MaxValue;
                UnityEngine.Debug.LogError("[RoundsJPSettings] カード/マップ画面の日本語化を停止: " + e);
            }
        }

        // Plugin.Update から呼ぶ。読み込まれた英字フォントに代わりのフォントを足す
        internal static void FallbackTick()
        {
            if (fallbackBroken || japaneseFont == null || Time.unscaledTime < nextFallbackTime) return;
            nextFallbackTime = Time.unscaledTime + 2f;
            try
            {
                EnsureOsFontLoaded();
                bool changed = false;
                foreach (TMP_FontAsset f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                {
                    if (f == null || f == japaneseFont || f == osFont) continue;
                    if (!patchedFonts.Add(f.GetInstanceID())) continue;
                    if (f.name.IndexOf("JP", StringComparison.OrdinalIgnoreCase) >= 0) continue; // 日本語フォント自身は EnsureOsFontLoaded で処理済み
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
