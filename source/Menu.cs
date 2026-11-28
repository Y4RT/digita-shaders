using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;

namespace GTShaderMod
{
    // On-screen menu (shows on the PC monitor window, not inside the VR headset).
    // A floating sidebar that slides out from the left edge. Top-left has three dots like a Mac window
    // (red = close, yellow = shader on/off, green = save). Every tab has its own coloured dot.
    public partial class Plugin
    {
        float SideW => panelW > 0f ? Mathf.Clamp(panelW, 320f, 1200f) : 420f;   // sidebar width (text size never changes, only the room)
        float panelW, dragW0;
        const float SideMargin = 12f;     // gap between the sidebar and the screen edge
        const float NavRowH = 30f;

        internal ConfigEntry<int> themeIndex;
        internal ConfigEntry<bool> showFps;
        internal ConfigEntry<float> uiScale, panelXCfg, panelYCfg, panelHCfg, panelWCfg;
        float panelH, dragH0;   // panel height in screen pixels (0 = full height)
        float panelX, panelY, uiScaleLive = 1f;       // screen pixels / scale while dragging; saved to the .cfg when you let go
        bool panelDragging, panelResizing;
        Vector2 dragMouse0, rawMouse; float dragX0, dragY0, dragScale0;
        float UiS => 1f;   // text and controls are never scaled; resizing changes the panel width/height instead
        internal ConfigEntry<float> windowOpacity, animSpeed, dragSmooth;   // dragSmooth is unused now, kept so old config files still load

        bool menuOpen;
        Rect windowRect;                  // not used for drawing any more; Presets.cs still pokes its height
        int tab, pendingTab = -1;
        readonly string[] tabs = { "Effects", "Color", "Weather", "Sky", "World", "Camera", "Presets", "UI" };
        Color[] tabColors;

        float menuAnim;                   // 0 = closed, 1 = open (smoothed)
        Vector2 scroll;
        float contentH, savedUntil;
        float scrollViewH;                // visible height of the scrolling area (used to skip drawing off-screen rows)
        readonly Dictionary<object, float> anim = new Dictionary<object, float>();
        readonly Dictionary<string, string> upperCache = new Dictionary<string, string>();
        readonly object freecamAnimKey = new object();

        // key hint + FPS counter (text is rebuilt twice a second, not every frame)
        readonly string modLower = MODNAME.ToLowerInvariant();
        readonly string verLabel = "v" + VERSION;
        readonly StringBuilder hintSb = new StringBuilder(128);
        string hintText = "", keyLabel = "";
        Vector2 hintSize;
        bool hintDirty = true, lastShowHint, lastShowFps;
        float fpsAcc;
        int fpsFrames;

        static readonly Color[] TrafficCols = { new Color(1f, 0.373f, 0.341f), new Color(1f, 0.741f, 0.18f), new Color(0.157f, 0.784f, 0.251f) };
        static readonly string[] TrafficGlyph = { "\u00d7", "\u2013", "+" };

        bool prevCursorVisible;
        CursorLockMode prevCursorLock;

        bool stylesBuilt;
        int themeApplied = -1;
        Font font;
        Texture2D circleTex, capsuleTex;
        GUIStyle sHint, sStatusOk, sSmall, sSmallR, sSide, sShadow, sTitle, sH1, sLabel, sMuted, sValue, sSection, sGlyph,
                 sNavOn, sNavHover, sNavText, sNavTextOn, sSeg, sSegOn,
                 sTab, sTabOn, sButton, sTag, sTagOn, sDrop, sDropItem, sDropItemOn, sInput;

        void BindUiConfig()
        {
            themeIndex    = B("UI", "Theme", 0, "Menu theme number (0 = Cyan, see the UI tab)");
            windowOpacity = B("UI", "Window Opacity", 0.96f, "0.5 - 1");
            animSpeed     = B("UI", "Animation Speed", 1f, "Sidebar slide speed");
            dragSmooth    = B("UI", "Drag Smoothing", 0.6f, "Not used any more");
            showFps       = B("UI", "Show FPS", true, "FPS counter next to the key hint");
            uiScale       = B("UI", "Menu Size", 1f, "Size of the menu panel (0.6 - 1.6). Drag the corner grip or use the UI tab slider");
            panelXCfg     = B("UI", "Panel X", 0f, "Menu panel offset from its default spot, in pixels (drag the title area to move it)");
            panelYCfg     = B("UI", "Panel Y", 0f, "Menu panel offset from its default spot, in pixels");
            panelWCfg     = B("UI", "Panel Width", 0f, "Menu panel width in pixels (0 = default 420). Drag the bottom-right corner left or right");
            panelW = panelWCfg.Value;
            panelHCfg     = B("UI", "Panel Height", 0f, "Menu panel height in pixels (0 = full screen height). Drag the bottom-right corner up or down");
            panelH = panelHCfg.Value;
            panelX = panelXCfg.Value; panelY = panelYCfg.Value; uiScaleLive = uiScale.Value;
        }

        void ToggleMenu()
        {
            menuOpen = !menuOpen;
            PlaySfx(menuOpen ? Sfx.Open : Sfx.Close);
            if (menuOpen)
            {
                prevCursorVisible = Cursor.visible;
                prevCursorLock = Cursor.lockState;
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
            else
            {
                GUI.FocusControl("");
                Keys.Typing = false;
                presetDropdown = false;
                Cursor.visible = prevCursorVisible;
                Cursor.lockState = prevCursorLock;
                Config.Save();
            }
        }

        // Called every frame from Update(): smooths the slide in/out
        void UpdateMenuAnim()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            float target = menuOpen ? 1f : 0f;
            float k = 1f - Mathf.Exp(-11f * animSpeed.Value * dt);
            menuAnim = Mathf.Lerp(menuAnim, target, k);
            if (Mathf.Abs(menuAnim - target) < 0.003f) menuAnim = target;

            // Esc closes the sidebar (not while typing in a text box, not during the loading screen)
            if (menuOpen && (introDone || !showIntro.Value) && Keys.Down(KeyCode.Escape)) ToggleMenu();

            UpdateHintText();
        }

        // FPS is averaged over half a second; the hint string is only rebuilt then (or when a toggle changes)
        void UpdateHintText()
        {
            fpsAcc += Time.unscaledDeltaTime;
            fpsFrames++;
            bool changed = showHint.Value != lastShowHint || showFps.Value != lastShowFps;
            if (fpsAcc < 0.5f && !changed && hintText.Length > 0) return;
            if (fpsAcc < 0.5f && !changed && !showHint.Value && !showFps.Value) return;

            int fps = fpsAcc > 0f ? Mathf.RoundToInt(fpsFrames / fpsAcc) : 0;
            float frameMs = fpsFrames > 0 ? fpsAcc / fpsFrames * 1000f : 0f;
            if (fpsFrames > 0)
            {
                double toMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency / fpsFrames;
                modMs = (float)(modTicks * toMs);
                uiMs = (float)(uiTicks * toMs);
                if (menuOpen && menuAnim >= 1f) uiMsOpen = uiMs;
            }
            modTicks = 0; uiTicks = 0;
            fpsAcc = 0f; fpsFrames = 0;
            lastShowHint = showHint.Value; lastShowFps = showFps.Value;

            hintSb.Length = 0;
            if (showHint.Value)
                hintSb.Append(modLower).Append(' ').Append(VERSION)
                      .Append("   \u00b7   ").Append(menuKey.Value.MainKey).Append(" menu")
                      .Append("   \u00b7   ").Append(freecamKey.Value.MainKey).Append(" freecam");
            if (showFps.Value)
            {
                if (hintSb.Length > 0) hintSb.Append("   \u00b7   ");
                hintSb.Append(fps).Append(" fps  ").Append(frameMs.ToString("0.0")).Append(" ms");
            }
            hintText = hintSb.ToString();
            keyLabel = menuKey.Value.MainKey.ToString();
            hintDirty = true;
        }

        // Click on mouse-DOWN (feels instant, and never misses at low frame rates)
        static bool Press(Rect r)
        {
            var ev = Event.current;
            if (ev.type == EventType.MouseDown && ev.button == 0 && r.Contains(ev.mousePosition)) { ev.Use(); return true; }
            return false;
        }

        // Same, for controls inside the scrolling area: only when the mouse is really over the visible part
        bool PressView(Rect r)
        {
            var m = Event.current.mousePosition;
            if (m.y < scroll.y || m.y > scroll.y + scrollViewH) return false;
            return Press(r);
        }

        // True if a row inside the scrolling area is on screen (off-screen rows skip their custom drawing)
        bool Visible(Rect r) { return r.yMax >= scroll.y - 4f && r.y <= scroll.y + scrollViewH + 4f; }

        static string Up(string s, Dictionary<string, string> cache)
        {
            string u;
            if (!cache.TryGetValue(s, out u)) { u = s.ToUpperInvariant(); cache[s] = u; }
            return u;
        }

        // ---------------- Styles ----------------
        static RectOffset Ro(int a) => new RectOffset(a, a, a, a);
        static Color Wh(float a) => new Color(1f, 1f, 1f, a);

        GUIStyle Style(Texture2D bg, Color text, int size = 0,
                       TextAnchor align = TextAnchor.MiddleLeft, FontStyle fs = FontStyle.Normal)
        {
            var s = new GUIStyle
            {
                font = font,
                fontSize = size > 0 ? size : Theme.FontSize,
                alignment = align,
                fontStyle = fs,
                padding = new RectOffset(8, 8, 5, 5),
                margin = new RectOffset(2, 2, 2, 2),
                wordWrap = false
            };
            s.normal.textColor = s.hover.textColor = s.active.textColor = text;
            if (bg != null)
            {
                s.normal.background = s.hover.background = s.active.background = bg;
                s.border = Ro(Theme.Radius + 2);
            }
            return s;
        }

        static Texture2D MakeCircle(int size)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            float c = size * 0.5f, rad = c - 2f;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(c, c));
                t.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01((rad - d) / 2.5f + 0.5f)));
            }
            t.Apply();
            return t;
        }

        // Pill-shaped texture, stretched to a fixed-size switch / swatch in a single draw
        static Texture2D MakeCapsule(int w, int h)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            float r = h * 0.5f, rad = r - 1f;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float px = Mathf.Clamp(x + 0.5f, r, w - r);
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(px, r));
                t.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01((rad - d) / 2f + 0.5f)));
            }
            t.Apply();
            return t;
        }

        void Capsule(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, c.a * old.a);
            GUI.DrawTexture(r, capsuleTex);
            GUI.color = old;
        }

        void BuildStyles()
        {
            hintDirty = true;
            try { font = Font.CreateDynamicFontFromOSFont(new[] { Theme.FontName, "Segoe UI", "Arial" }, Theme.FontSize); }
            catch { font = null; }

            if (circleTex == null) circleTex = MakeCircle(64);
            if (capsuleTex == null) capsuleTex = MakeCapsule(88, 44);

            tabColors = new[]
            {
                Theme.Hex("#5E5CE6"),   // Effects  - indigo
                Theme.Hex("#FF9F0A"),   // Color    - orange
                Theme.Hex("#64D2FF"),   // Weather  - sky blue
                Theme.Hex("#BF5AF2"),   // Sky      - purple
                Theme.Hex("#30D158"),   // World    - green
                Theme.Hex("#FF375F"),   // Camera   - pink
                Theme.Hex("#FFD60A"),   // Presets  - yellow
                Theme.Hex("#8E8E93"),   // UI       - grey
            };

            var r = Theme.Radius;
            var btn    = Theme.Rounded(Wh(0.08f), Color.clear, r);
            var hover  = Theme.Rounded(Wh(0.15f), Color.clear, r);
            var accent = Theme.Rounded(Theme.Accent, Color.clear, r);

            // sidebar panel + its soft shadow
            sSide = new GUIStyle { border = Ro(16) };
            sSide.normal.background = Theme.Rounded(Theme.Panel, Wh(0.10f), 14);
            sShadow = new GUIStyle { border = Ro(16) };
            sShadow.normal.background = Theme.Rounded(Color.black, Color.clear, 14);

            // key hint (top-left pill)
            sHint = Style(Theme.Rounded(new Color(0f, 0f, 0f, 0.5f), Color.clear, r), Wh(0.9f), 12);
            sHint.padding = new RectOffset(10, 10, 6, 6);

            // text
            sTitle    = Style(null, Theme.Text, 20, TextAnchor.MiddleLeft, FontStyle.Bold);
            sTitle.padding = new RectOffset(0, 0, 0, 0);
            sH1       = Style(null, Theme.Text, 22, TextAnchor.MiddleLeft, FontStyle.Bold);
            sH1.padding = new RectOffset(2, 2, 2, 4);
            sSmall    = Style(null, Theme.TextMuted, 11);
            sSmall.padding = new RectOffset(0, 0, 0, 0);
            sSmallR   = new GUIStyle(sSmall) { alignment = TextAnchor.MiddleRight };
            sGlyph    = Style(null, new Color(0f, 0f, 0f, 0.6f), 11, TextAnchor.MiddleCenter, FontStyle.Bold);
            sGlyph.padding = new RectOffset(0, 0, 0, 0);
            sLabel    = Style(null, Theme.Text);
            sLabel.fixedHeight = 26;
            sLabel.padding = new RectOffset(2, 4, 0, 0);
            sStatusOk = Style(null, Theme.Accent, Theme.FontSize - 1);
            sMuted    = Style(null, Theme.TextMuted, Theme.FontSize - 2);
            sMuted.wordWrap = true;
            sMuted.padding = new RectOffset(2, 2, 3, 3);
            sValue    = Style(null, Theme.TextMuted, Theme.FontSize - 1, TextAnchor.MiddleRight);
            sValue.fixedHeight = 26;
            sValue.padding = new RectOffset(0, 2, 0, 0);
            sSection  = Style(null, Theme.TextMuted, 11, TextAnchor.MiddleLeft, FontStyle.Bold);
            sSection.padding = new RectOffset(2, 2, 2, 4);

            // sidebar navigation rows
            sNavOn    = Style(Theme.Rounded(Wh(0.11f), Color.clear, r), Theme.Text);
            sNavHover = Style(Theme.Rounded(Wh(0.05f), Color.clear, r), Theme.Text);
            sNavText  = Style(null, Wh(0.72f) * Theme.Text, Theme.FontSize + 1);
            sNavText.padding = new RectOffset(0, 0, 0, 0);
            sNavTextOn = Style(null, Theme.Text, Theme.FontSize + 1, TextAnchor.MiddleLeft, FontStyle.Bold);
            sNavTextOn.padding = new RectOffset(0, 0, 0, 0);

            // segmented control text
            sSeg   = Style(null, Theme.TextMuted, 12, TextAnchor.MiddleCenter, FontStyle.Bold);
            sSeg.padding = new RectOffset(0, 0, 0, 0);
            sSegOn = Style(null, Theme.Text, 12, TextAnchor.MiddleCenter, FontStyle.Bold);
            sSegOn.padding = new RectOffset(0, 0, 0, 0);

            // buttons (also used by Presets.cs)
            sButton = Style(btn, Theme.Text, 0, TextAnchor.MiddleCenter);
            sButton.hover.background = hover;
            sButton.active.background = accent;
            sButton.active.textColor = Theme.TextOnAccent;

            sTab = Style(btn, Theme.TextMuted, Theme.FontSize - 1, TextAnchor.MiddleCenter);
            sTab.hover.background = hover;
            sTab.hover.textColor = Theme.Text;
            sTabOn = Style(accent, Theme.TextOnAccent, Theme.FontSize - 1, TextAnchor.MiddleCenter, FontStyle.Bold);

            sTag = Style(btn, Theme.Text, Theme.FontSize - 1, TextAnchor.MiddleCenter, FontStyle.Bold);
            sTag.hover.background = hover;
            sTag.padding = new RectOffset(12, 12, 3, 3);
            sTag.fixedHeight = 24;
            sTagOn = Style(accent, Theme.TextOnAccent, Theme.FontSize - 1, TextAnchor.MiddleCenter, FontStyle.Bold);
            sTagOn.padding = new RectOffset(12, 12, 3, 3);
            sTagOn.fixedHeight = 24;

            // preset dropdown + text box
            sDrop = Style(Theme.Rounded(Wh(0.05f), Wh(0.09f), r), Theme.Text);
            sDrop.padding = new RectOffset(8, 8, 6, 8);
            sDrop.margin = new RectOffset(0, 0, 4, 6);
            sDropItem = Style(null, Theme.Text, Theme.FontSize, TextAnchor.MiddleLeft);
            sDropItem.padding = new RectOffset(10, 8, 4, 4);
            sDropItem.hover.background = hover;
            sDropItemOn = Style(accent, Theme.TextOnAccent, Theme.FontSize, TextAnchor.MiddleLeft, FontStyle.Bold);
            sDropItemOn.padding = new RectOffset(10, 8, 4, 4);
            sInput = Style(Theme.Rounded(new Color(0f, 0f, 0f, 0.35f), Wh(0.12f), r), Theme.Text, 0, TextAnchor.MiddleLeft);
            sInput.padding = new RectOffset(10, 10, 4, 4);
            sInput.clipping = TextClipping.Clip;
            sInput.focused.background = Theme.Rounded(new Color(0f, 0f, 0f, 0.35f), Theme.Accent, r);
            sInput.focused.textColor = Theme.Text;
            GUI.skin.settings.cursorColor = Theme.Accent;
        }

        // ---------------- Small drawing helpers (all respect the current GUI.color alpha) ----------------
        void Fill(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, c.a * old.a);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = old;
        }

        void Dot(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, c.a * old.a);
            GUI.DrawTexture(r, circleTex);
            GUI.color = old;
        }

        // Fully rounded bar (horizontal by default). Caps are drawn as halves so see-through colours don't double up.
        void Pill(Rect r, Color c, bool vertical = false)
        {
            if (r.width <= 0.5f || r.height <= 0.5f) return;
            var old = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, c.a * old.a);
            if (!vertical)
            {
                if (r.width <= r.height) GUI.DrawTexture(r, circleTex);
                else
                {
                    float h = r.height, hh = h * 0.5f;
                    GUI.DrawTextureWithTexCoords(new Rect(r.x, r.y, hh, h), circleTex, new Rect(0f, 0f, 0.5f, 1f));
                    GUI.DrawTextureWithTexCoords(new Rect(r.xMax - hh, r.y, hh, h), circleTex, new Rect(0.5f, 0f, 0.5f, 1f));
                    GUI.DrawTexture(new Rect(r.x + hh, r.y, r.width - h, h), Texture2D.whiteTexture);
                }
            }
            else
            {
                if (r.height <= r.width) GUI.DrawTexture(r, circleTex);
                else
                {
                    float w = r.width, hw = w * 0.5f;
                    GUI.DrawTextureWithTexCoords(new Rect(r.x, r.y, w, hw), circleTex, new Rect(0f, 0.5f, 1f, 0.5f));
                    GUI.DrawTextureWithTexCoords(new Rect(r.x, r.yMax - hw, w, hw), circleTex, new Rect(0f, 0f, 1f, 0.5f));
                    GUI.DrawTexture(new Rect(r.x, r.y + hw, w, r.height - w), Texture2D.whiteTexture);
                }
            }
            GUI.color = old;
        }

        // Smoothly moves a stored number toward a target (used for switch knobs etc). Only steps on Repaint.
        float Anim(object key, float target, float speed = 8f)
        {
            float cur;
            if (!anim.TryGetValue(key, out cur)) cur = target;
            if (Event.current.type == EventType.Repaint)
            {
                cur = Mathf.MoveTowards(cur, target, Time.unscaledDeltaTime * speed);
                anim[key] = cur;
            }
            return cur;
        }

        // ---------------- Drawing ----------------
        float SidebarX() { return Mathf.Lerp(-SideW - 30f, SideMargin, menuAnim); }

        void OnGUI()
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            OnGUIInner();
            uiTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }

        void OnGUIInner()
        {
            rawMouse = Event.current.mousePosition;   // screen-space GUI position (before the menu's own scaling is applied)
            // (re)build styles when the theme changes - only on Layout so Layout and Repaint always agree
            if (Event.current.type == EventType.Layout && (!stylesBuilt || themeApplied != themeIndex.Value))
            {
                CrumbOnce("OnGUI: building styles");
                Theme.Apply(themeIndex.Value);
                themeApplied = themeIndex.Value;
                BuildStyles();
                BuildIntroStyles();
                stylesBuilt = true;
            }
            if (!stylesBuilt) return;

            CrumbOnce("OnGUI: styles built");
            if (DrawIntro()) return;
            CrumbOnce("OnGUI: intro finished/skipped");

            // a tab click is applied at the start of the next Layout so the controls always match
            if (Event.current.type == EventType.Layout && pendingTab >= 0)
            {
                tab = pendingTab;
                pendingTab = -1;
                scroll = Vector2.zero;
            }

            if (!panelResizing) uiScaleLive = uiScale.Value;
            DrawStormOverlay();
            DrawHandle();
            DrawHint();
            if (menuAnim <= 0.002f) { Keys.Typing = false; return; }
            var om = GUI.matrix;
            GUI.matrix = om * Matrix4x4.Scale(new Vector3(UiS, UiS, 1f));
            try { DrawSidebar(); } finally { GUI.matrix = om; }
        }

        // Small pill on the left edge that hints "pull me out". Clickable whenever the mouse is free.
        void DrawHandle()
        {
            float vis = 1f - menuAnim;
            if (vis <= 0.01f) return;
            if (streamActive && streamHideOverlay.Value) return;
            var ev = Event.current;
            float H = Screen.height;
            var hit = new Rect(0f, H * 0.5f - 60f, 26f, 120f);
            bool near = hit.Contains(ev.mousePosition);
            if (Press(hit)) ToggleMenu();
            if (ev.type != EventType.Repaint) return;

            float w = near ? 6f : 4f, h = near ? 64f : 44f;
            var old = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, vis);
            Pill(new Rect(5f, H * 0.5f - h * 0.5f, w, h), Wh(near ? 0.6f : 0.25f), true);
            GUI.color = old;
        }

        void DrawHint()
        {
            if (streamActive && streamHideOverlay.Value && !menuOpen) return;   // Stream mode: keep the pill off stream
            bool status = ShowStatus || perfRunning;
            if (hintText.Length == 0 && !status) return;
            string text = hintText;
            Vector2 size;
            if (status)
            {
                text += (text.Length > 0 ? "\n" : "") + (perfRunning ? perfLabel : statusText);
                size = sHint.CalcSize(new GUIContent(text));
            }
            else
            {
                if (hintDirty || hintSize.x <= 0f) { hintSize = sHint.CalcSize(new GUIContent(text)); hintDirty = false; }
                size = hintSize;
            }
            float hx = Mathf.Max(12f, (SidebarX() + SideW) * UiS + panelX + 12f);   // stay clear of the sidebar
            GUI.Label(new Rect(hx, 12f, size.x, size.y), text, sHint);
        }

        void TrafficClick(int i)
        {
            if (i == 0) ToggleMenu();
            else if (i == 1) { enabledCfg.Value = !enabledCfg.Value; PlaySfx(enabledCfg.Value ? Sfx.On : Sfx.Off); }
            else { Config.Save(); savedUntil = Time.unscaledTime + 1.6f; PlaySfx(Sfx.Click); }
        }

        void DrawSidebar()
        {
            var ev = Event.current;
            float a = menuAnim;
            float s = UiS;
            float fullH = Screen.height / s - SideMargin * 2f;                     // full-height panel, in menu units
            float hv = panelH > 0f ? Mathf.Clamp(panelH / s, Mathf.Min(300f, fullH), fullH) : fullH;
            if (menuAnim >= 0.99f)   // keep the whole panel on screen vertically, and its title reachable sideways
            {
                panelX = Mathf.Clamp(panelX, 100f - SideW * s - SideMargin * s, Screen.width - 100f - SideMargin * s);
                float minY = -SideMargin * s, maxY = Screen.height - (hv + SideMargin) * s;
                panelY = maxY > minY ? Mathf.Clamp(panelY, minY, maxY) : minY;
            }
            var rect = new Rect(SidebarX() + panelX / s, SideMargin + panelY / s, SideW, hv);
            var old = GUI.color;

            // soft shadow, then the panel
            if (ev.type == EventType.Repaint)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.16f * a);
                sShadow.Draw(new Rect(rect.x - 10f, rect.y - 4f, rect.width + 20f, rect.height + 20f), GUIContent.none, false, false, false, false);
                GUI.color = new Color(1f, 1f, 1f, a * Mathf.Clamp(windowOpacity.Value, 0.4f, 1f));
                sSide.Draw(rect, GUIContent.none, false, false, false, false);
            }
            GUI.color = new Color(1f, 1f, 1f, a);

            // ---- traffic lights ----
            float x0 = rect.x + 22f, y0 = rect.y + 20f;
            var group = new Rect(x0 - 6f, y0 - 8f, 70f, 28f);
            bool groupHover = group.Contains(ev.mousePosition);
            int hot = -1;
            for (int i = 0; i < 3; i++)
            {
                var d = new Rect(x0 + i * 20f, y0, 12f, 12f);
                var hit = new Rect(d.x - 4f, d.y - 8f, 20f, 28f);
                if (hit.Contains(ev.mousePosition)) hot = i;
                if (Press(hit)) TrafficClick(i);
                if (ev.type == EventType.Repaint)
                {
                    Color c = TrafficCols[i];
                    if (i == 1 && !enabledCfg.Value) c = Wh(0.22f);   // yellow goes grey while the shader is off
                    Dot(d, c);
                    if (groupHover) GUI.Label(new Rect(d.x - 4f, d.y - 4f, 20f, 20f), TrafficGlyph[i], sGlyph);
                }
            }
            if (ev.type == EventType.Repaint)
            {
                string lbl = hot == 0 ? "Close"
                           : hot == 1 ? (enabledCfg.Value ? "Turn shader off" : "Turn shader on")
                           : hot == 2 ? "Save settings"
                           : (Time.unscaledTime < savedUntil ? "Saved" : "");
                if (lbl.Length > 0) GUI.Label(new Rect(x0 + 72f, y0 - 2f, 200f, 16f), lbl, sSmall);
                GUI.Label(new Rect(rect.xMax - 22f - 80f, y0 - 2f, 80f, 16f), keyLabel, sSmallR);
            }

            // ---- title + preset tag ----
            GUI.Label(new Rect(rect.x + 22f, rect.y + 46f, 200f, 28f), modLower, sTitle);
            GUI.Label(new Rect(rect.x + 22f, rect.y + 74f, 200f, 14f), verLabel, sSmall);

            GUILayout.BeginArea(new Rect(rect.xMax - 22f - 170f, rect.y + 48f, 170f, 26f));
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            DrawPresetTag();
            GUILayout.EndHorizontal();
            GUILayout.EndArea();

            // ---- drag the title area to move the panel; drag the corner grip to resize it ----
            var head = new Rect(rect.x, rect.y, rect.width, 98f);
            if (Press(head)) { panelDragging = true; dragMouse0 = rawMouse; dragX0 = panelX; dragY0 = panelY; }
            var grip = new Rect(rect.xMax - 28f, rect.yMax - 28f, 28f, 28f);
            if (Press(grip)) { panelResizing = true; dragMouse0 = rawMouse; dragW0 = SideW; dragH0 = hv * s; }
            if (panelDragging)
            {
                if (ev.rawType == EventType.MouseUp) { panelDragging = false; panelXCfg.Value = panelX; panelYCfg.Value = panelY; }
                else { panelX = dragX0 + (rawMouse.x - dragMouse0.x); panelY = dragY0 + (rawMouse.y - dragMouse0.y); }
            }
            if (panelResizing)
            {
                if (ev.rawType == EventType.MouseUp) { panelResizing = false; panelHCfg.Value = panelH; panelWCfg.Value = panelW; }
                else
                {
                    panelH = Mathf.Max(200f, dragH0 + (rawMouse.y - dragMouse0.y));   // up/down changes the height, left/right changes the size
                    panelW = Mathf.Clamp(dragW0 + (rawMouse.x - dragMouse0.x), 320f, 1200f);
                }
            }
            if (ev.type == EventType.Repaint)
            {
                for (int g = 0; g < 3; g++) Dot(new Rect(rect.xMax - 12f - g * 6f, rect.yMax - 12f, 3f, 3f), Wh(0.3f));
                for (int g = 0; g < 2; g++) Dot(new Rect(rect.xMax - 12f - g * 6f, rect.yMax - 18f, 3f, 3f), Wh(0.3f));
                Dot(new Rect(rect.xMax - 12f, rect.yMax - 24f, 3f, 3f), Wh(0.3f));
            }

            // ---- navigation: one row per tab, each with its own coloured dot ----
            float ny = rect.y + 102f;
            for (int i = 0; i < tabs.Length; i++)
                NavRow(new Rect(rect.x + 12f, ny + i * NavRowH, rect.width - 24f, NavRowH - 2f), i);

            float divY = ny + tabs.Length * NavRowH + 6f;
            if (ev.type == EventType.Repaint) Fill(new Rect(rect.x + 22f, divY, rect.width - 44f, 1f), Wh(0.08f));

            // ---- scrolling content ----
            var content = new Rect(rect.x + 22f, divY + 10f, rect.width - 44f, rect.yMax - divY - 22f);
            scrollViewH = content.height;
            GUILayout.BeginArea(content);
            if (ev.type == EventType.Layout) typingNow = false;
            scroll = GUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUIStyle.none, GUIStyle.none);

            DrawPresetDropdown();
            GUILayout.Label(tabs[tab], sH1);
            switch (tab)
            {
                case 0: DrawEffects(); break;
                case 1: DrawColor(); break;
                case 2: DrawWeather(); break;
                case 3: DrawSky(); break;
                case 4: DrawWorld(); break;
                case 5: DrawCamera(); break;
                case 6: DrawPresets(); break;
                case 7: DrawUI(); break;
            }
            GUILayout.Space(24f);
            Rect endR = GUILayoutUtility.GetRect(1f, 1f);
            if (ev.type == EventType.Repaint) contentH = endR.yMax;

            GUILayout.EndScrollView();
            GUILayout.EndArea();

            // thin scroll indicator
            float viewH = content.height;
            if (ev.type == EventType.Repaint && contentH > viewH + 1f)
            {
                float th = Mathf.Max(30f, viewH * viewH / contentH);
                float ty = content.y + (viewH - th) * Mathf.Clamp01(scroll.y / (contentH - viewH));
                Pill(new Rect(rect.xMax - 10f, ty, 3f, th), Wh(0.25f), true);
            }

            Keys.Typing = menuOpen && typingNow;
            GUI.color = old;
        }

        void NavRow(Rect row, int i)
        {
            var ev = Event.current;
            bool on = i == tab;
            if (Press(row)) { pendingTab = i; PlaySfx(Sfx.Tab); }
            if (ev.type != EventType.Repaint) return;

            if (on) sNavOn.Draw(row, GUIContent.none, false, false, false, false);
            else if (row.Contains(ev.mousePosition)) sNavHover.Draw(row, GUIContent.none, false, false, false, false);

            Color c = tabColors[i];
            float cy = row.center.y;
            if (on) Dot(new Rect(row.x + 9f, cy - 8f, 16f, 16f), new Color(c.r, c.g, c.b, 0.28f));
            Dot(new Rect(row.x + 12f, cy - 5f, 10f, 10f), c);
            GUI.Label(new Rect(row.x + 36f, row.y, row.width - 44f, row.height), tabs[i], on ? sNavTextOn : sNavText);
        }

        // ---------------- Tabs ----------------
        void DrawEffects()
        {
            Toggle("Shader enabled", enabledCfg);

            Section("Post-processing");
            GUILayout.Label("Status: " + postFxStatus, postFxActive ? sStatusOk : sMuted);
            Toggle("Use shader bundle", useBundle);
            if (!postFxActive)
                GUILayout.Label("Bloom, color and lens effects need the 'gtshader' file.", sMuted);

            Section("Bloom");
            Slider("Intensity", bloomIntensity, 0f, 10f);
            Slider("Threshold", bloomThreshold, 0f, 2f);
            Slider("Scatter", bloomScatter, 0f, 1f);
            ColorRow("Glow color", bloomTint);

            Section("Lens");
            Slider("Vignette", vignetteIntensity, 0f, 1f);
            Slider("Chromatic aberration", chromaticAberration, 0f, 1f);
            Slider("Film grain", filmGrain, 0f, 1f);

            Section("Depth of field");
            Toggle("Blur the distance", dofEnabled);
            Slider("Start (m)", dofStart, 0f, 100f, "0");
            Slider("Full blur (m)", dofEnd, 5f, 300f, "0");
            Slider("Max blur", dofRadius, 1f, 8f);
            GUILayout.Label("Status: " + DofStatus(), sMuted);

            Section("Motion blur");
            Toggle("Motion blur", mbEnabled);
            Slider("Intensity", mbIntensity, 0f, 1f);
            GUILayout.Label("Can feel uncomfortable in VR - try it on the monitor first.", sMuted);
        }

        void DrawColor()
        {
            Section("Grading");
            Slider("Exposure", exposure, -2f, 2f);
            Slider("Contrast", contrast, -100f, 100f, "0");
            Slider("Saturation", saturation, -100f, 100f, "0");
            Slider("Hue shift", hueShift, -180f, 180f, "0");
            Toggle("ACES tonemapping", acesTonemap);

            Section("White balance");
            Slider("Temperature", temperature, -100f, 100f, "0");
            Slider("Tint", wbTint, -100f, 100f, "0");

            Section("Split toning");
            Toggle("Split toning", splitEnabled);
            ColorRow("Shadows", splitShadows);
            ColorRow("Highlights", splitHighlights);
            Slider("Balance", splitBalance, -100f, 100f, "0");

            Section("Screen filter");
            ColorRow("Filter color", colorFilter);
        }

        void DrawWeather()
        {
            Section("Rain");
            Toggle("Rain", rainEnabled);
            Slider("Amount", rainAmount, 0f, 1f);
            ColorRow("Rain color", rainColor);
            Toggle("Splashes (rain & snow hit surfaces)", splashEnabled);
            Slider("Puddles", puddleAmount, 0f, 1f);
            if (puddleAmount.Value > 0.001f && !worldFxReady)
                GUILayout.Label("Puddles need the updated 'gtshader' file (see README).", sMuted);

            Section("Snow");
            Toggle("Snow", snowEnabled);
            Slider("Amount", snowAmount, 0f, 1f);

            Section("Thunderstorm");
            Toggle("Thunderstorm", stormEnabled);
            Slider("Intensity", stormIntensity, 0f, 1f);
            Slider("Lightning rate", stormFrequency, 0f, 1f);
            Slider("Flash brightness", stormBrightness, 0f, 1f);
            Slider("Darkness", stormDarkness, 0f, 1f);
            Toggle("Show lightning bolts", stormBolts);
            Toggle("Storm clouds", cloudsEnabled);
            Slider("Cloud density", cloudDensity, 0f, 1f);
            Slider("Storm direction", cloudDirection, 0f, 360f, "0");
            Slider("Cloud size", cloudSize, 0.15f, 1f);
            ColorRow("Cloud color", cloudColor);
            ColorRow("Lightning color", lightningColor);
            Toggle("Rain & thunder sound", weatherSound);
            Slider("Sound volume", weatherVolume, 0f, 1f);
            if (GUILayout.Button("Strike now", sButton, GUILayout.Height(30)))
            {
                PlaySfx(Sfx.Click);
                StrikeNow();
            }
            if (!postFxActive)
                GUILayout.Label("Without the 'gtshader' file the flash is a simple screen tint.", sMuted);

            Section("Fog");
            GUILayout.Label("World shader: " + worldStatus, worldFxReady ? sStatusOk : sMuted);
            Toggle("Fog", fogEnabled);
            Slider("Density", fogDensity, 0f, 0.1f, "0.000");
            Slider("Start distance", fogStart, 0f, 100f, "0");
            Slider("Ground fog", fogHeightFalloff, 0f, 0.5f);
            Slider("Ground height", fogBaseHeight, -30f, 60f, "0");
            Slider("Sky fog", fogSky, 0f, 1f);
            Slider("Sun glow", fogSunGlow, 0f, 1f);
            ColorRow("Fog color", fogColor);

            if (rainPS == null)
                GUILayout.Label("Rain/snow unavailable (no particle shader found - check the log)", sMuted);
        }

        void DrawWorld()
        {
            Section("World shader");
            GUILayout.Label("Status: " + worldStatus, worldFxReady ? sStatusOk : sMuted);
            if (!worldFxReady)
                GUILayout.Label("Gloss, wetness, AO and fog need the updated 'gtshader' file (see README).", sMuted);

            Section("Performance");
            Choice("Level", perfLevel, new[] { "High", "Mid", "VR" });
            GUILayout.Label("VR = aims for 72 fps: cheaper reflections and rain, shorter effect range, no DOF / motion blur / grain / chromatic.", sMuted);

            Section("Glossy surfaces");
            Toggle("Gloss", glossEnabled);
            Slider("Strength", glossiness, 0f, 1f);
            Slider("Shininess", glossShine, 4f, 256f, "0");
            Slider("Mirror look", glossMirror, 0f, 1f);
            Slider("Edge reflection", glossFresnel, 0f, 1f);
            Slider("Wetness", wetness, 0f, 1f);
            Toggle("Debug: show normals", glossDebug);

            Section("Ambient occlusion");
            Toggle("Corner shadows", aoEnabled);
            Slider("Amount", aoAmount, 0f, 1f);
            Slider("Radius (m)", aoRadius, 0.1f, 3f);

            Section("Lighting");
            Toggle("Adjust lighting", lightingEnabled);
            Slider("Sun intensity", sunIntensity, 0f, 3f);
            ColorRow("Sun tint", sunTint);
            Slider("Ambient light", ambientIntensity, 0f, 3f);
            Slider("Shadow strength", shadowStrength, 0f, 1f);
            GUILayout.Label("The map's own shaders may ignore some of these.", sMuted);

            Section("Quality");
            Toggle("Override quality", qualityEnabled);
            Slider("Render scale", renderScaleCfg, 0.5f, 1.5f);
            Choice("MSAA", msaaCfg, new[] { "Off", "2x", "4x", "8x" });
            Slider("Shadow distance", shadowDistanceCfg, 10f, 150f, "0");
            Toggle("Soft shadows", softShadowsCfg);
            Toggle("HDR (better bloom)", hdrCfg);
            Toggle("Sharp textures", anisoCfg);
            GUILayout.Label("Higher quality costs frame rate. Watch your FPS in VR.", sMuted);
        }

        void DrawCamera()
        {
            Section("Freecam");
            if (Switch("Freecam", freecamOn, freecamAnimKey))
            { SetFreecam(!freecamOn); PlaySfx(freecamOn ? Sfx.On : Sfx.Off); }
            Slider("Speed", freecamSpeed, 1f, 30f, "0.0");
            GUILayout.Label(roomBlocked ? "Only works before joining a room (e.g. in the stump)." : "Ready - you're not in a room.", sMuted);
            GUILayout.Label("Right mouse: look   WASD: fly   E/Q: up/down", sMuted);
            GUILayout.Label("Shift: fast   Alt: slow", sMuted);

            Section("Debug");
            if (GUILayout.Button("Run diagnostics (writes to log)", sButton, GUILayout.Height(30))) { PlaySfx(Sfx.Click); RunDiagnostics(); }

            DrawStreamSection();

            DrawPerfSection();
        }

        void DrawPresets()
        {
            Section("Looks");
            foreach (var bp in builtinPresets)
            {
                var apply = bp.Value; string pn = bp.Key;
                if (GUILayout.Button(pn, activePresetName.Value == pn ? sTabOn : sButton, GUILayout.Height(30)))
                    ApplyBuiltinPreset(pn, apply);
            }

            Section("Your presets");
            DrawUserPresetList(true);
            GUILayout.Space(4);
            DrawSaveRow("dgPresetName2");

            Section("Settings");
            if (GUILayout.Button("Save settings", sButton, GUILayout.Height(30))) { PlaySfx(Sfx.Click); Config.Save(); savedUntil = Time.unscaledTime + 1.6f; }
            GUILayout.Label("Presets keep your menu theme, keys and animation settings.", sMuted);
        }

        void DrawUI()
        {
            Section("Theme");
            Rect row = GUILayoutUtility.GetRect(10f, 36f, GUILayout.ExpandWidth(true), GUILayout.Height(36f));
            float step = Mathf.Min(42f, row.width / Theme.All.Length);
            for (int j = 0; j < Theme.All.Length; j++)
            {
                var cell = new Rect(row.x + j * step, row.y, step, row.height);
                if (PressView(cell)) { themeIndex.Value = j; PlaySfx(Sfx.Tab); }
                if (Event.current.type != EventType.Repaint) continue;
                Color col = Theme.Hex(Theme.All[j].Accent);
                var c = cell.center;
                if (j == themeIndex.Value)
                {
                    Dot(new Rect(c.x - 13f, c.y - 13f, 26f, 26f), Wh(0.85f));
                    Dot(new Rect(c.x - 11f, c.y - 11f, 22f, 22f), Theme.Panel);
                    Dot(new Rect(c.x - 8f, c.y - 8f, 16f, 16f), col);
                }
                else Dot(new Rect(c.x - 9f, c.y - 9f, 18f, 18f), col);
            }
            GUILayout.Label(Theme.All[Mathf.Clamp(themeIndex.Value, 0, Theme.All.Length - 1)].Name, sMuted);

            Section("Sidebar");
            Slider("Opacity", windowOpacity, 0.4f, 1f);
            GUILayout.Label("Drag the title area to move the menu (any direction). Drag the dotted bottom-right corner to resize it: left/right = width, up/down = height. Text stays the same size.", sMuted);
            if (GUILayout.Button("Reset menu position and size", sButton, GUILayout.Height(30)))
            {
                PlaySfx(Sfx.Click);
                panelX = panelY = panelH = 0f; panelXCfg.Value = 0f; panelYCfg.Value = 0f; panelHCfg.Value = 0f; panelW = 0f; panelWCfg.Value = 0f;
            }
            Slider("Animation speed", animSpeed, 0.4f, 2.5f);
            Toggle("Show key hint", showHint);
            Toggle("Show FPS counter", showFps);
            Toggle("Menu sounds", soundsEnabled);
            Slider("Sound volume", soundVolume, 0f, 1f);

            Section("Loading screen");
            Toggle("Show on startup", showIntro);
            if (GUILayout.Button("Replay loading screen", sButton, GUILayout.Height(30)))
            {
                PlaySfx(Sfx.Click);
                showIntro.Value = true;
                introDone = false; introStarted = false;
            }
            GUILayout.Label("Change the menu key in the .cfg file (General > Menu Key).", sMuted);
        }

        // ---------------- Widgets ----------------
        void Section(string title)
        {
            GUILayout.Space(14f);
            GUILayout.Label(Up(title, upperCache), sSection);
        }

        // macOS style on-off switch with a label. The whole row is clickable. Returns true when clicked.
        bool Switch(string label, bool on, object key)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sLabel, GUILayout.ExpandWidth(true));
            Rect r = GUILayoutUtility.GetRect(44f, 26f, GUILayout.Width(44f), GUILayout.Height(26f));
            GUILayout.EndHorizontal();

            Rect row = GUILayoutUtility.GetLastRect();
            bool clicked = PressView(new Rect(row.x, row.y - 1f, row.width, row.height + 2f));
            float k = Anim(key, on ? 1f : 0f, 9f);
            if (Event.current.type == EventType.Repaint && Visible(r))
            {
                k = k * k * (3f - 2f * k);
                var track = new Rect(r.xMax - 44f, r.center.y - 11f, 44f, 22f);
                Capsule(track, Color.Lerp(Wh(0.16f), Theme.Accent, k));
                Dot(new Rect(Mathf.Lerp(track.x + 2f, track.xMax - 20f, k), track.y + 2f, 18f, 18f), Color.white);
            }
            return clicked;
        }

        void Toggle(string label, ConfigEntry<bool> e)
        {
            if (Switch(label, e.Value, e))
            { e.Value = !e.Value; PlaySfx(e.Value ? Sfx.On : Sfx.Off); }
        }

        // Segmented control: a few options in one rounded bar with a sliding highlight
        void Choice(string label, ConfigEntry<int> e, string[] names)
        {
            const float segW = 52f;
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sLabel, GUILayout.ExpandWidth(true));
            Rect r = GUILayoutUtility.GetRect(segW * names.Length, 26f, GUILayout.Width(segW * names.Length), GUILayout.Height(26f));
            GUILayout.EndHorizontal();

            int pick = -1;
            for (int i = 0; i < names.Length; i++)
                if (PressView(new Rect(r.x + i * segW, r.y, segW, r.height))) pick = i;

            float pos = Anim(e, e.Value, 12f);
            if (Event.current.type == EventType.Repaint && Visible(r))
            {
                Pill(r, Wh(0.09f));
                Pill(new Rect(r.x + 2f + pos * segW, r.y + 2f, segW - 4f, r.height - 4f), Wh(0.22f));
                for (int i = 0; i < names.Length; i++)
                    GUI.Label(new Rect(r.x + i * segW, r.y, segW, r.height), names[i], e.Value == i ? sSegOn : sSeg);
            }
            if (pick >= 0 && pick != e.Value) { e.Value = pick; PlaySfx(Sfx.Click); }
        }

        static float SliderVal(float mouseX, float x0, float x1, float min, float max)
        {
            return Mathf.Lerp(min, max, Mathf.InverseLerp(x0, x1, mouseX));
        }

        // Slim slider: filled track + round white knob (only 3 draws). The click area is taller than the knob.
        float MacSlider(Rect r, float v, float min, float max, Color fill)
        {
            int id = GUIUtility.GetControlID(FocusType.Passive);
            var ev = Event.current;
            const float pad = 9f;
            float x0 = r.x + pad, x1 = r.xMax - pad;

            switch (ev.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (ev.button == 0 && ev.mousePosition.y >= scroll.y && ev.mousePosition.y <= scroll.y + scrollViewH
                        && new Rect(r.x, r.y - 3f, r.width, r.height + 6f).Contains(ev.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        v = SliderVal(ev.mousePosition.x, x0, x1, min, max);
                        ev.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        v = SliderVal(ev.mousePosition.x, x0, x1, min, max);
                        ev.Use();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        ev.Use();
                    }
                    break;
                case EventType.Repaint:
                    if (Visible(r))
                    {
                        float t = Mathf.InverseLerp(min, max, v);
                        float cy = r.center.y;
                        float tx = x0 + (x1 - x0) * t;
                        Fill(new Rect(x0, cy - 1.5f, x1 - x0, 3f), Wh(0.16f));
                        if (tx - x0 >= 1f) Fill(new Rect(x0, cy - 1.5f, tx - x0, 3f), fill);
                        float ks = GUIUtility.hotControl == id ? 19f : 16f;
                        Dot(new Rect(tx - ks * 0.5f, cy - ks * 0.5f, ks, ks), Color.white);
                    }
                    break;
            }
            return v;   // only changes while dragging, so values outside the slider range are left alone
        }

        void Slider(string label, ConfigEntry<float> e, float min, float max, string fmt = "0.00")
        {
            SliderRow(label, e, min, max, fmt, Theme.Accent);
        }

        void SliderRow(string label, ConfigEntry<float> e, float min, float max, string fmt, Color fill)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sLabel, GUILayout.Width(132f));
            Rect r = GUILayoutUtility.GetRect(40f, 26f, GUILayout.ExpandWidth(true), GUILayout.Height(26f));
            float v = MacSlider(r, e.Value, min, max, fill);
            // the number box has a fixed size, so its text only matters when drawing (saves a string per event)
            GUILayout.Label(Event.current.type == EventType.Repaint ? v.ToString(fmt) : "", sValue, GUILayout.Width(52f));
            GUILayout.EndHorizontal();
            if (!Mathf.Approximately(v, e.Value)) { e.Value = v; SliderTick(Mathf.InverseLerp(min, max, v)); }
        }

        void ColorRow(string label, ConfigEntry<Color> e)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sLabel, GUILayout.ExpandWidth(true));
            Rect sw = GUILayoutUtility.GetRect(48f, 26f, GUILayout.Width(48f), GUILayout.Height(26f));
            GUILayout.EndHorizontal();
            if (Event.current.type == EventType.Repaint && Visible(sw))
            {
                Color c = e.Value;
                Capsule(new Rect(sw.x, sw.y + 3f, sw.width, 20f), Wh(0.30f));
                Capsule(new Rect(sw.x + 1.5f, sw.y + 4.5f, sw.width - 3f, 17f), new Color(c.r, c.g, c.b, 1f));
            }

            Color v = e.Value;
            v.r = Channel("Red",   v.r, new Color(1f, 0.30f, 0.30f));
            v.g = Channel("Green", v.g, new Color(0.30f, 0.85f, 0.40f));
            v.b = Channel("Blue",  v.b, new Color(0.35f, 0.55f, 1f));
            if (v != e.Value) e.Value = v;
        }

        float Channel(string label, float v, Color fill)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sMuted, GUILayout.Width(132f), GUILayout.Height(24f));
            Rect r = GUILayoutUtility.GetRect(40f, 24f, GUILayout.ExpandWidth(true), GUILayout.Height(24f));
            float nv = MacSlider(r, v, 0f, 1f, fill);
            GUILayout.Label(Event.current.type == EventType.Repaint ? Mathf.RoundToInt(nv * 255f).ToString() : "", sValue, GUILayout.Width(52f));
            GUILayout.EndHorizontal();
            if (!Mathf.Approximately(nv, v)) SliderTick(nv);
            return nv;
        }
    }
}
