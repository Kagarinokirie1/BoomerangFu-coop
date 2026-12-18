using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    internal static class TestPowerupInject
    {
        /// <summary>当前测试批次要自动装的道具。</summary>
        private static readonly PowerupType[] Loadout =
        {
        };

        private static int _logCount;
        private static bool _doneThisMatch;

        internal static void Tick()
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (plugin.Session.Role != NetRole.Host)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }
            if (gm.gameState != GameManager.GameState.Playing)
            {
                _doneThisMatch = false;   // 离开 Playing 就算这局结束，下局再注入
                return;
            }
            if (_doneThisMatch)
            {
                return;
            }
            _doneThisMatch = true;
            if (Loadout.Length == 0)
            {
                return;
            }
            for (int i = 0; i < gm.players.Count; i++)
            {
                var pl = gm.players[i];
                if (pl == null || pl.actorState == Actor.ActorState.Dead)
                {
                    continue;
                }
                for (int k = 0; k < Loadout.Length; k++)
                {
                    if (pl.powerupHistory.Count >= 3)
                    {
                        break;   // 只补到上限 3，绝不挤掉玩家自己捡的
                    }
                    int bit = (int)Loadout[k];
                    if (((int)pl.activePowerup & bit) == 0)
                    {
                        pl.StartPowerup(Loadout[k]);
                        if (_logCount++ < 20)
                        {
                            Plugin.Log.LogInfo($"[测试道具] 给 #{pl.playerID} 装上 {Loadout[k]}");
                        }
                    }
                }
            }
        }
    }
}
