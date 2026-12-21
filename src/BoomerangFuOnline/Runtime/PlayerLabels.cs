using BoomerangFuOnline.Net;

namespace BoomerangFuOnline.Runtime
{
    /// <summary>
    /// 玩家编号：一律按"主机视角的槽位"算，两边显示同一套。
    ///
    /// 之前直接用 playerID + 1，那是**本地视角**的槽号（每边都是 0 = 本机真人），
    /// 于是主机看到的是「我 P1、他 P2」，客机看到的是「我 P1、他 P2」——
    /// 同一局里同一个人，两边显示成不同的号，对战记录完全对不上。
    ///
    /// 现在：主机永远是 P1，先加入的客机永远是 P2，依次 P3/P4。
    /// 客机本地跟主机视角是镜像关系（SlotMap.Mirror），所以翻一次就够了。
    /// 以后接 3、4 号客机，把 SlotMap 换成真正的槽位表即可，这里不用动。
    /// </summary>
    internal static class PlayerLabels
    {
        public static int SlotOf(int localPlayerId)
        {
            var plugin = Plugin.Instance;
            var session = plugin != null ? plugin.Session : null;
            // 注意：这里**不能**再判 Connected。
            //
            // 结算界面那一帧如果连接状态没及时刷新（掉线、或者被 Status 判成断开），
            // 编号就会退化成"本地视角"——两边都把自己当 P1，
            // 于是客机结算界面上出现"我 P1、主机 P2"，看着像主客机互换了。
            // Role 在会话建立后就不再变化，用它判断足够了。
            if (session == null)
            {
                return localPlayerId;
            }
            // 2.25.9：客机侧要的是「本端槽 → 主机视角槽」，那就是 Unmirror。
            // 2 人时 Unmirror(x) == Mirror(x) == 1-x，结果完全不变；
            // 多人布局下 Mirror 的入参语义是「主机槽」，拿本端槽去问会算错。
            return session.Role == NetRole.Host
                ? localPlayerId
                : SlotMap.Unmirror(localPlayerId);
        }

        public static string Label(int localPlayerId)
        {
            int slot = SlotOf(localPlayerId);
            return "P" + (slot + 1) + (Plugin.Instance?.Session?.Difficulty(slot) > 0 ? " CPU" : "");
        }
    }
}
