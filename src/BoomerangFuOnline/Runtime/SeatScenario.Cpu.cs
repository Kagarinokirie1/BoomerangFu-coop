using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class SeatScenario
    {
        private static bool _guestFirst, _testCpu, _preparedCpu, _checkedCpu, _checkedSpawnHats;
        private static readonly Vector3[] StartPositions = new Vector3[SlotMap.MaxSlots];
        private static int _seen, _moved, _cpuSamples;

        // 只在静默测试中使用临时进度。测试补丁拦截原版存档写入。
        internal static void PrepareCpu(OnlineSession s)
        {
            if (!_testCpu || _preparedCpu || s == null || s.Role == NetRole.None) return;
            var gm = Singleton<GameManager>.Instance;
            var sm = Singleton<SettingsManager>.Instance;
            if (!gm || !sm || sm.UnlockedItems == null) return;
            if (_guestFirst && s.Role == NetRole.Host && s.ActivePeerCount == 0) return;
            _preparedCpu = true;
            var options = new System.Collections.Generic.List<HatType>();
            // 临时进度替换前，用与面板相同的入口核实真实存档的分类数量，不写盘。
            foreach (var type in new[] { CharacterType.Carrot, CharacterType.Chips, CharacterType.Milk })
            {
                int progress = QuickMatch.ListHats(type, options);
                Plugin.Log.LogInfo($"[头饰存档] 角色={type} 进度={progress} DLC={options.Count - 1 - progress}");
            }
            sm.UnlockedItems = new UnlockedItems();
            if (s.Role == NetRole.Host)
                for (int i = 1; i <= 3; i++) QuickMatch.AddCpu(s, i);
            QuickMatch.ListHats(CharacterType.Carrot, options);
            if (options.Count != 1 || options[0] != HatType.None) Plugin.Log.LogError("[人机核对] 空存档出现未解锁头饰");
            QuickMatch.ListHats(CharacterType.Carrot, options, true);
            if (!options.Contains(HatType.Sombrero) || options.Contains(HatType.Crown))
                Plugin.Log.LogError("[人机核对] 空存档下人机可用头饰错误");
            for (int i = 0; i < SlotMap.MaxSlots; i++)
            {
                if (!s.CanEditSeat(i)) continue;
                QuickMatch.Characters[i] = CharacterType.Carrot;
                // 房主只解锁厨师帽，三档人机均选房主未解锁的墨西哥帽。
                if (s.HostCpu(i))
                {
                    QuickMatch.Hats[i] = HatType.Sombrero;
                    if (QuickMatch.CanPickHat(CharacterType.Carrot, HatType.Sombrero) ||
                        QuickMatch.ReadHat(i, (int)CharacterType.Carrot) != (byte)HatType.Sombrero)
                        Plugin.Log.LogError("[人机核对] 真人和人机头饰权限未分开");
                    continue;
                }
                HatType hat = s.Role == NetRole.Client ? HatType.Sombrero : i == 0 ? HatType.Chef : HatType.None;
                if (hat != HatType.None) gm.UnlockHatForCharacter(CharacterType.Carrot, hat, false);
                QuickMatch.Hats[i] = hat;
                if (hat != HatType.None && (QuickMatch.ListHats(CharacterType.Carrot, options) != 1 ||
                    options.Count != 2 || options[1] != hat || QuickMatch.CanPickHat(CharacterType.Milk, hat)))
                    Plugin.Log.LogError("[人机核对] 角色存档或头饰来源错误");
                if (QuickMatch.CanPickHat(CharacterType.Carrot, s.Role == NetRole.Host ? HatType.Sombrero : HatType.Chef) ||
                    QuickMatch.ReadHat(i, (int)CharacterType.Carrot) != (byte)hat ||
                    QuickMatch.CanPickHat(CharacterType.Carrot, HatType.Crown))
                    Plugin.Log.LogError("[人机核对] 头饰筛选失败");
            }
        }

        private static void CheckCpu(OnlineSession s, GameManager gm, float t)
        {
            if (_checkedCpu) return;
            // 记录开局和交战后的实物状态，便于区分装扮、控制权或位移检查未通过。
            if (_cpuSamples == 0 || (_cpuSamples == 1 && t >= 2f))
            {
                _cpuSamples++;
                Plugin.Log.LogInfo($"[人机采样] 时间={t:F2} 人数={gm.players.Count}/{Total} 人机={s.CpuCount} 移动掩码={_moved}");
                foreach (var player in gm.players)
                {
                    int id = SlotMap.Unmirror(player.playerID);
                    var brain = player.GetComponent<PlayerAI>();
                    var proxy = player.GetComponent<RemoteInputSource>();
                    Plugin.Log.LogInfo($"[人机采样] P{id + 1} 难度={s.Difficulty(id)} AI={brain && brain.enabled} 代理={proxy && proxy.enabled} 角色={player.character?.characterType} 装备={player.character?.equippedHat} 实物={player.character?.CurrentHat?.hatType}");
                }
            }
            if (gm.players.Count != Total || s.CpuCount != 3) return;
            bool host = s.Role == NetRole.Host;
            if (_guestFirst && (s.Difficulty(Total - 3) != 1 || s.Difficulty(Total - 2) != 2 || s.Difficulty(Total - 1) != 3)) return;
            int count = 0;
            foreach (var p in gm.players)
            {
                int slot = SlotMap.Unmirror(p.playerID);
                int level = s.Difficulty(slot);
                var hat = level > 0 ? HatType.Sombrero : slot == 0 ? HatType.Chef :
                    (host ? !s.CanEditSeat(slot) : s.Owns(slot)) ? HatType.Sombrero : HatType.None;
                var actual = p.character.CurrentHat?.hatType ?? HatType.None;
                if (p.character.characterType != CharacterType.Carrot || p.character.equippedHat != hat) return;
                if (actual != hat)
                {
                    // 出生时必须见到全员原帽。交战后仅允许领先者按同步的王冠席位临时换帽。
                    if (!_checkedSpawnHats || actual != HatType.Crown) return;
                    byte crowns = host ? CrownSync.HostMask(gm) : s.CrownSlots;
                    if ((crowns & (1 << slot)) == 0) return;
                }
                if (level == 0) continue;
                var ai = p.GetComponent<PlayerAI>();
                var remote = p.GetComponent<RemoteInputSource>();
                if (!ai || ai.enabled != host || (remote && remote.enabled) == host) return;
                if ((_seen & 1 << level) == 0)
                {
                    float delay = Traverse.Create(ai).Field("inputDelay").GetValue<float>();
                    Plugin.Log.LogInfo($"[人机核对] P{slot + 1} 难度={level} AI={ai.enabled} 输入延时={delay:F2}");
                    if (host && Mathf.Abs(delay - (0.35f - level * 0.05f)) > 0.001f) return;
                    StartPositions[level] = p.transform.position;
                    _seen |= 1 << level;
                }
                if (Vector3.Distance(p.transform.position, StartPositions[level]) > 0.3f) _moved |= 1 << level;
                count++;
            }
            if (count != 3 || _seen != 14) return;
            _checkedSpawnHats = true;
            if (_moved != 14 || t < 2) return;
            _checkedCpu = true;
            Plugin.Log.LogInfo($"[人机核对] 通过 总人数={Total} 移动掩码={_moved} 同角色独立头饰=通过");
        }
    }
}
