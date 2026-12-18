using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    internal static class DiscSpawnProbeState
    {
        internal static float NextAt;
        internal static int Printed;
    }

    [HarmonyPatch(typeof(ParticleManager), "PlayPFX",
        new[] { typeof(PFXType), typeof(Vector3), typeof(Color), typeof(Transform) })]
    internal static class DiscSpawnProbePatch_Color
    {
        private static void Prefix(PFXType type, Vector3 position)
        {
            DiscSpawnProbe.Report("Color4", type, position);
        }
    }

    [HarmonyPatch(typeof(ParticleManager), "PlayPFX",
        new[] { typeof(PFXType), typeof(Vector3), typeof(Transform) })]
    internal static class DiscSpawnProbePatch_Plain
    {
        private static void Prefix(PFXType type, Vector3 position)
        {
            DiscSpawnProbe.Report("Plain3", type, position);
        }
    }

    internal static class DiscSpawnProbe
    {
        internal static void Report(string overload, PFXType type, Vector3 position)
        {
            return;
#pragma warning disable CS0162
            if (DiscSpawnProbeState.Printed >= 60)
            {
                return;
            }
            // 常驻型特效不看（拖尾/自转/光圈呼吸），只看"一闪而过"的
            string tname = type.ToString();
            if (tname.Contains("Trail") || tname.Contains("Spin") || tname.Contains("FlashLoop"))
            {
                return;
            }

            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }

            // 只记录"贴着某个玩家"的那些，离得远的与本条 bug 无关
            float bestHand = 999f;
            int bestId = -1;
            var sb = new System.Text.StringBuilder();
            try
            {
                for (int i = 0; i < gm.players.Count; i++)
                {
                    var p = gm.players[i];
                    if (p == null)
                    {
                        continue;
                    }
                    string hand = "?";
                    try
                    {
                        if (p.character != null && p.character.rightDisc != null)
                        {
                            var h = p.character.rightDisc.transform.position;
                            float dh = Vector2.Distance(new Vector2(h.x, h.y), new Vector2(position.x, position.y));
                            hand = $"({h.x:F2},{h.y:F2}) 距={dh:F2}";
                            if (dh < bestHand)
                            {
                                bestHand = dh;
                                bestId = p.playerID;
                            }
                        }
                    }
                    catch { }
                    sb.Append($" | 玩家#{p.playerID} 位置=({p.transform.position.x:F2},{p.transform.position.y:F2}) 右手={hand}");
                }
            }
            catch { }

            if (bestHand > 8f)
            {
                return;
            }
            if (Time.realtimeSinceStartup < DiscSpawnProbeState.NextAt)
            {
                return;
            }
            DiscSpawnProbeState.NextAt = Time.realtimeSinceStartup + 0.08f;
            DiscSpawnProbeState.Printed++;

            string caller = "?";
            try
            {
                var st = new System.Diagnostics.StackTrace(2, false);
                if (st.FrameCount > 0)
                {
                    var m = st.GetFrame(0)?.GetMethod();
                    caller = m != null ? (m.DeclaringType?.Name + "." + m.Name) : "?";
                }
            }
            catch { }

            Plugin.Log.LogInfo(
                $"[光圈探针] {overload} 类型={tname} 调用方={caller} 位置=({position.x:F2},{position.y:F2}) " +
                $"最贴近=玩家#{bestId} 距手 {bestHand:F2} 格{sb}");
#pragma warning restore CS0162
        }
    }
}
