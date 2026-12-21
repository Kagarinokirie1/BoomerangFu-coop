// 此段保留同一方法的完整控制流和相关字段，继续拆分会割裂状态处理。其余职责已按模块分文件。
using System;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Patches;
using BoomerangFuOnline.Runtime;
using BoomerangFuOnline.UI;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline
{
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public partial class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log = null!;
        internal static Plugin Instance = null!;

        internal OnlineSession Session;
        internal SteamFriendsLink Friends;
        internal NetSyncBehaviour Sync;
        internal OnlinePanel Panel;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            // 联机时窗口失焦不能暂停，否则收不到包
            /// <summary>终极隔离开关：跳过全部 Harmony 补丁</summary>
            const bool SkipAllPatches = false;   // 恢复补丁（流程追踪要用）

            // 双开时必须让后台也继续运行：否则点另一个窗口，这边就直接暂停。
            Application.runInBackground = true;
            Log.LogInfo("Boomerang Fu Online v" + PluginInfo.Version + " 加载中……");

            // ★ 2.25.73：本机网络模拟器（单向延迟/抖动/丢包）。文件不在就是关，行为一个字节都不变。
            Net.NetSim.Load();

            // ★ 2.25.74：回放延迟自动档（按实测抖动选 100/80/60，并落盘记住）
            NetClientTuning.Load();

            // ★ 2.25.77：诊断日志总开关（默认静音；放 bfo_verbose.flag 即全开）
            Diag.Load();

            // ★ 2.25.97：伪装分身的同步（bfo_decoy_off.flag 可整段关掉）
            DecoySync.Load();

            // ★ 2.25.108：分身动诊断（bfo_decoy_probe.flag；只读探针，默认静音）
            Runtime.DecoyMotionProbe.Load();

            // BepInEx 5 不会自动应用插件里的 [HarmonyPatch]，必须手动 PatchAll
            // 逐个类型打补丁，而不是 PatchAll。
            //
            // PatchAll 是整批的：只要有一个补丁的目标方法签名对不上（比如我把
            // BuildMatchPlaylist 写成了 GameManager 的），整批回滚，而且只在日志里
            // 留一段异常 —— 后面所有改动都白做，界面上毫无提示。
            // 这里逐个 patch、逐个 catch，失败清单直接显示在 F1 面板上。
            try
            {
                var harmony = new Harmony(PluginInfo.Guid);
                var failed = new System.Collections.Generic.List<string>();
                int applied = 0;

                // 终极隔离开关：为 true 时一个补丁都不打，用来判断
                // "大厅卡死"到底是不是某个 Harmony 补丁造成的。
                if (SkipAllPatches)
                {
                    Log.LogWarning("[隔离测试] 已跳过全部 Harmony 补丁");
                }

                foreach (var type in typeof(Plugin).Assembly.GetTypes())
                {
                    if (SkipAllPatches)
                    {
                        break;
                    }
                    if (type.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0)
                    {
                        continue;
                    }
                    try
                    {
                        var list = harmony.CreateClassProcessor(type).Patch();
                        applied += list != null ? list.Count : 0;
                    }
                    catch (System.Exception ex)
                    {
                        var msg = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                        failed.Add(type.Name + " → " + msg);
                    }
                }

                PatchHealth.Applied = applied;
                PatchHealth.Failed = failed;

                if (failed.Count == 0)
                {
                    Log.LogInfo($"Harmony 补丁已应用，覆盖 {applied} 个方法");
                }
                else
                {
                    Log.LogError($"Harmony 有 {failed.Count} 个补丁没挂上（共成功 {applied} 个）：");
                    foreach (var s in failed)
                    {
                        Log.LogError("    " + s);
                    }
                }
            }
            catch (System.Exception ex)
            {
                Log.LogError("Harmony 初始化失败：" + ex);
            }

            Session = new OnlineSession();
            if (ScenarioCheck.Seats) SeatScenario.Setup(Session);
            Session.InMatchSettings = () => Singleton<UIManager>.Instance?.GetCurrentMenu() is UIMenuMatchSettings;
            Session.ReadMapPacks = Runtime.SharedMaps.ReadLocal;
            Session.ReadCharacters = Runtime.QuickMatch.ReadUnlocked;
            Session.ReadSelection = i => (int)QuickMatch.Characters[i];
            Session.ReadHat = QuickMatch.ReadHat;
            Session.HatAllowed = QuickMatch.SharedHat;
            Session.MoveCpuAppearance = QuickMatch.MoveCpuAppearance;
            Session.OnClash += Patches.ClashPatch.Play;
            Session.SettingsRosterChanged += Runtime.QuickMatch.RefreshSettingsRoster;
            Friends = new SteamFriendsLink(Session);
            Sync = gameObject.AddComponent<NetSyncBehaviour>();
            Sync.Session = Session;
            // ★ 2.25.42：某个客机掉线 → 只把那一个槽的代理交回 AI（会话不断）。
            Session.OnPeerLost += slot => Sync.OnPeerLost(slot);
            // ★ 2.25.88：隧道抽风 → 先把代理冻住（原地不动、不交 AI），等它回来
            Session.OnPeerFrozen += slot => Sync.FreezePeerProxy(slot);
            Panel = gameObject.AddComponent<OnlinePanel>();
            Panel.Session = Session;
            Panel.Sync = Sync;

            Session.OnConnected += () =>
            {
                Log.LogInfo("连接建立");
                _lastHandledLevelStamp = _selfStartedLevelStamp = 0;
                _lastLaunchTime = -999f;
                if (Session.Role == NetRole.Host)
                {
                    AutoBindRemotePlayer();
                }
            };
            Session.OnDisconnected += () =>
            {
                Log.LogInfo("连接断开");
                bool wasClient = Session.Role == NetRole.Client;
                Session.ResetReady();
                // 掉线兜底：把 AI 还回去，别让对面角色站成木头人
                foreach (var kv in Sync.RemoteSources)
                {
                    RemoteInputSource.Detach(kv.Value != null ? kv.Value.Target : null);
                }
                Sync.ClearAll();

                if (wasClient)
                {
                    ReturnClientToMainMenu("主机断开");
                }
            };

            Session.OnMatchEnd += Sync.HandleMatchEnd;

            Session.OnPlayerDied += Sync.HandleRemoteDeath;

            Session.OnLevelPathChanged += path =>
            {
                if (Session.Role != NetRole.Client || string.IsNullOrEmpty(path))
                {
                    return;
                }
                // 不能按路径字符串去重。
                //
                // 关卡池只有一两张图时（实测跳过教学关后只剩 1 张），
                // 下一回合仍是同一张 —— 按内容去重会把这唯一的一次跟随也丢掉，
                // 客机就永远停在上一回合的结算界面（日志里连"客机跟随"都不出现）。
                // 改成按包的序号判断"这是新的一次下发"。
                if (Session.PendingLevelPathStamp == _lastHandledLevelStamp)
                {
                    return;
                }
                Log.LogInfo($"[关卡同步] LevelPath 到达 stamp={Session.PendingLevelPathStamp} 上次已处理={_lastHandledLevelStamp} 客机自己开局用掉={_selfStartedLevelStamp} path={path}");
                _lastHandledLevelStamp = Session.PendingLevelPathStamp;
                _lastHandledLevelPath = path;
                Log.LogInfo("主机进入下一关：" + path + "，客机跟随");
                StartCoroutine(FollowHostRound(path, _lastHandledLevelStamp));
            };

            Session.OnStartMatchSignal += () =>
            {
                if (Time.realtimeSinceStartup - _lastLaunchTime <= 6f)
                {
                    Log.LogWarning("6 秒内重复收到开赛指令，忽略");
                    return;
                }
                _lastLaunchTime = Time.realtimeSinceStartup;
                Log.LogInfo("收到主机的开赛指令，跟着进比赛设置");
                Session.ResetReady();
                StartCoroutine(DelayedQuickPrepare(0.1f));
            };

            Log.LogInfo("加载完成。按 F1 打开联机面板。");
        }

        private bool _started;
        private float _autoHostTimer = -1f;
        private float _autoClientTimer = -1f;

        // 自测开关：BepInEx/config/bfo_autotest.flag
        //   内容 "host"           → 自动开房 + 自动加 Bot + 自动准备
        //   内容 "client"         → 自动连 127.0.0.1 + 自动加 Bot + 自动准备
        //   内容 "client 1.2.3.4" → 连指定地址
        // flag 不存在时整段不启用，正常游玩完全不受影响。
        private bool _autoTest;
        private string _autoTestRole = "";
        private int _autoConnectPort = NetProtocol.DefaultPort;
        private string _autoConnectAddr = "127.0.0.1";

        /// <summary>镖外观自检开关（BepInEx/config/bfo_disctest.flag）：克隆一次 prefab，检查拆得干不干净。</summary>
        private float _discTestTimer = -1f;

        /// <summary>
        /// 免手大厅的自动开局开关（BepInEx/config/bfo_autostart.flag）。
        ///
        /// 只给自测用：主菜单里等一会儿，直接 QuickMatch.Prepare + 走游戏自己的开局入口，
        /// 不碰大厅 UI（坑 #9）。联机手感测试仍然要真人操作，这条路只是让"两边都进局"这件事
        /// 不需要人点。
        /// </summary>
        private float _autoStartTimer = -1f;

        /// <summary>2.25.84：连跑延迟 —— 一局打完回大厅后隔这么久自动开下一局（只给连跑复现用）。</summary>
        private const float AutoRestartDelay = 20f;
        private int _autoRounds;


        private void Update()
        {
            SilentTestPatch.CheckExit();
            LocalDevices.Refresh(Session);
            // 2.9.23：联机测试时自动补道具（组合排查用，单人无影响）
            try
            {
                Patches.TestPowerupInject.Tick();
            }
            catch { }

            // 主机采样全部分身，客机按主人和生成代号回放。
            try
            {
                DecoySync.Tick(Session);
            }
            catch { }

            // 2.25.82：本机复现器（bfo_drill.flag 存在才生效：自动投掷/挥砍/冲刺）
            try
            {
                DrillDriver.TryAttach(Session);
            }
            catch { }

            // 2.25.116：开关翻转同步（两端各翻一次同一个开关）
            try
            {
                Patches.SwitchSync.Tick(Session);
            }
            catch { }

            // 2.25.114：关卡布局一次性转储（诊断用；每关一次，只读）
            try
            {
                Patches.LevelLayoutDump.Tick();
            }
            catch { }

            try
            {
                HealthWatch.Tick(Session);
            }
            catch { }

            // 2.25.74：回放延迟自动档（读探针抖动 → 目标档 → 平滑趋近，不瞬跳）
            try
            {
                NetClientTuning.Tick(Session);
            }
            catch { }

            Friends?.Tick(Panel != null && Panel.ListingFriends);

            if (!_started)
            {
                _started = true;
                Log.LogInfo("Plugin 第一帧，配置目录=" + BepInEx.Paths.ConfigPath);
                // 自动化测试开关：存在 BepInEx/config/bfo_autohost.flag 时自动开主机
                var flag = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "bfo_autohost.flag");
                if (System.IO.File.Exists(flag))
                {
                    Log.LogInfo("检测到 bfo_autohost.flag，5 秒后自动开主机");
                    _autoHostTimer = 5f;
                }

                var autoStartFlag = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "bfo_autostart.flag");
                if (System.IO.File.Exists(autoStartFlag))
                {
                    Log.LogInfo("检测到 bfo_autostart.flag，12 秒后自动开局（自测用）");
                    _autoStartTimer = 12f;
                }

                var discTestFlag = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "bfo_disctest.flag");
                if (System.IO.File.Exists(discTestFlag))
                {
                    Log.LogInfo("检测到 bfo_disctest.flag，5 秒后跑一次镖外观自检");
                    _discTestTimer = 5f;
                }

                var autoFlag = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "bfo_autotest.flag");
                if (System.IO.File.Exists(autoFlag))
                {
                    var text = System.IO.File.ReadAllText(autoFlag).Trim();
                    var parts = text.Split(new[] { ' ', '	', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0)
                    {
                        _autoTestRole = parts[0].ToLowerInvariant();
                        if (parts.Length > 1)
                        {
                            _autoConnectAddr = parts[1];
                            // 自测可显式指定隧道远端端口，避免误连默认端口。
                            if (parts.Length > 2 && (!int.TryParse(parts[2], out _autoConnectPort) ||
                                _autoConnectPort < 1 || _autoConnectPort > 65535))
                            {
                                _autoTestRole = "";
                                Log.LogError("[自动测试] 无效的目标端口");
                            }
                        }
                    }
                    _autoTest = !string.IsNullOrEmpty(_autoTestRole);
                    Log.LogInfo($"[自动测试] 模式={_autoTestRole} 地址={_autoConnectAddr}");
                    if (_autoTestRole == "client")
                    {
                        _autoClientTimer = 5f;
                    }
                    else
                    {
                        _autoHostTimer = 5f;
                    }
                }
            }
            if (_autoHostTimer > 0f)
            {
                _autoHostTimer -= Time.unscaledDeltaTime;
                if (_autoHostTimer <= 0f)
                {
                    _autoHostTimer = -1f;
                    var hostFlag = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "bfo_autohost.flag");
                    string testHost = System.IO.File.Exists(hostFlag) ? System.IO.File.ReadAllText(hostFlag).Trim() : "";
                    if (testHost == "steam-local")
                    {
                        // 仅在 Steam 安装目录演练三人大厅，不发布房间，不自动开赛。
                        if (Friends.Available) Friends.Host(0, true);
                        else Log.LogWarning("[自动测试] Steam 好友未就绪，跳过混合大厅演练");
                    }
                    else if (testHost.StartsWith("udp ", StringComparison.Ordinal))
                    {
                        if (ushort.TryParse(testHost.Substring(4), out var port) && port > 0) Session.StartHost(port, "host");
                        else Log.LogError("[自动测试] 无效的监听端口");
                    }
                    else Session.StartHost(NetProtocol.DefaultPort, "host");
                }
            }
            if (_autoClientTimer > 0f)
            {
                _autoClientTimer -= Time.unscaledDeltaTime;
                if (_autoClientTimer <= 0f)
                {
                    _autoClientTimer = -1f;
                    Log.LogInfo($"[自动测试] 自动连接 {_autoConnectAddr}:{_autoConnectPort}");
                    Session.StartClient(_autoConnectAddr, _autoConnectPort, "client");
                }
            }

            // 自检的"数一遍残留"必须每帧跑，不能挂在联机 Tick 上（未连接时那条链会提前 return）
            DiscSync.SelfTestTick();

            // 投掷自测已删除：它每 2.5 秒替本机调一次 ThrowDisc()，
            // 只要启动时 bfo_throwtest.flag 还在，就会一直"自己扔镖"，
            // 之后删文件也没用（值已经读进内存了）。交付版本不该带这种开关。

            // 专项演练自己管理续局和重赛。原版 EndRound 也会进入 Menu，不能在此重建比赛。
            if (_autoStartTimer > 0f && (_autoRounds == 0 || !Runtime.ScenarioCheck.Active || (_autoRounds == 1 && Runtime.AwardScenario.Restart)))
            {
                _autoStartTimer -= Time.unscaledDeltaTime;
                if (_autoStartTimer <= 0f)
                {
                    var gmAuto = Singleton<GameManager>.Instance;
                    var uiAuto = Singleton<UIManager>.Instance;
                    if (gmAuto == null || uiAuto == null ||
                        (ScenarioCheck.Seats && Session.ActivePlayers < SeatScenario.Total) ||
                        (SilentTestPatch.Enabled && (ScenarioCheck.Clash || ScenarioCheck.Team) && Session.ActivePeerCount < 2))
                    {
                        _autoStartTimer = 2f;
                    }
                    else if (gmAuto.gameState != GameManager.GameState.Menu)
                    {
                        _autoStartTimer = AutoRestartDelay;
                    }
                    else
                    {
                        var lobbyAuto = uiAuto.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby;
                        if (Runtime.QuickMatch.Prepare(lobbyAuto, Runtime.QuickMatch.MyChar, CharacterType.Sushi))
                        {
                            if (Session.Role == NetRole.Host && Session.Connected) Session.SendStartMatch();
                            _autoRounds++;
                            _autoStartTimer = Runtime.ScenarioCheck.AwardTest != "" ? 1.5f : AutoRestartDelay;
                            Log.LogInfo($"[自动开局] 第 {_autoRounds} 局：已进比赛设置，0.8 秒后开打（连跑复现）");
                            StartCoroutine(DelayedLaunch(0.8f));
                        }
                        else
                        {
                            _autoStartTimer = 5f;
                            Log.LogWarning("[自动开局] QuickMatch.Prepare 失败，5 秒后重试");
                        }
                    }
                }
            }

            if (_discTestTimer > 0f)
            {
                _discTestTimer -= Time.unscaledDeltaTime;
                if (_discTestTimer <= 0f)
                {
                    if (Singleton<GameManager>.Instance != null)
                    {
                        _discTestTimer = -1f;
                        DiscSync.SelfTest();
                    }
                    else
                    {
                        _discTestTimer = 1f;   // GameManager 还没起来，等一会儿再试
                    }
                }
            }

            Session?.Update();
            if (Session != null) QuickMatch.RefreshSharedHats(Session);
            if (ScenarioCheck.Seats) SeatScenario.PrepareCpu(Session);
            // 大厅看门狗：Init 之后 1.5 秒大厅还没挂上就退回主菜单（见 LobbyInitGuardPatch）
            LobbyRecoveryWatchdog.Tick();
            // UI 导航看门狗：菜单把 sendNavigationEvents 锁死超过 1.5 秒就强制放开
            NavRecoveryWatchdog.Tick();
            LobbyMirror.Tick(Session, Time.unscaledDeltaTime);
            ApplyRemoteMatchMode();
            AutoTestTick();

            // 主机：双方都准备好，且游戏在菜单里，才下令开赛。
            // 冷却 6 秒，防止 StartMatch 协程还没跑起来时被反复触发（那会创建出一堆重复玩家直接崩）。
            var gm = Singleton<GameManager>.Instance;

            // 只在「大厅/主菜单」这一层自动开赛。
            //
            // 以前只要"双方就绪 + gameState == Menu"就开 —— 而比赛设置界面同样属于 Menu。
            // 于是进了比赛设置（还在选规则/选角色）之后，只要准备状态还留着，
            // 过一会儿就自己开打了（实测："进比赛设置几十秒后自动开赛"）。
            // 比赛设置界面里的开局应该由玩家自己长按开始（或面板的"开始"）触发。
            bool inLobbyLayer = true;
            try
            {
                var uiNow = Singleton<UIManager>.Instance;
                var curNow = uiNow != null ? uiNow.GetCurrentMenu() : null;
                if (curNow != null && curNow.MenuID == UIMenuBase.MenuType.MatchSettings)
                {
                    inLobbyLayer = false;
                }
            }
            catch { }

            if (Session != null && Session.Role == NetRole.Host && Session.Connected
                && inLobbyLayer
                && Session.LocalReady && Session.RemoteReady
                && gm != null && gm.gameState == GameManager.GameState.Menu
                && Time.realtimeSinceStartup - _lastLaunchTime > 6f)
            {
                _lastLaunchTime = Time.realtimeSinceStartup;
                Log.LogInfo("双方就绪，主机下令开赛");
                // 关键：开赛瞬间把"准备"清掉，否则游戏回到菜单时条件又成立，会反复开局
                Session.ResetReady();
                Session.SendReady(false);
                LaunchMatch();
                // 等主机这边生成好关卡顺序、把列表发出去之后，再通知客机开赛
                StartCoroutine(SendStartSignal(0.5f));
            }
        }

        /// <summary>客机已经落地过的模式（避免每帧重复调 UIResponse_XXX）。</summary>
        private int _lastAppliedMatchMode = -1;
    }

    /// <summary>
    /// UI 导航看门狗。
    ///
    /// UIButton.OnSubmit 按下时把 eventSystem.sendNavigationEvents 设 false、0.2 秒后恢复 true。
    /// 如果这中间菜单被别的菜单盖住/停用（实测就是"暂停菜单被回合标题盖住"），
    /// 恢复那一步不会跑，导航就永久 false —— 表现是"界面在、按什么都没反应"。
    ///
    /// 这里只救两种明确该能操作的菜单：暂停菜单和结算菜单。别的菜单故意关导航是正常的
    /// （比如按下的那 0.2 秒、UIMenuAlert、UIMenuInstructions），不去碰。
    /// </summary>
    internal static class NavRecoveryWatchdog
    {
        private static float _lockedSince;

        internal static void Tick()
        {
            try
            {
                var ui = Singleton<UIManager>.Instance;
                if (ui == null || ui.eventSystem == null)
                {
                    _lockedSince = 0f;
                    return;
                }
                if (ui.eventSystem.sendNavigationEvents)
                {
                    _lockedSince = 0f;
                    return;
                }
                var cur = ui.GetCurrentMenu();
                bool shouldBeOperable = cur != null &&
                    (cur.MenuID == UIMenuBase.MenuType.Pause || cur.MenuID == UIMenuBase.MenuType.RoundEnd);
                if (!shouldBeOperable)
                {
                    _lockedSince = 0f;
                    return;
                }
                if (_lockedSince <= 0f)
                {
                    _lockedSince = Time.realtimeSinceStartup;
                    return;
                }
                if (Time.realtimeSinceStartup - _lockedSince < 1.5f)
                {
                    return;
                }
                _lockedSince = 0f;
                ui.eventSystem.sendNavigationEvents = true;
                Plugin.Log.LogWarning("[导航守护] UI 导航被菜单锁死了，已强制恢复（否则按键全部无响应）");
            }
            catch
            {
                _lockedSince = 0f;
            }
        }
    }

    /// <summary>补丁健康状态，给 F1 面板显示用。</summary>
    internal static class PatchHealth
    {
        public static int Applied;
        public static System.Collections.Generic.List<string> Failed = new System.Collections.Generic.List<string>();
    }

    internal static class PluginInfo
    {
        public const string Guid = "com.dafiyu.boomerangfuonline";
        public const string Name = "Boomerang Fu Online";

        /// <summary>版本号唯一来源：src/BoomerangFuOnline/version.txt（编译时生成 VersionConst）。</summary>
        public const string Version = VersionConst.Version;
    }
}
