using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 临时探针（2.8.5）：谁在什么时候把镖回收了。
    ///
    /// 现象：主机视角地上多一颗客机的镖（幽灵镖），客机视角没有。
    /// 主机侧"要画影子镖"的告警一次都没出现，说明不是影子镖那条路 ——
    /// 那就是两份模拟回收时机不同：一边回收了、另一边还留着。
    /// 这里只读记录 Disc.GetPickedUp（回收/接住/落地消失都会走这里）。
    /// </summary>
    [HarmonyPatch(typeof(Disc), "GetPickedUp")]
    internal static class DiscPickupProbePatch
    {
        private static int _count;

        /// <summary>
        /// v8.2（2.11.0）：客机"主动把本地那颗镖收掉"时，不要当成"回手上报给主机"。
        ///
        /// 客机本地镖现在扔出当帧就被 ClientNoLocalDiscSpawnPatch 收掉（真身由主机下发渲染）。
        /// 那次回收离主人只有 0.75 格，正好满足"离主人 &lt; 3 格算回手"的判据 —— 一上报，
        /// 主机会把自己那颗真镖也销毁，客机就永远看不到自己的镖。
        /// </summary>
        internal static bool Suppress;

        private static void Postfix(Disc __instance, bool vanish)
        {
            if (__instance == null || _count >= 60)
            {
                return;
            }
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null)
            {
                return;
            }
            _count++;
            var pos = __instance.transform.position;
            int owner = -1;
            try
            {
                if (__instance.DiscOwner != null)
                {
                    owner = __instance.DiscOwner.playerID;
                }
            }
            catch { }
            // 2.9.7：把"回收这一刻本地还剩几颗镖 / 手里几颗"一起打出来。
            // 连续两次回收同一颗镖（位置只差一格）就是"两次收回动画"的来源，必须看到镖数才能判断
            // 是"同一颗被回收两遍"还是"本地多补了一颗"。
            string localInfo = "?";
            try
            {
                var gm = Singleton<GameManager>.Instance;
                if (gm != null && gm.players != null)
                {
                    for (int i = 0; i < gm.players.Count; i++)
                    {
                        var p = gm.players[i];
                        if (p != null && p.playerID == plugin.Session.LocalPlayerId)
                        {
                            localInfo = $"本地镖数={(p.thrownDiscs != null ? p.thrownDiscs.Count : -1)} " +
                                        $"手里={p.HasDiscs} retrieve={p.retrieveCharge:F2} " +
                                        $"瞄准={p.IsAiming}";
                            break;
                        }
                    }
                }
            }
            catch { }
            // （2.19.0 清理：[镖回收] 探针已删除，回收同步已稳定）

            try
            {
                bool nearOwner = false;
                try
                {
                    var own = __instance.DiscOwner;
                    if (own != null)
                    {
                        nearOwner = Vector2.Distance(
                            new Vector2(pos.x, pos.y),
                            new Vector2(own.transform.position.x, own.transform.position.y)) < 3f;
                    }
                }
                catch { }

                if (!Suppress
                    && plugin.Session.Role == NetRole.Client
                    && owner == plugin.Session.LocalPlayerId
                    && nearOwner)
                {
                    plugin.Session.SendDiscRecycled(pos.x, pos.y);

                    // ★ 2.9.38：这里所有"手动补镖"全部撤销，回到 2.9.27 的行为。
                    //
                    // 教训（2.9.30 → 2.9.36 六版都在同一个坑里打转）：
                    //   2.9.30 回收处补 0.35s → 与原版叠加，手里两个
                    //   2.9.31 撤销 → 空手
                    //   2.9.33 放投掷后 0.5s → 扔出瞬间手上就有，节奏错
                    //   2.9.34 放回收处 1.2s → 回收事件在客机上压根不触发（日志 0 条）
                    //   2.9.35 加兜底 2.5s → 与镖飞行无关，镖飞得久就比原版早
                    //   2.9.36 对齐 1.75s → 仍然是兜底路径在补
                    // 结论：**不要在接收端手搓补镖**。原版唯一正路是
                    //   Disc.Explode → DiscOwner.RespawnDisc(1.75f)（Grenade.cs:77）；
                    // 客机要做的只是别拦这颗镖走 Explode。

                }
            }
            catch { }
        }
    }
}
