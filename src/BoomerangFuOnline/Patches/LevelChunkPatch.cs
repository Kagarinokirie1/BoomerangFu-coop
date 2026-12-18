using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 关卡里的随机块（LevelRandomChunk）原本用 Unity 的随机序列挑 prefab 和旋转，
    /// 两端的随机序列只要有一点偏移，布局就不一样（框的朝向会反）。
    /// 这里改成"按块的世界坐标做哈希"，同一位置的块在两边必然选到同一个、同角度。
    /// </summary>
    [HarmonyPatch(typeof(LevelRandomChunk), "Start")]
    internal static class LevelChunkPatch
    {
        private static bool Prefix(LevelRandomChunk __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;
            }
            var chunks = Singleton<LevelManager>.Instance != null
                ? Singleton<LevelManager>.Instance.levelChunks
                : null;
            if (chunks == null || chunks.Length == 0)
            {
                return true;
            }

            if (__instance.placeholder != null)
            {
                __instance.placeholder.SetActive(false);
            }

            var pos = __instance.transform.position;
            int hash = StableHash(pos);
            int index = Mathf.Abs(hash % chunks.Length);
            if (_logged < 8)
            {
                _logged++;
                Plugin.Log.LogInfo($"[块诊断] {plugin.Session.Role} pos=({pos.x:F1},{pos.y:F1}) hash={hash} -> chunk[{index}] rot={__instance.chunkRotation}");
            }
            Object.Instantiate(chunks[index], pos, __instance.transform.rotation, __instance.transform);

            // 布局指纹：每个块把 (位置哈希, 选中块号) 混进一个数。
            // 两端指纹相同就说明整张图的块布局逐个对上了，比肉眼看可信。
            unchecked
            {
                _fingerprint = _fingerprint * 31 + hash;
                _fingerprint = _fingerprint * 31 + index;
            }
            _chunkCount++;

            float z;
            switch (__instance.chunkRotation)
            {
                case LevelRandomChunk.ChunkRotation.BottomLeft: z = 0f; break;
                case LevelRandomChunk.ChunkRotation.TopLeft: z = -90f; break;
                case LevelRandomChunk.ChunkRotation.TopRight: z = -180f; break;
                case LevelRandomChunk.ChunkRotation.BottomRight: z = -270f; break;
                default:
                    z = -90f * (Mathf.Abs(hash / 7) % 4);
                    break;
            }
            __instance.transform.Rotate(new Vector3(0f, 0f, z));
            return false;
        }

        private static int _logged;
        private static int _fingerprint = 1;
        private static int _chunkCount;

        /// <summary>本关所有随机块的布局指纹。两端应完全一致。</summary>
        public static string Fingerprint => $"{_fingerprint:X8}/{_chunkCount}块";

        public static void ResetLog()
        {
            _logged = 0;
            _fingerprint = 1;
            _chunkCount = 0;
        }

        private static int StableHash(Vector3 p)
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + Mathf.RoundToInt(p.x * 10f);
                h = h * 31 + Mathf.RoundToInt(p.y * 10f);
                h = h * 31 + Mathf.RoundToInt(p.z * 10f);
                h ^= h >> 13;
                return h;
            }
        }
    }
}
