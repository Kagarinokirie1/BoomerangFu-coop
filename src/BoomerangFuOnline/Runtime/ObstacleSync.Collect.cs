using BoomerangFuOnline.Net;
using System.Collections.Generic;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class ObstacleSync
    {
        /// <summary>
        /// 把一个障碍物对象的"Inspector 信息"打到日志里：
        /// 层级路径、身上所有组件的类型/开关、父级链。
        /// 目的是找出到底是哪个组件每帧在改它的位置。
        /// </summary>
        private static void DumpObject(Entry e)
        {
            if (e == null || e.Comp == null)
            {
                return;
            }
            var go = e.Comp.gameObject;
            var sb = new System.Text.StringBuilder();
            sb.Append("    ").Append(e.Key).Append(" | 组件:");

            var comps = go.GetComponents<Component>();
            for (int i = 0; i < comps.Length; i++)
            {
                var c = comps[i];
                if (c == null)
                {
                    sb.Append(" <缺失>");
                    continue;
                }
                var beh = c as Behaviour;
                sb.Append(" ").Append(c.GetType().Name);
                if (beh != null)
                {
                    sb.Append(beh.enabled ? "(开)" : "(关)");
                }
            }

            sb.Append(" | 父级:");
            var p = go.transform.parent;
            int guard = 0;
            while (p != null && guard++ < 5)
            {
                var pc = p.GetComponents<Component>();
                sb.Append(" [").Append(p.name).Append(":");
                for (int i = 0; i < pc.Length; i++)
                {
                    if (pc[i] != null && !(pc[i] is Transform))
                    {
                        sb.Append(pc[i].GetType().Name).Append(",");
                    }
                }
                sb.Append("]");
                p = p.parent;
            }

            Plugin.Log.LogInfo(sb.ToString());
        }
        private static uint[] _keys;
        private static float[] _data;


        /// <summary>
        /// 沿父级往上找真正的旋转挂点（Spinner / Whisks 这类整体旋转层）。
        /// 找不到就返回原对象。
        /// </summary>
        private static Transform FindSpinRoot(Transform t)
        {
            var cur = t;
            var probe = t.parent;
            int guard = 0;
            while (probe != null && guard++ < 6)
            {
                var n = probe.name;
                if (n.Contains("Spinner") || n.Contains("Whisks") || n.Contains("Rotator"))
                {
                    return probe;
                }
                probe = probe.parent;
            }
            return cur;
        }

        private static System.Collections.Generic.HashSet<string> findKey;

        /// <summary>当前是否客机（收集时据此决定要不要禁用驱动）</summary>
        private static bool m_isClient;

        private static Entry[] Collect()
        {
            var all = UnityEngine.Object.FindObjectsOfType<MonoBehaviour>();
            var list = new List<Entry>();
            findKey = new System.Collections.Generic.HashSet<string>();
            for (int i = 0; i < all.Length; i++)
            {
                var mb = all[i];
                if (mb == null || mb.gameObject == null)
                {
                    continue;
                }
                // 平面姿态包只有 Z 角。绕 X/Y 自转的装饰网格必须保留原版完整姿态，
                // 否则欧拉角换表示时，只套用对端的 Z 分量会把轴盖翻到背面。
                // 碰撞和移动仍由上层 MovingObstacle 同步。
                if (mb is AutoRotate spinMesh && (spinMesh.rotateX || spinMesh.rotateY) && !spinMesh.rotateZ &&
                    spinMesh.GetComponent<MeshRenderer>() != null &&
                    spinMesh.GetComponent<Rigidbody2D>() == null &&
                    spinMesh.GetComponent<Collider2D>() == null &&
                    spinMesh.GetComponentInParent<Collider2D>() != null)
                    continue;

                var tn = mb.GetType().Name;
                // 从"全场景脚本清单"里实测出来的真实类名：
                //   WobblyObstacle×12  ← 会转/晃的十字平台（之前一直没抓到）
                //   MovingFloor×1      ← 会移动的地板
                //   MovingObstacle*  / RotatingObstacle* / AutoRotate / PolygonRotation / Spinner ← 之前就有的
                if (tn.Contains("MovingObstacle") || tn.Contains("RotatingObstacle") ||
                    tn == "AutoRotate" || tn == "PolygonRotation" || tn.Contains("Spinner") ||
                    tn.Contains("WobblyObstacle") || tn.Contains("MovingFloor") ||
                    tn.Contains("DestructableObstacle"))
                {
                    // 关键：同步的是【父级】而不是这块木板本身。
                    //
                    // WobblyObstacle 是一堆木板挂在一个会整体旋转的父级下。
                    // 只摆木板自己的局部坐标不够 —— 父级本身如果也在动，
                    // 整体还是会偏。所以这里取父级当作同步单位，并且按父级去重
                    // （12 块木板共享同一个父级时只留一条）。
                    // 带 IgnoreParentRotation 的对象跳过：它的用途就是"无视父级旋转、保持自己朝向"
                    if (mb.GetComponent<IgnoreParentRotation>() != null)
                    {
                        continue;
                    }

                    // 关键：找到真正的"旋转源"。
                    //
                    // 实测结构是  Movers/Spinner/{Crates,Tiki,...}：
                    // 箱子、火炬都只是挂在 Spinner 下面跟着走，真正转的是 Spinner 这一层。
                    // 之前同步每个子物体的局部角度，等于和 Spinner 的旋转互相打架 ——
                    // 客机那边看起来就是"一直在翻转"。
                    // 所以这里沿父级往上找到旋转挂点，只同步那一个。
                    // 回到 1.6.5 的做法：每块木板独立同步自己的局部量（那一版相位是完全正确的）
                    var spin = mb.transform;
                    var key = WorldKey.Path(spin);
                    if (findKey == null)
                    {
                        findKey = new System.Collections.Generic.HashSet<string>();
                    }
                    if (!findKey.Add(key))
                    {
                        continue;   // 同一个旋转源只留一条
                    }
                    // 客机侧：把旋转挂点【自己身上的驱动脚本】也禁掉。
                    // 之前只禁用了子物体（箱子/火炬）的 WobblyObstacle，
                    // 而真正在转 Spinner 的脚本还活着 —— 它每帧写角度，
                    // 和我同步进去的角度互相打架，红圈那个转轴就一直翻。
                    // 注意：这里【不再】禁用 Spinner 自己的驱动。
                    //
                    // 之前禁掉它，就等于让客机停止自转、完全靠我每帧硬写角度 ——
                    // 结果就是"某一帧突然跳到另一个朝向"（你看到的那两张图之间的突变）。
                    // 正确做法是让它按自己的节奏转，我只做相位微调。

                    // 暂停对 Spinner 的角度同步。
                    //
                    // 试了六种写法（世界角/局部角/硬设/插值/微调/禁用驱动）全都会让它翻转，
                    // 说明它这一层的角度不是"能不能对齐"的问题，而是我的写法和它自己的驱动
                    // 在相位上互相拉扯。先停掉同步，让它两台机器各自转 ——
                    // 相位可能不完全一致，但至少不会翻。诊断同时开着，找真正的原因。
                    list.Add(new Entry
                    {
                        Key = key,
                        Id = WorldCodec.Key(key),
                        Extra = Motion.For(spin, key),
                        Comp = mb,
                        SyncT = spin,
                        SyncPos = true,
                        SyncRot = true,
                    });
                }
            }
            return list.ToArray();
        }

        /// <summary>层级路径：同一份关卡预制体，两边路径一致，可当稳定 ID。</summary>
        private static void CollectState(Entry e, float[] data, uint[] keys, int index)
        {
            keys[index] = e.Id;
            int b = index * 3;
            if (e.Comp == null)
            {
                data[b] = data[b + 1] = data[b + 2] = 0f;
                return;
            }
            // 发【父级】的局部位置 + Z 角度
            var t = e.SyncT != null ? e.SyncT : (e.Comp != null ? e.Comp.transform : null);
            if (t == null)
            {
                data[b] = data[b + 1] = data[b + 2] = 0f;
                return;
            }
            // 发送局部量，和接收端设置的 localEulerAngles 保持一致
            var p = t.localPosition;
            data[b] = p.x;
            data[b + 1] = p.y;
            data[b + 2] = t.localEulerAngles.z;
        }

        private static int LevelId()
        {
            var lm = Singleton<LevelManager>.Instance;
            if (lm == null || lm.level == null)
            {
                return -1;
            }
            return lm.level.GetInstanceID();
        }
    }
}
