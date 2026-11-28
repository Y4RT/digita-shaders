using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace GTShaderMod
{
    // Thunderstorm: heavy wind-blown rain, lightning bolts with a screen flash, delayed thunder and a darker look.
    // Rain colour and lightning colour are settings you can change in the Weather tab.
    //
    // How the flash reaches the screen (so it works whatever the map uses):
    //   1. post-processing: a short exposure + bloom spike tinted with the lightning colour (needs the 'gtshader' file)
    //   2. fog: the fog colour flashes too (needs the world shader and fog switched on)
    //   3. fallback: if post-processing isn't active, a full-screen tinted overlay is drawn instead
    public partial class Plugin
    {
        internal ConfigEntry<bool> stormEnabled, stormBolts, weatherSound, cloudsEnabled;
        internal ConfigEntry<float> stormIntensity, stormFrequency, stormBrightness, stormDarkness, weatherVolume, cloudDensity, cloudDirection, cloudSize;
        internal ConfigEntry<Color> rainColor, lightningColor, cloudColor;

        void BindStormConfig()
        {
            rainColor        = B("Weather", "Rain Color", new Color(0.8f, 0.88f, 1f), "Color of the rain (also used by the thunderstorm)");
            stormEnabled     = B("Storm", "Enabled", false, "Thunderstorm: heavy rain, wind, lightning and thunder");
            stormIntensity   = B("Storm", "Intensity", 0.7f, "How heavy the rain and how strong the wind (0-1)");
            stormFrequency   = B("Storm", "Lightning Frequency", 0.5f, "How often lightning strikes (0 = never, 1 = constantly)");
            stormBrightness  = B("Storm", "Flash Brightness", 0.7f, "How bright the lightning flash is (0-1)");
            stormDarkness    = B("Storm", "Darkness", 0.5f, "How much darker and greyer the world gets during a storm (0-1)");
            stormBolts       = B("Storm", "Show Bolts", true, "Draw visible lightning bolts in the sky (off = flashes only)");
            lightningColor   = B("Storm", "Lightning Color", new Color(0.75f, 0.82f, 1f), "Color of lightning bolts and flashes");
            cloudsEnabled    = B("Storm", "Clouds", true, "Dark storm clouds drift over the map while the storm is on");
            cloudColor       = B("Storm", "Cloud Color", new Color(0.2f, 0.22f, 0.27f), "Color of the storm clouds");
            cloudDirection   = B("Storm", "Cloud Direction", 0f, "Compass direction (0-360 degrees, from the way you start facing) the supercell tower is in");
            cloudSize        = B("Storm", "Cloud Size", 0.4f, "Size of the storm (0.1-1). Bigger = taller, wider and further away; smaller = tighter and closer");
            cloudDensity     = B("Storm", "Cloud Density", 0.85f, "How thick the cloud layer is (0-1)");
            weatherSound     = B("Storm", "Rain And Thunder Sound", true, "Rain patter and thunder (also plays for normal rain)");
            weatherVolume    = B("Storm", "Sound Volume", 0.6f, "0-1");
        }

        // ---------------- What the rain is doing right now ----------------
        // Weather.cs asks these so the storm and the normal rain switch share one rain system.
        bool RainOn { get { return enabledCfg.Value && (rainEnabled.Value || stormEnabled.Value); } }

        float RainAmt
        {
            get
            {
                if (!stormEnabled.Value) return rainAmount.Value;
                float storm = Mathf.Lerp(0.45f, 1.2f, Mathf.Clamp01(stormIntensity.Value));
                return rainEnabled.Value ? Mathf.Max(rainAmount.Value, storm) : storm;
            }
        }

        // ---------------- State ----------------
        float stormRamp;                 // 0..1, fades in/out over a few seconds when the storm is switched
        float flash;                     // 0..1, current lightning flash
        float lastFlash = -1f, lastRamp = -1f;
        float nextStrike = -1f;

        bool strikeActive;
        float strikeT, strikeLen, strikeAmp;
        readonly float[] pulseT = new float[4];
        readonly float[] pulseA = new float[4];
        int pulseN;

        float curWind, nextWindSet;

        // bolts
        GameObject boltRoot;
        LineRenderer[] boltLines;        // 0 = glow, 1 = core, 2..4 = branches
        Material boltMat;
        bool boltTried, boltVisible;

        // audio
        struct PendingThunder { public float at, vol, pitch, pan; public int clip; }
        readonly List<PendingThunder> pendingThunder = new List<PendingThunder>();
        AudioSource[] thunderSrc;
        AudioSource rainSrc;
        AudioClip[] thunderClips;
        AudioClip rainClip;
        int thunderNext;
        float rainVol;
        bool stormAudioBuilt;

        // ---------------- Per-frame ----------------
        void UpdateStorm()
        {
            UpdateStormAudio();

            bool on = enabledCfg.Value && stormEnabled.Value;
            if (!on && stormRamp <= 0.0001f && !strikeActive && !boltVisible && curWind == 0f)
            {
                nextStrike = -1f;
                HideClouds();
                return;     // nothing going on: costs next to nothing
            }

            float dt = Time.unscaledDeltaTime;
            float now = Time.unscaledTime;
            stormRamp = Mathf.MoveTowards(stormRamp, on ? 1f : 0f, dt / 3f);

            // ---- when to strike ----
            if (on)
            {
                if (stormFrequency.Value < 0.01f) nextStrike = -1f;
                else
                {
                    if (nextStrike < 0f) nextStrike = now + Random.Range(1.5f, 4f);   // first one soon after switching on
                    if (!strikeActive && now >= nextStrike) StartStrike();
                }
            }
            else nextStrike = -1f;

            // ---- flash ----
            if (strikeActive)
            {
                strikeT += dt;
                if (glowOn)
                    while (glowPulse < pulseN && strikeT >= pulseT[glowPulse]) { EmitGlow(pulseA[glowPulse] * strikeAmp); glowPulse++; }
                float f = 0f;
                for (int i = 0; i < pulseN; i++)
                {
                    float tt = strikeT - pulseT[i];
                    if (tt >= 0f) f = Mathf.Max(f, pulseA[i] * Mathf.Exp(-tt * (i == 0 ? 7f : 11f)));
                }
                flash = f * strikeAmp;
                if (strikeT > strikeLen) { strikeActive = false; glowOn = false; flash = 0f; }
            }
            else flash = 0f;

            if (!Mathf.Approximately(flash, lastFlash) || !Mathf.Approximately(stormRamp, lastRamp))
            {
                lastFlash = flash; lastRamp = stormRamp;
                ApplyStormGrade();
            }

            UpdateBolt();
            UpdateStormWind();
            UpdateClouds(dt);
        }

        // Exposure / saturation / tint / bloom: base settings + storm darkness + lightning flash.
        // ApplyPostFX calls this too, so a setting change in the middle of a storm doesn't undo it.
        void ApplyStormGrade()
        {
            if (colorAdjustments == null || bloom == null) return;
            float dark = Mathf.Clamp01(stormDarkness.Value) * stormRamp;
            float fl = flash * Mathf.Clamp01(stormBrightness.Value);

            colorAdjustments.postExposure.Override(exposure.Value - 1.2f * dark + fl * 3f);
            colorAdjustments.saturation.Override(saturation.Value - 25f * dark);
            colorAdjustments.colorFilter.Override(colorFilter.Value * Color.Lerp(Color.white, LightningTint(), Mathf.Clamp01(flash)));
            bloom.intensity.Override(bloomIntensity.Value + fl * 2.5f);
        }

        // The lightning colour scaled so its brightest channel is 1 (so tinting never darkens the screen)
        Color LightningTint()
        {
            Color c = lightningColor.Value;
            float m = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
            if (m < 0.01f) return Color.white;
            return new Color(c.r / m, c.g / m, c.b / m, 1f);
        }

        // Used by the world shader update: the fog darkens during a storm and flashes with the lightning
        internal Color StormFogColor(Color c)
        {
            if (flash <= 0f && stormRamp <= 0f) return c;
            float dark = Mathf.Clamp01(stormDarkness.Value) * stormRamp;
            c = new Color(c.r * (1f - 0.4f * dark), c.g * (1f - 0.4f * dark), c.b * (1f - 0.4f * dark), 1f);
            return Color.Lerp(c, lightningColor.Value, Mathf.Clamp01(flash * stormBrightness.Value * 1.2f));
        }

        // Fallback flash when post-processing isn't running: a tinted full-screen layer (called from OnGUI)
        void DrawStormOverlay()
        {
            if (postFxActive || flash < 0.01f || Event.current.type != EventType.Repaint) return;
            Color c = lightningColor.Value;
            var old = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, Mathf.Clamp01(flash * stormBrightness.Value * 0.55f));
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = old;
        }

        // ---------------- Wind ----------------
        // Rain is blown sideways in slow gusts while the storm is on
        void UpdateStormWind()
        {
            if (rainPS == null) return;
            float now = Time.unscaledTime;
            if (now < nextWindSet) return;
            nextWindSet = now + 0.08f;

            float w = 0f;
            if (stormRamp > 0.001f)
            {
                float gust = Mathf.PerlinNoise(now * 0.35f, 7.3f);                    // 0..1, slow
                w = stormRamp * Mathf.Lerp(1.5f, 6.5f, Mathf.Clamp01(stormIntensity.Value)) * (0.45f + gust * 1.1f);
            }
            if (Mathf.Abs(w - curWind) < 0.05f && !(w == 0f && curWind != 0f)) return;
            curWind = w;
            SetRainWind(rainPS, w);
            SetRainWind(rainFarPS, w);
        }

        static void SetRainWind(ParticleSystem ps, float w)
        {
            if (ps == null) return;
            var vel = ps.velocityOverLifetime;
            vel.x = new ParticleSystem.MinMaxCurve(-1.4f - w, -0.9f - w);                 // x and z both stay TwoConstants like y
            vel.z = new ParticleSystem.MinMaxCurve(-0.2f - w * 0.35f, 0.2f - w * 0.35f);
        }

        // ---------------- Strikes ----------------
        void StartStrike()
        {
            strikeActive = true;
            strikeT = 0f;

            var cam = ViewCamera();
            bool bolt = stormBolts.Value && cam != null && Random.value < 0.6f;       // the rest are distant "sheet" lightning
            strikeAmp = bolt ? Random.Range(0.8f, 1f) : Random.Range(0.3f, 0.6f);

            pulseN = bolt ? Random.Range(2, 5) : Random.Range(1, 3);
            float t = 0f;
            for (int i = 0; i < pulseN; i++)
            {
                pulseT[i] = t;
                pulseA[i] = i == 0 ? 1f : Random.Range(0.4f, 0.9f);
                t += Random.Range(0.07f, 0.16f);
            }
            strikeLen = t + 0.5f;

            if (cam != null)
            {
                Vector3 fwd = cam.transform.forward; fwd.y = 0f;
                if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
                fwd.Normalize();
                Vector3 dir = Quaternion.Euler(0f, bolt ? Random.Range(-75f, 75f) : Random.Range(-180f, 180f), 0f) * fwd;
                float dist = bolt ? Random.Range(45f, 130f) : Random.Range(180f, 400f);
                // most bolts come out of the supercell's side of the sky
                if (bolt && cloudsEnabled.Value && Random.value < 0.6f)
                    dir = Quaternion.Euler(0f, cloudDirection.Value + Random.Range(-35f, 35f), 0f) * Vector3.forward;

                if (bolt) BuildBolt(cam.transform.position, dir, dist);

                glowOn = false; glowPulse = 0;
                if (cloudsEnabled.Value && stormRamp > 0.05f && EnsureClouds() && cloudGlowPS != null)
                {
                    glowOn = true;
                    glowPos = bolt ? cam.transform.position + dir * dist + Vector3.up * (CloudHeight - 4f) : StormGlowPos();
                }
                QueueThunder(dist, strikeAmp, Vector3.Dot(dir, cam.transform.right));
            }

            float mean = Mathf.Lerp(30f, 3.5f, Mathf.Clamp01(stormFrequency.Value));
            nextStrike = Time.unscaledTime + mean * Random.Range(0.4f, 1.6f);
        }

        // Manual test from the menu button
        internal void StrikeNow()
        {
            if (!enabledCfg.Value || strikeActive) return;
            StartStrike();
        }

        // ---------------- Bolt drawing ----------------
        bool EnsureBolt()
        {
            if (boltLines != null) return true;
            if (boltTried) return false;
            boltTried = true;
            try
            {
                boltMat = MakeParticleMaterial(BoltTex(2, 32));
                if (boltMat == null) return false;
                if (boltMat.HasProperty("_DstBlend")) boltMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);   // additive: glows

                boltRoot = new GameObject("GTShaderMod_Lightning");
                DontDestroyOnLoad(boltRoot);
                boltLines = new LineRenderer[5];
                var taper = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0.45f));
                for (int i = 0; i < boltLines.Length; i++)
                {
                    var go = new GameObject("Bolt" + i);
                    go.transform.SetParent(boltRoot.transform, false);
                    var lr = go.AddComponent<LineRenderer>();
                    lr.useWorldSpace = true;
                    lr.sharedMaterial = boltMat;
                    lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    lr.receiveShadows = false;
                    lr.alignment = LineAlignment.View;
                    lr.textureMode = LineTextureMode.Stretch;
                    lr.numCornerVertices = 2;
                    lr.numCapVertices = 2;
                    lr.widthCurve = taper;
                    lr.positionCount = 0;
                    lr.enabled = false;
                    boltLines[i] = lr;
                }
                return true;
            }
            catch (System.Exception e)
            {
                Logger.LogWarning("Lightning bolts unavailable: " + e.Message);
                boltLines = null;
                return false;
            }
        }

        // Jagged line from a to b: repeatedly split every segment and push the middle sideways
        static Vector3[] Jagged(Vector3 a, Vector3 b, float disp, int iterations, Vector3 sideA, Vector3 sideB)
        {
            var pts = new List<Vector3> { a, b };
            for (int it = 0; it < iterations; it++)
            {
                var next = new List<Vector3>(pts.Count * 2);
                for (int i = 0; i < pts.Count - 1; i++)
                {
                    Vector3 mid = (pts[i] + pts[i + 1]) * 0.5f + (sideA * Random.Range(-1f, 1f) + sideB * Random.Range(-1f, 1f)) * disp;
                    next.Add(pts[i]);
                    next.Add(mid);
                }
                next.Add(pts[pts.Count - 1]);
                pts = next;
                disp *= 0.5f;
            }
            return pts.ToArray();
        }

        void BuildBolt(Vector3 origin, Vector3 dir, float dist)
        {
            if (!EnsureBolt()) return;

            Vector3 right = Vector3.Cross(Vector3.up, dir).normalized;
            Vector3 ground = origin + dir * dist;
            Vector3 top = ground + right * Random.Range(-25f, 25f);
            top.y = origin.y + CloudHeight - Random.Range(0f, 8f);     // starts inside the clouds
            Vector3 bot = ground + right * Random.Range(-8f, 8f);
            bot.y = origin.y + Random.Range(-12f, -3f);

            float len = (top - bot).magnitude;
            Vector3[] main = Jagged(top, bot, len * 0.12f, 5, right, dir);

            float coreW = dist * 0.0075f;
            SetLine(boltLines[0], main, coreW * 6f);
            SetLine(boltLines[1], main, coreW);

            // a few side branches that fork off and fall away
            for (int k = 0; k < 3; k++)
            {
                var lr = boltLines[2 + k];
                if (main.Length < 14 || Random.value < 0.25f) { lr.enabled = false; lr.positionCount = 0; continue; }
                Vector3 s = main[Random.Range(4, main.Length - 8)];
                Vector3 e = s + (right * Random.Range(-1f, 1f) + dir * Random.Range(-0.5f, 0.5f) + Vector3.down * 0.7f).normalized * Random.Range(25f, 55f);
                SetLine(lr, Jagged(s, e, (e - s).magnitude * 0.12f, 3, right, dir), coreW * 0.55f);
            }

            boltVisible = true;
            UpdateBolt();
        }

        static void SetLine(LineRenderer lr, Vector3[] pts, float width)
        {
            lr.positionCount = pts.Length;
            lr.SetPositions(pts);
            lr.widthMultiplier = width;
            lr.enabled = true;
        }

        // Bolt brightness follows the flash; hidden again when the strike is over
        void UpdateBolt()
        {
            if (!boltVisible || boltLines == null) return;
            if (!strikeActive)
            {
                foreach (var lr in boltLines) { lr.enabled = false; lr.positionCount = 0; }
                boltVisible = false;
                return;
            }
            Color lc = lightningColor.Value;
            Color core = Color.Lerp(lc, Color.white, 0.65f);
            float a = Mathf.Clamp01(flash * 1.3f);
            Color glow = new Color(lc.r, lc.g, lc.b, a * 0.35f);
            Color cc = new Color(core.r, core.g, core.b, a);
            Color branch = new Color(lc.r, lc.g, lc.b, a * 0.8f);
            boltLines[0].startColor = glow;   boltLines[0].endColor = glow;
            boltLines[1].startColor = cc;     boltLines[1].endColor = cc;
            for (int i = 2; i < boltLines.Length; i++) { boltLines[i].startColor = branch; boltLines[i].endColor = branch; }
        }

        // Soft across its width, even along its length (LineRenderer stretches u along the line and v across it)
        static Texture2D BoltTex(int w, int h)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float d = (y + 0.5f) / h * 2f - 1f;
                t.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Exp(-d * d * 3.5f)));
            }
            t.Apply();
            return t;
        }

        // ---------------- Clouds ----------------
        // A supercell: a dark flat base with a lowered wall cloud, a tall sunlit updraft tower, a spreading anvil and a
        // grey rain shaft, plus a cloud deck that drifts overhead. Every cloud mass is built from many soft puffs
        // that are lit by their position inside the mass (see Cell). Everything is laid out in "design units" and scaled by CloudScale around the
        // player, so it looks like a huge distant storm without needing a long draw distance.
        float CloudHeight { get { return 165f * CloudScale; } }                      // where bolts start (inside the cloud deck)
        float CloudScale { get { return Mathf.Clamp(cloudSize.Value, 0.1f, 1f); } }   // metres per design unit
        GameObject cloudDeckRoot, cloudStormRoot;
        ParticleSystem cloudDeckPS, cloudStormPS, cloudGlowPS;
        Material cloudMat, glowMat;
        string cloudColProp;
        float cloudDeckYaw;
        Vector3 cloudAnchor;
        bool cloudAnchorSet;
        static float DeadZone(float v, float dz) { return v > dz ? v - dz : (v < -dz ? v + dz : 0f); }
        bool cloudTried, cloudShown, glowOn;
        int cloudBuiltPerf = -1, glowPulse;
        Color cloudBuiltColor;
        float cloudBuiltSize;
        Vector3 glowPos;

        bool EnsureClouds()
        {
            if (cloudStormPS != null) return true;
            if (cloudTried) return false;
            cloudTried = true;
            try
            {
                Crumb("storm: building clouds");
                cloudMat = MakeParticleMaterial(CloudAtlas());
                if (cloudMat == null) return false;
                cloudMat.renderQueue = 2999;                                   // behind the rain
                cloudColProp = cloudMat.HasProperty("_BaseColor") ? "_BaseColor" : (cloudMat.HasProperty("_Color") ? "_Color" : null);

                glowMat = MakeParticleMaterial(SoftDot(32));
                if (glowMat != null && glowMat.HasProperty("_DstBlend")) glowMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);   // additive

                cloudDeckPS = BuildCloudPS("GTShaderMod_CloudDeck", out cloudDeckRoot);
                cloudStormPS = BuildCloudPS("GTShaderMod_Supercell", out cloudStormRoot);
                if (glowMat != null)
                {
                    cloudGlowPS = BuildFx("GTShaderMod_CloudGlow", glowMat, 60, 0f, ParticleSystemRenderMode.Billboard, false);
                    cloudGlowPS.GetComponent<ParticleSystemRenderer>().maxParticleSize = 1f;
                }
                FillClouds();
                Crumb("storm: clouds built");
                return true;
            }
            catch (System.Exception e)
            {
                Logger.LogWarning("Storm clouds unavailable: " + e.Message);
                cloudStormPS = null;
                return false;
            }
        }

        // A particle system whose particles are placed by script and never die; it lives in the local space of a root
        // object that is anchored in the world (see UpdateClouds), so the clouds have real depth and parallax.
        ParticleSystem BuildCloudPS(string name, out GameObject go)
        {
            go = new GameObject(name);
            DontDestroyOnLoad(go);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.maxParticles = 1600;
            main.startLifetime = 1000000f;
            main.startSpeed = 0f;
            main.gravityModifier = 0f;
            main.startSize = 100f;
            main.startColor = Color.white;

            var em = ps.emission; em.rateOverTime = 0f;
            var sh = ps.shape; sh.enabled = false;

            // the texture holds 16 different puffs (4 x 4); each particle picks one at random
            var ts = ps.textureSheetAnimation;
            ts.enabled = true;
            ts.numTilesX = 4;
            ts.numTilesY = 4;
            ts.animation = ParticleSystemAnimationType.WholeSheet;
            ts.frameOverTime = new ParticleSystem.MinMaxCurve(0f);
            ts.startFrame = new ParticleSystem.MinMaxCurve(0f, 0.99f);

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = cloudMat;
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.sortMode = ParticleSystemSortMode.Distance;                      // soft puffs must blend back to front
            r.maxParticleSize = 1f;                                            // don't clamp huge clouds
            r.enabled = false;
            ps.Play(false);
            return ps;
        }

        void Puff(ParticleSystem ps, float x, float y, float z, float size, Color col)
        {
            var ep = new ParticleSystem.EmitParams();
            ep.position = new Vector3(x, y, z) * CloudScale;
            ep.velocity = Vector3.zero;
            ep.rotation = Random.Range(0f, 360f);                              // the puffs have no baked light direction, so they can be turned freely
            ep.startSize = size * CloudScale;
            ep.startColor = col;
            ep.startLifetime = 1000000f;
            ps.Emit(ep, 1);
        }

        static Color Shade(Color c, float k, float a) { return new Color(c.r * k, c.g * k, c.b * k, a); }

        // One lumpy cloud mass (a cumulus cell): a flat, dark bottom and a domed top built from many overlapping puffs.
        // Each puff is lit by where it sits in the mass (top = lit, bottom = shaded, edges a little lighter), so the whole
        // thing reads as one solid 3D cloud instead of a flat picture. Smaller puffs sit on top for the cauliflower look.
        void Cell(ParticleSystem ps, System.Random rng, Vector3 c, float rx, float ry, float rz, int count,
                  float sizeMin, float sizeMax, Color dark, Color lite, float alpha)
        {
            System.Func<float, float, float> Rn = (lo, hi) => lo + (float)rng.NextDouble() * (hi - lo);
            for (int i = 0; i < count; i++)
            {
                Vector3 u = Vector3.zero;
                for (int k = 0; k < 12; k++)
                {
                    u = new Vector3(Rn(-1f, 1f), Rn(-1f, 1f), Rn(-1f, 1f));
                    if (u.sqrMagnitude <= 1f) break;
                }
                if (u.y < 0f) u.y *= 0.22f;                                    // flat bottom
                float top = Mathf.Max(u.y, 0f);
                float size = Rn(sizeMin, sizeMax) * (1f - 0.4f * top);          // smaller puffs on top
                float rim = Mathf.Clamp01(new Vector2(u.x, u.z).magnitude);
                float l = Mathf.Clamp01(0.32f + 0.62f * u.y + 0.12f * u.x + 0.1f * rim);
                l = Mathf.Pow(l, 1.25f);
                Color col = Color.Lerp(dark, lite, l);
                float j = Rn(0.92f, 1.08f);
                col = new Color(col.r * j, col.g * j, col.b * j, alpha * Rn(0.8f, 1f));
                Puff(ps, c.x + u.x * rx, c.y + u.y * ry, c.z + u.z * rz, size, col);
            }
        }

        // Lays out the whole storm. Storm is built toward +Z (the root is turned by "Storm direction"); +Y is up.
        // The clouds are anchored in the world (they do not follow your head), so you can fly/climb around them.
        void FillClouds()
        {
            cloudDeckPS.Clear();
            cloudStormPS.Clear();
            int pl = Mathf.Clamp(PerfLevelNow, 0, 2);
            cloudBuiltPerf = pl;
            cloudBuiltColor = cloudColor.Value;
            cloudBuiltSize = cloudSize.Value;
            float density = pl >= 2 ? 0.55f : (pl == 1 ? 0.8f : 1f);          // fewer puffs in VR

            var rng = new System.Random(2024);
            System.Func<float, float, float> Rn = (a, b) => a + (float)rng.NextDouble() * (b - a);
            System.Func<int, int> Cnt = k => Mathf.Max(2, Mathf.RoundToInt(k * density));

            Color dark = cloudColor.Value;
            // sunlit tops: a pale version of the cloud colour, kept below the bloom threshold so they don't glare
            Color lite = new Color(Mathf.Min(1f, dark.r * 3.5f), Mathf.Min(1f, dark.g * 3.5f), Mathf.Min(1f, dark.b * 3.5f), 1f);
            lite = Color.Lerp(lite, Color.white, 0.5f);
            lite = new Color(lite.r * 0.62f, lite.g * 0.62f, lite.b * 0.62f, 1f);
            Color deckLite = Color.Lerp(Shade(dark, 1.9f, 1f), lite, 0.35f);

            // overcast deck right over the map: separate lumpy masses with gaps and dark bottoms
            for (int i = 0; i < 16; i++)
            {
                float ang = Rn(0f, Mathf.PI * 2f), rad = Mathf.Sqrt(Rn(0.02f, 1f)) * 520f;
                Cell(cloudDeckPS, rng, new Vector3(Mathf.Cos(ang) * rad, Rn(145f, 185f), Mathf.Sin(ang) * rad),
                     Rn(120f, 200f), Rn(40f, 75f), Rn(120f, 200f), Cnt(9), 110f, 210f, Shade(dark, 0.7f, 1f), deckLite, 0.85f);
            }
            // low ragged scud drifting under the deck
            for (int i = 0; i < 10; i++)
            {
                float ang = Rn(0f, Mathf.PI * 2f), rad = Rn(100f, 350f);
                Cell(cloudDeckPS, rng, new Vector3(Mathf.Cos(ang) * rad, Rn(60f, 110f), Mathf.Sin(ang) * rad),
                     Rn(50f, 90f), Rn(18f, 30f), Rn(50f, 90f), Cnt(5), 45f, 90f, Shade(dark, 0.6f, 1f), Shade(dark, 1.3f, 1f), 0.55f);
            }

            // a wall of cloud masses all around the horizon, so the sky is never empty
            for (int i = 0; i < 14; i++)
            {
                float ang = Rn(0f, Mathf.PI * 2f), rad = Rn(720f, 950f);
                Cell(cloudStormPS, rng, new Vector3(Mathf.Cos(ang) * rad, Rn(40f, 130f), Mathf.Sin(ang) * rad),
                     Rn(200f, 320f), Rn(100f, 200f), Rn(150f, 250f), Cnt(12), 140f, 260f, Shade(dark, 0.6f, 1f), deckLite, 0.7f);
            }

            // dark flat base under the storm
            for (int i = 0; i < 10; i++)
                Cell(cloudStormPS, rng, new Vector3(Rn(-380f, 380f), Rn(118f, 135f), Rn(60f, 420f)),
                     Rn(130f, 180f), Rn(28f, 40f), Rn(110f, 150f), Cnt(9), 100f, 180f, Shade(dark, 0.42f, 1f), Shade(dark, 0.85f, 1f), 0.9f);
            // lowered wall cloud
            Cell(cloudStormPS, rng, new Vector3(-20f, 85f, 165f), 90f, 30f, 80f, Cnt(8), 70f, 115f, Shade(dark, 0.38f, 1f), Shade(dark, 0.75f, 1f), 0.92f);

            // the updraft tower: stacked billowing masses, dark at the bottom, sunlit at the top, leaning a little
            const int levels = 10;
            for (int lv = 0; lv < levels; lv++)
            {
                float t = lv / (float)(levels - 1);
                float st = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.1f, 0.95f, t));
                float r = Mathf.Lerp(115f, 175f, Mathf.Sin(t * Mathf.PI * 0.5f));
                Color lvDark = Color.Lerp(Shade(dark, 0.5f, 1f), Shade(lite, 0.68f, 1f), st);
                Color lvLite = Color.Lerp(Shade(dark, 1.35f, 1f), lite, st);
                Vector3 c = new Vector3(40f + t * 40f, 170f + t * 480f, 260f + t * 40f);
                Cell(cloudStormPS, rng, c, r, r * 0.75f, r * 0.8f, Cnt(11), 100f * (0.8f + 0.5f * t), 190f * (0.8f + 0.5f * t), lvDark, lvLite, 0.92f);
                if (lv > 0 && lv < levels - 1)                                 // side bulges, so the tower isn't a smooth column
                {
                    float sa = Rn(0f, Mathf.PI * 2f);
                    Vector3 cb = c + new Vector3(Mathf.Cos(sa) * r * 0.8f, Rn(-0.2f, 0.3f) * r, Mathf.Sin(sa) * r * 0.65f);
                    Cell(cloudStormPS, rng, cb, r * 0.5f, r * 0.45f, r * 0.5f, Cnt(6), 70f, 130f, lvDark, lvLite, 0.9f);
                }
            }

            // the anvil: a wide flat sheet spreading out over the top
            for (int i = 0; i < 5; i++)
                Cell(cloudStormPS, rng, new Vector3(Rn(-400f, 400f), Rn(575f, 625f), Rn(100f, 500f)),
                     Rn(180f, 280f), Rn(25f, 40f), Rn(150f, 220f), Cnt(10), 130f, 220f, Shade(dark, 0.9f, 1f), lite, 0.88f);

            // grey rain shaft under the base: a faint curtain, not a solid cloud
            int n = Cnt(20);
            for (int i = 0; i < n; i++)
                Puff(cloudStormPS, Rn(-150f, -60f), Rn(0f, 130f), Rn(150f, 220f), Rn(80f, 130f), new Color(0.5f, 0.55f, 0.62f, 0.3f));
        }

        void UpdateClouds(float dt)
        {
            bool show = stormRamp > 0.001f && cloudsEnabled.Value;
            if (!show) { HideClouds(); return; }
            if (!EnsureClouds()) return;
            var cam = ViewCamera();
            if (cam == null) return;

            if (Mathf.Clamp(PerfLevelNow, 0, 2) != cloudBuiltPerf || cloudColor.Value != cloudBuiltColor || cloudSize.Value != cloudBuiltSize) FillClouds();
            if (!cloudShown) { ShowClouds(true); cloudAnchorSet = false; }

            // The clouds hang in the world. They only follow you very slowly once you are far from where the storm
            // formed (so you can't walk out from under it), which keeps real parallax: move and they shift like real clouds.
            Vector3 cp = cam.transform.position;
            if (!cloudAnchorSet || (cp - cloudAnchor).sqrMagnitude > 700f * 700f) { cloudAnchor = cp; cloudAnchorSet = true; }
            float dzH = 120f * CloudScale, dzV = 60f * CloudScale;
            Vector3 off = cp - cloudAnchor;
            Vector3 ex = new Vector3(DeadZone(off.x, dzH), DeadZone(off.y, dzV), DeadZone(off.z, dzH));
            cloudAnchor += ex * Mathf.Min(1f, dt * 0.5f);
            Vector3 p = cloudAnchor;

            cloudDeckYaw += dt * 0.3f;                                         // the overhead deck drifts slowly
            cloudDeckRoot.transform.SetPositionAndRotation(p, Quaternion.Euler(0f, cloudDeckYaw, 0f));
            cloudStormRoot.transform.SetPositionAndRotation(p, Quaternion.Euler(0f, cloudDirection.Value + 3f * Mathf.Sin(Time.unscaledTime * 0.05f), 0f));

            // the lightning lights the whole mass from inside: tinted and brightened (alpha = fade-in and density)
            Color tint = Color.Lerp(Color.white, LightningTint(), Mathf.Clamp01(flash)) * (1f + flash * 1.2f);   // not too bright: bloom blows it out
            tint.a = stormRamp * Mathf.Clamp01(cloudDensity.Value);
            if (cloudColProp != null) cloudMat.SetColor(cloudColProp, tint);
        }

        void HideClouds()
        {
            if (cloudShown) ShowClouds(false);
        }

        void ShowClouds(bool v)
        {
            cloudShown = v;
            ShowPS(cloudDeckPS, v);
            ShowPS(cloudStormPS, v);
        }

        static void ShowPS(ParticleSystem ps, bool v)
        {
            if (ps == null) return;
            ps.GetComponent<ParticleSystemRenderer>().enabled = v;
            if (v) { if (!ps.isPlaying) ps.Play(false); }
            else if (ps.isPlaying) ps.Pause(false);
        }

        // A bright glow inside the clouds where the lightning is (one per flicker)
        void EmitGlow(float amp)
        {
            if (cloudGlowPS == null || !cloudShown) return;
            var ep = new ParticleSystem.EmitParams();
            Color lc = lightningColor.Value;
            for (int k = 0; k < 3; k++)
            {
                ep.position = glowPos + (k == 0 ? Vector3.zero : Random.insideUnitSphere * 25f);
                ep.velocity = Vector3.zero;
                ep.startSize = k == 0 ? 120f : Random.Range(50f, 90f);
                ep.startLifetime = Random.Range(0.25f, 0.4f);
                ep.startColor = new Color(lc.r, lc.g, lc.b, Mathf.Clamp01(amp * stormBrightness.Value * 0.6f) * (k == 0 ? 1f : 0.6f));
                cloudGlowPS.Emit(ep, 1);
            }
        }

        // For strikes without a visible bolt: somewhere inside the storm tower
        Vector3 StormGlowPos()
        {
            return cloudStormRoot.transform.TransformPoint(new Vector3(Random.Range(-150f, 150f), Random.Range(250f, 600f), Random.Range(200f, 360f)) * CloudScale);
        }

        // Sixteen different puffs (4 x 4 atlas). Each is a soft, billowy blob with wispy edges, grey only, with NO baked light
        // direction (the puffs are turned at random and always face the camera). The particle colour decides how dark or lit
        // each one is. Density is darker in the thick core and lighter toward the thin edges.
        static Texture2D CloudAtlas()
        {
            const int N = 4, T = 128;
            const int size = T * N;
            var px = new Color32[size * size];

            for (int tile = 0; tile < N * N; tile++)
            {
                int ox = (tile % N) * T, oy = (tile / N) * T;
                float off = tile * 17.3f;
                float sx = 0.85f + 0.3f * Hash2(tile, 1, 9), sy = 0.85f + 0.3f * Hash2(tile, 2, 9);   // each tile a slightly different shape
                for (int y = 0; y < T; y++)
                for (int x = 0; x < T; x++)
                {
                    float nx = ((x + 0.5f) / T * 2f - 1f) / sx, ny = ((y + 0.5f) / T * 2f - 1f) / sy;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);

                    // domain-warped billow noise: round bumps with wispy gaps
                    float wx = ValueNoise((nx + off) * 1.6f, (ny + off) * 1.6f, tile * 5 + 1) - 0.5f;
                    float wy = ValueNoise((nx + off) * 1.6f + 7.3f, (ny + off) * 1.6f + 3.1f, tile * 5 + 2) - 0.5f;
                    float bill = 0f, amp = 0.55f, fr = 2.0f;
                    for (int o = 0; o < 4; o++)
                    {
                        float v = ValueNoise((nx + off + wx * 0.8f) * fr, (ny + off + wy * 0.8f) * fr, tile * 7 + o);
                        bill += amp * (1f - Mathf.Abs(2f * v - 1f));           // billow = rounded ridges
                        amp *= 0.5f; fr *= 2.2f;
                    }
                    bill /= 1.0f;
                    float body = 1f - Mathf.Pow(Mathf.Clamp01(r), 1.6f);
                    float d = body * 1.15f + (bill - 0.55f) * 0.9f * Mathf.Clamp01(body * 2.2f);
                    d = Mathf.Clamp01(d);
                    float a = Mathf.SmoothStep(0.02f, 0.7f, d) * Mathf.Clamp01((1f - r) * 3.2f);   // nothing at the tile border
                    float core = Mathf.Clamp01(d);
                    float g01 = 0.62f + 0.38f * Mathf.Pow(core, 0.7f) - 0.08f * bill;   // gentle self-shadow in the bumps, no direction
                    byte g = (byte)(Mathf.Clamp01(g01) * 255f);
                    px[(oy + y) * size + ox + x] = new Color32(g, g, g, (byte)(Mathf.Clamp01(a) * 255f));
                }
            }
            var t2 = new Texture2D(size, size, TextureFormat.RGBA32, false);
            t2.wrapMode = TextureWrapMode.Clamp;
            t2.filterMode = FilterMode.Bilinear;
            t2.SetPixels32(px);
            t2.Apply();
            return t2;
        }

        static float Hash2(int x, int y, int seed)
        {
            unchecked
            {
                int k = x * 374761393 + y * 668265263 + seed * 1442695041;
                k = (k ^ (k >> 13)) * 1274126177;
                k ^= k >> 16;
                return (k & 0xFFFFFF) / 16777215f;
            }
        }

        static float ValueNoise(float x, float y, int seed)
        {
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = x - x0, fy = y - y0;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
            float a = Mathf.Lerp(Hash2(x0, y0, seed), Hash2(x0 + 1, y0, seed), fx);
            float b = Mathf.Lerp(Hash2(x0, y0 + 1, seed), Hash2(x0 + 1, y0 + 1, seed), fx);
            return Mathf.Lerp(a, b, fy);
        }

        // ---------------- Sound ----------------
        // Rain and thunder are synthesized in code, like the menu sounds (no audio files).
        const float ThunderGain = 0.4f;     // thunder loudness relative to the Sound Volume slider (lower = quieter)
        void QueueThunder(float dist, float amp, float pan)
        {
            if (!weatherSound.Value || weatherVolume.Value < 0.01f) return;
            if (!stormAudioBuilt) BuildStormAudio();
            if (thunderClips == null) return;
            var p = new PendingThunder();
            p.at = Time.unscaledTime + dist / 110f;                       // speed of sound, exaggerated so it feels close
            p.vol = Mathf.Clamp01(weatherVolume.Value * ThunderGain * Mathf.Lerp(0.3f, 1f, amp));
            p.pitch = dist > 150f ? Random.Range(0.7f, 0.85f) : Random.Range(0.9f, 1.05f);
            p.pan = Mathf.Clamp(pan, -1f, 1f) * 0.8f;
            p.clip = Random.Range(0, thunderClips.Length);
            pendingThunder.Add(p);
        }

        void UpdateStormAudio()
        {
            bool wantRain = weatherSound.Value && RainOn && weatherVolume.Value > 0.01f;
            if (!wantRain && rainSrc == null && pendingThunder.Count == 0) return;     // nothing built, nothing wanted
            if (wantRain && !stormAudioBuilt) BuildStormAudio();

            if (rainSrc != null)
            {
                float target = wantRain ? Mathf.Clamp01(weatherVolume.Value) * Mathf.Lerp(0.25f, 1f, Mathf.Clamp01(RainAmt)) * 0.6f : 0f;
                rainVol = Mathf.MoveTowards(rainVol, target, Time.unscaledDeltaTime * 0.5f);
                if (rainVol > 0.001f)
                {
                    rainSrc.volume = rainVol;
                    if (!rainSrc.isPlaying) rainSrc.Play();
                }
                else if (rainSrc.isPlaying) rainSrc.Stop();
            }

            for (int i = pendingThunder.Count - 1; i >= 0; i--)
            {
                var p = pendingThunder[i];
                if (Time.unscaledTime < p.at) continue;
                pendingThunder.RemoveAt(i);
                if (!weatherSound.Value || thunderSrc == null || thunderClips == null) continue;
                var s = thunderSrc[thunderNext];
                thunderNext = (thunderNext + 1) % thunderSrc.Length;
                s.clip = thunderClips[p.clip];
                s.volume = p.vol;
                s.pitch = p.pitch;
                s.panStereo = p.pan;
                s.Play();
            }
        }

        void BuildStormAudio()
        {
            stormAudioBuilt = true;
            Crumb("storm: building sounds");
            try
            {
                thunderClips = new[] { MakeThunder(11, 4.2f), MakeThunder(23, 3.6f), MakeThunder(37, 5f) };
                rainClip = MakeRainLoop();

                thunderSrc = new AudioSource[2];
                for (int i = 0; i < thunderSrc.Length; i++)
                {
                    var go = new GameObject("GTShaderMod_Thunder" + i);
                    DontDestroyOnLoad(go);
                    var s = go.AddComponent<AudioSource>();
                    s.playOnAwake = false;
                    s.spatialBlend = 0f;
                    thunderSrc[i] = s;
                }

                var rg = new GameObject("GTShaderMod_RainSound");
                DontDestroyOnLoad(rg);
                rainSrc = rg.AddComponent<AudioSource>();
                rainSrc.playOnAwake = false;
                rainSrc.spatialBlend = 0f;
                rainSrc.loop = true;
                rainSrc.clip = rainClip;
                rainSrc.volume = 0f;
                Crumb("storm: sounds built");
            }
            catch (System.Exception e)
            {
                Logger.LogWarning("Storm sounds unavailable: " + e.Message);
                thunderClips = null; thunderSrc = null; rainSrc = null;
            }
        }

        // A sharp crack, then low rumbles that swell and fade
        static AudioClip MakeThunder(int seed, float dur)
        {
            const int sr = 22050;
            int n = (int)(dur * sr);
            var d = new float[n];
            var rng = new System.Random(seed);

            const int swells = 5;
            var st = new float[swells]; var sa = new float[swells]; var sw = new float[swells];
            for (int k = 0; k < swells; k++)
            {
                st[k] = 0.15f + (float)rng.NextDouble() * dur * 0.55f;     // when
                sa[k] = 0.35f + (float)rng.NextDouble() * 0.65f;           // how loud
                sw[k] = 0.12f + (float)rng.NextDouble() * 0.35f;           // how long
            }

            float lp1 = 0f, lp2 = 0f, lp3 = 0f, peak = 0.0001f;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)sr;
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp1 += (white - lp1) * 0.035f;                             // deep rumble
                lp2 += (lp1 - lp2) * 0.05f;
                lp3 += (white - lp3) * 0.30f;
                float hp = white - lp3;                                    // bright crack

                float swell = 0.5f;
                for (int k = 0; k < swells; k++) { float x = (t - st[k]) / sw[k]; swell += sa[k] * Mathf.Exp(-x * x); }
                float env = (1f - Mathf.Exp(-t * 18f)) * Mathf.Exp(-t / (dur * 0.4f));
                float tail = Mathf.Clamp01((dur - t) / 0.4f);              // fade to silence at the very end

                float v = (lp2 * swell * env * 12f + hp * Mathf.Exp(-t * 28f) * 0.5f) * tail;
                d[i] = v;
                float av = Mathf.Abs(v); if (av > peak) peak = av;
            }
            float g = 0.9f / peak;
            for (int i = 0; i < n; i++) d[i] *= g;

            var clip = AudioClip.Create("dg_thunder" + seed, n, 1, sr, false);
            clip.SetData(d, 0);
            return clip;
        }

        // Two seconds of rain hiss that loops without a click
        static AudioClip MakeRainLoop()
        {
            const int sr = 22050;
            int n = sr * 2, xf = sr / 10;
            var raw = new float[n + xf];
            var rng = new System.Random(5);
            float lp = 0f, body = 0f, peak = 0.0001f;
            for (int i = 0; i < raw.Length; i++)
            {
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (white - lp) * 0.5f;
                body += (white - body) * 0.12f;
                float v = (white - lp) * 0.6f + body * 0.9f;               // bright hiss + soft body
                raw[i] = v;
                float av = Mathf.Abs(v); if (av > peak) peak = av;
            }
            var d = new float[n];
            float g = 0.8f / peak;
            for (int i = 0; i < n; i++)
            {
                if (i < xf) { float w = i / (float)xf; d[i] = (raw[i] * w + raw[n + i] * (1f - w)) * g; }   // blend the tail into the start
                else d[i] = raw[i] * g;
            }
            var clip = AudioClip.Create("dg_rainloop", n, 1, sr, false);
            clip.SetData(d, 0);
            return clip;
        }
    }
}
