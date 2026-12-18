using BoomerangFuOnline.Net;
using HarmonyLib;
using TeamRules = BoomerangFuOnline.Net.OnlineSession.TeamRules;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 客机：开赛之前先把主机的对局设置套用一次。
    ///
    /// 原来的套用在 DiagTick 里（3 秒一次），而玩家的命数是在 Player.Init 里初始化的：
    ///     if (SettingsManager.PlayersHaveLives) numLivesLeft = MatchSettings.playersHaveLives;
    /// 设置晚到一步，客机的 numLivesLeft 就按旧值（0）初始化 ——
    /// 于是"设置 3 条命，落水一次"就变成 OpponentsLeftStandingNow() 里
    /// 「PlayersHaveLives && numLivesLeft > 0」不成立，直接判回合结束、弹结算界面。
    ///
    /// 所以在 GameManager.StartMatch 的 Prefix 里抢在创建玩家之前套一次。
    /// DiagTick 里那次仍然保留（幂等），负责后续变化。
    /// </summary>
    [HarmonyPatch(typeof(GameManager), "StartMatch")]
    internal static class MatchSettingsEarlyPatch
    {
        internal static TeamRules GetTeamRules(SettingsManager sm)
        {
            if (!sm.teamMatch || sm.matchType != SettingsManager.MatchType.DeathMatch) return 0;
            var options = sm.MatchSettings;
            return TeamRules.Enabled |
                (sm.GetVictoryCondition == VictoryCondition.Kills ? TeamRules.Kills : 0) |
                (options.friendlyFire ? TeamRules.FriendlyFire : 0) |
                (options.teamRevives ? TeamRules.Revives : 0) |
                (options.canCatchTeammatesDiscs ? TeamRules.Catch : 0);
        }

        internal static MatchModifiers GetModifiers(MatchSettings ms) => new MatchModifiers
        {
            Flags = (ms.victoryConditionDeathMatch == VictoryCondition.Survival ? MatchFlags.Survival : 0) |
                (ms.canThrowDiscs ? MatchFlags.Throw : 0) |
                (ms.canRetrieveDiscs ? MatchFlags.Retrieve : 0) |
                (ms.canStealOpponentDiscs ? MatchFlags.Steal : 0) |
                (ms.dashDisarmsOpponents ? MatchFlags.DashDisarm : 0) |
                (ms.canSwapDiscs ? MatchFlags.Swap : 0) |
                (ms.deadDiscsArePublic ? MatchFlags.PublicOnDeath : 0) |
                (ms.discsHaveKnockback ? MatchFlags.Knockback : 0) |
                (ms.homingEnabled ? MatchFlags.Homing : 0) |
                (ms.autoBalance ? MatchFlags.AutoBalance : 0),
            Frequency = (byte)ms.powerupSpawnFrequency,
            EdgeProtection = (byte)ms.edgeProtection,
            SuddenDeath = ms.suddenDeathTime
        };

        private static void ApplyModifiers(MatchSettings ms, MatchModifiers value)
        {
            var flags = value.Flags;
            ms.victoryConditionDeathMatch = (flags & MatchFlags.Survival) != 0 ? VictoryCondition.Survival : VictoryCondition.Kills;
            ms.canThrowDiscs = (flags & MatchFlags.Throw) != 0;
            ms.canRetrieveDiscs = (flags & MatchFlags.Retrieve) != 0;
            ms.canStealOpponentDiscs = (flags & MatchFlags.Steal) != 0;
            ms.dashDisarmsOpponents = (flags & MatchFlags.DashDisarm) != 0;
            ms.canSwapDiscs = (flags & MatchFlags.Swap) != 0;
            ms.deadDiscsArePublic = (flags & MatchFlags.PublicOnDeath) != 0;
            ms.discsHaveKnockback = (flags & MatchFlags.Knockback) != 0;
            ms.homingEnabled = (flags & MatchFlags.Homing) != 0;
            ms.autoBalance = (flags & MatchFlags.AutoBalance) != 0;
            ms.powerupSpawnFrequency = (PowerupSpawnFrequency)value.Frequency;
            ms.edgeProtection = value.EdgeProtection;
            ms.suddenDeathTime = value.SuddenDeath;
        }

        internal static byte GetHideRules(SettingsManager sm)
        {
            if (sm.matchType != SettingsManager.MatchType.HideAndSeek) return 0;
            var ms = sm.MatchSettings;
            return (byte)(0x80 | (int)ms.hideAndSeekHideTime | (int)ms.hideAndSeekTimeLimit << 2 |
                (int)ms.hideAndSeekAttempts << 4);
        }

        internal static void ApplyRules(SettingsManager sm, OnlineSession s)
        {
            ApplyModifiers(sm.MatchSettings, s.Modifiers);
            if ((s.HideRules & 0x80) != 0)
            {
                sm.teamMatch = false;
                sm.matchType = SettingsManager.MatchType.HideAndSeek;
                var ms = sm.MatchSettings;
                ms.hideAndSeekHideTime = (HideAndSeekHideTime)(s.HideRules & 3);
                ms.hideAndSeekTimeLimit = (HideAndSeekTimeLimit)((s.HideRules >> 2) & 3);
                ms.hideAndSeekAttempts = (HideAndSeekAttempts)((s.HideRules >> 4) & 3);
                sm.limitSeekAttempts = ms.hideAndSeekAttempts != HideAndSeekAttempts.Unlimited;
                return;
            }
            var rules = s.Set_TeamRules;
            if ((rules & TeamRules.Enabled) != 0)
            {
                sm.matchType = SettingsManager.MatchType.DeathMatch;
                sm.teamMatch = true;
                var options = sm.MatchSettings;
                options.victoryConditionTeamUp = (rules & TeamRules.Kills) != 0 ? VictoryCondition.Kills : VictoryCondition.Survival;
                options.friendlyFire = (rules & TeamRules.FriendlyFire) != 0;
                options.teamRevives = (rules & TeamRules.Revives) != 0;
                options.canCatchTeammatesDiscs = (rules & TeamRules.Catch) != 0;
                Runtime.QuickMatch.ApplyTeamsToLobby(s);
                return;
            }
            if (s.Set_GoldenRule != 1 && s.Set_GoldenRule != 2) return;
            sm.matchType = SettingsManager.MatchType.GoldenDisc;
            sm.teamMatch = false;
            sm.MatchSettings.victoryConditionGoldenBoomerang =
                s.Set_GoldenRule == 1 ? VictoryCondition.Survival : VictoryCondition.Kills;
        }

        private static void Prefix()
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            var s = plugin.Session;
            if (s.Role != NetRole.Client)
            {
                return;
            }

            // 先把已经到达但还没在主线程处理的包吃掉，避免"设置包其实到了但还没应用"
            try
            {
                s.PumpQuick();
            }
            catch { }

            if (!s.HasMatchSettings)
            {
                Plugin.Log.LogWarning("[设置同步] 开赛前还没收到主机的对局设置，这一局客机的命数/道具池可能不对");
                return;
            }

            var sm = Singleton<SettingsManager>.Instance;
            if (sm == null || sm.MatchSettings == null)
            {
                return;
            }
            ApplyRules(sm, s);
            sm.MatchSettings.playersHaveLives = s.Set_Lives;
            sm.MatchSettings.availablePowerups = (PowerupType)s.Set_AvailablePowerups;
            if (s.Set_ScoreGoal > 0)
            {
                sm.matchScoreGoal = s.Set_ScoreGoal;
            }
            if (System.Enum.IsDefined(typeof(MatchLength), s.Set_MatchLength))
            {
                sm.MatchSettings.matchLength = (MatchLength)s.Set_MatchLength;
            }
            Plugin.Log.LogInfo(
                $"[设置同步] 开赛前已提前套用：命数={sm.MatchSettings.playersHaveLives} " +
                $"道具池={(int)sm.MatchSettings.availablePowerups} 胜利局数={sm.matchScoreGoal}");
        }
    }
}
