using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using UnityEngine;

namespace BoomerangFuOnline.UI
{
    public sealed partial class OnlinePanel
    {
        private float _mapWarningUntil, _nextMapCheck;
        private MapPacks _common;

        internal void WarnMaps()
        {
            _mapWarningUntil = Time.realtimeSinceStartup + 6f;
            Plugin.Log.LogWarning("[共同地图] " + SharedMaps.Empty);
        }

        private void DrawMapWarning()
        {
            if (Time.realtimeSinceStartup >= _mapWarningUntil || Session?.Role != NetRole.Host) return;
            float width = Mathf.Min(490f, Screen.width);
            int depth = GUI.depth;
            try
            {
                GUI.depth = -100;
                GUI.Box(new Rect((Screen.width - width) / 2f, 12f, width, 36f), SharedMaps.Empty);
            }
            finally { GUI.depth = depth; }
        }

        private void DrawSharedMaps()
        {
            if (Time.realtimeSinceStartup >= _nextMapCheck)
            {
                _nextMapCheck = Time.realtimeSinceStartup + 1f;
                _common = Session.CommonMaps();
            }
            string packs = _common == MapPacks.All ? "基础地图、甜点、街头美食" :
                _common == MapPacks.Desserts ? "基础地图、甜点" :
                _common == MapPacks.Street ? "基础地图、街头美食" : "仅基础地图";
            GUILayout.Label("共同可用地图：" + packs);
        }
    }
}
