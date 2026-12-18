using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private void HideSeekLevelDiagTick()
        {
            if (Session == null || !Session.Connected)
            {
                return;
            }
            var sm = Singleton<SettingsManager>.Instance;
            if (sm == null || sm.matchType != SettingsManager.MatchType.HideAndSeek)
            {
                return;
            }
            if (Time.realtimeSinceStartup < _hsDiagAt)
            {
                return;
            }
            _hsDiagAt = Time.realtimeSinceStartup + 2f;
            try
            {
                var lm = Singleton<LevelManager>.Instance;
                var level = lm != null ? lm.level : null;
                int total = -1;
                int active = 0;
                if (level != null && level.hideAndSeekPropRoots != null)
                {
                    total = level.hideAndSeekPropRoots.Count;
                    for (int i = 0; i < total; i++)
                    {
                        var root = level.hideAndSeekPropRoots[i];
                        if (root != null && root.activeSelf)
                        {
                            active++;
                        }
                    }
                }
                int nDes = 0, nPlant = 0, nWob = 0, nExpr = 0, nAnim = 0, nPropChildren = -1;
                try
                {
                    nDes = UnityEngine.Object.FindObjectsOfType<DestructableObstacle>().Length;
                    nPlant = UnityEngine.Object.FindObjectsOfType<Plant>().Length;
                    nWob = UnityEngine.Object.FindObjectsOfType<WobblyObstacle>().Length;
                    nExpr = UnityEngine.Object.FindObjectsOfType<ExpressiveObstacle>().Length;
                    nAnim = UnityEngine.Object.FindObjectsOfType<AnimatedObstacle>().Length;
                    if (level != null && level.hideAndSeekPropRoots != null
                        && level.hideAndSeekPropRoots.Count > 0 && level.hideAndSeekPropRoots[0] != null)
                    {
                        nPropChildren = level.hideAndSeekPropRoots[0].GetComponentsInChildren<Transform>(true).Length;
                    }
                }
                catch { }
                Plugin.Log.LogInfo(
                    $"[躲猫猫诊断] {Session.Role} numPlayers={sm.numPlayers} numBots={sm.numBots} " +
                    $"propRoots={total} 激活={active} 伪装类型数={(level != null && level.availableDisguiseTypes != null ? level.availableDisguiseTypes.Length : -1)} " +
                    $"可破坏={nDes} 植物={nPlant} 弹簧={nWob} 表情={nExpr} 动画={nAnim} propRoot子物体={nPropChildren}");
            }
            catch { }
        }
        private float _disgDiagAt;


        private float _seekerPfxAt;

        private void SeekerPfxWatch()
        {
            if (Session == null || !Session.Connected)
            {
                return;
            }
            var sm = Singleton<SettingsManager>.Instance;
            if (sm == null || sm.matchType != SettingsManager.MatchType.HideAndSeek)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }
            if (Time.realtimeSinceStartup < _seekerPfxAt)
            {
                return;
            }
            _seekerPfxAt = Time.realtimeSinceStartup + 0.5f;
            try
            {
                var seekerNow = gm.GetSeeker();
                if (seekerNow != null && gm.seekAttemptBar != null && gm.seekAttemptBar.player != seekerNow)
                {
                    bool wasActive = gm.seekAttemptBar.gameObject.activeSelf;
                    gm.seekAttemptBar.Init(seekerNow);
                    if (wasActive)
                    {
                        gm.seekAttemptBar.ShowSeekAttemptBar();
                    }
                    Plugin.Log.LogInfo(
                        $"[捉迷藏] 搜索次数图标重绑到追捕者 #{seekerNow.playerID}（颜色按 Init 重算）");
                }
            }
            catch { }

            // 搜索时原版撤掉追捕者特效，揭晓时改为标记幸存者，不能再强制改回。
            if (!gm.IsInHidingPhase || gm.gameState != GameManager.GameState.Playing) return;
            for (int i = 0; i < gm.players.Count; i++)
            {
                var p = gm.players[i];
                if (p == null || p.seekerPFX == null)
                {
                    continue;
                }
                bool isSeeker = gm.IsPlayerSeeker(p);
                bool shown = p.seekerPFX.gameObject.activeSelf;
                if (isSeeker && !shown)
                {
                    p.ShowSeekerPFX();
                }
                else if (!isSeeker && shown)
                {
                    p.HideSeekerPFX();
                }
            }
        }
        private void DisguiseDiagTick()
        {
            if (Session == null || !Session.Connected)
            {
                return;
            }
            if (Time.realtimeSinceStartup < _disgDiagAt)
            {
                return;
            }
            _disgDiagAt = Time.realtimeSinceStartup + 0.5f;
            try
            {
                var sm = Singleton<SettingsManager>.Instance;
                var gm = Singleton<GameManager>.Instance;
                if (gm == null)
                {
                    return;
                }
                var self = FindPlayer(gm, Session.LocalPlayerId);
                if (self == null || self.character == null)
                {
                    return;
                }
                // 只在这个人手里有伪装、或者已经在伪装状态时才打（否则日志太吵）
                if (!self.activePowerup.HasPowerup(PowerupType.Disguise) && !self.IsDisguised)
                {
                    return;
                }
                int nDisg = -1;
                try
                {
                    var fArr = typeof(Player).GetField("disguises",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Public);
                    if (fArr != null && fArr.GetValue(self) is System.Array arr)
                    {
                        nDisg = arr.Length;
                    }
                }
                catch { }
                float disgTimer = ReadFloat(self, "disguiseTimer");
                Plugin.Log.LogInfo(
                    $"[变装诊断] {Session.Role} self#{self.playerID} powerup={self.activePowerup} " +
                    $"IsDisguised={self.IsDisguised} hider={self.IsHider} hidden={self.IsHidden} " +
                    $"timer={disgTimer:F2} vel={self.velocity.magnitude:F2} canWalk={self.canWalk} " +
                    $"spawning={self.isSpawningIn} state={self.actorState} 可见={self.character.IsVisible} " +
                    $"disguises={nDisg} 局状态={gm.gameState} 躲藏期={gm.IsInHidingPhase} 搜索期={gm.IsInSeekingPhase} " +
                    $"追捕者槽={Session.SeekerSlot} 模式={sm.matchType}");
                var proxy = FindPlayer(gm, SlotMap.Mirror(Session.LocalPlayerId));
                if (proxy != null && proxy.character != null)
                {
                    Plugin.Log.LogInfo(
                        $"[变装诊断] 代理#{proxy.playerID} powerup={proxy.activePowerup} " +
                        $"IsDisguised={proxy.IsDisguised} vel={proxy.velocity.magnitude:F2} " +
                        $"可见={proxy.character.IsVisible}");
                }
            }
            catch { }
        }
        // ───────── 2.22.9：捉迷藏「谁是追捕者」同步 ─────────
        //
        // 原版 GameManager.PrepareRound（GameManager.cs:1721-1731）：
        //   第一回合 seekerIndex = Random.Range(0, players.Count)；之后每回合 (seekerIndex + 1) % players.Count。
        // **第一回合两端各自随机** → 可能选出不同的人。而 IsSeeker 就是
        //   players.IndexOf(player) == seekerIndex（3777-3788），
        // 直接决定：能不能扔镖（1642）、能不能冲刺（1377）、hider 的速度系数（1368）、
        // 出生时清道具还是拿变装（975-985）。两端判成不同的人，这个回合基本没法玩。
        //
        private static readonly System.Reflection.FieldInfo SeekerIndexField =
            HarmonyLib.AccessTools.Field(typeof(GameManager), "seekerIndex");

        private void ApplySeekerIndex()
        {
            if (!Session.WorldReady || Singleton<SettingsManager>.Instance.matchType != SettingsManager.MatchType.HideAndSeek) return;
            var gm = Singleton<GameManager>.Instance;
            if (!gm || gm.players.Count == 0) return;
            int slot = Session.SeekerSlot;
            var snap = Session.LatestSnapshot;
            if (slot < 0 && snap != null && snap.HidePhase > 0) slot = snap.SeekerSlot;
            if (slot < 0) return;
            // 房主下发玩家槽。客机角色列表可能按本地加入顺序排列，须反查列表下标。
            int id = SlotMap.Mirror(slot);
            var player = FindPlayer(gm, id);
            if (!player || gm.IsPlayerSeeker(player)) return;
            int index = gm.players.IndexOf(player);
            if (index < 0) return;
            SeekerIndexField.SetValue(gm, index);
            Plugin.Log.LogInfo($"[捉迷藏] 回合={Session.LoadedRound} 追捕者房主槽={slot} 本机列表下标={index}");
            // PrepareRound 仍会本地随机一次。若开场标题已经开始，才按正确人选重播。
            if (gm.IsInHidingPhase && gm.gameState == GameManager.GameState.TransitionIn &&
                Singleton<UIManager>.Instance?.GetCurrentMenu() is UIMenuRoundTitles title &&
                title.titlesShowing && player.character) title.ShowSeekerTitle();
        }
        private GameManager.GameState _lastRoundState = GameManager.GameState.Menu;
        private bool _roundEndSent;
    }
}
