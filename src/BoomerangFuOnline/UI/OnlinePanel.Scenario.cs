#if PANEL_TEST
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.UI
{
    // 只在测试构建中识别实际绘制且可用的按钮，模拟返回值，不向系统发送输入。
    [HarmonyPatch(typeof(GUI), "Button", typeof(Rect), typeof(GUIContent), typeof(GUIStyle))]
    internal static class PanelProbe
    {
        internal static readonly List<(string name, Vector2 point)> Buttons = new List<(string, Vector2)>();
        private static int _frame;
        internal static Vector2? Target;
        internal static string Name;
        private static bool Prepare() => Patches.SilentTestPatch.Enabled;
        private static void Postfix(Rect __0, GUIContent __1, GUIStyle __2, ref bool __result)
        {
            if (Event.current.type != EventType.Repaint || !GUI.enabled || __2 == GUI.skin.button) return;
            if (_frame != Time.frameCount) { Buttons.Clear(); _frame = Time.frameCount; }
            var point = GUIUtility.GUIToScreenPoint(__0.center);
            Buttons.Add((__1.text, point));
            if (!Target.HasValue || __1.text != Name || (Target.Value - point).sqrMagnitude > 1) return;
            Target = null;
            __result = true;
        }
    }

    public sealed partial class OnlinePanel
    {
        private string _folder;
        private void LateUpdate()
        {
            if (_folder != null || !Patches.SilentTestPatch.Enabled) return;
            var path = Path.Combine(BepInEx.Paths.ConfigPath, "bfo_panel.flag");
            if (!File.Exists(path)) return;
            var config = File.ReadAllLines(path);
            _port = config[1];
            _folder = config[2];
            Application.runInBackground = true;
            Application.targetFrameRate = 60;
            StartCoroutine(ExercisePanel(config[0] == "host"));
        }

        private void Capture(string name)
        {
            var capture = Type.GetType("UnityEngine.ScreenCapture, UnityEngine.ScreenCaptureModule");
            capture.GetMethod("CaptureScreenshot", new[] { typeof(string) }).Invoke(null,
                new object[] { Path.Combine(_folder, name + ".png") });
        }

        private IEnumerator Click(string name, int index = 0)
        {
            yield return new WaitForSecondsRealtime(0.18f);
            var buttons = PanelProbe.Buttons.FindAll(x => x.name == name);
            if (buttons.Count <= index)
            {
                Plugin.Log.LogError($"[面板演练] 缺少按钮 {name} {index} 当前={string.Join(" ", PanelProbe.Buttons)}");
                yield break;
            }
            var pt = buttons[index].point;
            float scale = Mathf.Min(_scale, Screen.width / 490f);
            for (int i = 0; !_pickerVisible && i < 3 &&
                (pt.y < (_window.y + 48) * scale || pt.y > (_window.yMax - 24) * scale); i++)
            {
                _scroll.y = Mathf.Max(0, _scroll.y + pt.y / scale - _window.center.y);
                yield return new WaitForSecondsRealtime(0.2f);
                pt = PanelProbe.Buttons.FindAll(x => x.name == name)[index].point;
            }
            if (pt.y < 0 || pt.y > Screen.height || pt.x < 0 || pt.x > Screen.width ||
                (!_pickerVisible && (pt.y < (_window.y + 34) * scale || pt.y > (_window.yMax - 10) * scale)))
            {
                Plugin.Log.LogError($"[面板演练] 按钮越界 {name} {pt}");
                yield break;
            }
            PanelProbe.Target = pt;
            PanelProbe.Name = name;
            Plugin.Log.LogInfo($"[面板演练] 按钮 {name} {index} 位置={pt} 滚动={_scroll}");
            yield return new WaitForSecondsRealtime(0.2f);
            if (PanelProbe.Target.HasValue) Plugin.Log.LogError($"[面板演练] 未触发 {name}");
        }

        private IEnumerator Until(Func<bool> condition, string label)
        {
            float limit = Time.realtimeSinceStartup + 10;
            while (!condition() && Time.realtimeSinceStartup < limit) yield return null;
            if (!condition()) Plugin.Log.LogError("[面板演练] 等待超时 " + label);
        }

        private IEnumerator Barrier(bool host, string stage)
        {
            File.WriteAllText(Path.Combine(_folder, stage + (host ? "-host" : "-guest")), "1");
            yield return Until(() => File.Exists(Path.Combine(_folder, stage + (host ? "-guest" : "-host"))), stage);
        }

        private static int BaseCharacters(int mask)
        {
            var game = Singleton<GameManager>.Instance;
            foreach (var group in new[] { game.dlcOneCharacters, game.dlcTwoCharacters, game.dlcThreeCharacters })
                foreach (var type in group) mask &= ~(int)type;
            return mask;
        }

        // 仅在演练进程中收窄一端上报的角色集合，保留本机完整存档及真实 DLC 列表。
        private IEnumerator ExerciseHatPacks(bool host)
        {
            var game = Singleton<GameManager>.Instance;
            var read = Session.ReadCharacters;
            int all = Session.CommonCharacters(), baseOnly = BaseCharacters(all);
            var human = new List<HatType>();
            QuickMatch.ListHats(CharacterType.Carrot, human);
            bool Dlc(HatType h) => h != HatType.None && game.GetHat(h).dlcID != DownloadableContentID.None;
            var selected = human.Find(Dlc);
            if (selected == HatType.None || baseOnly == all) yield break;
            for (int i = 0; i < 2; i++)
            {
                string name = i == 0 ? "guest-limited" : "host-limited";
                QuickMatch.Hats[0] = selected;
                if (host) QuickMatch.Hats[3] = selected;
                yield return Until(() => Session.LobbySlots[0].Hat == (byte)selected &&
                    Session.LobbySlots[1].Hat == (byte)selected && Session.LobbySlots[3].Hat == (byte)selected, "三席佩戴扩展包头饰");
                yield return Barrier(host, name + "-ready");
                if (host == (i == 1)) Session.ReadCharacters = () => read() & baseOnly;
                yield return Until(() => Session.CommonCharacters() == baseOnly && !_hats.Exists(Dlc) &&
                    QuickMatch.Hats[0] == HatType.None && (!host || QuickMatch.Hats[3] == HatType.None) &&
                    Session.LobbySlots[0].Hat == 0 && Session.LobbySlots[1].Hat == 0 && Session.LobbySlots[3].Hat == 0,
                    "共同头饰筛选 " + name);
                QuickMatch.ListHats(CharacterType.Carrot, human);
                if (human.Exists(Dlc) || _hats.Count <= 1 || !_pickerVisible ||
                    QuickMatch.CanPickHat(CharacterType.Carrot, selected, true))
                    Plugin.Log.LogError("[面板演练] 缺包头饰过滤错误 " + name);
                Plugin.Log.LogInfo($"[面板演练] {name} 真人={human.Count - 1} 当前弹窗={_hats.Count - 1} DLC=0");
                Capture(name + (host ? "-cpu" : "-human"));
                yield return Barrier(host, name + "-filtered");
                Session.ReadCharacters = read;
                yield return Until(() => Session.CommonCharacters() == all && _hats.Contains(selected), "恢复头饰列表");
                yield return Barrier(host, name + "-restored");
            }
        }

        private IEnumerator ExercisePanel(bool host)
        {
            yield return new WaitForSecondsRealtime(5.5f);
            var shared = Singleton<SettingsManager>.Instance.GameOptions.secondKeyboardAllowed;
            Plugin.Log.LogInfo($"[面板演练] 原版共享键盘={shared}");
            Plugin.Log.LogInfo($"[面板演练] 屏幕={Screen.width}x{Screen.height} 窗口={_window}");
            if (host)
            {
                var game = Singleton<GameManager>.Instance;
                foreach (DownloadableContentID pack in Enum.GetValues(typeof(DownloadableContentID)))
                    if (pack != DownloadableContentID.None)
                        Plugin.Log.LogInfo($"[面板演练] 扩展包={pack} 可用={game.IsDLCUnlocked(pack)}");
                var choices = new List<HatType>();
                var cpuChoices = new List<HatType>();
                for (int bit = 1; bit <= OnlineSession.AllCharacters; bit <<= 1)
                {
                    var type = (CharacterType)bit;
                    if (!game.IsCharacterUnlocked(type)) continue;
                    int progress = QuickMatch.ListHats(type, choices);
                    QuickMatch.ListHats(type, cpuChoices, true);
                    if (choices.Exists(x => !cpuChoices.Contains(x)))
                        Plugin.Log.LogError($"[面板演练] 人机缺少真人可用头饰 {type}");
                    Plugin.Log.LogInfo($"[面板演练] 角色={type} 进度={progress} DLC={choices.Count - 1 - progress} 人机={cpuChoices.Count - 1}");
                }
                Capture("idle");
                yield return Click(HatName((int)QuickMatch.Hats[0]));
                Capture("human-hats");
                yield return Click(HatName((int)HatType.None));
                yield return Click("作为主机开房");
                yield return Until(() => Session.ActivePeerCount == 1, "客机加入");
                Capture("connected");
                yield return Click("＋ 添加人机");
                Capture("difficulty");
                yield return Click("简单");
                yield return Click("＋ 添加人机");
                yield return Click("困难");
                yield return Click(CharacterNames.Get(QuickMatch.Characters[3]));
                Capture("characters");
                yield return Click(CharacterNames.Get(CharacterType.Carrot));
                Capture("hats");
                yield return ExerciseHatPacks(true);
                var human = new List<HatType>();
                QuickMatch.ListHats(_hatCharacter, human);
                foreach (HatType candidate in Enum.GetValues(typeof(HatType)))
                {
                    var item = Singleton<GameManager>.Instance.GetHat(candidate);
                    bool expected = candidate == HatType.None || (candidate != HatType.Crown && item != null &&
                        item.hatPrefab && !item.bannedCharacters.Contains(_hatCharacter));
                    if (_hats.Contains(candidate) != expected)
                        Plugin.Log.LogError($"[面板演练] 人机头饰列表异常 {candidate}");
                }
                var selected = _hats.Find(x => !human.Contains(x) && game.GetHat(x).dlcID == DownloadableContentID.None);
                if (selected == HatType.None) selected = _hats[1];
                Plugin.Log.LogInfo($"[面板演练] 人机={_hats.Count - 1} 真人={human.Count - 1} 选择={selected} 真人可用={human.Contains(selected)}");
                yield return Click(HatName((int)selected));
                yield return Click("移除", 0);
                if (Session.Difficulty(2) != 3 || QuickMatch.Characters[2] != CharacterType.Carrot ||
                    QuickMatch.Hats[2] != selected) Plugin.Log.LogError("[面板演练] 移除后人机装扮异常");
                Capture("removed");
                File.WriteAllText(Path.Combine(_folder, "leave"), ((int)selected).ToString());
                yield return Until(() => Session.ActivePeerCount == 0, "客机退出");
                if (Session.Difficulty(1) != 3 || QuickMatch.Hats[1] != selected)
                    Plugin.Log.LogError("[面板演练] 客机离开后人机装扮异常");
                var dlc = human.Find(x => x != HatType.None && game.GetHat(x).dlcID != DownloadableContentID.None);
                QuickMatch.Hats[0] = dlc;
                yield return Click(HatName((int)dlc));
                yield return Barrier(true, "rejoin");
                yield return Until(() => Session.ActivePeerCount == 1, "客机重新加入");
                yield return Until(() => _pickerVisible && _hats.Count == _progressHats + 1 &&
                    QuickMatch.Hats[0] == HatType.None, "重入后房主已打开的头饰窗口更新");
                Capture("rejoin-host");
                yield return Click(HatName((int)HatType.None));
                foreach (var difficulty in new[] { "中等", "简单", "困难" })
                {
                    yield return Click("＋ 添加人机");
                    yield return Click(difficulty);
                }
                _scale = 1.45f;
                yield return new WaitForSecondsRealtime(0.3f);
                Capture("full");
                yield return new WaitForSecondsRealtime(0.2f);
                _scale = 2;
                _scroll.y = 10000;
                yield return new WaitForSecondsRealtime(0.3f);
                if (_scroll.y <= 0 || _scroll.y >= 10000) Plugin.Log.LogError("[面板演练] 滚动范围异常");
                Capture("scroll");
                yield return Click("组队");
                yield return Until(() => PanelProbe.Buttons.Exists(x => x.name == "红队"), "主机分队");
                for (int i = 0; i < 5; i++) yield return Click(i % 2 == 0 ? "红队" : "蓝队", i);
                yield return Until(CanStartTeamMatch, "分队完成");
                _scale = 1;
            }
            else
            {
                yield return new WaitForSecondsRealtime(1);
                yield return Click("加入主机");
                yield return Until(() => Session.Connected && Session.FirstSlot == 1, "首次加入 P2");
                yield return Click(HatName((int)QuickMatch.Hats[0]));
                yield return ExerciseHatPacks(false);
                yield return Click(HatName((int)HatType.None));
                yield return Until(() => File.Exists(Path.Combine(_folder, "leave")), "准备退出");
                Capture("guest");
                yield return Click("断开");
                yield return new WaitForSecondsRealtime(0.8f);
                var read = Session.ReadCharacters;
                int limited = BaseCharacters(read());
                Session.ReadCharacters = () => read() & limited;
                yield return Barrier(false, "rejoin");
                yield return Click("加入主机");
                yield return Until(() => Session.Connected && Session.FirstSlot == 2, "重入 P3");
                yield return Until(() => PanelProbe.Buttons.Exists(x => x.name == "蓝队"), "客机分队");
                if (PanelProbe.Buttons.FindAll(x => x.name == "蓝队").Count != 1)
                    Plugin.Log.LogError("[面板演练] 客机可选择其他玩家队伍");
                yield return Click("蓝队");
                yield return Until(() => Session.Teams[5] != 0, "收到队表");
            }
            yield return new WaitForSecondsRealtime(0.4f);
            Capture(host ? "host-team" : "guest-team");
            if (string.Join(",", Session.Teams) != "1,2,2,1,2,1")
                Plugin.Log.LogError("[面板演练] 队表异常 " + string.Join(",", Session.Teams));
            yield return new WaitForSecondsRealtime(0.4f);
            if (host) yield return Click("开始比赛（组队已就绪）");
            yield return Until(() => Session.WorldReady &&
                Singleton<GameManager>.Instance?.gameState == GameManager.GameState.Playing, "进入组队比赛");
            var gm = Singleton<GameManager>.Instance;
            var hat = (HatType)int.Parse(File.ReadAllText(Path.Combine(_folder, "leave")));
            if (!gm || gm.players.Count != 6 || !Singleton<SettingsManager>.Instance.teamMatch)
            {
                Plugin.Log.LogError("[面板演练] 组队开赛人数或模式异常");
                yield break;
            }
            foreach (var p in gm.players)
            {
                int slot = host ? p.playerID : SlotMap.Unmirror(p.playerID);
                Plugin.Log.LogInfo($"[面板演练] P{slot + 1} 队伍={p.team} 角色={p.character.characterType} 头饰={p.character.equippedHat}");
                if (p.team != Session.Teams[slot]) Plugin.Log.LogError("[面板演练] 实战队伍异常");
                if (p.character.equippedHat != HatType.None &&
                    gm.GetHat(p.character.equippedHat).dlcID != DownloadableContentID.None)
                    Plugin.Log.LogError("[面板演练] 缺包开赛出现 DLC 头饰");
                if (slot == 1 && (p.character.characterType != CharacterType.Carrot ||
                    p.character.equippedHat != hat || p.character.CurrentHat?.hatType != hat))
                    Plugin.Log.LogError("[面板演练] 实战人机装扮异常");
            }
            if (Singleton<SettingsManager>.Instance.GameOptions.secondKeyboardAllowed != shared)
                Plugin.Log.LogError("[面板演练] 开赛后原版共享键盘设置变化");
            _scroll.y = 10000;
            yield return new WaitForSecondsRealtime(0.3f);
            if (PanelProbe.Buttons.Exists(x => x.name == "组队" || x.name == "自由击杀"))
                Plugin.Log.LogError("[面板演练] 对战中仍能切换模式");
            Capture(host ? "host-game" : "guest-game");
            yield return new WaitForSecondsRealtime(0.3f);
            Plugin.Log.LogInfo("[面板演练] 完成");
        }
    }
}
#endif
