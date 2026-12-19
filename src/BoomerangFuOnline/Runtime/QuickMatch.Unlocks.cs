using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class QuickMatch
    {
        private static int _unlocked;
        private static float _refreshAt;

        internal static int ReadUnlocked()
        {
            var gm = Singleton<GameManager>.Instance;
            var sm = Singleton<SettingsManager>.Instance;
            if (!gm || !sm || sm.UnlockedItems == null) return 0;
            // 避免 IMGUI 每次重绘都逐个查询平台 DLC。
            if (_unlocked != 0 && Time.realtimeSinceStartup < _refreshAt) return _unlocked;
            int mask = 0;
            for (int bit = 1; bit <= OnlineSession.AllCharacters; bit <<= 1)
                if (gm.IsCharacterUnlocked((CharacterType)bit)) mask |= bit;
            if (ScenarioCheck.Clash && System.IO.File.Exists(System.IO.Path.Combine(
                BepInEx.Paths.ConfigPath, "bfo_limit_character.flag"))) mask &= ~(int)CharacterType.Coconut;
            if (mask != _unlocked) Plugin.Log.LogInfo($"[共同角色] 本机可用集合 {mask:X6}");
            _refreshAt = Time.realtimeSinceStartup + 1f;
            return _unlocked = mask;
        }

        internal static void CheckSelection(OnlineSession session)
        {
            var next = (CharacterType)session.ChooseCharacter((int)MyChar);
            if (next == CharacterType.None || MyChar == next) return;
            Plugin.Log.LogInfo($"[共同角色] 房间有人未解锁 {MyChar}，已改选 {next}");
            MyChar = next;
        }

        internal static Character AllowedCharacter(UIMenuLobby lobby, Character original)
        {
            var session = Plugin.Instance.Session;
            var type = (CharacterType)session.ChooseCharacter(original ? (int)original.characterType : 0);
            if (type == CharacterType.None) return null;
            return original && original.characterType == type ? original : FindChar(lobby, type);
        }
    }
}
