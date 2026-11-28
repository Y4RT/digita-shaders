using UnityEngine;

namespace GTShaderMod
{
    // ============================================================
    //  MENU THEME - change these values to restyle the whole menu.
    //  Colors are hex codes, like on a website.
    // ============================================================
    internal static class Theme
    {
        public struct Def
        {
            public string Name, Bg, Panel, Hover, Track, Accent, AccentDim, Text, Muted, OnAccent;
            public Def(string n, string bg, string panel, string hover, string track, string accent, string accentDim, string text, string muted, string onAccent)
            { Name = n; Bg = bg; Panel = panel; Hover = hover; Track = track; Accent = accent; AccentDim = accentDim; Text = text; Muted = muted; OnAccent = onAccent; }
        }

        // Add your own theme by copying a line here (colors are hex codes like on a website).
        public static readonly Def[] All =
        {
            new Def("Cyan",    "#07090D", "#0F141B", "#18202B", "#1E2733", "#00E5FF", "#0A5C66", "#E6EDF3", "#6E7B8B", "#041014"),
            new Def("Matrix",  "#030A05", "#0A140D", "#112419", "#17301F", "#00FF66", "#0B5E2E", "#D8FFE6", "#5E8A6E", "#021208"),
            new Def("Violet",  "#0A0710", "#141021", "#1E1833", "#2A2144", "#B26BFF", "#4B2A80", "#EEE6FF", "#8576A8", "#12041F"),
            new Def("Crimson", "#0D0708", "#1A0F11", "#281619", "#3A1F24", "#FF3B4E", "#7A1823", "#FFE8EA", "#A87078", "#1A0306"),
            new Def("Ice",     "#0B1015", "#141C24", "#1D2833", "#263441", "#9AD8FF", "#3B6F8F", "#F2F8FF", "#7E94A6", "#06131C"),
            new Def("Sunset",  "#100A08", "#1C1310", "#2B1D17", "#3A2820", "#FF9F43", "#7A4A1C", "#FFF0E0", "#A88A70", "#1A0D02"),
            new Def("Sakura",  "#100810", "#1D1019", "#2B1727", "#3A2034", "#FF7EB6", "#7A3A5C", "#FFEAF4", "#A87C96", "#1A0410"),
            new Def("Mono",    "#0A0A0A", "#151515", "#222222", "#2E2E2E", "#FFFFFF", "#5A5A5A", "#EDEDED", "#808080", "#0A0A0A"),
        };

        public static Color Background, Panel, PanelHover, Track, Accent, AccentDim, Text, TextMuted, TextOnAccent;

        public static string FontName = "Segoe UI";       // any font installed on Windows
        public static int FontSize = 13;
        public static int Radius = 8;                      // corner roundness

        public static string CurrentName = "Cyan";

        static Theme() { Apply(0); }

        public static void Apply(int index)
        {
            var d = All[Mathf.Clamp(index, 0, All.Length - 1)];
            CurrentName = d.Name;
            Background = Hex(d.Bg); Panel = Hex(d.Panel); PanelHover = Hex(d.Hover); Track = Hex(d.Track);
            Accent = Hex(d.Accent); AccentDim = Hex(d.AccentDim); Text = Hex(d.Text);
            TextMuted = Hex(d.Muted); TextOnAccent = Hex(d.OnAccent);
        }

        // ------------------------------------------------------------

        public static Color Hex(string hex)
        {
            ColorUtility.TryParseHtmlString(hex, out var c);
            return c;
        }

        static Texture2D NewTex(int w, int h)
        {
            return new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        // Rounded rectangle with optional 1px edge, used as a 9-sliced GUI background
        public static Texture2D Rounded(Color fill, Color edge, int r)
        {
            r = Mathf.Max(2, r);
            int s = r * 2 + 4;
            var t = NewTex(s, s);
            for (int y = 0; y < s; y++)
            for (int x = 0; x < s; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float cx = Mathf.Clamp(px, r, s - r), cy = Mathf.Clamp(py, r, s - r);
                float inner = r - Vector2.Distance(new Vector2(px, py), new Vector2(cx, cy));
                Color c = (edge.a > 0f && inner < 1.5f) ? edge : fill;
                c.a *= Mathf.Clamp01(inner);
                t.SetPixel(x, y, c);
            }
            t.Apply();
            return t;
        }

        // Thin horizontal bar centered in a 14px tall texture (slider track)
        public static Texture2D TrackTex(Color c)
        {
            const int w = 12, h = 14;
            var t = NewTex(w, h);
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                bool bar = y >= 5 && y <= 8;
                bool corner = (x == 0 || x == w - 1) && (y == 5 || y == 8);
                t.SetPixel(x, y, bar && !corner ? c : Color.clear);
            }
            t.Apply();
            return t;
        }

        public static Texture2D Circle(Color c, int size)
        {
            var t = NewTex(size, size);
            float center = size / 2f;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(center, center));
                var col = c;
                col.a *= Mathf.Clamp01(center - d);
                t.SetPixel(x, y, col);
            }
            t.Apply();
            return t;
        }
    }
}
