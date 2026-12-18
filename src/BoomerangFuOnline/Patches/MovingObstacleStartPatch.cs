using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(MovingObstacle), "Start")]
    internal static class MovingObstacleStartPatch
    {
        private static readonly FieldInfo PosIndexField =
            typeof(MovingObstacle).GetField("posIndex", BindingFlags.NonPublic | BindingFlags.Instance);

        private static int _logged;

        [HarmonyPostfix]
        private static void Postfix(MovingObstacle __instance)
        {
            if (__instance == null || !__instance.randomizedStart)
            {
                return;
            }
            var positions = __instance.positions;
            if (positions == null || positions.Length < 2)
            {
                return;
            }
            try
            {
                var plugin = Plugin.Instance;
                int seed = plugin != null ? plugin.LastSeedUsed : 0;
                int want = Pick(__instance, seed);
                var t = __instance.transform;
                Vector3 cur = t.localPosition;
                float d0 = Vector2.Distance(new Vector2(cur.x, cur.y), positions[0]);
                float d1 = Vector2.Distance(new Vector2(cur.x, cur.y), positions[1]);
                int have = d1 < d0 ? 1 : 0;
                if (have != want)
                {
                    t.localPosition = new Vector3(positions[want].x, positions[want].y, cur.z);
                    var it = __instance.GetComponent<InterpolatedTransform>();
                    if (it != null)
                    {
                        it.ForgetPreviousTransforms();
                    }
                }
                if (PosIndexField != null)
                {
                    PosIndexField.SetValue(__instance, want);
                }
                if (_logged++ < 40)
                {
                    Plugin.Log.LogInfo("[机关起点] 端点=" + want + " 原来=" + have + " 种子=" + seed + " 路径=" + PathOf(t));
                }
            }
            catch
            {
            }
        }

        private static int Pick(MovingObstacle inst, int seed)
        {
            unchecked
            {
                string p = PathOf(inst.transform);
                int h = 19;
                for (int i = 0; i < p.Length; i++)
                {
                    h = h * 31 + p[i];
                }
                h = h * 31 + (seed & 0xFFFF);
                h ^= h >> 13;
                return Mathf.Abs(h % 2);
            }
        }

        private static string PathOf(Transform t)
        {
            if (t == null)
            {
                return "null";
            }
            var sb = new System.Text.StringBuilder(t.name);
            var p = t.parent;
            int guard = 0;
            while (p != null && guard++ < 12)
            {
                sb.Insert(0, p.name + "/");
                p = p.parent;
            }
            return sb.ToString();
        }
    }
}