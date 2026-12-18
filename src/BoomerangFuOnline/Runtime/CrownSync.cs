using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static class CrownSync
    {
        private static readonly System.Reflection.FieldInfo InstanceField =
            AccessTools.Field(typeof(Character), "currentHatInstance");

        internal static byte HostMask(GameManager gm)
        {
            var sm = Singleton<SettingsManager>.Instance;
            if (sm == null || sm.teamMatch || gm.players.Count < 3 || sm.trailerMode ||
                sm.matchType == SettingsManager.MatchType.HideAndSeek ||
                (sm.PlayersHaveLives && sm.GetVictoryCondition != VictoryCondition.Survival)) return 0;
            byte mask = 0;
            foreach (var p in gm.players)
            {
                if (p != null && gm.IsLeadingPlayer(p) &&
                    gm.matchScores.TryGetValue(p.playerID, out var score) && score.Total > 0)
                    mask |= (byte)(1 << p.playerID);
            }
            return mask;
        }

        internal static bool Visible(Character ch)
        {
            if (ch == null || ch.CurrentHat?.hatType != HatType.Crown) return false;
            var hat = InstanceField?.GetValue(ch) as GameObject;
            return hat != null && hat.activeInHierarchy;
        }

        internal static void Apply(GameManager gm, byte mask, bool client)
        {
            foreach (var p in gm.players)
            {
                if (p == null || p.character == null) continue;
                int slot = client ? SlotMap.Unmirror(p.playerID) : p.playerID;
                bool want = slot >= 0 && (mask & (1 << slot)) != 0;
                if (want && (p.actorState != Actor.ActorState.Alive || p.IsDisguised || !p.character.IsVisible)) continue;
                Set(p.character, want);
            }
        }

        // 显示临时领先标志，不改变玩家保存的装饰帽。复活和角色重建后也重新核验实例。
        internal static void Set(Character ch, bool want)
        {
            if (ch == null || ch.hatJoint == null || ch.faceJoint == null) return;
            if (want)
            {
                if (!Visible(ch) && ch.IsVisible) ch.AddHat(HatType.Crown);
            }
            else if (ch.CurrentHat?.hatType == HatType.Crown)
            {
                ch.RemoveCurrentHat();
                if (ch.equippedHat != HatType.None && ch.equippedHat != HatType.Crown)
                {
                    ch.AddHat(ch.equippedHat);
                    // 隐身期间换人也要还原原帽，等角色再次可见时交给原版显示。
                    if (!ch.IsVisible) (InstanceField?.GetValue(ch) as GameObject)?.SetActive(false);
                }
            }
        }
    }
}
