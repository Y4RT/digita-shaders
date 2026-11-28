using BepInEx.Configuration;
using UnityEngine;

namespace GTShaderMod
{
    public partial class Plugin
    {
        internal ConfigEntry<bool> showIntro;

        const float IntroLength = 6.5f;
        float introT;
        bool introStarted, introDone;

        static readonly string[] IntroStatus =
        {
            "Loading render pipeline",
            "Injecting post-processing",
            "Compiling world shader",
            "Attaching weather",
            "Ready",
        };

        const int RingReps = 5;
        static readonly string[] RingSlots = BuildRingSlots();
        static string[] BuildRingSlots()
        {
            string[] unit = { "D", "I", "G", "I", "T", "A", "\u2022" };
            var s = new string[unit.Length * RingReps];
            for (int i = 0; i < s.Length; i++) s[i] = unit[i % unit.Length];
            return s;
        }

        const float RingK = 0.34f;
        const float GlyphK = 0.6f;
        const float RingTilt = -16f;
        const float PlanetR = 0.40f;
        const float RingInner = 0.66f, RingOuter = 0.96f, RingTextR = 0.81f;
        const float CardH = 86f;
        const int RingTexW = 512, RingTexH = 90;

        GUIStyle sRing, sIntroL, sIntroR, sIntroC, sIntroPct;
        Texture2D planetTex, glowTex, ringBackTex, ringFrontTex;
        string introVer = "", pctStr = "0%";
        int lastPct = -1;

        void BindIntroConfig()
        {
            showIntro = B("General", "Show Intro", true, "Loading screen when the game starts");
        }

        void BuildIntroStyles()
        {
            sRing = Style(null, Theme.Accent, 20, TextAnchor.MiddleCenter, FontStyle.Bold);
            sRing.padding = new RectOffset(0, 0, 0, 0);
            sRing.margin = new RectOffset(0, 0, 0, 0);

            sIntroL = Style(null, Theme.TextMuted, 12, TextAnchor.MiddleLeft);
            sIntroL.padding = new RectOffset(0, 0, 0, 0);
            sIntroR = Style(null, Theme.TextMuted, 11, TextAnchor.MiddleRight);
            sIntroR.padding = new RectOffset(0, 0, 0, 0);
            sIntroC = Style(null, Theme.TextMuted, 12, TextAnchor.MiddleCenter);
            sIntroC.padding = new RectOffset(0, 0, 0, 0);
            sIntroPct = Style(null, Theme.Text, 12, TextAnchor.MiddleRight, FontStyle.Bold);
            sIntroPct.padding = new RectOffset(0, 0, 0, 0);

            introVer = "SHADER MOD  \u00B7  v" + VERSION;
            lastPct = -1;

            if (planetTex == null)
            {
                try { BuildIntroTextures(); }
                catch (System.Exception e) { Logger.LogWarning("intro textures failed: " + e.Message); }
            }
        }

        static Texture2D NewIntroTex(int w, int h)
        {
            return new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        void BuildIntroTextures()
        {
            const int P = 256;
            var planet = NewIntroTex(P, P);
            var px = new Color32[P * P];
            Vector3 L = new Vector3(-0.5f, 0.62f, 0.6f).normalized;
            for (int y = 0; y < P; y++)
            for (int x = 0; x < P; x++)
            {
                float nx = (x + 0.5f - P * 0.5f) / (P * 0.5f);
                float ny = (y + 0.5f - P * 0.5f) / (P * 0.5f);
                float r = Mathf.Sqrt(nx * nx + ny * ny);
                float rc = Mathf.Min(r, 0.998f);
                float k = r > 0.0001f ? rc / r : 0f;
                float cx = nx * k, cy = ny * k;
                float nz = Mathf.Sqrt(Mathf.Max(0f, 1f - rc * rc));
                float lam = Mathf.Max(0f, cx * L.x + cy * L.y + nz * L.z);
                float shade = 0.15f + 0.85f * Mathf.Pow(lam, 0.85f);
                float bands = 0.5f + 0.5f * Mathf.Sin(cy * 10f + Mathf.Sin(cx * 3f + 1f) * 0.8f);
                shade *= 0.86f + 0.14f * bands;
                shade = Mathf.Clamp01(shade + Mathf.Pow(1f - nz, 3f) * 0.35f);
                float cov = Mathf.Clamp01((1f - r) * (P * 0.5f) + 0.5f);
                byte g = (byte)(shade * 255f + 0.5f);
                px[y * P + x] = new Color32(g, g, g, (byte)(cov * 255f + 0.5f));
            }
            planet.SetPixels32(px);
            planet.Apply(false, true);
            planetTex = planet;

            const int G = 128;
            var glow = NewIntroTex(G, G);
            var gp = new Color32[G * G];
            for (int y = 0; y < G; y++)
            for (int x = 0; x < G; x++)
            {
                float nx = (x + 0.5f - G * 0.5f) / (G * 0.5f);
                float ny = (y + 0.5f - G * 0.5f) / (G * 0.5f);
                float r = Mathf.Min(1f, Mathf.Sqrt(nx * nx + ny * ny));
                gp[y * G + x] = new Color32(255, 255, 255, (byte)(Mathf.Pow(1f - r, 2.4f) * 255f + 0.5f));
            }
            glow.SetPixels32(gp);
            glow.Apply(false, true);
            glowTex = glow;

            ringBackTex = BuildRingTex(false);
            ringFrontTex = BuildRingTex(true);
        }

        static float Cov(float rho, float lo, float hi, float g)
        {
            return Mathf.Clamp01((rho - lo) / g + 0.5f) * Mathf.Clamp01((hi - rho) / g + 0.5f);
        }
        static float Line(float rho, float r0, float widthPx, float g)
        {
            float h = 0.5f * widthPx * g;
            return Cov(rho, r0 - h, r0 + h, g);
        }

        Texture2D BuildRingTex(bool front)
        {
            var tex = NewIntroTex(RingTexW, RingTexH);
            var px = new Color32[RingTexW * RingTexH];
            const float half = RingTexW * 0.5f;
            for (int y = 0; y < RingTexH; y++)
            {
                float d = (front ? (RingTexH - 1 - y) : y) + 0.5f;
                float vv = d / (half * RingK);
                for (int x = 0; x < RingTexW; x++)
                {
                    float u = (x + 0.5f - half) / half;
                    float rho = Mathf.Max(0.001f, Mathf.Sqrt(u * u + vv * vv));

                    float gx = (u / rho) / half, gy = (vv / rho) / (half * RingK);
                    float g = Mathf.Sqrt(gx * gx + gy * gy);

                    float a = 0.14f * Cov(rho, RingInner, RingOuter, g);
                    a = Mathf.Max(a, 0.95f * Line(rho, RingOuter, 1.8f, g));
                    a = Mathf.Max(a, 0.70f * Line(rho, RingInner, 1.4f, g));
                    a = Mathf.Max(a, 0.35f * Line(rho, RingInner - 0.045f, 1.2f, g));
                    a = Mathf.Max(a, 0.25f * Line(rho, RingOuter + 0.04f, 1.0f, g));
                    px[y * RingTexW + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(a) * 255f + 0.5f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        void UpdateIntroClock()
        {
            if (introDone || !showIntro.Value || !stylesBuilt) return;

            if (!introStarted)
            {
                introStarted = true;
                introT = 0f;
                lastPct = -1;
                Crumb("intro: start");
                PlaySfx(Sfx.IntroStart);
                Crumb("intro: sound ok");
            }

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            introT += dt;

            if (Keys.Down(KeyCode.Escape) || introT >= IntroLength) { introDone = true; PlaySfx(Sfx.IntroDone); }
        }

        static float Ease(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }

        bool DrawIntro()
        {
            if (introDone || !showIntro.Value) return false;
            if (!introStarted) return true;
            if (Event.current.type != EventType.Repaint) return true;
            if (planetTex == null || sRing == null) return true;

            float t = introT;
            float W = Screen.width, H = Screen.height;
            float alpha = t < 0.5f ? t / 0.5f : (t > IntroLength - 0.7f ? (IntroLength - t) / 0.7f : 1f);
            alpha = Mathf.Clamp01(alpha);

            var oldC = GUI.color;
            var oldM = GUI.matrix;
            Color A = Theme.Accent, bg = Theme.Background;
            float cx = W * 0.5f;

            GUI.color = new Color(bg.r, bg.g, bg.b, alpha);
            GUI.DrawTexture(new Rect(0, 0, W, H), Texture2D.whiteTexture);
            GUI.color = Color.white;
            for (int i = 0; i < 44; i++)
            {
                int h = (i + 1) * 73856093 ^ 19349663;
                h = ((h ^ (h >> 13)) * 1274126177) & 0x7fffffff;
                float sx = (h % 1000) / 1000f, sy = ((h / 1000) % 1000) / 1000f;
                float sz = 2f + (h / 1000000) % 3;
                float tw = 0.5f + 0.5f * Mathf.Sin(t * (0.8f + (h % 7) * 0.25f) + i);
                Dot(new Rect(sx * W, sy * H, sz, sz), new Color(1f, 1f, 1f, (0.06f + 0.22f * tw) * alpha));
            }

            float Hs = Mathf.Clamp(Mathf.Min(W * 0.19f, H * 0.27f), 90f, 360f);
            float gap = 44f;
            float blockH = Hs * 0.84f + gap + CardH;
            float top = H * 0.5f - blockH * 0.5f;
            float cy = top + Hs * 0.42f + Mathf.Sin(t * 1.1f) * 3f;
            Hs *= Mathf.Lerp(0.9f, 1f, Ease(t / 0.9f));

            GUI.matrix = oldM;
            GUIUtility.RotateAroundPivot(RingTilt, new Vector2(cx, cy));
            Matrix4x4 groupM = GUI.matrix;

            float gs = Hs * 2.9f;
            GUI.color = new Color(A.r, A.g, A.b, 0.20f * alpha);
            GUI.DrawTexture(new Rect(cx - gs * 0.5f, cy - gs * 0.5f, gs, gs), glowTex);

            float px1 = Hs * 2f / RingTexW;
            float ringH = RingTexH * px1;
            GUI.color = new Color(A.r, A.g, A.b, 0.55f * alpha);
            GUI.DrawTexture(new Rect(cx - Hs, cy - ringH, Hs * 2f, ringH), ringBackTex);
            DrawRingLetters(false, cx, cy, Hs, t, alpha, groupM);

            float rp = PlanetR * Hs;
            Color pc = Color.Lerp(Theme.AccentDim, A, 0.65f);
            GUI.color = new Color(pc.r, pc.g, pc.b, alpha);
            GUI.DrawTexture(new Rect(cx - rp, cy - rp, rp * 2f, rp * 2f), planetTex);

            GUI.color = new Color(A.r, A.g, A.b, 0.95f * alpha);
            GUI.DrawTexture(new Rect(cx - Hs, cy, Hs * 2f, ringH), ringFrontTex);
            DrawRingLetters(true, cx, cy, Hs, t, alpha, groupM);

            GUI.matrix = oldM;

            float p = Ease((t - 0.8f) / (IntroLength - 2.0f));
            int pct = Mathf.RoundToInt(p * 100f);
            if (pct != lastPct) { lastPct = pct; pctStr = pct + "%"; }

            float cw = Mathf.Clamp(W * 0.28f, 300f, 440f);
            var card = new Rect(cx - cw * 0.5f, top + blockH - CardH, cw, CardH);
            float ca = Ease((t - 0.5f) / 0.6f) * alpha;
            GUI.color = new Color(1f, 1f, 1f, 0.16f * ca);
            sShadow.Draw(new Rect(card.x - 10f, card.y - 4f, card.width + 20f, card.height + 20f), GUIContent.none, false, false, false, false);
            GUI.color = new Color(1f, 1f, 1f, ca);
            sSide.Draw(card, GUIContent.none, false, false, false, false);

            const float pad = 18f;
            float x0 = card.x + pad, y0 = card.y + 16f;
            for (int i = 0; i < 3; i++)
            {
                Color dc = Color.Lerp(Wh(0.22f), TrafficCols[i], Ease((p * 3f - i - 0.4f) / 0.6f));
                Dot(new Rect(x0 + i * 20f, y0, 12f, 12f), dc);
            }
            GUI.color = new Color(1f, 1f, 1f, ca);
            GUI.Label(new Rect(card.xMax - pad - 200f, y0 - 2f, 200f, 16f), introVer, sIntroR);

            int si = Mathf.Min(IntroStatus.Length - 1, (int)(p * (IntroStatus.Length - 1) + (p >= 0.98f ? 1f : 0f)));
            GUI.Label(new Rect(x0, card.y + 35f, cw - pad * 2f - 56f, 18f), IntroStatus[si], sIntroL);
            GUI.Label(new Rect(card.xMax - pad - 56f, card.y + 35f, 56f, 18f), pctStr, sIntroPct);

            var bar = new Rect(x0, card.y + 62f, cw - pad * 2f, 6f);
            Pill(bar, Wh(0.10f));
            float fw = bar.width * p;
            if (fw > 0.5f)
            {
                Pill(new Rect(bar.x, bar.y, fw, bar.height), A);
                float hx = bar.x + fw;
                float headA = 1f - Ease((p - 0.96f) / 0.04f);
                Dot(new Rect(hx - 11f, bar.center.y - 11f, 22f, 22f), new Color(A.r, A.g, A.b, 0.22f * headA));
                Dot(new Rect(hx - 5f, bar.center.y - 5f, 10f, 10f), new Color(A.r, A.g, A.b, 0.55f * headA));
            }

            GUI.color = new Color(1f, 1f, 1f, 0.35f * alpha);
            GUI.Label(new Rect(0, H - 34f, W, 18f), "esc to skip", sIntroC);

            GUI.color = oldC;
            GUI.matrix = oldM;
            return true;
        }

        void DrawRingLetters(bool front, float cx, float cy, float Hs, float t, float alpha, Matrix4x4 groupM)
        {
            int n = RingSlots.Length;
            float a = Hs * RingTextR;
            float step = Mathf.PI * 2f / n;
            float baseA = 1.2f - t * 0.42f;
            int fs = Mathf.Clamp(Mathf.RoundToInt(Hs * 0.085f), 12, 30);
            if (sRing.fontSize != fs) sRing.fontSize = fs;
            float box = fs * 2.2f;

            for (int i = 0; i < n; i++)
            {
                float th = baseA - i * step;
                float s = Mathf.Sin(th);
                if ((s >= 0f) != front) continue;

                float reveal = Ease((t - 0.35f - i * 0.028f) / 0.45f);
                if (reveal <= 0.001f) continue;

                float c = Mathf.Cos(th);
                float d01 = s * 0.5f + 0.5f;
                float sc = Mathf.Lerp(0.8f, 1.1f, d01);
                float la = Mathf.Lerp(0.16f, 1f, Ease(d01)) * reveal * alpha;
                if (i % 7 == 6) la *= 0.6f;

                Vector2 p = new Vector2(cx + c * a, cy + s * a * RingK);

                Matrix4x4 L = Matrix4x4.identity;
                L.m00 = s * sc;           L.m01 = c * sc;
                L.m10 = -c * GlyphK * sc; L.m11 = s * GlyphK * sc;
                GUI.matrix = groupM * Matrix4x4.Translate(new Vector3(p.x, p.y, 0f)) * L * Matrix4x4.Translate(new Vector3(-p.x, -p.y, 0f));
                Color col = Color.Lerp(Theme.Accent, Theme.Text, d01);
                GUI.color = new Color(col.r, col.g, col.b, la);
                GUI.Label(new Rect(p.x - box * 0.5f, p.y - box * 0.5f, box, box), RingSlots[i], sRing);
            }
            GUI.matrix = groupM;
        }
    }
}
