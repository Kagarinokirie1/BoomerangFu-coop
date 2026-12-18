using System.Collections.Generic;
using I2.Loc;

namespace BoomerangFuOnline.UI
{
    internal static class CharacterNames
    {
        // 原版 resources.assets 的 ChineseSimplified 列。语言包尚未载入时也能在 F1 里选人。
        private static readonly Dictionary<CharacterType, string> Names = new Dictionary<CharacterType, string>
        {
            { CharacterType.Eggplant, "茄子" }, { CharacterType.Avocado, "牛油果" },
            { CharacterType.Banana, "香蕉" }, { CharacterType.Milk, "牛奶" },
            { CharacterType.Watermelon, "西瓜" }, { CharacterType.Donut, "甜甜圈" },
            { CharacterType.Coffee, "咖啡" }, { CharacterType.PaddlePop, "冰淇淋" },
            { CharacterType.Bacon, "培根" }, { CharacterType.Bread, "面包" },
            { CharacterType.Carrot, "胡萝卜" }, { CharacterType.Sushi, "寿司" },
            { CharacterType.Burger, "汉堡" }, { CharacterType.HotSauce, "辣酱" },
            { CharacterType.Ramen, "拉面" }, { CharacterType.Pineapple, "菠萝" },
            { CharacterType.BubbleTea, "珍珠奶茶" }, { CharacterType.Chips, "薯条" },
            { CharacterType.Chocolate, "巧克力" }, { CharacterType.Jelly, "果冻" },
            { CharacterType.Grapes, "葡萄" }, { CharacterType.SaltAndPepper, "胡椒盐" },
            { CharacterType.Fish, "鱼儿" }, { CharacterType.Coconut, "椰子" }
        };

        internal static string Get(CharacterType type) =>
            Names.TryGetValue(type, out string name) ? name : "未选择";

        internal static void FillGrid(List<CharacterType> grid)
        {
            grid.Clear();
            var gm = Singleton<GameManager>.Instance;
            // 跟随原版大厅的角色顺序，不读取已被选空的展示格或异色副本。
            if (gm && gm.characters != null)
                foreach (var character in gm.characters)
                {
                    if (!character) continue;
                    var type = character.characterType;
                    if (!Names.ContainsKey(type) || grid.Contains(type)) continue;
                    grid.Add(type);
                    if (!gm.characterNames.TryGetValue(type, out string key)) continue;
                    string text = LocalizationManager.GetTranslation(key, FixForRTL: false, overrideLanguage: "ChineseSimplified");
                    if (string.IsNullOrEmpty(text)) continue;
                    text = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]*>", "").Trim();
                    if (text.Length > 0 && text[0] >= '一' && text[0] <= '鿿') Names[type] = text;
                }
            foreach (var type in Names.Keys)
                if (!grid.Contains(type)) grid.Add(type);
        }
    }
}
