using System.Collections.Generic;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static class SpawnOrder
    {
        /// <summary>按坐标排好的出生点（跳过 null）。两端对同一张地图返回同一个顺序。</summary>
        public static Transform[] Canonical(IList<Transform> pts)
        {
            if (pts == null)
            {
                return new Transform[0];
            }
            var list = new List<Transform>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                if (pts[i] != null)
                {
                    list.Add(pts[i]);
                }
            }
            list.Sort((a, b) =>
            {
                int ax = Mathf.RoundToInt(a.position.x * 100f);
                int bx = Mathf.RoundToInt(b.position.x * 100f);
                if (ax != bx)
                {
                    return ax.CompareTo(bx);
                }
                int ay = Mathf.RoundToInt(a.position.y * 100f);
                int by = Mathf.RoundToInt(b.position.y * 100f);
                return ay.CompareTo(by);
            });
            return list.ToArray();
        }

        /// <summary>取规范顺序里的第 idx 个（自动取模，越界不崩）。</summary>
        public static Transform At(IList<Transform> pts, int idx)
        {
            var c = Canonical(pts);
            if (c.Length == 0)
            {
                return null;
            }
            int i = idx % c.Length;
            if (i < 0)
            {
                i = 0;
            }
            return c[i];
        }

        /// <summary>把规范顺序打成一行，方便两端日志直接对比。</summary>
        public static string Describe(IList<Transform> pts)
        {
            var c = Canonical(pts);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < c.Length; i++)
            {
                sb.Append(i).Append("=(")
                  .Append(c[i].position.x.ToString("F1")).Append(',')
                  .Append(c[i].position.y.ToString("F1")).Append(") ");
            }
            return sb.ToString();
        }
    }
}
