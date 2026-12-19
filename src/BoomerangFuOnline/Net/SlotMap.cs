namespace BoomerangFuOnline.Net
{
    // 同一连接占一段连续席位。本机真人排在前面，其他玩家按全房编号排列。
    internal static class SlotMap
    {
        public const int MaxSlots = 6;
        public static int PlayerCount { get; private set; } = 2;
        public static bool IsTwoSlotLayout => PlayerCount == 2;
        public static int MySlotInHostView { get; private set; }
        internal static int LocalCount { get; private set; } = 1;

        internal static void Configure(int count, int first, int locals)
        {
            PlayerCount = System.Math.Max(2, count);
            MySlotInHostView = first;
            LocalCount = locals;
        }

        public static int Mirror(int hostSlot)
        {
            if (hostSlot < 0 || hostSlot >= PlayerCount) return -1;
            int first = MySlotInHostView;
            if (hostSlot < first) return LocalCount + hostSlot;
            return hostSlot < first + LocalCount ? hostSlot - first : hostSlot;
        }

        public static int Unmirror(int localSlot)
        {
            if (localSlot < 0 || localSlot >= PlayerCount) return -1;
            if (localSlot < LocalCount) return MySlotInHostView + localSlot;
            return localSlot < MySlotInHostView + LocalCount ? localSlot - LocalCount : localSlot;
        }
    }
}
