using System.Text;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 5.1 探针：客机开局手里多出两把镖（正常只有 1 把）。
    ///
    /// 现有日志只能看到"结果"（[视觉诊断] 本体 #0 手里=N），看不到"谁写的"：
    ///   1) 持镖同步那条路只写**代理**（_remoteSources 里的 target），不写本体；
    ///   2) RemoteInputSource._applyDiscs 在客机侧是 false；
    ///   3) 于是本体的 2 把必然是**游戏自己的**逻辑发的，但游戏里有三条发镖路径：
    ///        Player.Go()            → RespawnDisc(combatDelayAtStart, ExtraDisc ? 2 : 1)
    ///        Player.Init(respawn)   → RespawnDisc(1.75f,   ExtraDisc ? 2 : 1)
    ///        StartPowerup(ExtraDisc)→ PickUpDisc(null)
    ///      光看结果分不出是哪一条，也分不出"Go 是不是跑了两遍"。
    ///
    /// 这个探针**只读**：一个状态都不改，只把"发镖"这件事带调用栈打进日志。
    /// 定位完就删掉这个文件。
    /// </summary>
    internal static class DiscGrantProbe
    {
        /// <summary>打印预算：一局下来发镖事件很少，300 条足够覆盖开局那几秒。用完自动停。</summary>
        private static int _budget = 300;

        internal static void Info(string msg)
        {
            if (_budget <= 0)
            {
                return;
            }
            _budget--;
            Plugin.Log.LogInfo(msg);
            if (_budget == 0)
            {
                Plugin.Log.LogInfo("[镖探针] 预算用完，后续不再打印");
            }
        }

        /// <summary>"角色名#槽号(实例)"，用来区分是不是换了新对象。</summary>
        internal static string Tag(Player p)
        {
            if (p == null)
            {
                return "?";
            }
            return p.name + "#" + p.playerID + "(iid=" + p.GetInstanceID() + ")";
        }

        internal static string State()
        {
            var gm = Singleton<GameManager>.Instance;
            return gm != null ? gm.gameState.ToString() : "?";
        }

        /// <summary>调用栈（跳过第 0 帧 = 探针自己），最多 frames 帧。</summary>
        internal static string Stack(int frames)
        {
            var sb = new StringBuilder();
            var st = new System.Diagnostics.StackTrace(false);
            int used = 0;
            for (int i = 1; i < st.FrameCount && used < frames; i++)
            {
                var m = st.GetFrame(i).GetMethod();
                if (m == null)
                {
                    continue;
                }
                var t = m.DeclaringType;
                sb.Append(t != null ? t.Name : "?").Append('.').Append(m.Name);
                sb.Append(" < ");
                used++;
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// 镖数"变多"的那一刻。这是最关键的一条：直接抓到写的人。
    /// 只在 value &gt; 旧值 时打印（扔镖是变少，不关心）。
    /// </summary>
    [HarmonyPatch(typeof(Player), "set_HasDiscs")]
    internal static class HasDiscsGainProbe
    {
        private static void Prefix(Player __instance, ref int __state)
        {
            __state = __instance != null ? __instance.HasDiscs : 0;
        }

        private static void Postfix(Player __instance, int value, int __state)
        {
            if (__instance == null || value <= __state)
            {
                return;
            }
            DiscGrantProbe.Info(
                "[镖探针] 发镖 " + DiscGrantProbe.Tag(__instance) +
                " HasDiscs " + __state + " → " + value +
                " pending=" + __instance.pendingDiscs +
                " 道具=" + __instance.activePowerup +
                " 局状态=" + DiscGrantProbe.State() +
                " t=" + Time.realtimeSinceStartup.ToString("F2") +
                " | 栈: " + DiscGrantProbe.Stack(7));
        }
    }

    /// <summary>开局发镖的正式入口。跑两遍就会发两把。</summary>
    [HarmonyPatch(typeof(Player), "Go")]
    internal static class PlayerGoProbe
    {
        private static void Prefix(Player __instance)
        {
            if (__instance == null)
            {
                return;
            }
            DiscGrantProbe.Info(
                "[镖探针] 调用 Go " + DiscGrantProbe.Tag(__instance) +
                " 前 HasDiscs=" + __instance.HasDiscs +
                " pending=" + __instance.pendingDiscs +
                " 道具=" + __instance.activePowerup +
                " 命数=" + __instance.numLivesLeft +
                " 局状态=" + DiscGrantProbe.State() +
                " t=" + Time.realtimeSinceStartup.ToString("F2") +
                " | 栈: " + DiscGrantProbe.Stack(5));
        }
    }

    /// <summary>Init 会把 HasDiscs 清回 startDiscs，是"两把变一把"或被重置的唯一途径。</summary>
    [HarmonyPatch(typeof(Player), "Init")]
    internal static class PlayerInitProbe
    {
        private static void Prefix(Player __instance, int startDiscs, bool resetPowerups, bool respawn, bool spawnNewDisc)
        {
            if (__instance == null)
            {
                return;
            }
            DiscGrantProbe.Info(
                "[镖探针] 调用 Init " + DiscGrantProbe.Tag(__instance) +
                " startDiscs=" + startDiscs +
                " respawn=" + respawn +
                " spawnNewDisc=" + spawnNewDisc +
                " 前 HasDiscs=" + __instance.HasDiscs +
                " pending=" + __instance.pendingDiscs +
                " 局状态=" + DiscGrantProbe.State() +
                " t=" + Time.realtimeSinceStartup.ToString("F2") +
                " | 栈: " + DiscGrantProbe.Stack(5));
        }
    }

    /// <summary>延迟发镖的排队入口：numDiscs=2 就说明 ExtraDisc 生效了。</summary>
    [HarmonyPatch(typeof(Player), "RespawnDisc")]
    internal static class RespawnDiscProbe
    {
        private static void Prefix(Player __instance, float waitTime, int numDiscs)
        {
            if (__instance == null)
            {
                return;
            }
            DiscGrantProbe.Info(
                "[镖探针] 排队发镖 " + DiscGrantProbe.Tag(__instance) +
                " 数量=" + numDiscs +
                " 等待=" + waitTime.ToString("F2") +
                " 当前 HasDiscs=" + __instance.HasDiscs +
                " pending=" + __instance.pendingDiscs +
                " 道具=" + __instance.activePowerup +
                " t=" + Time.realtimeSinceStartup.ToString("F2") +
                " | 栈: " + DiscGrantProbe.Stack(6));
        }
    }

    /// <summary>真正落地的发镖动作（disc == null 表示不是捡镖，是白送的）。</summary>
    [HarmonyPatch(typeof(Player), "PickUpDisc")]
    internal static class PickUpDiscProbe
    {
        private static void Prefix(Player __instance, Collider2D collider)
        {
            if (__instance == null || collider != null)
            {
                return;
            }
            DiscGrantProbe.Info(
                "[镖探针] 白送一颗 " + DiscGrantProbe.Tag(__instance) +
                " 前 HasDiscs=" + __instance.HasDiscs +
                " pending=" + __instance.pendingDiscs +
                " | 栈: " + DiscGrantProbe.Stack(6));
        }
    }

    /// <summary>开局流程本身跑了几遍 —— 一次 StartMatch 只应该发一轮镖。</summary>
    [HarmonyPatch(typeof(GameManager), "StartMatch")]
    internal static class StartMatchProbe
    {
        private static void Prefix(bool rematch)
        {
            if (Plugin.Instance != null && Plugin.Instance.Sync != null)
            {
                Plugin.Instance.Sync.ArmJumpTrail();
            }
            DiscGrantProbe.Info(
                "[镖探针] StartMatch rematch=" + rematch +
                " 局状态=" + DiscGrantProbe.State() +
                " t=" + Time.realtimeSinceStartup.ToString("F2") +
                " | 栈: " + DiscGrantProbe.Stack(6));
        }
    }
}
