using System;
using System.IO;

namespace BoomerangFuOnline.Net
{
    /// <summary>网络包类型。数值写死，避免两端版本不一致时错位。</summary>
    public enum PacketType : byte
    {
        Hello = 1,
        Welcome = 2,
        Input = 3,
        Snapshot = 4,
        Ping = 5,
        Pong = 6,
        Bye = 7,
        Ready = 8,
        StartMatch = 9,
        ClientPos = 10,
        PlayerDied = 11,
        LevelList = 12,
        LevelSeed = 13,
        LevelPath = 14,
        /// <summary>开赛前主机下发的阵容：每个玩家的角色类型。客机照这个还原，避免两边各自随机选人。</summary>
        MatchConfig = 15,
        /// <summary>大厅状态镜像：主机选人界面里每个槽的玩家类型/角色/就绪状态，客机照这个显示同一份名单。</summary>
        LobbyState = 16,
        /// <summary>客机把自己的大厅状态回报给主机（角色 + 是否就绪），主机侧那个槽才能显示成真人而不是随机 Bot。</summary>
        LobbySelf = 17,
        /// <summary>飞行中的回旋镖状态。客机据此摆影子镖，否则代理手上永远是空的（看起来像一直举着）。</summary>
        DiscState = 18,
        /// <summary>主机挑的出生点基准索引，保证每局换位置，且两边用同一对。</summary>
        SpawnBase = 19,
        /// <summary>客机扔出一颗镖。主机收到后在自己这边生成一颗真镖，判定才有依据。</summary>
        DiscThrow = 20,
        /// <summary>主机下发某个玩家的复活位置（复活是随机点，两边各随机会对不上）。</summary>
        RespawnPos = 21,
        /// <summary>主机下发活动障碍物（旋转/移动平台）的位置与角度。</summary>
        ObstacleState = 22,
        /// <summary>主机下发场上道具（技能书）的位置。</summary>
        PowerupPos = 23,
        /// <summary>主机下发对局设置（命数/道具池/胜利局数等）。两边不一致会导致玩法整个跑偏。</summary>
        MatchSettings = 24,
        /// <summary>主机按稳定路径报告塌陷阶段。</summary>
        FloorFall = 25,
        /// <summary>主机下发比分（胜利点数）。客机本地是不判定的，不抄就没有分。</summary>
        Scores = 26,
        /// <summary>主机退出了比赛。客机必须跟着回菜单，否则它会一直停在 Playing。</summary>
        MatchQuit = 27,
        /// <summary>
        /// 主机那边回合结束了，客机也进结算。
        ///
        /// 客机本地判"回合结束"靠的是 OpponentsLeftStandingNow()，而它的代理（代表主机）
        /// 会被快照从 Falling 拉回 Alive（落水两条路径的老问题），于是客机眼里
        /// "还有两个人站着"，永远不结束 —— 实测主机三条命打完进了结算、客机还在打。
        /// 回合结束这个判定只该由主机说了算，这里照 MatchQuit 的方式补一条下行通知。
        /// </summary>
        RoundEnd = 28,
        /// <summary>
        /// 主机开始缩圈时下发中心点。
        ///
        /// 缩圈目标是 LevelManager.GetRandomPointInLevelBounds() —— 两个实例各自随机，
        /// 于是两边的圈往不同位置收，最后站的地方完全不一样（实测）。
        /// 和道具、伤害一样：判定权归主机，客机照下发的点执行。
        /// </summary>
        Shrink = 29,
        /// <summary>
        /// 主机的一颗镖炸了（爆炸镖）。
        ///
        /// 爆炸是瞬时事件，靠快照表达不了；客机的影子镖也不会走 Disc.Explode，
        /// 所以主机那边一团火球，客机什么都没有。这里补一条一次性事件。
        /// </summary>
        DiscBoom = 31,
        /// <summary>
        /// 主机赢了整场比赛（进入"某某获胜！"界面）。
        ///
        /// 整场结束由主机的 AddPlayerKill → EndMatch 触发，客机本地不做击杀判定，
        /// 它的 matchWinners 永远是空的，于是主机进了胜利界面、客机还停在回合结算页（实测）。
        /// 这里由主机把赢家槽位发下来，客机照着走一遍 EndMatch。
        /// </summary>
        MatchEnd = 30,
        /// <summary>
        /// 客机报"我把这颗镖收回来了"（2.9.14）。
        ///
        /// 主机那边也有一颗客机的真镖（SpawnFromPeerThrow 生成的，用来做判定）。
        /// 客机本地那颗由本地物理判定谁先碰到谁拾取，主机那颗完全不知道 ——
        /// 于是客机视角镖回手了、主机视角那颗还躺在地上，看起来就是"凭空多一颗"。
        /// 这里让客机在回收时把坐标报上来，主机把就近的那颗也回收掉。
        /// </summary>
        DiscRecycled = 32,
        /// <summary>
        /// 主机：这里铺了一格火（2.9.17）。
        ///
        /// 火格子（CellManager.CellType.Fire）以前完全没有下行 —— 主机的火镖轨迹、
        /// 着火的人走路留下的火，客机一律看不到；客机自己铺的那份位置也对不上。
        /// 这里按坐标下发，客机 RegisterCell 一格，和塌陷地板/缩圈同一套"按位置执行"的做法。
        /// </summary>
        CellFire = 33,
        /// <summary>
        /// 主机：一颗镖的生死事件（v8，2.10.0）。
        ///
        /// 以前客机的影子镖是"这一帧下发列表里没有它 → 当成消失了"，
        /// 于是分裂/回收/被偷这几种情况全靠猜，猜错就出现"多一颗镖""镖凭空消失"。
        /// v8 给每颗镖一个稳定的 NetId（主机分配），生死由这条事件明说：
        ///   0 = Spawn（新镖出生，含分裂出的迷你镖）
        ///   1 = Recycle（收回/炸掉/落地消失）
        /// </summary>
        DiscLife = 34,
        /// <summary>
        /// 主机：两位玩家手上各有几颗镖（v8 预留，2.10.1 起使用）。
        ///
        /// 现在客机本机的手上镖数是客机自己算的（原版 Player.Update 补镖 + 本地拾取），
        /// 于是"贴墙扔出生即回手"这类分叉能一直刷。v8 把这件事也交给主机权威。
        /// </summary>
        HandsState = 35,
        /// <summary>
        /// 客机只请求目标镖编号，主机按真镖和原版规则执行。只允许有序交付。
        /// </summary>
        ClientTeleport = 36,
        ObstacleBreak = 37,
        MatchMode = 39,
        /// <summary>
        /// 主机：捉迷藏这一回合谁当追捕者（2.22.9）。
        ///
        /// 原版 GameManager.PrepareRound（GameManager.cs:1721-1731）里：
        ///     第一回合 seekerIndex = Random.Range(0, players.Count);
        ///     之后每回合 seekerIndex = (seekerIndex + 1) % players.Count;
        /// —— **第一回合是各自随机的**，两端必然可能选出不同的人。
        /// 而 IsSeeker（GameManager.cs:3777）就是 `players.IndexOf(player) == seekerIndex`，
        /// 直接影响：能不能扔镖（Player.cs:1642）、能不能冲刺（1377）、速度系数（1368）、
        /// 出生时清道具还是拿变装（975-985）。两端判成不同的人，这个回合就废了。
        /// 房主可靠下发玩家槽，客机从本地玩家列表反查对应下标。
        /// </summary>
        HideSeekSeeker = 40,

        /// <summary>
        /// 2.25.47：组队模式的红/蓝队选择。
        ///   客机 → 主机：1 字节（自己选的队：1=红 2=蓝）；
        ///   主机 → 客机：6 字节（整张队表，主机视角槽 0..5，0=未定 1=红 2=蓝）。
        /// 原版的「挑选队伍」页要本地按键逐个确认，联机时两端都动不了，
        /// 所以改成在联机面板上选、由主机下发这张表。
        /// </summary>
        TeamPick = 41,

        /// <summary>
        /// v18 诱饵分身全量列表。由主机按玩家槽位和生成代号发送，空列表也有序。
        /// </summary>
        DecoyState = 42,

        // v16 开关仅由主机触发，按玩家独立确认，门另发绝对状态。
        SwitchFlip = 43,
        Ordered = 44,
        Ack = 45,
        DoorState = 46,
        SceneReady = 47,
        RoundGo = 48,
        HideLayout = 49,
        SettingsRoster = 50,
        MapMismatch = 51,
        Clash = 52,

    }

    /// <summary>协议常量。改动任何字段布局都要同时改 ProtocolVersion。</summary>
    public static class NetProtocol
    {
        // 2：PlayerState 增加了 PowerupPick（包结构变了）。
        // 混版本会直接拒绝连接，比静悄悄解析错位强。
        // 3：PlayerState 增加了 Ext（冻住状态等）。混版本会直接拒绝连接。
        // 4：InputFrame 增加第二个 flags 字节（Retrieving）。包结构变了，必须两边同版本。
        // 5：新增 DiscRecycled（客机 → 主机的镖回收事件）。新增包类型也要两端同版本。
        // 6：新增 CellFire（主机 → 客机的火格子）。新增包类型同样要两端同版本。
        // 7：DiscBoom 包追加 isMini 字段（迷你镖爆炸的半径是大爆炸的一半）。
        // 8：镖同步改用稳定 NetId + 生死事件（DiscLife），DiscState 追加
        //    NetId / Movement / Velocity，Flags 扩到 16 位；新增 HandsState 包（v8 预留给 2.10.1）。
        //    两端必须同版本，混用直接拒绝连接。
        // 9：PlayerState 末尾追加 Disguise（捉迷藏伪装的形态下标，2.24.0）。
        //    包结构变了，v8 与 v9 不能混用 —— 握手时版本号不等直接拒绝连接。
        // 11（2.25.22）：HandsState 改成「按槽」—— 包首是主机视角槽号，
        //     一包只描述那一个人的手上镖数。以前一包塞两格（主机 + 第一个客机）
        //     又广播给所有人，第二个客机会把第一个客机的镖数当成自己的（无限扔）。
        // 10（2.25.16）：LobbyState 每个槽追加「名字」字符串。
        //     面板要显示主机视角的 6 槽名单，两个客机选同一个角色时必须靠名字区分。
        //     包结构变了，v9 与 v10 不能混用。
        // 14（2.25.45）：LevelList 改成分块发送。
        //     原来整张关卡表（78 张，约 2.3 KB）塞一个 UDP 报文里 ——
        //     本机回环没事，一走内网穿透（公网 MTU ~1500 且中间设备丢大包）就必丢，
        //     客机等不到关卡信息、主机又等不到客机发包，两边同时超时断开。
        //     现在每块 ≤900 字节，包首带 total/offset，客机收齐再落地。
        // 15（2.25.47）：新增 TeamPick（组队模式的红/蓝队选择）。
        //     新增包类型同样要求两端同版本，v14 与 v15 不能混用。
        // v16 有序事件、房间和回合标识、输入确认、机关分包及飞镖状态序号。
        // v17 下发捉迷藏布局及玩家井盖阶段、缩放、位移序号、颠倒剩余时间及击杀归属。
        // v18 分身、技能书与比分按房间和回合排序，比分带王冠槽位。复活坐标改为有序事件。
        // v19 端口迁移使用跨回合递增的发送序号，退出按房间和连接确认归属。玩家快照保留召回蓄力。
        // v20 可靠消息与确认带房间，瞬移请求和地板阶段按序发送，快照带瞬移计数，探针带主机进度。
        // v21 机关附带滚木自转角和平台速度，玩家 Ext 的第 5 位记录最近一次近战是否左手。
        // v22 金镖计时快照附带每人蓄时和本回合目标，设置同步规则，结算同步得分者。
        // v23 选队和模式可靠有序，设置附队表和规则，快照带救援进度，复活和回合结束区分救援与胜队。
        // v24 躲猫猫规则、追捕者槽、阶段时钟、剩余次数和多人胜者。
        // v25 设置页可靠同步名单和模式，镖全量帧带同一时刻的手持数量。
        // v26 开赛设置追加自由局胜利条件、通用规则、道具频率、边缘保护和决胜时间。
        // v27 握手追加两套地图包的可选状态。中途加入不兼容时按会话号回复。
        // v28 同步角色可选集合、入房限制、结算前分数与拼刀事件。
        // v29 握手申请整组席位，名单附每端人数，玩家消息携带名单版本及主机槽。
        // v30 整场胜利通知携带主机实际展示的每人前三项结算标签。
        // v31 名单增加逐席人机难度，选角和开赛阵容增加头饰。
        // v32 人机和客机组按实际加入顺序混排，难度位可在客机前后。
        public const byte Version = 32;
        public const int DefaultPort = 27111;
        public const float ClientTimeoutSeconds = 25f;
        public const float HostTimeoutSeconds = 25f;

        /// <summary>包头：版本(1) + 类型(1) + 长度(2)。</summary>
        public const int HeaderSize = 4;
        public const int MaxPayload = 8192;

        public static byte[] Build(PacketType type, Action<BinaryWriter> writeBody)
        {
            using (var ms = new MemoryStream(256))
            {
                using (var w = new BinaryWriter(ms))
                {
                    w.Write(Version);
                    w.Write((byte)type);
                    w.Write((ushort)0); // 长度占位
                    writeBody?.Invoke(w);
                }
                var bytes = ms.ToArray();
                var len = (ushort)(bytes.Length - HeaderSize);
                bytes[2] = (byte)(len & 0xFF);
                bytes[3] = (byte)(len >> 8);
                return bytes;
            }
        }

        public static bool TryParse(byte[] data, int length, out PacketType type, out BinaryReader body)
        {
            type = 0;
            body = null;
            if (data == null || length < HeaderSize)
            {
                return false;
            }
            if (data[0] != Version)
            {
                return false;
            }
            type = (PacketType)data[1];
            int payload = data[2] | (data[3] << 8);
            if (payload + HeaderSize > length || payload > MaxPayload)
            {
                return false;
            }
            var ms = new MemoryStream(data, HeaderSize, payload, false);
            body = new BinaryReader(ms);
            return true;
        }
    }
}
