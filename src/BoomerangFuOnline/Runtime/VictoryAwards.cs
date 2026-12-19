using System;
using System.Linq;
using System.Reflection;
using BoomerangFuOnline.Net;

namespace BoomerangFuOnline.Runtime
{
    // 原版 MatchAward 是一组静态单例。使用固定的序号顺序，零表示该行没有标签。
    // 传单例编号，保留本地翻译以及游戏按 Name 判断成就的流程。
    internal static class VictoryAwards
    {
        private static readonly MatchAward[] Catalog = typeof(MatchAward)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(MatchAward))
            .OrderBy(field => field.Name, StringComparer.Ordinal)
            .Select(field => (MatchAward)field.GetValue(null)).ToArray();

        internal static byte[] Capture(GameManager gm)
        {
            var data = new byte[OnlineSession.AwardBytes];
            if (!gm) return data;
            foreach (var p in gm.players)
            {
                if (!p || p.playerID < 0 || p.playerID >= SlotMap.MaxSlots) continue;
                int offset = p.playerID * OnlineSession.AwardsPerSlot;
                for (int i = 0; i < Math.Min(OnlineSession.AwardsPerSlot, p.awards.Count); i++)
                    data[offset + i] = (byte)(Array.IndexOf(Catalog, p.awards[i]) + 1);
            }
            return data;
        }

        internal static void Apply(GameManager gm, byte[] data)
        {
            if (!gm || data == null || data.Length != OnlineSession.AwardBytes) return;
            foreach (var p in gm.players)
            {
                if (!p) continue;
                int slot = SlotMap.Unmirror(p.playerID);
                if (slot < 0 || slot >= SlotMap.MaxSlots) continue;
                p.awards.Clear();
                for (int i = 0; i < OnlineSession.AwardsPerSlot; i++)
                {
                    int id = data[slot * OnlineSession.AwardsPerSlot + i];
                    if (id > 0 && id <= Catalog.Length) p.awards.Add(Catalog[id - 1]);
                }
            }
        }
    }
}
