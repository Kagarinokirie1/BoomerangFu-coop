using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 出生点精确定位。
    ///
    /// 之前挂在 Player.Init 的 Postfix 上，实测根本没执行（日志里一条 [出生点] 都没有），
    /// 玩家位置完全由游戏自己的 num = spawnPointOffset + 序号*2 决定，两边不一定同舱位。
    ///
    /// 改挂 GameManager.StartRound：它在 PrepareRound 把玩家摆完之后调用，
    /// 这里统一按 playerID 重摆一遍，两边用同一张镜像映射表。
    /// </summary>
    [HarmonyPatch(typeof(GameManager), "StartRound")]
    internal static class SpawnPlacementPatch
    {

        private static void Prefix()
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }

            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null || gm.players.Count == 0)
            {
                return;
            }

            var lm = Singleton<LevelManager>.Instance;
            if (lm == null || lm.level == null)
            {
                return;
            }
            var pts = lm.level.playerSpawnPoints;
            if (pts == null || pts.Count == 0)
            {
                Plugin.Log.LogWarning("[出生点] 关卡没有出生点");
                return;
            }

            bool host = plugin.Session.Role == NetRole.Host;
            int n = pts.Count;

            int baseIndex = plugin.Session.ResolveSpawnBase(n);
            if (host) plugin.Session.SendSpawnBase(baseIndex);

            Plugin.Log.LogInfo(
                $"[出生点] {plugin.Session.Role} 共 {pts.Count} 个点，玩家 {gm.players.Count} 个，" +
                $"基准={baseIndex}");
            // ★ 2.25.41：两端的 playerSpawnPoints **数组顺序不一样**（坐标集合相同），
            // 所以下标一律在"按坐标排好的规范顺序"里取，并把这份顺序打到日志里，
            // 下次两端对不上能当场看出来。见 Runtime/SpawnOrder.cs。
            Plugin.Log.LogInfo("[出生点] 规范顺序: " + SpawnOrder.Describe(pts));

            // 金镖诊断：此时关卡已经初始化完，discSpawnPoints 应该已经填充过。
            // 之前放在 InitNewLevel 的 Prefix（太早），两边读到的都是 0。
            try
            {
                int discPts = lm.level != null && lm.level.discSpawnPoints != null
                    ? lm.level.discSpawnPoints.Count : -1;
                var allDiscs = Object.FindObjectsOfType<Disc>();
                int golden = 0;
                for (int i = 0; i < allDiscs.Length; i++)
                {
                    if (allDiscs[i] != null && allDiscs[i].IsGoldenDisc)
                    {
                        golden++;
                    }
                }
                Plugin.Log.LogInfo(
                    $"[金镖诊断] {plugin.Session.Role} 镖点={discPts} 场景内Disc={allDiscs.Length} 其中金镖={golden}");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[金镖诊断] 出错：" + ex.Message);
            }

            // 逐点探测脚下有没有碰撞体。
            // 两边坐标一致却一边落水，只能说明场景内容不同 —— 这一步就是取证。
            for (int i = 0; i < pts.Count; i++)
            {
                if (pts[i] == null)
                {
                    continue;
                }
                var pp = pts[i].position;
                var hits = Physics2D.OverlapCircleAll(new Vector2(pp.x, pp.y), 0.6f);
                var names = new System.Text.StringBuilder();
                int shown = 0;
                for (int k = 0; k < hits.Length && shown < 4; k++)
                {
                    names.Append(hits[k].name).Append(' ');
                    shown++;
                }
                Plugin.Log.LogInfo(
                    $"[出生点]   点[{i}] ({pp.x:F2},{pp.y:F2}) 附近碰撞体 {hits.Length} 个: {names}");
            }

            for (int i = 0; i < gm.players.Count; i++)
            {
                var p = gm.players[i];
                if (p == null)
                {
                    continue;
                }

                int hostSlot = host ? p.playerID : SlotMap.Unmirror(p.playerID);
                int idx = (baseIndex + hostSlot) % n;
                if (idx < 0)
                {
                    idx = 0;
                }

                // ★ 2.25.41：不能再用 pts[idx]（数组顺序两端不一致，会把 P2 摆到主机点上）。
                var point = SpawnOrder.At(pts, idx);
                if (point == null)
                {
                    continue;
                }

                p.transform.SetParent(null);
                p.transform.position = new Vector3(point.position.x, point.position.y, Actor.zPos);

                // 关键：游戏在 GameManager.Setup() 里关了 Physics2D.autoSyncTransforms。
                // 不手动同步的话，transform 已经在出生点、碰撞体却还停在创建时的 (1000,1000)，
                // 判定层就认为"出界" → 人站着不动却显示落水身亡。
                Physics2D.SyncTransforms();

                var interp = p.GetComponent<InterpolatedTransform>();
                if (interp != null)
                {
                    interp.ForgetPreviousTransforms();
                }

                Plugin.Log.LogInfo(
                    $"[出生点] {(host ? "Host" : "Client")} 本地槽 {p.playerID}（主机视角 {hostSlot}）" +
                    $" → spawn[{idx}] ({point.position.x:F2},{point.position.y:F2})");
            }
        }
    }
}
