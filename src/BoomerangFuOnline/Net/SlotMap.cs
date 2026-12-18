namespace BoomerangFuOnline.Net
{
    /// <summary>
    /// 槽位换算的唯一出口。
    ///
    /// 两端的玩家列表布局：**每端都是「0 = 本机真人，1..N = 代表别人的 Bot 槽」**。
    /// 所以「主机视角的槽位」和「本端视角的槽位」不是同一个数，必须换算。
    ///
    /// 历史：这里原来写死 `1 - id`（只对 2 人成立），注释里也写了
    /// 「4 人局必须换成真正的槽位表」。2.25.6 换成映射表，
    /// 但 **2 人时结果与 `1 - id` 完全一致**，现有行为一点不变（可回退）。
    /// </summary>
    internal static class SlotMap
    {
        /// <summary>快照数组上限，和 WorldSnapshot.Players 保持一致。</summary>
        public const int MaxSlots = 6;

        /// <summary>是否还在 2 人镜像布局（保留给旧代码判断）。</summary>
        public static bool IsTwoSlotLayout = true;

        /// <summary>本局参与人数（含主机）。2 = 老的镜像布局。</summary>
        public static int PlayerCount = 2;

        /// <summary>本机在主机视角里的槽号：主机是 0；客机由主机握手时分配（1、2…）。</summary>
        public static int MySlotInHostView = 0;

        /// <summary>主机视角槽 → 本端视角槽。</summary>
        public static int Mirror(int hostSlot)
        {
            // 2 人局保持老行为（1 - id），这次改造对现有联机零影响
            if (PlayerCount <= 2 || MySlotInHostView <= 0)
            {
                return 1 - hostSlot;
            }
            if (hostSlot == MySlotInHostView)
            {
                return 0;   // 就是我
            }
            if (hostSlot == 0)
            {
                return 1;   // 主机
            }
            int local = 2;
            for (int s = 1; s < PlayerCount; s++)
            {
                if (s == MySlotInHostView)
                {
                    continue;
                }
                if (s == hostSlot)
                {
                    return local;
                }
                local++;
            }
            return -1;
        }

        /// <summary>本端视角槽 → 主机视角槽（Mirror 的反函数，多人分支才用）。</summary>
        public static int Unmirror(int localSlot)
        {
            if (PlayerCount <= 2 || MySlotInHostView <= 0)
            {
                return 1 - localSlot;
            }
            if (localSlot == 0)
            {
                return MySlotInHostView;
            }
            if (localSlot == 1)
            {
                return 0;
            }
            int host = 1;
            for (int l = 2; l <= localSlot; l++)
            {
                if (host == MySlotInHostView)
                {
                    host++;
                }
                if (l == localSlot)
                {
                    return host;
                }
                host++;
            }
            return -1;
        }

        /// <summary>人数变化时同步 2 人标记。</summary>
        public static void SetPlayerCount(int count)
        {
            PlayerCount = count < 2 ? 2 : (count > MaxSlots ? MaxSlots : count);
            IsTwoSlotLayout = PlayerCount <= 2;
        }
    }
}