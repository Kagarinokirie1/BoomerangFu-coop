using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        /// <summary>某人死了。playerId 用"发送方视角"的槽位，收到方自行映射。</summary>
        public void SendPlayerDied(byte playerId, int deathType, byte killer, byte kind)
        {
            if (Role == NetRole.None || !Connected || _remote == null)
            {
                return;
            }
            QueueReliable(NetProtocol.Build(PacketType.PlayerDied, w =>
            {
                w.Write(_rosterVersion);
                w.Write(playerId);
                w.Write((byte)deathType);
                w.Write(killer);
                w.Write(kind);
            }));
            PacketsSent++;
        }

        /// <summary>客户端把自己的真实位置报告给主机（位置由本人说了算，手感才好）。</summary>
        public void SendClientPos(Vector2 pos, int local = 0)
        {
            if (Role != NetRole.Client || !Connected || _remote == null)
            {
                return;
            }
            // 2.25.23（v12）：**包首带来源槽**。
            // 以前没有槽号，主机只能靠"来源端点等于 _remote"认人 —— 第二个、第三个客机
            // 的位置包全被当成不认识而丢弃（(1990) 那条判断）。

            SendAll(NetProtocol.Build(PacketType.ClientPos, w =>
            {
                WriteSeat(w, local);
                w.Write(pos.x);
                w.Write(pos.y);
            }));
            PacketsSent++;
        }

        /// <summary>胜者与每个玩家的三项标签作为同一条可靠通知送达。</summary>
        public void SendMatchEnd(int winnerSlot, byte hideWinners, byte[] awards)
        {
            if (Role != NetRole.Host || !Connected)
            {
                return;
            }
            if (awards == null || awards.Length != AwardBytes) throw new ArgumentException(nameof(awards));
            var packet = NetProtocol.Build(PacketType.MatchEnd, w =>
            {
                w.Write((byte)winnerSlot);
                w.Write(hideWinners);
                w.Write(awards);
            });
            QueueReliable(packet);
            Plugin.Log.LogInfo($"[整场结束] 通知客机赢家槽={winnerSlot}");
        }

        public void SendMatchConfig(byte[] ids, int[] types)
        {
            if (Role != NetRole.Host || ids == null || types == null || ids.Length != types.Length ||
                ids.Length > SlotMap.MaxSlots || Array.Exists(ids, id => id >= SlotMap.MaxSlots))
            {
                return;
            }
            int n = ids.Length;
            Array.Clear(_matchHats, 0, _matchHats.Length);
            // 即使房主只带人机开局，后来加入的客机也要具备本场角色。
            RequiredCharacters = 0;
            for (int i = 0; i < n; i++)
            {
                RequiredCharacters |= types[i];
                _matchHats[ids[i]] = LobbyHat(ids[i], types[i]);
            }
            if (!Connected || _remote == null) return;
            var packet = NetProtocol.Build(PacketType.MatchConfig, w =>
            {
                w.Write((byte)n);
                for (int i = 0; i < n; i++)
                {
                    w.Write(ids[i]);
                    w.Write(types[i]);
                    w.Write(_matchHats[ids[i]]);
                }
            });
            QueueReliable(packet);
        }

        /// <summary>主机下发出生点基准。</summary>
        /// <summary>客机 → 主机：我扔了一颗镖，请在你那边生成一颗真的。</summary>
        private readonly int[] _throwEventSeq = new int[SlotMap.MaxSlots];

        /// <summary>对局设置的发送计数。客机按它判断"这是新的一局设置"，而不是只认第一次。</summary>
        private int _matchSettingsSeq;

        /// <summary>关卡序列的发送计数（连发三次用同一个序号）。</summary>
        private int _levelListSeq;

        public void SendDiscThrow(Vector2 from, Vector2 dir, float aimPower, int local = 0)
        {
            if (Role != NetRole.Client || !Connected || _remote == null)
            {
                return;
            }
            var eventId = ++_throwEventSeq[local];
            var packet = NetProtocol.Build(PacketType.DiscThrow, w =>
            {
                WriteSeat(w, local);
                w.Write(from.x);
                w.Write(from.y);
                w.Write(dir.x);
                w.Write(dir.y);
                w.Write(aimPower);
                w.Write(eventId);
            });
            // 输入历史不包含实物投掷。首包丢失时，约两帧后用原有序号补发，后续仍按原节奏退避。
            QueueReliable(packet, fastRetry: true);
        }

        /// <summary>主机 → 客机：某个玩家复活在哪个点。</summary>
        public void SendRespawnPos(int playerId, Vector2 pos, bool rescued = false)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            var packet = NetProtocol.Build(PacketType.RespawnPos, w =>
            {
                w.Write((byte)playerId);
                w.Write(pos.x);
                w.Write(pos.y);
                w.Write(rescued);
            });
            QueueReliable(packet);
        }

        /// <summary>主机 → 客机：技能书的位置列表。</summary>
        public void SendPowerupPos(float[] data, byte[] states, int[] types, int count)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            if (count > 40)
            {
                count = 40;
            }
            var packet = NetProtocol.Build(PacketType.PowerupPos, w =>
            {
                WritePresentationHeader(w, ++_powerTick, count);
                for (int i = 0; i < count; i++)
                {
                    w.Write(data[i * 2]);
                    w.Write(data[i * 2 + 1]);
                    w.Write(states != null && i < states.Length ? states[i] : (byte)0);
                    w.Write(types != null && i < types.Length ? types[i] : 0);
                }
            });
            SendAll(packet);
        }

        /// <summary>主机 → 客机：我这颗镖炸了。</summary>
        /// <summary>主机：这一格火已经铺好了，客机照位置也铺一格（2.9.17）。</summary>
        public void SendCellFire(float x, float y, float duration)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            var packet = NetProtocol.Build(PacketType.CellFire, w =>
            {
                w.Write(_room);
                w.Write(PendingLevelPathStamp);
                w.Write(x);
                w.Write(y);
                w.Write(duration);
            });
            SendAll(packet);
        }

        /// <summary>客机：这颗镖我收回来了，主机那边就近的那颗也回收掉（2.9.14）。</summary>
        public void SendDiscRecycled(float x, float y, int local = 0)
        {
            if (Role != NetRole.Client || !Connected || _remote == null)
            {
                return;
            }
            // 2.25.23（v12）：带上来源槽，主机才知道该去哪个代理的镖里找。

            int evtId = ++_recycleEventSeq;
            var packet = NetProtocol.Build(PacketType.DiscRecycled, w =>
            {
                WriteSeat(w, local);
                w.Write(x);
                w.Write(y);
                w.Write(evtId);   // 2.25.85：重发要去重，否则主机把第二颗镖也回收了
            });
            QueueReliable(packet);
        }

        public void SendDiscBoom(float x, float y, int kind, bool isMini = false)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            var packet = NetProtocol.Build(PacketType.DiscBoom, w =>
            {
                w.Write(_room);
                w.Write(PendingLevelPathStamp);
                w.Write(x);
                w.Write(y);
                w.Write((byte)kind);
                // 2.9.27：迷你爆炸标记（协议 v7）
                w.Write((byte)(isMini ? 1 : 0));
            });
            for (int i = 0; i < 3; i++)
            {
                SendAll(packet);
            }
        }

        /// <summary>2.25.116：翻了一个开关（主机广播 / 客机上报都用它）。</summary>
        public void SendSwitchFlip(string path)
        {
            if (Role != NetRole.Host || !Connected || string.IsNullOrEmpty(path)) return;
            QueueReliable(NetProtocol.Build(PacketType.SwitchFlip, w => w.Write(path)));
        }

        private readonly Queue<string> _switchFlips = new Queue<string>();

        /// <summary>取一条「别人翻了开关」的通知（主线程里消费）。</summary>
        public bool TryDequeueSwitchFlip(out string path)
        {
            if (_switchFlips.Count == 0)
            {
                path = null;
                return false;
            }
            path = _switchFlips.Dequeue();
            return true;
        }

        /// <summary>主机 → 客机：一颗镖出生 / 消失了（v8）。</summary>
        public void SendDiscLife(byte evt, ushort netId, byte ownerId, float x, float y, bool isMini)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            var packet = NetProtocol.Build(PacketType.DiscLife, w =>
            {
                w.Write(evt);
                w.Write(netId);
                w.Write(ownerId);
                w.Write(x);
                w.Write(y);
                w.Write((byte)(isMini ? 1 : 0));
            });
            // 2.25.85：生死事件丢了就是「镖凭空消失 / 多一颗」。
            // 以前同一帧连发 2 份，突发丢包一锅端；现在跨时间发 4 份。
            // 幂等：Recycle 重复收到时影子已经没了（且 2.25.79 的墓碑兜住），Spawn 本来就只靠 DiscState 建。
            QueueReliable(packet);
        }

        /// <summary>
        /// 主机 → 客机：**某一个槽**手上各有几颗镖（2.25.22 起按槽下发，v11）。
        /// 客机只应用 hostSlot == 自己的那份，别人的状态与它无关。
        /// </summary>
        public void SendHandsState(int hostSlot, byte has, byte pending, byte ackThrow)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            if (hostSlot < 0 || hostSlot >= SlotMap.MaxSlots)
            {
                return;
            }
            var last = _handsLastSent[hostSlot];
            if (last.Has == has && last.Pending == pending && last.Ack == ackThrow && last.Seq != 0)
            {
                return;   // 没变化不发，省得刷包
            }
            _handsLastSent[hostSlot] = new HandsSlotState { Has = has, Pending = pending, Ack = ackThrow, Seq = 1 };

            var packet = NetProtocol.Build(PacketType.HandsState, w =>
            {
                w.Write((byte)hostSlot);
                w.Write(has);
                w.Write(pending);
                w.Write(ackThrow);
            });
            QueueReliable(packet);
        }

        /// <summary>主机 → 客机：我开始缩圈了，中心点在这里。</summary>
        public void SendShrink(float x, float y)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            var packet = NetProtocol.Build(PacketType.Shrink, w =>
            {
                w.Write(x);
                w.Write(y);
            });
            QueueReliable(packet);
        }

        /// <summary>主机 → 客机：回合结束了，你也进结算界面。</summary>
        public void SendRoundEnd(int goldenWinner = -1, bool matchWon = false, byte winningTeams = 0, byte hideWinners = 0,
            ScoreEntry[] before = null)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            var packet = NetProtocol.Build(PacketType.RoundEnd, w =>
            {
                w.Write((sbyte)goldenWinner);
                w.Write(matchWon);
                w.Write(winningTeams);
                w.Write(hideWinners);
                int count = Math.Min(before?.Length ?? 0, SlotMap.MaxSlots);
                w.Write((byte)count);
                for (int i = 0; i < count; i++)
                {
                    var row = before[i];
                    w.Write(row.Id);
                    w.Write(row.Points);
                    w.Write(row.Suicides);
                    w.Write(row.TeamKills);
                    w.Write(row.Total);
                }
            });
            QueueReliable(packet);
        }

        /// <summary>主机 → 客机：我退出比赛了，你也回菜单。</summary>
        public void SendMatchQuit()
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            var packet = NetProtocol.Build(PacketType.MatchQuit, null);
            QueueReliable(packet);
        }

        /// <summary>
        /// 主机 → 客机：这个可破坏障碍物碎了（2.21.0；2.25.119 起带层级路径 + 跨时间重发）。
        /// </summary>
        public void SendObstacleBreak(Vector2 pos, Vector2 force, string path)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            if (string.IsNullOrEmpty(path) || !_broken.Add(path)) return;
            var packet = NetProtocol.Build(PacketType.ObstacleBreak, w =>
            {
                w.Write(pos.x);
                w.Write(pos.y);
                w.Write(force.x);
                w.Write(force.y);
                w.Write(path ?? string.Empty);
            });
            QueueReliable(packet);
        }
    }
}
