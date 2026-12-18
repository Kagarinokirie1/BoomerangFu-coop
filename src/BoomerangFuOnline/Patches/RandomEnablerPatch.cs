using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 关卡里挂着 RandomEnabler 组件：它从一组子物体里随机启用一个、其余全部关掉
    /// —— 这就是"整张图选一套变体"（比如上下两个框 / 左右两个框 / 别的布局）。
    ///
    /// 它在 OnEnable 就执行，比 LevelRandomChunk.Start 还早，也完全绕开 InitState 和块补丁，
    /// 所以之前堵种子、堵块朝向都没能动到它。
    ///
    /// 改成"按物体位置 + 名字做稳定哈希"：同一张图里的同一个 RandomEnabler，两端必然选到同一条。
    /// </summary>
    [HarmonyPatch(typeof(RandomEnabler), "OnEnable")]
    internal static class RandomEnablerPatch
    {
        private static bool Prefix(RandomEnabler __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;
            }

            var objs = __instance.gameObjects;
            if (objs == null || objs.Length == 0)
            {
                return true;
            }

            int pick = PickIndex(__instance, objs.Length);

            if (_logged < 60)
            {
                _logged++;
                var t = __instance.transform;
                var chosen = objs[pick];
                string cname = chosen != null ? chosen.name : "无";
                string cpos = chosen != null
                    ? string.Format("({0:F2},{1:F2})", chosen.transform.position.x, chosen.transform.position.y)
                    : "(无)";
                string active = "";
                for (int i = 0; i < objs.Length; i++)
                {
                    active += objs[i] != null && objs[i].activeSelf ? "1" : "0";
                }
                Diag.Log(
                    $"[变体诊断] {plugin.Session.Role} name={t.name} parent={(t.parent != null ? t.parent.name : "-")} " +
                    $"pos=({t.position.x:F1},{t.position.y:F1}) count={objs.Length} pick={pick} 选中={cname}{cpos} 位图={active}");
            }

            for (int i = 0; i < objs.Length; i++)
            {
                if (objs[i] != null)
                {
                    objs[i].SetActive(i == pick);
                }
            }

            return false;
        }

        private static int _logged;

        public static void ResetLog()
        {
            _logged = 0;
        }

        private static int PickIndex(RandomEnabler inst, int count)
        {
            var t = inst.transform;
            int h;
            unchecked
            {
                h = 17;
                h = h * 31 + Mathf.RoundToInt(t.position.x * 10f);
                h = h * 31 + Mathf.RoundToInt(t.position.y * 10f);
                h = h * 31 + NameHash(t.name);
                if (t.parent != null)
                {
                    h = h * 31 + NameHash(t.parent.name);
                }
                h ^= h >> 13;
            }
            return Mathf.Abs(h % count);
        }

        /// <summary>
        /// 不用 string.GetHashCode —— 它在 .NET 里每个进程带随机盐，两端算出来不一样。
        /// </summary>
        private static int NameHash(string s)
        {
            unchecked
            {
                int h = 23;
                if (s != null)
                {
                    for (int i = 0; i < s.Length; i++)
                    {
                        h = h * 31 + s[i];
                    }
                }
                return h;
            }
        }
    }
}
