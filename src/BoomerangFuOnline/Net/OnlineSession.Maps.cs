using System;

namespace BoomerangFuOnline.Net
{
    // 所有基础地图均无 DLC 要求。这里仅记录两套地图包，角色交集另由 Characters 管理。
    [Flags]
    internal enum MapPacks : byte
    {
        Base = 0,
        Desserts = 1,
        Street = 2,
        All = Desserts | Street
    }

    public sealed partial class OnlineSession
    {
        internal Func<MapPacks> ReadMapPacks;
        // null 表示尚未生成本场列表，Base 表示已经开赛且整场只用基础图。
        internal MapPacks? RequiredMaps;
        internal bool MapJoinRejected;

        internal MapPacks CommonMaps()
        {
            MapPacks common = ReadMapPacks?.Invoke() ?? MapPacks.Base;
            foreach (var link in _links.Values) common &= link.Maps;
            return common & MapPacks.All;
        }

        internal bool CanJoinWith(MapPacks maps) =>
            !RequiredMaps.HasValue || (RequiredMaps.Value & ~maps) == 0;
    }
}
