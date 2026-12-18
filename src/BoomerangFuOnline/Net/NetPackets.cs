using System.IO;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    /// <summary>一帧的本地输入（来自真人手柄或远端玩家）。</summary>
    public struct InputFrame
    {
        public Vector2 Move;
        public bool Dash;
        public bool Attack;
        public bool Throw;
        public bool ThrowHeld;
        public bool Wave;

        /// <summary>
        /// 手里有没有镖 / 有没有两颗。
        ///
        /// 之前镖数只有"主机 → 客机"这一个方向（快照 flags bit1/bit7），
        /// 反向是空的：客机扔镖后主机上的代理 HasDiscs 永远不减，
        /// 表现就是"主机视角里客机扔完飞镖，手里还举着镖"。
        /// 复用 flags 的空闲位 5/6，包长度不变，协议完全兼容。
        /// </summary>
        public bool HasDisc;
        public bool HasTwoDiscs;

        /// <summary>
        /// 本机身上有没有护盾（2.4.96，复用 flags 的 bit7）。
        ///
        /// 不同步的后果（实测）：客机拿到护盾后主机完全不知道，主机的伤害判定
        /// 认为"这人没盾"，一刀穿过去直接把客机打死 —— 就是"护盾是个摆设"。
        /// </summary>
        public bool HasShield;

        /// <summary>
        /// 本机正在召回飞镖（2.6.0，第二条 flags 字节）。
        ///
        /// 原版召回时人不能动（只会举手），而"召回"这个状态以前完全没有上行 ——
        /// 主机上的代理不知道客机在召回，照样按 walkSpeed 走，客机于是"边召回边跑"，
        /// 而且顺着这条还能一边瞄准一边走。
        /// </summary>
        public bool Retrieving;

        // 第二个标志字节的 bit1 留空。燃烧只从玩家快照下发，输入帧保持原长度。
        public void Write(BinaryWriter w)
        {
            w.Write((sbyte)Mathf.Clamp(Mathf.RoundToInt(Move.x * 127f), -127, 127));
            w.Write((sbyte)Mathf.Clamp(Mathf.RoundToInt(Move.y * 127f), -127, 127));
            byte flags = 0;
            if (Dash) flags |= 1 << 0;
            if (Attack) flags |= 1 << 1;
            if (Throw) flags |= 1 << 2;
            if (ThrowHeld) flags |= 1 << 3;
            if (Wave) flags |= 1 << 4;
            if (HasDisc) flags |= 1 << 5;
            if (HasTwoDiscs) flags |= 1 << 6;
            if (HasShield) flags |= 1 << 7;
            w.Write(flags);
            byte flags2 = 0;
            if (Retrieving) flags2 |= 1 << 0;
            w.Write(flags2);
        }

        public static InputFrame Read(BinaryReader r)
        {
            var f = new InputFrame
            {
                Move = new Vector2(r.ReadSByte() / 127f, r.ReadSByte() / 127f),
            };
            byte flags = r.ReadByte();
            f.Dash = (flags & (1 << 0)) != 0;
            f.Attack = (flags & (1 << 1)) != 0;
            f.Throw = (flags & (1 << 2)) != 0;
            f.ThrowHeld = (flags & (1 << 3)) != 0;
            f.Wave = (flags & (1 << 4)) != 0;
            f.HasDisc = (flags & (1 << 5)) != 0;
            f.HasTwoDiscs = (flags & (1 << 6)) != 0;
            f.HasShield = (flags & (1 << 7)) != 0;
            byte flags2 = r.ReadByte();
            f.Retrieving = (flags2 & (1 << 0)) != 0;
            return f;
        }
    }

    /// <summary>单个玩家的同步状态。</summary>
    public struct PlayerState
    {
        public byte Id;
        public float X;
        public float Y;
        public float VX;
        public float VY;
        public byte ActorState;
        public byte Flags; // bit0: 正在瞄准
        public float RotationZ;

        /// <summary>
        /// 手里持有的道具（PowerupType 位掩码）。
        ///
        /// 不同步的后果（实测）：主机吃了分裂镖，主机道具图标是分裂镖，
        /// 客机那边画的是"冰冻镖"（客机本地随机出来的），
        /// 但实际扔出去效果是分裂 —— 因为效果在主机判定，只有图标是各自本地算的。
        /// </summary>
        public int Powerup;

        /// <summary>剩余命数。命数由主机判定，客机代理直接抄，避免两边各扣一次。</summary>
        public byte LivesLeft;

        /// <summary>
        /// 这个玩家"捡起道具"的累计次数（主机每调一次 StartPowerup 就 +1）。
        ///
        /// 光看 Powerup 位掩码是不够的：连续捡两个同类型的道具时掩码不变，
        /// 客机就不知道"又生效了一次"—— 实测"颠颠倒倒"连拿两个，主机脚下计时圈重新计时，
        /// 客机那个圈还停在第一次的时间上。用这个计数就能识别"又捡了一次"。
        /// </summary>
        public byte PowerupPick;

        /// <summary>
        /// 扩展状态位。Flags 的 8 位已经用满，冻住这类新状态只能另开一字节。
        ///   bit0 冰冻，bit1 着火，bit2 金镖已投出，bit3 挥刀或突进，bit4 冲刺。
        ///   bit5 最近一次攻击为左手，和 AttackSeq 一起保留到下一次攻击。
        ///   bit6 原版破盾闪烁，独立于 Flags 中的通用无敌位。
        /// </summary>
        public byte Ext;

        public byte Disguise;

        /// <summary>
        /// 2.25.33（协议 v13）：**近战挥刀的累计次数**（每挥一次 +1，按玩家各算）。
        ///
        /// 为什么不用 Ext bit3：三开实测里主机明确写了 Ext=8，客机读到的却一直是 0
        /// （见 [快照诊断] 的原始快照），这条链路查了几轮都没定位到。
        /// 而"事件计数"这条路项目里已经验证过（PowerupPick / ThrowEventId）——
        /// 客机只要看到这个数变了就播一次挥刀，不依赖任何布尔位的上升沿，
        /// 也不会因为丢一帧而彻底漏掉。
        /// </summary>
        public byte AttackSeq, TeleportSeq;
        public ushort InputAck;
        // 0 为普通状态，1 为进井，2 为出井。位移序号在真正切换位置时递增。
        public byte Tunnel, TunnelScale, WarpSeq, ReverseTicks, RetrieveTicks;
        public uint LidKey;
        // 仅金镖计时局由 WorldSnapshot 追加。掉镖后的负值必须保留。
        public float GoldenTime;
        public byte ReviveProgress;

        public const int Size = 1 + 16 + 2 + 8 + 5 + 2 + 3 + 4 + 3;

        public void Write(BinaryWriter w)
        {
            w.Write(Id);
            w.Write(X); w.Write(Y);
            w.Write(VX); w.Write(VY);
            w.Write(ActorState);
            w.Write(Flags);
            w.Write(RotationZ);
            w.Write(Powerup);
            w.Write(LivesLeft);
            w.Write(PowerupPick);
            w.Write(Ext);
            w.Write(Disguise);
            w.Write(AttackSeq); w.Write(TeleportSeq);
            w.Write(InputAck);
            w.Write(Tunnel); w.Write(TunnelScale); w.Write(WarpSeq); w.Write(LidKey); w.Write(ReverseTicks); w.Write(RetrieveTicks);
        }

        public static PlayerState Read(BinaryReader r)
        {
            return new PlayerState
            {
                Id = r.ReadByte(),
                X = r.ReadSingle(), Y = r.ReadSingle(),
                VX = r.ReadSingle(), VY = r.ReadSingle(),
                ActorState = r.ReadByte(),
                Flags = r.ReadByte(),
                RotationZ = r.ReadSingle(),
                Powerup = r.ReadInt32(),
                LivesLeft = r.ReadByte(),
                PowerupPick = r.ReadByte(),
                Ext = r.ReadByte(),
                Disguise = r.ReadByte(),
                AttackSeq = r.ReadByte(), TeleportSeq = r.ReadByte(),
                InputAck = r.ReadUInt16(),
                Tunnel = r.ReadByte(), TunnelScale = r.ReadByte(), WarpSeq = r.ReadByte(), LidKey = r.ReadUInt32(), ReverseTicks = r.ReadByte(), RetrieveTicks = r.ReadByte(),
            };
        }
    }

    /// <summary>主机发来的世界快照。</summary>
    public sealed class WorldSnapshot
    {
        public uint Tick;
        public float SentTime;
        public PlayerState[] Players = new PlayerState[6];
        public int PlayerCount;
        public float GoldenGoal;
        public bool TeamRevives;
        public byte HidePhase, SeekerSlot, SeekAttempts;
        public float PhaseSeconds;

        public void Write(BinaryWriter w)
        {
            w.Write(Tick);
            w.Write(SentTime);
            bool timed = GoldenGoal > 0f;
            w.Write((byte)(PlayerCount | (timed ? 0x80 : 0) | (TeamRevives ? 0x40 : 0) | (HidePhase != 0 ? 0x20 : 0)));
            if (HidePhase != 0)
            {
                w.Write(HidePhase);
                w.Write(SeekerSlot);
                w.Write(SeekAttempts);
                w.Write(PhaseSeconds);
            }
            if (timed) w.Write(GoldenGoal);
            for (int i = 0; i < PlayerCount; i++)
            {
                Players[i].Write(w);
                if (timed) w.Write(Players[i].GoldenTime);
                if (TeamRevives) w.Write(Players[i].ReviveProgress);
            }
        }

        public static WorldSnapshot Read(BinaryReader r)
        {
            var s = new WorldSnapshot { Tick = r.ReadUInt32(), SentTime = r.ReadSingle(), PlayerCount = r.ReadByte() };
            bool timed = (s.PlayerCount & 0x80) != 0;
            s.TeamRevives = (s.PlayerCount & 0x40) != 0;
            bool hiding = (s.PlayerCount & 0x20) != 0;
            s.PlayerCount &= 0x1f;
            if (hiding)
            {
                s.HidePhase = r.ReadByte();
                s.SeekerSlot = r.ReadByte();
                s.SeekAttempts = r.ReadByte();
                s.PhaseSeconds = r.ReadSingle();
                if (s.HidePhase < 1 || s.HidePhase > 3 || s.SeekerSlot >= SlotMap.MaxSlots ||
                    !(s.PhaseSeconds >= 0 && s.PhaseSeconds <= 131f))
                    throw new InvalidDataException("躲猫猫快照无效");
            }
            if (timed)
            {
                s.GoldenGoal = r.ReadSingle();
                if (!(s.GoldenGoal > 0f && s.GoldenGoal <= 60f)) throw new InvalidDataException("金镖目标无效");
            }
            if (s.PlayerCount > s.Players.Length) throw new InvalidDataException("快照人数超限");
            for (int i = 0; i < s.PlayerCount; i++)
            {
                s.Players[i] = PlayerState.Read(r);
                if (timed)
                {
                    float held = r.ReadSingle();
                    if (float.IsNaN(held) || float.IsInfinity(held)) throw new InvalidDataException("金镖蓄时无效");
                    s.Players[i].GoldenTime = held;
                }
                if (s.TeamRevives) s.Players[i].ReviveProgress = r.ReadByte();
            }
            return s;
        }
    }

    /// <summary>客户端上报的玩家信息（握手用）。</summary>
    public struct ClientProfile
    {
        public string Name;
        public byte CharacterId;

        public void Write(BinaryWriter w)
        {
            w.Write(Name ?? "玩家");
            w.Write(CharacterId);
        }

        public static ClientProfile Read(BinaryReader r)
        {
            return new ClientProfile { Name = r.ReadString(), CharacterId = r.ReadByte() };
        }
    }
}
