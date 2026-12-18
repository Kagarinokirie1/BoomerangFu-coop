using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只由 bfo_scenario.flag 的 replicas 场景调用，记录本地实体而非收到的网络字段。
    internal static class ReplicaScenario
    {
        private static int _last = -1, _round;
        private static bool _restart;
        private static HatType _original;

        internal static void Tick(OnlineSession s, GameManager gm, float time)
        {
            if (time >= 2.9f && time < 5f)
            {
                foreach (var ch in Object.FindObjectsOfType<Character>())
                    if (ch.name.EndsWith("_BfoTmp") && ch.transform.position.sqrMagnitude < 1f)
                        Plugin.Log.LogError("[分身核对] 地图中心出现活动临时角色");
            }
            int sec = Mathf.FloorToInt(time);
            if (_round == s.LoadedRound && _last == sec) return;
            _round = s.LoadedRound;
            _last = sec;
            int crowns = 0, copies = 0, count = 0, moving = 0;
            string scores = "", positions = "";
            foreach (var p in gm.players)
            {
                int id = s.Role == NetRole.Host ? p.playerID : SlotMap.Unmirror(p.playerID);
                if (_round == 1 && id == 1)
                {
                    var ch = p.character;
                    if (sec == 0)
                    {
                        _original = ch.equippedHat;
                        ch.equippedHat = HatType.Chef;
                        ch.SetHat();
                    }
                    if (sec == 5)
                    {
                        Plugin.Log.LogInfo($"[装饰核对] 易主后帽子={ch.CurrentHat?.hatType}");
                        ch.equippedHat = _original;
                        ch.SetHat();
                    }
                }
                if (CrownSync.Visible(p.character)) crowns |= 1 << id;
                scores += $"{id}={gm.matchScores[p.playerID].Total} ";
            }
            foreach (var d in gm.activeDecoys)
            {
                if (d == null || d.owner == null || !d.gameObject.activeInHierarchy ||
                    d.character == null || !d.character.IsVisible || !d.character.gameObject.activeInHierarchy) continue;
                bool rendered = false;
                foreach (var renderer in d.character.GetComponentsInChildren<Renderer>())
                    if (renderer.enabled && renderer.gameObject.activeInHierarchy) { rendered = true; break; }
                if (!rendered) continue;
                int id = s.Role == NetRole.Host ? d.owner.playerID : SlotMap.Unmirror(d.owner.playerID);
                if (d.owner.character == null || d.character.characterType != d.owner.character.characterType)
                    Plugin.Log.LogError($"[分身核对] 槽={id} 分身角色与主人不符");
                copies |= 1 << id;
                count++;
                if (d.character.anim.GetFloat("MoveSpeed") > 0.01f) moving |= 1 << id;
                positions += $"{id}={(Vector2)d.transform.position} ";
            }
            Plugin.Log.LogInfo($"[多人核对] 回合={_round} 秒={sec} 王冠={crowns} 分身={copies} 数量={count} 走动={moving} 分数={scores}位置={positions}");
            if (_round != 1) return;
            if (sec >= 13 && !_restart)
            {
                _restart = true;
                gm.CleanUpRound();
                gm.StartCoroutine(gm.StartMatch(true));
                return;
            }
            if (s.Role != NetRole.Host) return;
            if (sec == 1)
                foreach (var p in gm.players) p.StartPowerup(PowerupType.Decoy);
            if (sec == 6)
                foreach (var p in gm.players) gm.KillDecoy(p);
            // 最高分固定为 2，分别覆盖换人、并列、归零以及带冠重赛。
            if (sec == 1 || sec == 4 || sec == 6 || sec == 8 || sec == 10)
                foreach (var row in gm.matchScores)
                {
                    int id = row.Key;
                    row.Value.Points = (sec == 1 && id == 1 || sec == 4 && id == 2 ||
                        sec == 6 && id > 0 || sec == 10 && id == 0) ? 2 : 0;
                    row.Value.Suicides = row.Value.TeamKills = 0;
                }
        }
    }
}
