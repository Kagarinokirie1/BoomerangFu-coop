using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    /// <summary>
    /// 场上道具（技能书）位置同步。
    ///
    /// 技能书的落点是本机随机算的（LevelManager.FindSuitablePowerupSpawnPoint
    /// 里一连串 Random.Range），两台机器各算各的，位置必然不同 ——
    /// 实测现象：同一本技能书，主机这边在左边、客机那边在右边。
    ///
    /// 做法：主机按 GameManager.spawnedPowerups 的顺序播报位置，客机照着摆。
    /// 两边生成逻辑相同、顺序一致，所以按索引对齐是可靠的。
    /// </summary>
    internal static class PowerupSync
    {
        /// <summary>本机补一本道具占位（位置稍后由主机播报覆盖）。</summary>
        private static bool SpawnLocalPowerup(GameManager gm)
        {
            try
            {
                var lm = Singleton<LevelManager>.Instance;
                if (lm == null || lm.powerupPrefab == null)
                {
                    return false;
                }
                var go = UnityEngine.Object.Instantiate(lm.powerupPrefab, Vector3.zero, Quaternion.identity);
                if (go == null)
                {
                    return false;
                }
                var pw = go.GetComponent<Powerup>();
                if (pw != null && pw.interpolatedTransform != null)
                {
                    pw.interpolatedTransform.ForgetPreviousTransforms();
                }
                gm.spawnedPowerups.Add(go);
                Plugin.Log.LogInfo($"[道具同步] 客机补齐一本道具，现在 {gm.spawnedPowerups.Count} 本");
                return true;
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[道具同步] 补齐道具失败：" + ex.Message);
                return false;
            }
        }

        private static float _timer;
        private static int _lastSeq = -1;
        private static float[] _data;
        private static byte[] _states;
        private static int[] _types;

        public static void Tick(OnlineSession session, float dt)
        {
            if (session == null || !session.Connected || !session.WorldReady)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.spawnedPowerups == null)
            {
                return;
            }

            if (session.Role == NetRole.Host)
            {
                _timer -= dt;
                if (_timer > 0f)
                {
                    return;
                }
                _timer = 0.1f;   // 10Hz 足够，道具不会高速移动

                int n = Mathf.Min(gm.spawnedPowerups.Count, 40);
                if (_data == null || _data.Length < n * 2)
                {
                    _data = new float[Mathf.Max(n * 2, 80)];
                    _states = new byte[Mathf.Max(n, 40)];
                    _types = new int[Mathf.Max(n, 40)];
                }
                for (int i = 0; i < n; i++)
                {
                    var go = gm.spawnedPowerups[i];
                    if (go == null)
                    {
                        _data[i * 2] = _data[i * 2 + 1] = 0f;
                        _states[i] = 0;
                        continue;
                    }
                    var p = go.transform.position;
                    _data[i * 2] = p.x;
                    _data[i * 2 + 1] = p.y;
                    var pw = go.GetComponent<Powerup>();
                    _states[i] = pw != null ? (byte)pw.powerupState : (byte)0;
                    _types[i] = pw != null ? (int)pw.power : 0;
                }
                session.SendPowerupPos(_data, _states, _types, n);
                return;
            }

            // 客机：按主机播报对齐
            if (!session.HasPowerupFrame || session.PowerupSeq == _lastSeq)
            {
                return;
            }
            _lastSeq = session.PowerupSeq;

            // 主机场上已经一本都不剩了 —— 这里以前直接 return，
            // 于是客机本地那本"已经被主机捡走/毁掉"的书永远留在场上（看得见、捡不起来）。
            if (session.PowerupCount <= 0)
            {
                if (gm.spawnedPowerups.Count > 0)
                {
                    int removed = gm.spawnedPowerups.Count;
                    for (int i = 0; i < gm.spawnedPowerups.Count; i++)
                    {
                        var gone = gm.spawnedPowerups[i];
                        if (gone != null)
                        {
                            UnityEngine.Object.Destroy(gone);
                        }
                    }
                    gm.spawnedPowerups.Clear();
                    Plugin.Log.LogInfo($"[道具同步] 主机场上已经没有道具，客机清掉 {removed} 本本地副本");
                }
                return;
            }

            // 先把数量补齐：主机有几本，客机就得有几本。
            //
            // 客机自己刷道具那条路已经被 ClientNoPowerupSpawnPatch 关了，
            // 但同一局里进出过几次、或者这本是拦掉之前刷的，列表长度仍可能对不上。
            // 按索引对齐的前提就是长度一致，少了就补一本（位置随后会被覆盖成主机的）。
            int hostCount = Mathf.Min(session.PowerupCount, 40);

            // ── 按位置匹配，而不是按索引 ──
            //
            // 客机现在不本地判定拾取（判权在主机），所以本地那本书永远不会被"捡掉"。
            // 如果只按数量对齐，就会出现：主机捡走一本、同时又刷出一本新的，
            // 数量正好抵消 → 客机把已经消失的那本一直留在场上（看得见、捡不起来）。
            // 主机播报里带着每本的位置，用坐标配对就能认出"哪一本没了"。
            var local = gm.spawnedPowerups;
            int localCount = local.Count;
            var matchOfLocal = new int[localCount];
            var hostUsed = new bool[hostCount];
            for (int i = 0; i < localCount; i++)
            {
                matchOfLocal[i] = -1;
                var go0 = local[i];
                if (go0 == null)
                {
                    continue;
                }
                Vector3 lp = go0.transform.position;
                int pwType = 0;
                var pwTmp = go0.GetComponent<Powerup>();
                if (pwTmp != null)
                {
                    pwType = (int)pwTmp.power;
                }
                float best = 2.0f;
                int bestIdx = -1;
                for (int h = 0; h < hostCount; h++)
                {
                    if (hostUsed[h])
                    {
                        continue;
                    }
                    float d = Vector2.Distance(
                        new Vector2(lp.x, lp.y),
                        new Vector2(session.PowerupPositions[h * 2], session.PowerupPositions[h * 2 + 1]));
                    if (d < best)
                    {
                        best = d;
                        bestIdx = h;
                    }
                }
                if (bestIdx >= 0)
                {
                    hostUsed[bestIdx] = true;
                    matchOfLocal[i] = bestIdx;
                }
            }

            // 没配对上的本地书 = 主机那边已经没了（被捡 / 掉水里），销毁。
            var keepLocal = new System.Collections.Generic.List<GameObject>();
            var keepMatch = new System.Collections.Generic.List<int>();
            for (int i = 0; i < localCount; i++)
            {
                if (matchOfLocal[i] >= 0)
                {
                    keepLocal.Add(local[i]);
                    keepMatch.Add(matchOfLocal[i]);
                }
                else
                {
                    var extra = local[i];
                    if (extra != null)
                    {
                        Vector3 ep = extra.transform.position;
                        UnityEngine.Object.Destroy(extra);
                        Plugin.Log.LogInfo(
                            $"[道具同步] 主机那边没有对应道具，客机销毁副本 ({ep.x:F1},{ep.y:F1})");
                    }
                }
            }
            local.Clear();
            local.AddRange(keepLocal);

            int apply = Mathf.Min(hostCount, local.Count);
            for (int i = 0; i < apply; i++)
            {
                int hIdx = keepMatch[i];
                var go = local[i];
                if (go == null)
                {
                    continue;
                }
                var pos = new Vector3(session.PowerupPositions[hIdx * 2],
                                      session.PowerupPositions[hIdx * 2 + 1],
                                      go.transform.position.z);

                // 状态也同步：Locked / Unlocked / Collected 是各自本地算的，
                // 不同步就会出现"一边锁着拿不了、一边已经解锁"。
                var pw2 = go.GetComponent<Powerup>();
                if (pw2 != null && hIdx < session.PowerupStates.Length)
                {
                    var want = (Powerup.PowerupState)session.PowerupStates[hIdx];
                    if (pw2.powerupState != want)
                    {
                        pw2.powerupState = want;
                    }

                    // 类型也要跟主机一致。
                    // 原本 power 在"被捡起时"才各自随机决定（Powerup.GetCollected），
                    // 那两台机器会随机出不同的道具 —— 一边显示金色飞镖、一边是别的东西。
                    if (hIdx < session.PowerupTypes.Length)
                    {
                        var wantType = (PowerupType)session.PowerupTypes[hIdx];
                        if (wantType != PowerupType.None && pw2.power != wantType)
                        {
                            pw2.power = wantType;
                        }
                    }
                }

                if (Vector3.Distance(go.transform.position, pos) < 0.05f)
                {
                    continue;
                }
                go.transform.position = pos;
                // InterpolatedTransform 记住的旧位置会把它拽回去
                var it = go.GetComponent<InterpolatedTransform>();
                if (it != null)
                {
                    it.ForgetPreviousTransforms();
                }
                Physics2D.SyncTransforms();
            }

            // 主机有、客机没有的条目 → 补一本（位置/状态/类型立刻按主机的填）。
            for (int h = 0; h < hostCount; h++)
            {
                if (hostUsed[h])
                {
                    continue;
                }
                if (!SpawnLocalPowerup(gm))
                {
                    break;
                }
                var goNew = local.Count > 0 ? local[local.Count - 1] : null;
                if (goNew == null)
                {
                    continue;
                }
                goNew.transform.position = new Vector3(
                    session.PowerupPositions[h * 2],
                    session.PowerupPositions[h * 2 + 1],
                    goNew.transform.position.z);
                var pwN = goNew.GetComponent<Powerup>();
                if (pwN != null)
                {
                    if (h < session.PowerupStates.Length)
                    {
                        pwN.powerupState = (Powerup.PowerupState)session.PowerupStates[h];
                    }
                    if (h < session.PowerupTypes.Length)
                    {
                        var wantTypeN = (PowerupType)session.PowerupTypes[h];
                        if (wantTypeN != PowerupType.None)
                        {
                            pwN.power = wantTypeN;
                        }
                    }
                }
                var itN = goNew.GetComponent<InterpolatedTransform>();
                if (itN != null)
                {
                    itN.ForgetPreviousTransforms();
                }
                Physics2D.SyncTransforms();
            }
        }
    }
}
