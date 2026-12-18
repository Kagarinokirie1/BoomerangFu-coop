using System.Collections.Generic;
using System.Text;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class DiscSync
    {
        /// <summary>
        /// 拖尾的实际颜色。
        ///
        /// 原版拖尾是很淡的一层（Disc.cs:1393：startColor = 颜色 - (0,0,0, 0.85/0.45)，
        /// 也就是 alpha 只有 0.15~0.55）。这里直接给不透明色会糊成一条实心色带，
        /// 所以统一压到 0.22 左右，接近原版普通投掷时的浓度。
        /// </summary>
        private static Color TrailTint(Color c)
        {
            c.a = 0.22f;
            return c;
        }

        /// <summary>拖尾颜色跟着镖身走（真镖就是这么染的：DiscTrail 的 startColor = 镖的颜色）。</summary>
        private static void ApplyTrailColor(Shadow sh, Color color)
        {
            if (sh == null || sh.Trail == null || SameColor(sh.TrailColor, color))
            {
                return;
            }
            try
            {
                var main = sh.Trail.main;
                main.startColor = TrailTint(color);
                sh.TrailColor = color;
            }
            catch { }
        }

        /// <summary>回收拖尾（粒子是池化的，不还回去会一直占用）。</summary>
        private static void ReleaseTrail(Shadow sh)
        {
            if (sh == null || sh.Trail == null)
            {
                return;
            }
            try
            {
                var pm = Singleton<ParticleManager>.Instance;
                if (pm != null)
                {
                    pm.StopPFXAndRecycle(sh.Trail);
                }
            }
            catch { }
            sh.Trail = null;
        }

        /// <summary>
        /// 镖消失时光圈该画在哪。
        ///
        /// 镖回手时，客机这边拿到的是"主人手附近"的最后一次采样，但那已经是 100ms 前的，
        /// 加上采样间隔，光圈会落在人物**前方**一小段距离（实测：主机在手上、客机在身前）。
        /// 所以只要镖最后的位置离主人很近，就直接画到主人手上。
        /// </summary>
        private static Vector3 PopFxPosition(Shadow sh)
        {
            var here = sh.Go != null ? sh.Go.transform.position : Vector3.zero;
            // st.OwnerId 是**主机视角**的槽位；客机的 playerID 是本地视角。
            // 直接拿原值去 FindPlayer 会找错人（找成自己），距离判断永远失败，
            // 于是光圈用镖自己的位置 —— 就是"落在人物前面"的原因。
            var session = Plugin.Instance != null ? Plugin.Instance.Session : null;
            // ★ 2.25.21：主机侧 OwnerId 就是本机槽（主机玩家列表 = 主机视角），不能 Mirror；
            // 客机侧才需要 主机槽 → 本端槽。
            int localOwner = sh.OwnerId;
            if (session != null && session.Connected && session.Role == NetRole.Client)
            {
                localOwner = SlotMap.Mirror(sh.OwnerId);
            }
            var owner = FindPlayer(localOwner);
            if (owner == null)
            {
                return here;
            }
            // 阈值给到 4 格：镖飞回手上时，客机最后一次采样还落后主人一段距离
            // （100ms 延迟 + 采样间隔），2 格以内根本盖不住，光圈就落到身前去了。
            if (Vector2.Distance(here, owner.transform.position) > 4f)
            {
                return here;   // 离得远，说明是落地回收，就用镖自己的位置
            }
            try
            {
                var ch = owner.character;
                if (ch != null)
                {
                    var hand = ch.rightDisc != null ? ch.rightDisc.transform : null;
                    if (hand == null)
                    {
                        hand = ch.leftDisc != null ? ch.leftDisc.transform : null;
                    }
                    if (hand != null)
                    {
                        return hand.position;
                    }
                }
            }
            catch { }
            return owner.transform.position;
        }

        private static void ApplyColor(Renderer main, Color color, bool mini, bool golden)
        {
            var cm = Singleton<ColorManager>.Instance;
            if (cm != null && main != null)
            {
                // 用游戏自己的染色入口：它会把 discMaterial 挂上去，再写 _Color / _OccludedColor
                cm.SetDiscColor(main, color, mini, golden);
                return;
            }
            if (main != null)
            {
                main.material.color = color;
            }
        }

        private static bool SameColor(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) + Mathf.Abs(a.a - b.a) < 0.02f;
        }

        /// <summary>本机是不是已经在模拟这个玩家的镖了（主机上的代理会真的扔镖）。</summary>
        private static bool LocalSimHasDiscs(int ownerId)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return false;
            }
            for (int i = 0; i < gm.players.Count; i++)
            {
                var p = gm.players[i];
                if (p == null || p.playerID != ownerId)
                {
                    continue;
                }
                return (p.thrownDiscs != null && p.thrownDiscs.Count > 0) || p.thrownGoldenDisc != null;
            }
            return false;
        }
    }
}
