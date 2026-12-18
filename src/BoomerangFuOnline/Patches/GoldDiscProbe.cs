using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 金镖探针：查清这个"金色回旋镖"到底是什么、生成在哪、为什么朝客机飞。
    ///
    /// 已知现象（实测）：
    ///   · 主机看得见、拿不了
    ///   · 客机看不见、但"拿得起"
    ///   · 一开局就朝客机方向飞，路上经过主机时会把主机打死
    ///
    /// 代码里它是 GameManager 的一个协程生成的：
    ///     discPrefab.Spawn(point)
    ///     disc.throwDirection = Vector2.zero
    ///     disc.aimPower = 0f
    ///     disc.Init(isDropped: true, isMiniDisc: false, isGoldenDisc: true)
    /// 也就是说它本该是"静止掉落"，不该有速度。探针要抓的就是谁给了它速度。
    /// </summary>
    [HarmonyPatch(typeof(Disc), "Init")]
    internal static class GoldDiscProbe
    {
        private static int _initCount;

        private static void Postfix(Disc __instance, bool isDropped, bool isMiniDisc, bool isGoldenDisc)
        {
            if (!isGoldenDisc || __instance == null)
            {
                return;
            }
            _initCount++;
            var pos = __instance.transform.position;
            Plugin.Log.LogInfo(
                $"[金镖探针] Init #{_initCount} 金镖生成: 位置=({pos.x:F2},{pos.y:F2}) " +
                $"isDropped={isDropped} 迷你={isMiniDisc} " +
                $"throwDirection={__instance.throwDirection} aimPower={__instance.aimPower:F2} " +
                $"owner={( __instance.owner != null ? __instance.owner.name : "无")} " +
                $"父级={(__instance.transform.parent != null ? __instance.transform.parent.name : "无")} " +
                $"角色={Plugin.Instance?.Session?.Role}");

            var comps = __instance.GetComponents<Component>();
            var sb = new System.Text.StringBuilder("[金镖探针] 组件:");
            for (int i = 0; i < comps.Length; i++)
            {
                if (comps[i] == null) { continue; }
                sb.Append(" ").Append(comps[i].GetType().Name);
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
    }

    /// <summary>金镖飞行追踪：生成后连续几帧报告速度，看它什么时候被加速、朝哪个方向。</summary>
    [HarmonyPatch(typeof(Disc), "Update")]
    internal static class GoldDiscTrackPatch
    {
        private static int _frames;

        private static void Postfix(Disc __instance)
        {
            if (__instance == null || !__instance.IsGoldenDisc)
            {
                return;
            }
            if (_frames > 40)
            {
                return;
            }
            _frames++;
            var pos = __instance.transform.position;
            var vel = __instance.velocity;
            Plugin.Log.LogInfo(
                $"[金镖追踪] 帧{_frames} 位置=({pos.x:F2},{pos.y:F2}) 速度=({vel.x:F2},{vel.y:F2}) " +
                $"速度值={vel.magnitude:F2} movement={__instance.movement} " +
                $"owner={( __instance.owner != null ? __instance.owner.name : "无")}");
        }
    }
}
