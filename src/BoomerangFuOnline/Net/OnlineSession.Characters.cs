using System;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        // CharacterType 的 24 个单独位。只传可选集合，不传存档、购买记录或服装。
        internal const int AllCharacters = 0xffffff;
        internal Func<int> ReadCharacters;
        internal int RequiredCharacters;
        internal bool CharacterJoinRejected;
        private int _roomCharacters = AllCharacters;

        internal int LocalCharacters => (ReadCharacters?.Invoke() ?? AllCharacters) & AllCharacters;

        internal int CommonCharacters()
        {
            int mask = LocalCharacters;
            if (Role == NetRole.Client) return mask & _roomCharacters;
            foreach (var link in _links.Values) mask &= link.Characters;
            return mask;
        }

        internal static bool Allows(int mask, int type) =>
            type > 0 && (type & (type - 1)) == 0 && (mask & type) != 0;

        internal int ChooseCharacter(int type)
        {
            int common = CommonCharacters();
            if (Allows(common, type)) return type;
            const int carrot = 0x400;
            return Allows(common, carrot) ? carrot : common & -common;
        }
    }
}
