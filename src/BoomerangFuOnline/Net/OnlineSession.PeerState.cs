using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        /// <summary>客户端上报的自己的真实位置（主机侧使用）。</summary>
        public Vector2 RemotePlayerPos { get; private set; }
        public bool HasRemotePlayerPos { get; private set; }

        /// <summary>客机位置上报计数。主机只在序号变新时纠正一次，不要每帧重复拉扯。</summary>
        public int ClientPosSeq { get; private set; }

        /// <summary>收到的输入包计数。代理端靠它去重，否则同一帧输入会被每帧重放。</summary>
        public int InputSeq { get; private set; }

        /// <summary>
        /// 一个飞行中的镖（只同步表现，不做判定）。
        ///
        /// 0.7.8 之前同步的是"贴图名"，但 prefab 里三个 sprite 全叫 Disc，
        /// 靠名字根本区分不出来，客机只能画出一个橙色圆盘。
        /// 0.7.9 改成同步"镖本身的状态"：位置 + 朝向 + 染色 + 金镖/迷你镖标记，
        /// 外观由客机直接克隆 prefab（见 DiscSync），不再依赖贴图名。
        /// </summary>
        public struct DiscState
        {
            public const ushort GoldenSpawn = 1 << 9;
            /// <summary>★ v8：主机分配的稳定编号。客机的影子按它建表，不再靠"列表下标"猜。</summary>
            public ushort NetId;
            public byte OwnerId;
            public float X;
            public float Y;
            public float RotZ;
            /// <summary>★ v8：这颗镖的速度，客机插值/预测都用它（以前靠位置差分估）。</summary>
            public float VX;
            public float VY;
            /// <summary>bit0 = 这一条状态有效。</summary>
            public byte Visible;
            /// <summary>★ v8：Projectile.Movement（0=Throwing 1=Returning 2=Free 3=Dropped 4=Squished 5=Controlled）。</summary>
            public byte Movement;
            /// <summary>bit0 = 迷你镖，bit1 = 金镖，bit2 = 静止，bit3 = 钻，bit4 = 受控，bit5=燃烧，bit6=结冰，bit7=召回，bit8=爆炸引信，bit9=金镖生成光圈。</summary>
            public ushort Flags;
            /// <summary>镖的实测染色（主机上 Disc.projectileColor）。</summary>
            public Color Color;

            /// <summary>
            /// 这颗镖带的是什么道具（PowerupType 位掩码，主机上的 Disc.discPowerup）。
            ///
            /// 火焰镖/冰冻镖在飞行时会往**地面**留一串火/冰（真实实现是
            /// Disc.MoveProjectile 里每 0.4 格 CellManager.RegisterCell）。
            /// 客机的影子镖只有渲染体，没有这套登记，所以主机一路上有火、客机什么都没有。
            /// </summary>
            public int Powerup;
        }

        /// <summary>主机挑的出生点基准（偶数）。客机照这个摆，保证同一个人两边同点。</summary>
        public int SpawnBase { get; private set; }
        public bool HasSpawnBase { get; private set; }

        /// <summary>对端飞行中的镖（双向：主机收客机的、客机收主机的）。</summary>
        /// <summary>主机下发的对局设置</summary>
        public bool HasMatchSettings { get; private set; }
        /// <summary>命数（MatchSettings.playersHaveLives 本身就是 int，1 或 5）</summary>
        public int Set_Lives;
        /// <summary>可用道具池（PowerupType 位标志）</summary>
        public int Set_AvailablePowerups;

        /// <summary>主机算好的胜利局数（不是客机自己按人数推算的那个）。</summary>
        public int Set_ScoreGoal;

        /// <summary>比赛长度档位（MatchLength 枚举的整数值）。</summary>
        public int Set_MatchLength;
        [Flags]
        public enum TeamRules : byte
        {
            Enabled = 1, Kills = 2, FriendlyFire = 4, Revives = 8, Catch = 16
        }
        public TeamRules Set_TeamRules;
        public MatchModifiers Modifiers { get; private set; }
        public byte Set_GoldenRule; // 0 其他模式，1 持有计时，2 击杀

        /// <summary>设置包序号：客机见到新序号就重新套用一次（退出比赛重开也能刷新）。</summary>
        public int Set_Seq;

        /// <summary>
        /// 主机报告的「这个可破坏障碍物碎了」的位置与那一击的方向（2.21.0）。
        ///
        /// 客机拿着位置在场景里就近找同一个 DestructableObstacle，直接调原版
        /// Interact(force) —— 粒子、碎片飞出、SetActive(false) 全都照原版走一遍，
        /// 不自己重写表现（重写就会和原版越走越远，见第 7 章教训 4）。
        /// </summary>
        public Vector2 ObstacleBreakPos;
        public Vector2 ObstacleBreakForce;
        public int ObstacleBreakSeq;

        /// <summary>2.25.119：碎箱子事件改成**队列**。
        /// 以前是「单值 + Seq」，同一瞬间碎两个以上时后一个把前一个覆盖掉 → 客机少碎一个。
        /// 而且重发的 4 份到达时，Seq 变一次只应用一次，配合队列就能做到「每个事件各自幂等」。</summary>
        public struct ObstacleBreakEvt
        {
            public Vector2 Pos;
            public Vector2 Force;
            public string Path;
        }

        private readonly Queue<ObstacleBreakEvt> _obstacleBreaks = new Queue<ObstacleBreakEvt>();

        public bool TryDequeueObstacleBreak(out ObstacleBreakEvt evt)
        {
            if (_obstacleBreaks.Count == 0)
            {
                evt = default(ObstacleBreakEvt);
                return false;
            }
            evt = _obstacleBreaks.Dequeue();
            return true;
        }

        /// <summary>主机选的比赛模式（2.22.0）：0=自由击杀 1=组队 2=捉迷藏 3=金色回旋镖。</summary>
        public int MatchMode = -1;

        // 房主视角的玩家槽，不能直接用作客机 players 列表下标。
        public int SeekerSlot = -1;
        public byte HideRules, HideWinners;
        public int MatchModeSeq;
        public bool HasMatchMode => MatchMode >= 0;

        // ★ 2.25.47：组队模式的红/蓝队表（主机视角槽 0..5；0=未定 1=红 2=蓝）。
        //
        // 原版那个「挑选队伍」页在联机下是死路：它要本地按键逐个把 UI 上的角色挪进红/蓝，
        // 主机只能操作自己那一份，客机那边根本收不到输入 —— 两端一起卡在那一页。
        // 所以队伍改由联机面板选，主机维护这张表并下发；开打前两端各自把表写进
        // UILobbyPlayer.team（GameManager.CreatePlayer 就是照它给 Player.team）。
        public readonly byte[] Teams = new byte[SlotMap.MaxSlots];
        public int TeamSeq;
        public bool HasTeamTable;


        /// <summary>
        /// 主机下发的比分。
        ///
        /// 客机本地不做击杀判定（判定权在主机），所以它自己的 matchScores 永远是 0 ——
        /// 回合结算界面上那排胜利圆点一个都不会亮。
        /// PlayerIds 是"主机视角"的槽位，客机收到要自己镜像。
        /// </summary>
        /// <summary>主机要求退出比赛的序号（客机见到变化就跟着退）。</summary>
        public int MatchQuitSeq;
        /// <summary>收到几次主机的"回合结束"通知（递增，用来判断是新的还是重复）。</summary>
        public int RoundEndSeq;
        public int GoldenWinner = -1;
        public bool GoldenMatchWon;
        public byte WinningTeams;
        /// <summary>缩圈通知序号与中心点（主机权威）。</summary>
        public int ShrinkSeq;
        /// <summary>镖爆炸事件（主机 → 客机）：序号 + 位置 + 类型（0 普通 / 1 火 / 2 冰）。</summary>
        public int BoomSeq;
        public float BoomX;
        public float BoomY;
        public int BoomKind;
        /// <summary>这次爆炸是不是迷你镖炸的（2.9.27，协议 v7）。</summary>
        public bool BoomIsMini;

        /// <summary>一次爆炸事件（2.9.22）。</summary>
        public struct BoomEvent
        {
            public float X;
            public float Y;
            public int Kind;
            /// <summary>迷你镖爆炸（半径是大爆炸的一半，2.9.27）。</summary>
            public bool IsMini;
        }

        public readonly System.Collections.Generic.List<BoomEvent> BoomEvents =
            new System.Collections.Generic.List<BoomEvent>(8);

        // ───────────── v8（2.10.0）：镖的生死事件 + 手上镖数 ─────────────

        /// <summary>一颗镖的生死事件（主机下发）。</summary>
        public struct DiscLifeEvent
        {
            /// <summary>0 = Spawn（出生，含分裂出的迷你镖）；1 = Recycle（收回/炸掉/消失）。</summary>
            public byte Evt;
            public ushort NetId;
            public byte OwnerId;
            public float X;
            public float Y;
            /// <summary>bit0 = 迷你镖。</summary>
            public byte Flags;
        }

        /// <summary>待处理的生死事件队列。客机按 NetId 建/销影子，不再"列表里没有就算没了"。</summary>
        public readonly System.Collections.Generic.List<DiscLifeEvent> DiscLifeEvents =
            new System.Collections.Generic.List<DiscLifeEvent>(64);

        /// <summary>主机权威的"手上有几颗 / 待补几颗"（v8 预留，2.10.1 起真正使用）。</summary>
        public byte HandsSlot0;
        public byte HandsSlot1;
        public byte HandsPending0;
        public byte HandsPending1;
        /// <summary>主机已经处理过客机多少次投掷（ThrowEventId &amp; 0xFF）。
        /// 客机只应用"确认数正好等于自己扔的次数"的那一包，否则会被上一帧的旧值覆盖（2.11.0 的自激就是死在这里）。</summary>
        public byte HandsAckThrow;
        public int HandsSeq;

        public struct HandsSlotState
        {
            public byte Has;
            public byte Pending;
            public byte Golden;
            public float GoldenTime;
            public byte Ack;
            public int Seq;
        }

        public readonly HandsSlotState[] HandsBySlot = new HandsSlotState[SlotMap.MaxSlots];

        private readonly int[] _throwAck = new int[SlotMap.MaxSlots];
        private readonly HandsSlotState[] _handsLastSent = new HandsSlotState[SlotMap.MaxSlots];

        /// <summary>主机：某个槽又确认处理了一次投掷（ack 递增，客机靠它对齐"我扔了几颗"）。</summary>
        public void BumpThrowAck(int hostSlot)
        {
            if (hostSlot < 0 || hostSlot >= SlotMap.MaxSlots)
            {
                return;
            }
            _throwAck[hostSlot]++;
        }

        /// <summary>主机：某个槽已经确认过多少次投掷（&amp; 0xFF）。</summary>
        public byte GetThrowAck(int hostSlot)
        {
            if (hostSlot < 0 || hostSlot >= SlotMap.MaxSlots)
            {
                return 0;
            }
            return (byte)(_throwAck[hostSlot] & 0xFF);
        }

        public float ShrinkX;
        public float ShrinkY;

        public readonly ScoreEntry[] PeerScores = new ScoreEntry[8];
        public int PeerScoreCount;
        public int ScoreSeq;

        public struct ScoreEntry
        {
            public byte Id;
            public int Points;
            public int Suicides;
            public int TeamKills;
            public int Total;

            internal void FinalizeKills()
            {
                Suicides = Math.Min(Suicides, Points);
                TeamKills = Math.Min(TeamKills, Points - Suicides);
                Total = Points - Suicides - TeamKills;
            }
        }

        /// <summary>场上道具位置（按 GameManager.spawnedPowerups 的顺序）</summary>
        public float[] PowerupPositions = new float[0];
        /// <summary>道具状态（0=Locked 1=Unlocked 2=Collected），和位置同序</summary>
        public byte[] PowerupStates = new byte[0];
        /// <summary>道具类型（PowerupType，主机权威），和位置同序</summary>
        public int[] PowerupTypes = new int[0];
        public int PowerupCount { get; private set; }
        public int PowerupSeq { get; private set; }

        /// <summary>障碍物状态：每个 3 个 float（x, y, rotZ）。</summary>
        public int ObstacleCount => _obstacles.Count;
        public int ObstacleSeq { get; private set; }

        /// <summary>主机下发的复活位置。</summary>
        public int RespawnSeq { get; private set; }

        /// <summary>主机扔镖事件（主机据此在本地生成一颗真镖，判定才有依据）。</summary>
        /// <summary>2.25.23：每个槽最近上报的位置（主机侧纠偏/瞄准用）。</summary>
        public readonly Vector2[] PeerPosBySlot = new Vector2[SlotMap.MaxSlots];
        public readonly bool[] PeerHasPosBySlot = new bool[SlotMap.MaxSlots];

        /// <summary>2.25.23：最近一次镖回收事件来自哪个主机视角槽。</summary>
        public int DiscRecycledSlot { get; private set; } = 1;

        /// <summary>2.25.21：最近一次客机投掷事件来自哪个**主机视角槽**（1、2…）。
        /// 主机侧靠它把镖记到正确的人头上，不再一律算第一个客机。</summary>
        public int ThrowFromSlot { get; private set; } = 1;

        public Vector2 ThrowFrom;
        public Vector2 ThrowDir;
        /// <summary>
        /// 松手那一刻的力度（0~1）。Disc.Init → StartThrow 用它算 throwStrength / speedLimit，
        /// 不传的话主机生成的镖永远是"零蓄力"，比客机看到的那颗飞得近。
        /// </summary>
        public float ThrowAimPower;

        /// <summary>
        /// 投掷事件编号（客机每扔一次 +1，同一个事件连发三个包时编号相同）。
        ///
        /// 主机必须按它去重，不能按"收到几个包"去重：
        /// 连发三次是抗丢包用的，三个包一旦跨帧到达，就会生成两三颗镖。
        /// </summary>
        public int ThrowEventId = -1;

        public int ThrowSeq;

        /// <summary>2.25.85：回收事件编号（客机自增）。重发 4 份，主机按这个号去重。</summary>
        private int _recycleEventSeq;
        private readonly System.Collections.Generic.Dictionary<byte, int> _lastRecycleEvent
            = new System.Collections.Generic.Dictionary<byte, int>();

        public DiscState[] PeerDiscs { get; } = new DiscState[32];
        public int PeerDiscCount { get; private set; }
        public int PeerDiscSeq { get; private set; }

        /// <summary>主机下发的阵容：playerID → CharacterType。客机用它还原角色，别自己随机选。</summary>
        public Dictionary<byte, int> MatchChars { get; } = new Dictionary<byte, int>();

        /// <summary>大厅一个槽的状态（主机权威，客机只读）。</summary>
        public struct LobbySlot
        {
            public byte PlayerId;
            public byte PlayerType;   // 0 = 空 / 1 = 真人 / 2 = Bot
            // CharacterType 是位标志枚举（Carrot=1024, Sushi=2048...），byte 装不下，必须用 int
            public int CharType;
            public byte Hat;
            public byte Ready;        // 0 = 未就绪 / 1 = 已就绪
            // ★ 2.25.16：名字。三个面板要显示同一份名单，光有角色不够 ——
            // 两个客机可能选同一个角色，没有名字就分不清谁是谁。
            public string Name;
        }

        /// <summary>主机的大厅快照，客机拿它镜像自己的选人界面。</summary>
        public LobbySlot[] LobbySlots { get; } = new LobbySlot[8];
        public int LobbySlotCount { get; private set; }
        public bool HasLobbyState { get; private set; }

        /// <summary>
        /// ★ 2.25.16：主机侧把"这份权威名单"也写进 LobbySlots，
        /// 这样主机面板和客机面板读的是同一个字段、同一套代码，不会再各画一套。
        /// </summary>
        public void SetLocalLobbyState(LobbySlot[] slots, int count)
        {
            if (slots == null)
            {
                return;
            }
            int n = Math.Min(count, LobbySlots.Length);
            for (int i = 0; i < n; i++)
            {
                LobbySlots[i] = slots[i];
            }
            for (int i = n; i < LobbySlots.Length; i++)
            {
                LobbySlots[i] = default(LobbySlot);
            }
            LobbySlotCount = n;
            HasLobbyState = n > 0;
        }

        /// <summary>本机名字（握手包里发出去的那个），面板显示"你"的那一格用。</summary>
        public string LocalName { get; private set; } = string.Empty;

        private readonly System.Collections.Generic.Dictionary<byte, string> _peerNames
            = new System.Collections.Generic.Dictionary<byte, string>();

        public bool TryGetPeerName(int hostSlot, out string name)
        {
            return _peerNames.TryGetValue((byte)hostSlot, out name);
        }

        /// <summary>客机回报的自己：角色 + 是否就绪。主机侧据此填自己的远端槽。</summary>
        public int RemoteLobbyChar { get; private set; }
        public bool RemoteLobbyReady { get; private set; }
        public bool HasRemoteLobby { get; private set; }

        private readonly System.Collections.Generic.Dictionary<byte, int> _peerLobbyChars
            = new System.Collections.Generic.Dictionary<byte, int>();

        /// <summary>取某个**主机视角槽**上报的角色；还没有上报过就返回 false。</summary>
        public bool TryGetPeerLobbyChar(int hostSlot, out int charType)
        {
            return _peerLobbyChars.TryGetValue((byte)hostSlot, out charType);
        }

        public int PeerLobbyCharCount => _peerLobbyChars.Count;

        public int? GetMatchChar(int playerId)
        {
            return MatchChars.TryGetValue((byte)playerId, out var v) ? v : (int?)null;
        }

        /// <summary>主机下发的关卡顺序（客机用）。</summary>
        public string[] PendingLevelList { get; private set; }

        /// <summary>
        /// 关卡序列的到达序号。客机开局前要"等新的一局列表"，
        /// 不能只看 PendingLevelList 非空 —— 那是上一局残留的，会让等待瞬间通过。
        /// </summary>
        public int PendingLevelListStamp { get; private set; }

        // ★ 2.25.45（协议 v14）：关卡表分块接收的临时状态。
        private int _listStamp = -1;
        private int _listTotal;
        private string[] _listBuf;
        private bool[] _listGot;

        /// <summary>主机下发的关卡随机种子（客机用）。</summary>
        public int PendingLevelSeed { get; private set; } = -1;

        /// <summary>主机下一关要加载的场景（客机用，逐回合同步）。</summary>
        public string PendingLevelPath { get; private set; }
        public int PendingLevelPathStamp { get; private set; }

        public float LastRecvAgo => Time.realtimeSinceStartup - _lastRecvTime;

        /// <summary>收发统计，给面板看"到底通没通"。</summary>
        public int PacketsSent { get; private set; }
        public int PacketsRecv { get; private set; }
        public int SnapshotRecv { get; private set; }

        public bool LocalReady { get; private set; }
        public bool RemoteReady { get; private set; }

        public event Action OnConnected;
        public event Action OnDisconnected;
        public event Action OnStartMatchSignal;
        public event Action<int, int, byte, byte> OnPlayerDied;
        public event Action<string> OnLevelPathChanged;
        internal const int AwardsPerSlot = 3;
        internal const int AwardBytes = SlotMap.MaxSlots * AwardsPerSlot;
        /// <summary>主机胜者行及按主机槽排列的结算标签。</summary>
        public event Action<int, byte[]> OnMatchEnd;
    }
}
