using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    internal static class LevelLayoutDump
    {
        /// <summary>2.25.118：诊断完改成默认静音。要看布局对账时放 BepInEx\config\bfo_layout_dump.flag。</summary>
        private static bool _on;
        private static bool _flagChecked;

        private static int _doneLevel = int.MinValue;
        private static float _dueAt;
        private static int _lines;
        private static bool _armed;

        private const int MaxLines = 1200;
        private const float SettleSeconds = 1.5f;

        public static void Tick()
        {
            if (!_flagChecked)
            {
                _flagChecked = true;
                try
                {
                    _on = System.IO.File.Exists(System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "bfo_layout_dump.flag"));
                }
                catch
                {
                    _on = false;
                }
            }
            if (!_on)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            var lm = Singleton<LevelManager>.Instance;
            if (gm == null || lm == null || lm.level == null)
            {
                return;
            }
            if (gm.gameState != GameManager.GameState.Playing)
            {
                _armed = false;
                return;
            }
            int id = lm.level.GetInstanceID();
            if (id == _doneLevel)
            {
                return;
            }
            if (!_armed)
            {
                _armed = true;
                _dueAt = Time.realtimeSinceStartup + SettleSeconds;
                return;
            }
            if (Time.realtimeSinceStartup < _dueAt)
            {
                return;
            }
            _doneLevel = id;
            _armed = false;
            _lines = 0;
            Plugin.Log.LogInfo("[布局] 关卡=" + lm.level.name + " iid=" + id + " 开始转储（上限 " + MaxLines + " 行）");
            Dump(lm.level.transform, "", 0);
            Plugin.Log.LogInfo("[布局] 转储结束，共 " + _lines + " 行");
        }

        /// <summary>2.25.115：把组件名一起打出来 —— 找到「哪个物件不一样」的同时就知道它挂的是什么机关。</summary>
        private static string Comps(Transform t)
        {
            var all = t.GetComponents<Component>();
            var sb = new System.Text.StringBuilder(64);
            for (int i = 0; i < all.Length && i < 6; i++)
            {
                var c = all[i];
                if (c == null || c is Transform)
                {
                    continue;
                }
                if (sb.Length > 0)
                {
                    sb.Append(",");
                }
                sb.Append(c.GetType().Name);
                if (c is MonoBehaviour)
                {
                    var mb = (MonoBehaviour)c;
                    if (!mb.enabled)
                    {
                        sb.Append("(关)");
                    }
                }
            }
            return sb.Length == 0 ? "-" : sb.ToString();
        }

        private static void Dump(Transform t, string parentPath, int depth)
        {
            if (t == null || _lines >= MaxLines)
            {
                return;
            }
            string p = parentPath.Length == 0 ? t.name : parentPath + "/" + t.name;
            var col = t.GetComponent<Collider2D>();
            _lines++;
            Plugin.Log.LogInfo(string.Format(
                "[布局] {0}|{1:F2}|{2:F2}|{3:F3}|{4:F2}|{5}|{6}|{7}",
                p, t.position.x, t.position.y, t.position.z, t.eulerAngles.z,
                t.gameObject.activeInHierarchy ? 1 : 0, col != null ? "C" : "-", Comps(t)));
            if (depth >= 8)
            {
                return;
            }
            for (int i = 0; i < t.childCount; i++)
            {
                Dump(t.GetChild(i), p, depth + 1);
            }
        }
    }
}
