using System;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using UnityEngine;

namespace BoomerangFuOnline.UI
{
    public sealed partial class OnlinePanel
    {
        private static bool PanelButton(string text, params GUILayoutOption[] options) =>
            GUILayout.Button(text, CharacterPickerStyles.Action, options);
        private static bool ChoiceButton(string text, bool selected, params GUILayoutOption[] options) =>
            GUILayout.Button(text, selected ? CharacterPickerStyles.Active : CharacterPickerStyles.Action, options);
        private static bool DangerButton(string text, params GUILayoutOption[] options) =>
            GUILayout.Button(text, CharacterPickerStyles.Danger, options);
        // 先给两列相同的基础宽度，再平分滚动条以外的空间，避免中线随文字长度偏移。
        private static readonly GUILayoutOption[] HalfRow = { GUILayout.Width(100), GUILayout.ExpandWidth(true) };
        private static bool PrimaryButton(string text, params GUILayoutOption[] options) =>
            GUILayout.Button(text, CharacterPickerStyles.Primary, options);

        private void Draw(int id)
        {
            GUI.Label(new Rect(14, 4, 360, 28), $"Boomerang Fu Online  {PluginInfo.Version}", CharacterPickerStyles.Title);
            GUI.Label(new Rect(398, 4, 78, 28), "F1 收起", CharacterPickerStyles.Hint);
            _scroll = GUILayout.BeginScrollView(_scroll);
            bool idle = Session.Role == NetRole.None;
            if (!idle) DrawLobbyButtons();

            GUILayout.BeginHorizontal();
            GUILayout.Label("缩放", GUILayout.Width(36));
            _scale = GUILayout.HorizontalSlider(_scale, 0.7f, 2f, GUILayout.Width(180));
            GUILayout.Label(_scale.ToString("0.00"), GUILayout.Width(42));
            GUILayout.EndHorizontal();

            // 补丁健康：有补丁没挂上就红字顶在最上面。
            // 这次的坑是 PatchAll 整批回滚却毫无提示，界面上看不出来。
            if (PatchHealth.Failed != null && PatchHealth.Failed.Count > 0)
            {
                var prevColor = GUI.color;
                GUI.color = new Color(1f, 0.35f, 0.35f);
                GUILayout.Label($"⚠ {PatchHealth.Failed.Count} 个补丁没挂上（成功 {PatchHealth.Applied} 个）");
                for (int i = 0; i < PatchHealth.Failed.Count && i < 6; i++)
                {
                    GUILayout.Label("   " + PatchHealth.Failed[i]);
                }
                GUI.color = prevColor;
            }

            GUILayout.Space(6);
            GUILayout.Label("状态：" + _status);
            if (Session.SeatsRejected) GUILayout.Label("房间席位不足，本机所有玩家均未加入。");
            if (Session.CharacterJoinRejected)
                GUILayout.Label("房间没有共同可选角色或本场含未解锁角色，请等房主返回大厅。");
            if (Session.MapJoinRejected)
                GUILayout.Label("本场包含你未解锁的地图，请等房主返回大厅后再加入。");

            if (idle) DrawSeats(false);
            DrawConnection();
            GUILayout.BeginHorizontal();
            if (!idle && DangerButton("断开"))
            {
                Session.Stop();
                Sync.ClearAll();
                _status = "已断开";
                var pluginB = Plugin.Instance;
                if (pluginB != null)
                {
                    pluginB.ReturnToMainMenu("本地主动断开");
                }
            }
            GUILayout.EndHorizontal();





            GUILayout.Space(6);
            if (Session != null && Session.Role != NetRole.None)
            {
                GUILayout.Label($"收发：发出 {Session.PacketsSent} 包 / 收到 {Session.PacketsRecv} 包 / 快照 {Session.SnapshotRecv}");

                // ★ 2.25.72：网络质量（探针 10 Hz / 窗口 5 秒）+ 回放延迟三档。
                // 数字全来自 OnlineSession 的探针，面板只负责显示和设档。
                if (NetSim.Enabled && Session.ListenPort > 0)
                {
                    GUILayout.Label(string.Format(
                        "⚠ 本机网络模拟中：单向延迟 {0} ms / 抖动 {1} ms / 丢包 {2} %（别当成真网络）",
                        NetSim.LatencyMs, NetSim.JitterMs, NetSim.LossPercent));
                }
                if (Session.Connected)
                {
                    GUILayout.Label(string.Format(
                        "网络：延迟 {0:0} ms / 抖动 {1:0.0} ms / 峰值 {2:0.0} ms / 丢包 {3:0.0} % / 快照 {4:0}/s",
                        Session.RttMs, Session.JitterMs, Session.JitterPeakMs, Session.LossPercent, Session.SnapshotRate));
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("回放延迟", GUILayout.Width(60));
                    if (ChoiceButton("自动", NetClientTuning.Auto, GUILayout.Width(62)))
                    {
                        NetClientTuning.SetAuto(!NetClientTuning.Auto);
                    }
                    for (int i = 1; i < DelayTiers.Length; i++)   // 2.25.89：100 只作应急，不给手动档
                    {
                        bool on = !NetClientTuning.Auto && NetClientTuning.TierIndex == i;
                        if (ChoiceButton((DelayTiers[i] * 1000f).ToString("0") + "ms", on, GUILayout.Width(70)))
                        {
                            NetClientTuning.SetManual(i);
                        }
                    }
                    GUILayout.EndHorizontal();
                    GUILayout.Label(string.Format(
                        "当前 {0:0} ms{1}｜目标 {2:0} ms｜峰值={3:0.0} ms（<10→60，<30→80，≥45 或丢包≥20%→应急 100）",
                        NetClientTuning.CurrentMs, NetClientTuning.Auto ? "（自动）" : "（手动）",
                        NetClientTuning.TargetMs, NetClientTuning.LastPeakMs));
                }
                if (Session.Role == NetRole.Client && Session.Connected)
                {
                    GUILayout.Label(Session.SnapshotRecv > 0
                        ? "快照正在到达：对面已经在同步了"
                        : "已连接但还没收到快照（对面可能还没开局）");
                }
            }

            DumpPlayers();

            GUILayout.EndScrollView();
            GUI.DragWindow(new Rect(0, 0, 10000, 32));
        }

        private void DrawUdp()
        {
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUILayout.Label("端口", GUILayout.Width(40));
            _port = GUILayout.TextField(_port, GUILayout.Width(90));
            GUILayout.Label("地址", GUILayout.Width(40));
            _ip = GUILayout.TextField(_ip, GUILayout.Width(160));
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            // ★ 2.25.86：已经连上了就把这两个按钮灰掉 —— 连点按钮会一路新建 socket，
            // 主机那边就把同一台机器当成好几台客机（P2~P6 全被占满，实测）。
            var prevNetEnabled = GUI.enabled;
            GUI.enabled = Session != null && Session.Role == NetRole.None;
            if (PrimaryButton("作为主机开房", HalfRow))
            {
                int port = ParsePort();
                if (port > 0 && Session.StartHost(port, Environment.MachineName))
                {
                    _status = "主机已开启";
                }
            }
            if (PrimaryButton("加入主机", HalfRow))
            {
                int port = ParsePort();
                if (port > 0)
                {
                    if (!Session.StartClient(_ip, port, Environment.MachineName))
                    {
                        _status = "已在连接/已连接，先点「断开」再换主机";
                    }
                }
            }
            GUI.enabled = prevNetEnabled;
            GUILayout.EndHorizontal();
        }

        private int ParsePort()
        {
            if (int.TryParse(_port, out var port) && port > 0 && port < 65536)
            {
                return port;
            }
            _status = "端口不合法";
            return -1;
        }

        private void BindFirstBot()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }
            for (int i = 0; i < gm.players.Count; i++)
            {
                var p = gm.players[i];
                if (p == null || Session.HostCpu(p.playerID) || p.playerType != PlayerType.Bot)
                {
                    continue;
                }
                var source = RemoteInputSource.Attach(p);
                Sync.RegisterRemote(p.playerID, source);
                Plugin.Log.LogInfo($"已把 Bot（playerID {p.playerID}）改成网络驱动");
                return;
            }
            Plugin.Log.LogWarning("没找到可以接管的 Bot");
        }

        private void DumpPlayers()
        {
            var gm = Singleton<GameManager>.Instance;
            if (!gm || !Session.WorldReady || gm.players.Count == 0) return;
            GUILayout.Space(6);
            GUILayout.Label("场内坐标（按房间编号）");
            for (int slot = 0; slot < SlotMap.MaxSlots; slot++)
            {
                int id = Session.Role == NetRole.Client ? SlotMap.Mirror(slot) : slot;
                if (id < 0) continue;
                foreach (var p in gm.players)
                {
                    if (!p || p.playerID != id) continue;
                    string name = p.character ? CharacterNames.Get(p.character.characterType) : "未选择";
                    GUILayout.Label($"  P{slot + 1} {name} @ {p.transform.position}");
                    break;
                }
            }
        }
    }
}
