using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        internal bool HasShrink { get; private set; }

        private void ReceiveGameEvents(IPEndPoint from, PacketType type, System.IO.BinaryReader body)
        {
            switch (type)
            {
                case PacketType.LevelList:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    // ★ 2.25.45（协议 v14）：分块拼装。
                    int stamp = body.ReadInt32();
                    int total = body.ReadUInt16();
                    int offset = body.ReadByte();
                    int n = body.ReadByte();
                    if (total < 0 || total > 255)
                    {
                        return;
                    }
                    if (stamp != _listStamp)
                    {
                        _listStamp = stamp;
                        _listTotal = total;
                        _listBuf = new string[total];
                        _listGot = new bool[total];
                        Plugin.Log.LogInfo("[关卡同步] 开始接收关卡表：" + total + " 张");
                    }
                    for (int i = 0; i < n; i++)
                    {
                        string nm = body.ReadString();
                        int slotIdx = offset + i;
                        if (slotIdx >= 0 && slotIdx < _listTotal)
                        {
                            _listBuf[slotIdx] = nm;
                            _listGot[slotIdx] = true;
                        }
                    }
                    int gotCount = 0;
                    for (int i = 0; i < _listTotal; i++)
                    {
                        if (_listGot[i])
                        {
                            gotCount++;
                        }
                    }
                    if (gotCount >= _listTotal)
                    {
                        PendingLevelList = _listBuf;
                        PendingLevelListStamp = stamp;
                        Plugin.Log.LogInfo("[关卡同步] 关卡表已收齐：" + _listTotal + " 张，首张 " + _listBuf[0]);
                    }
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.MatchQuit:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    MatchQuitSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.CellFire:
            {
                if (!ReadWorldHeader(body) || !WorldReady) return;
                float fx = body.ReadSingle();
                float fy = body.ReadSingle();
                float fd = body.ReadSingle();
                Runtime.NetSyncBehaviour.OnCellFire(fx, fy, fd);
                break;
            }

            case PacketType.DecoyState:
                ReadDecoys(from, body);
                break;

            case PacketType.SwitchFlip:
            {
                string flipPath = body.ReadString();
                if (!string.IsNullOrEmpty(flipPath))
                {
                    _switchFlips.Enqueue(flipPath);
                }
                _lastRecvTime = Time.realtimeSinceStartup;
                break;
            }

            case PacketType.DiscRecycled:
            {
                if (!ReadSeat(from, body, out byte recycFromSlot)) return;
                float rx = body.ReadSingle();
                float ry = body.ReadSingle();
                DiscRecycledSlot = recycFromSlot;

                // ★ 2.25.85：重发 4 份 → 同一事件会到多次。不去重的话主机把**第二颗**镖也回收了
                // （「扔两颗、回来一颗」那种诡异现象就是这么来的）。事件号在包尾，老包没有就当 0 处理。
                int evtId = 0;
                if (body.BaseStream.Length - body.BaseStream.Position >= 4)
                {
                    evtId = body.ReadInt32();
                }
                if (evtId != 0)
                {
                    int lastEvt;
                    if (_lastRecycleEvent.TryGetValue(recycFromSlot, out lastEvt) && evtId <= lastEvt)
                    {
                        break;   // 同一事件的重复份，丢掉
                    }
                    _lastRecycleEvent[recycFromSlot] = evtId;
                }
                Runtime.NetSyncBehaviour.OnPeerDiscRecycled(recycFromSlot, rx, ry);
                break;
            }

            case PacketType.DiscBoom:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    if (!ReadWorldHeader(body) || !WorldReady) return;
                    BoomX = body.ReadSingle();
                    BoomY = body.ReadSingle();
                    BoomKind = body.ReadByte();
                    bool boomMini = body.ReadByte() != 0;
                    BoomIsMini = boomMini;
                    BoomSeq++;
                    // 2.9.22：进队列，不再覆盖。
                    // MultiDisc（分裂镖）+ Explosive 会在同一瞬间炸出好几颗，
                    // 以前后到的包直接覆盖前一组坐标 —— 客机只看到一团爆炸。
                    // 上限 16，防止异常刷包把队列撑爆。
                    if (BoomEvents.Count < 16)
                    {
                        BoomEvents.Add(new BoomEvent { X = BoomX, Y = BoomY, Kind = BoomKind, IsMini = boomMini });
                    }
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.DiscLife:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    byte evt = body.ReadByte();
                    ushort lifeId = body.ReadUInt16();
                    byte lifeOwner = body.ReadByte();
                    float lifeX = body.ReadSingle();
                    float lifeY = body.ReadSingle();
                    byte lifeFlags = body.ReadByte();
                    if (DiscLifeEvents.Count < 128)
                    {
                        DiscLifeEvents.Add(new DiscLifeEvent
                        {
                            Evt = evt,
                            NetId = lifeId,
                            OwnerId = lifeOwner,
                            X = lifeX,
                            Y = lifeY,
                            Flags = lifeFlags,
                        });
                    }
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.HandsState:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    // v11（2.25.22）：按槽，一包只描述一个人。
                    byte handsSlot = body.ReadByte();
                    byte handsHas = body.ReadByte();
                    byte handsPending = body.ReadByte();
                    byte handsAck = body.ReadByte();
                    if (handsSlot < SlotMap.MaxSlots)
                    {
                        HandsBySlot[handsSlot].Has = handsHas;
                        HandsBySlot[handsSlot].Pending = handsPending;
                        HandsBySlot[handsSlot].Ack = handsAck;
                        HandsBySlot[handsSlot].Seq++;
                    }
                    // 旧字段留给还在读它们的诊断代码（只反映槽 1 那个客机）
                    if (handsSlot == 1)
                    {
                        HandsSlot1 = handsHas;
                        HandsPending1 = handsPending;
                        HandsAckThrow = handsAck;
                    }
                    HandsSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.Shrink:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    ShrinkX = body.ReadSingle();
                    ShrinkY = body.ReadSingle();
                    HasShrink = true;
                    ShrinkSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
            }
        }
    }
}
