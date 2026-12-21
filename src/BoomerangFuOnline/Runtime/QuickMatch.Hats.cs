using System.Collections.Generic;
using BoomerangFuOnline.Net;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class QuickMatch
    {
        internal static readonly HatType[] Hats = new HatType[SlotMap.MaxSlots];

        // 原版 IsCharacterUnlocked 对每个扩展包内的所有角色使用同一许可。
        // 共用已同步的角色交集，无需传送各端的购买记录或头饰存档。
        internal static bool SharedHat(byte id, int common)
        {
            if (id == 0) return true;
            var gm = Singleton<GameManager>.Instance;
            if (!gm || id == (byte)HatType.Crown) return false;
            var item = gm.GetHat((HatType)id);
            if (item == null || !item.hatPrefab) return false;
            List<CharacterType> pack;
            switch (item.dlcID)
            {
                case DownloadableContentID.None: return true;
                case DownloadableContentID.FreshFlavorsPack: pack = gm.dlcOneCharacters; break;
                case DownloadableContentID.JustDessertsPack: pack = gm.dlcTwoCharacters; break;
                case DownloadableContentID.StreetFoodPack: pack = gm.dlcThreeCharacters; break;
                default: return false;
            }
            if (pack != null)
                foreach (var type in pack)
                    if (OnlineSession.Allows(common, (int)type)) return true;
            return false;
        }

        // 新客机加入时同时清理大厅、比赛缓存和已生成的角色，保留临时王冠。
        internal static void RefreshSharedHats(OnlineSession session)
        {
            if (!session.RefreshHatPermissions()) return;
            for (int i = 0; i < Hats.Length; i++)
                if (session.CanEditSeat(i) && session.FilterHat((byte)Hats[i]) == 0)
                    Hats[i] = HatType.None;
            var gm = Singleton<GameManager>.Instance;
            if (!gm || gm.gameState == GameManager.GameState.Menu || gm.players == null) return;
            foreach (var p in gm.players)
            {
                if (!p || !p.character) continue;
                var ch = p.character;
                var hat = ch.equippedHat;
                if (hat == HatType.None || hat == HatType.Crown || session.FilterHat((byte)hat) != 0) continue;
                ch.equippedHat = HatType.None;
                if (ch.CurrentHat?.hatType == hat) ch.RemoveCurrentHat();
            }
        }

        // 选人机头饰和两端生成角色时使用同一套模型检查。王冠由比分决定。
        internal static bool FitsHat(GameManager gm, CharacterType type, HatType hat)
        {
            if (!gm || hat == HatType.None || hat == HatType.Crown) return false;
            var item = gm.GetHat(hat);
            return item != null && item.hatPrefab && !item.bannedCharacters.Contains(type);
        }

        internal static bool CanPickHat(CharacterType type, HatType hat, bool cpu = false)
        {
            if (hat == HatType.None) return true;
            var gm = Singleton<GameManager>.Instance;
            if (!FitsHat(gm, type, hat) || !gm.IsCharacterUnlocked(type) ||
                Plugin.Instance.Session.FilterHat((byte)hat) == 0) return false;
            if (cpu) return true;
            var items = Singleton<SettingsManager>.Instance?.UnlockedItems;
            return items?.unlockedCharacterHats != null && gm.IsHatUnlockedForCharacter(type, hat) &&
                gm.CanCharacterWearHat(type, hat);
        }

        // 原版读档后会为已拥有的扩展包补发头饰。只查该角色的记录，不使用全角色的历史汇总。
        internal static int ListHats(CharacterType type, List<HatType> result, bool cpu = false)
        {
            result.Clear();
            result.Add(HatType.None);
            if (cpu)
            {
                foreach (HatType hat in System.Enum.GetValues(typeof(HatType)))
                    if ((int)hat > 0 && (int)hat <= byte.MaxValue && CanPickHat(type, hat, true))
                        result.Add(hat);
                return 0;
            }
            var records = Singleton<SettingsManager>.Instance?.UnlockedItems?.unlockedCharacterHats;
            var gm = Singleton<GameManager>.Instance;
            if (!gm || records == null) return 0;
            var record = records.Find(x => x != null && x.characterType == type);
            if (record?.unlockedHats == null) return 0;
            int progress = 0;
            foreach (int id in record.unlockedHats)
            {
                var hat = (HatType)id;
                if (id <= 0 || id > byte.MaxValue || result.Contains(hat) || !CanPickHat(type, hat)) continue;
                if (gm.GetHat(hat).dlcID == DownloadableContentID.None)
                    result.Insert(++progress, hat);
                else result.Add(hat);
            }
            return progress;
        }

        internal static byte ReadHat(int local, int type)
        {
            if (local < 0 || local >= Hats.Length || type != (int)Characters[local]) return 0;
            var hat = Hats[local];
            return CanPickHat(Characters[local], hat, Plugin.Instance.Session.HostCpu(local)) ? (byte)hat : (byte)0;
        }

        internal static void MoveCpuAppearance(Dictionary<byte, byte> remap)
        {
            var s = Plugin.Instance.Session;
            var oldChars = (CharacterType[])Characters.Clone();
            var oldHats = (HatType[])Hats.Clone();
            foreach (var pair in remap)
            {
                if (!s.HostCpu(pair.Value)) continue;
                Characters[pair.Value] = oldChars[pair.Key];
                Hats[pair.Value] = oldHats[pair.Key];
            }
        }

        internal static int AddCpu(OnlineSession session, int level)
        {
            int slot = session.AppendCpu(level);
            if (slot < 0) return -1;
            int available = session.CommonCharacters();
            for (int i = 0; i < slot; i++)
            {
                if (session.CanEditSeat(i)) available &= ~(int)Characters[i];
                else if (session.TryGetPeerLobbyChar(i, out var other)) available &= ~other;
            }
            Characters[slot] = (CharacterType)session.ChooseCharacter(available & -available);
            Hats[slot] = HatType.None;
            return slot;
        }
    }
}
