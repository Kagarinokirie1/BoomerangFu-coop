using UnityEngine;

namespace BoomerangFuOnline.UI
{
    internal static class CharacterPickerStyles
    {
        internal static GUIStyle Window, Panel, Title, Current, Hint, Cell, Selected, Action, Active, Danger, Primary;
        private static Font _font;

        internal static void EnsureBuilt()
        {
            if (Window?.normal.background && Cell.normal.background && Selected.normal.background) return;
            if (!_font)
            {
                _font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei" }, 15);
                if (_font) _font.hideFlags = HideFlags.HideAndDontSave;
            }
            Window = new GUIStyle { border = new RectOffset(10, 10, 10, 10) };
            Window.normal.background = Rounded(0x15171C, 10);
            Title = Label(18, 0xF0F2F5, FontStyle.Bold);
            Current = Label(14, 0xFFC94D, FontStyle.Bold);
            Hint = Label(12, 0xABB2BF);
            Cell = Button(0x272C36, 0x3B4659, 0x4B5A72, 0xE8EAEF);
            Selected = Button(0xFFC94D, 0xFFDB80, 0xE9AB3F, 0x28200E);
            Selected.fontStyle = FontStyle.Bold;
            Action = Row(Cell);
            Active = Row(Selected);
            Danger = Row(Button(0x43272F, 0x633541, 0x7E3F4A, 0xFFB6B6));
            Primary = Row(Button(0x986617, 0xB57919, 0x835615, 0xFFFFFF));
            Panel = new GUIStyle(Window) { padding = new RectOffset(10, 10, 34, 10) };
        }

        private static GUIStyle Row(GUIStyle style)
        {
            return new GUIStyle(style)
            {
                fixedHeight = 28, stretchWidth = true,
                margin = new RectOffset(3, 3, 3, 3),
                padding = new RectOffset(4, 4, 0, 0)
            };
        }

        private static GUIStyle Label(int size, int color, FontStyle weight = FontStyle.Normal)
        {
            var style = new GUIStyle
            {
                alignment = TextAnchor.MiddleLeft, font = _font ? _font : GUI.skin.font,
                fontSize = size, fontStyle = weight, clipping = TextClipping.Clip
            };
            style.normal.textColor = Tint(color);
            return style;
        }

        private static GUIStyle Button(int normal, int hover, int active, int text)
        {
            var style = Label(14, text);
            style.alignment = TextAnchor.MiddleCenter;
            style.border = new RectOffset(6, 6, 6, 6);
            style.normal.background = Rounded(normal, 6);
            style.hover.background = Rounded(hover, 6);
            style.active.background = Rounded(active, 6);
            style.hover.textColor = style.active.textColor = style.normal.textColor;
            return style;
        }

        private static Color Tint(int rgb) =>
            new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);

        private static Texture2D Rounded(int rgb, int radius)
        {
            int size = radius * 2 + 1;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp
            };
            var color = Tint(rgb);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    color.a = Mathf.Clamp01(radius + 0.5f - new Vector2(x - radius, y - radius).magnitude);
                    texture.SetPixel(x, y, color);
                }
            texture.Apply(false, true);
            return texture;
        }
    }
}
