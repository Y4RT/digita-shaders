using System.Collections.Generic;
using UnityEngine;
using BepInEx.Configuration;

namespace GTShaderMod
{
    // Rain and snow: particle systems that follow the player's camera.
    public partial class Plugin
    {
        ParticleSystem rainPS, rainFarPS, snowPS;
        ParticleSystem dropFx, mistFx, flakeFx;     // splash effects, emitted by script when rain/snow hits something
        Material weatherMat, rainMat;
        Vector3 weatherCamPos;
        int splashFrame, splashCount;
        int SplashMax => PerfLevelNow >= 2 ? 12 : (PerfLevelNow == 1 ? 25 : 50);   // splashes per frame
        float SplashRange => PerfLevelNow >= 2 ? 10f : (PerfLevelNow == 1 ? 14f : 18f);
        float RainScale => PerfLevelNow >= 2 ? 0.4f : (PerfLevelNow == 1 ? 0.6f : 1f);
        int lastWeatherPerf = -1;

        internal ConfigEntry<bool> splashEnabled;
        internal ConfigEntry<float> puddleAmount;

        void BindWeatherConfig()
        {
            splashEnabled = B("Weather", "Splashes", true, "Rain and snow hit the ground: splashes, ripples, blocked by roofs");
            puddleAmount  = B("Weather", "Puddles", 0f, "Puddles on flat ground with rain ripples (needs the world shader)");
        }

        void CreateWeather()
        {
            Crumb("weather: materials");
            weatherMat = MakeParticleMaterial(SoftDot(32));
            if (weatherMat == null) return;
            rainMat = MakeParticleMaterial(StreakTex(16, 64)) ?? weatherMat;
            Crumb("weather: rain");
            rainPS = BuildWeather("GTShaderMod_Rain", true);
            rainFarPS = BuildWeather("GTShaderMod_RainFar", true, true);
            Crumb("weather: snow");
            snowPS = BuildWeather("GTShaderMod_Snow", false);
            Crumb("weather: splash fx");

            dropFx  = BuildFx("GTShaderMod_Drops", weatherMat, 1500, 1f, ParticleSystemRenderMode.Billboard, false);
            flakeFx = BuildFx("GTShaderMod_Flakes", weatherMat, 1500, 0f, ParticleSystemRenderMode.Billboard, true);
            mistFx  = BuildFx("GTShaderMod_Mist", weatherMat, 400, -0.02f, ParticleSystemRenderMode.Billboard, false, true);
        }

        // A particle system that only emits when the script asks it to (splashes, ripples, settling snow)
        ParticleSystem BuildFx(string name, Material mat, int max, float gravity, ParticleSystemRenderMode mode, bool slow, bool grow = false)
        {
            var go = new GameObject(name);
            DontDestroyOnLoad(go);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = max;
            main.startLifetime = 0.5f;
            main.startSpeed = 0f;
            main.gravityModifier = gravity;
            main.startSize = 0.02f;
            main.startColor = Color.white;

            var em = ps.emission; em.rateOverTime = 0f;
            var sh = ps.shape; sh.enabled = false;

            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                      new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.7f, 0.35f), new GradientAlphaKey(0f, 1f) });
            col.color = g;

            if (grow)       // ripples expand outwards
            {
                var sz = ps.sizeOverLifetime;
                sz.enabled = true;
                sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.15f, 1f, 1f));
            }
            if (slow)       // snow puffs drift to a stop
            {
                var lim = ps.limitVelocityOverLifetime;
                lim.enabled = true;
                lim.limit = 0f;
                lim.dampen = 0.1f;
                var sz = ps.sizeOverLifetime;
                sz.enabled = true;
                sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0.35f));
            }

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.material = mat;
            r.renderMode = mode;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            ps.Play();
            return ps;
        }

        // Called (via the relay below) when rain or snow particles hit a collider
        internal void OnWeatherHit(bool rain, List<ParticleCollisionEvent> evs, int n)
        {
            if (!splashEnabled.Value) return;
            CrumbOnce("first splash event");
            if (Time.frameCount != splashFrame) { splashFrame = Time.frameCount; splashCount = 0; }
            float chance = rain ? 0.5f : 0.6f;
            Color rc = Color.Lerp(rainColor.Value, Color.white, 0.3f);   // splashes follow the rain colour

            for (int i = 0; i < n && splashCount < SplashMax; i++)
            {
                if (Random.value > chance) continue;
                Vector3 pos = evs[i].intersection, nrm = evs[i].normal;
                if ((pos - weatherCamPos).sqrMagnitude > SplashRange * SplashRange) continue;   // too far to see
                splashCount++;
                var ep = new ParticleSystem.EmitParams();

                if (rain)
                {
                    // tiny crown of droplets thrown outwards and up, then pulled down by gravity
                    if (dropFx != null)
                    {
                        int c = PerfLevelNow >= 2 ? Random.Range(1, 3) : Random.Range(2, 5);
                        for (int k = 0; k < c; k++)
                        {
                            Vector2 d = Random.insideUnitCircle.normalized * Random.Range(0.25f, 0.9f);
                            ep.position = pos + nrm * 0.01f;
                            ep.velocity = nrm * Random.Range(0.8f, 2.0f) + new Vector3(d.x, 0f, d.y);
                            ep.startSize = Random.Range(0.006f, 0.014f);
                            ep.startLifetime = Random.Range(0.2f, 0.38f);
                            ep.startColor = new Color(rc.r, rc.g, rc.b, Random.Range(0.35f, 0.7f));
                            dropFx.Emit(ep, 1);
                        }
                    }
                    // hard rain throws up a faint spray haze at ground level
                    if (mistFx != null && PerfLevelNow < 2 && nrm.y > 0.7f && Random.value < 0.12f)
                    {
                        ep.position = pos + nrm * 0.05f;
                        ep.velocity = nrm * 0.12f;
                        ep.startSize = Random.Range(0.3f, 0.6f);
                        ep.startLifetime = Random.Range(0.6f, 1.0f);
                        ep.startColor = new Color(rc.r, rc.g, rc.b, Random.Range(0.04f, 0.08f));
                        mistFx.Emit(ep, 1);
                    }
                }
                else if (flakeFx != null)
                {
                    // the flake settles on the surface and melts away...
                    ep.position = pos + nrm * 0.012f;
                    ep.velocity = Vector3.zero;
                    ep.startSize = Random.Range(0.04f, 0.08f);
                    ep.startLifetime = Random.Range(2f, 4f);
                    ep.startColor = new Color(1f, 1f, 1f, 0.8f);
                    flakeFx.Emit(ep, 1);
                    // ...and a puff of snow kicks up
                    int c = Random.Range(1, 3);
                    for (int k = 0; k < c; k++)
                    {
                        ep.velocity = nrm * Random.Range(0.25f, 0.6f) + new Vector3(Random.Range(-0.25f, 0.25f), 0f, Random.Range(-0.25f, 0.25f));
                        ep.startSize = Random.Range(0.02f, 0.04f);
                        ep.startLifetime = Random.Range(0.4f, 0.8f);
                        ep.startColor = new Color(1f, 1f, 1f, 0.9f);
                        flakeFx.Emit(ep, 1);
                    }
                }
            }
        }

        ParticleSystem BuildWeather(string name, bool rain, bool far = false)
        {
            var go = new GameObject(name);
            DontDestroyOnLoad(go);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = rain ? (far ? 5000 : 6000) : 4000;
            main.startLifetime = rain ? (far ? 2.2f : 1.4f) : 7f;
            main.startSpeed = 0f;
            main.gravityModifier = 0f;
            // Rain: thin streaks with varied thickness and brightness. Near layer = brighter/thicker,
            // far layer = fine and faint. Uniform streaks are what makes rain look fake.
            main.startSize = rain ? (far ? new ParticleSystem.MinMaxCurve(0.004f, 0.008f) : new ParticleSystem.MinMaxCurve(0.007f, 0.014f))
                                  : new ParticleSystem.MinMaxCurve(0.04f, 0.09f);
            if (rain)
                main.startColor = new ParticleSystem.MinMaxGradient(
                    new Color(0.8f, 0.88f, 1f, far ? 0.08f : 0.2f),
                    new Color(0.8f, 0.88f, 1f, far ? 0.22f : 0.55f));
            else
                main.startColor = new Color(1f, 1f, 1f, 0.9f);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = rain ? (far ? new Vector3(64f, 0.5f, 64f) : new Vector3(24f, 0.5f, 24f)) : new Vector3(30f, 0.5f, 30f);

            // All three axes must use the same curve mode (TwoConstants)
            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            float side = rain ? 0.2f : 0.4f;
            // rain falls at a slight consistent angle (wind) instead of dead straight down
            vel.x = rain ? new ParticleSystem.MinMaxCurve(-1.4f, -0.9f) : new ParticleSystem.MinMaxCurve(-side, side);
            vel.y = rain ? new ParticleSystem.MinMaxCurve(-15f, -10f) : new ParticleSystem.MinMaxCurve(-1.2f, -0.7f);
            vel.z = rain ? new ParticleSystem.MinMaxCurve(-0.2f, 0.2f) : new ParticleSystem.MinMaxCurve(-side, side);

            if (!rain)
            {
                var noise = ps.noise;
                noise.enabled = true;
                noise.strength = 0.4f;
                noise.frequency = 0.3f;
                noise.scrollSpeed = 0.2f;
            }

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.material = rain ? rainMat : weatherMat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            if (rain)
            {
                r.renderMode = ParticleSystemRenderMode.Stretch;
                r.velocityScale = 0.035f;
                r.lengthScale = 1f;
            }
            else
            {
                r.renderMode = ParticleSystemRenderMode.Billboard;
            }

            if (far) return ps;                 // far layer is visual only: no collision, no splashes

            // Hit the world: die on contact and tell us where (for splashes)
            var cl = ps.collision;
            cl.enabled = false;                 // switched on by ApplyWeather when Splashes is on
            cl.type = ParticleSystemCollisionType.World;
            cl.mode = ParticleSystemCollisionMode.Collision3D;
            cl.dampen = 1f;
            cl.bounce = 0f;
            cl.lifetimeLoss = 1f;
            cl.quality = ParticleSystemCollisionQuality.Low;
            cl.maxCollisionShapes = 128;
            cl.enableDynamicColliders = false;  // ignore players and moving things
            cl.collidesWith = ~0;
            cl.sendCollisionMessages = true;
            go.AddComponent<WeatherCollisionRelay>().Init(this, rain);
            return ps;
        }

        void ApplyWeather()
        {
            bool rainOn = RainOn;          // normal rain switch OR the thunderstorm (Storm.cs)
            float rainAmt = RainAmt;
            SetWeather(rainPS, rainOn, rainAmt * 4000f * RainScale);
            SetWeather(rainFarPS, rainOn, rainAmt * 1800f * RainScale);
            ApplyRainColor();
            SetWeather(snowPS, enabledCfg.Value && snowEnabled.Value, snowAmount.Value * 600f * RainScale);
            int pl = Mathf.Clamp(PerfLevelNow, 0, 2);
            if (pl != lastWeatherPerf && rainPS != null && rainFarPS != null)
            {
                lastWeatherPerf = pl;
                if (rainPS != null)
                {
                    var sh = rainPS.shape; float w = pl >= 2 ? 16f : 24f; sh.scale = new Vector3(w, 0.5f, w);
                    var c = rainPS.collision; c.maxCollisionShapes = pl >= 2 ? 48 : 128;
                }
                if (rainFarPS != null) { var sh = rainFarPS.shape; float w = pl >= 2 ? 40f : 64f; sh.scale = new Vector3(w, 0.5f, w); }
            }
            CrumbOnce("weather: collision toggle");
            if (rainPS != null) { var c = rainPS.collision; c.enabled = splashEnabled.Value; }
            if (snowPS != null) { var c = snowPS.collision; c.enabled = splashEnabled.Value; }
        }

        // Rain colour setting: near drops are brighter, far ones fainter (new drops pick it up straight away)
        void ApplyRainColor()
        {
            Color c = rainColor.Value;
            if (rainPS != null)
            {
                var m = rainPS.main;
                m.startColor = new ParticleSystem.MinMaxGradient(new Color(c.r, c.g, c.b, 0.2f), new Color(c.r, c.g, c.b, 0.55f));
            }
            if (rainFarPS != null)
            {
                var m = rainFarPS.main;
                m.startColor = new ParticleSystem.MinMaxGradient(new Color(c.r, c.g, c.b, 0.08f), new Color(c.r, c.g, c.b, 0.22f));
            }
        }

        static void SetWeather(ParticleSystem ps, bool on, float rate)
        {
            if (ps == null) return;
            var em = ps.emission;
            em.rateOverTime = rate;
            if (on && !ps.isPlaying) ps.Play(false);
            else if (!on && ps.isPlaying) ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }

        void UpdateWeatherPosition()
        {
            if (rainPS == null) return;
            var cam = ViewCamera();
            if (cam == null) return;
            Vector3 p = cam.transform.position;
            weatherCamPos = p;
            rainPS.transform.position = p + Vector3.up * 12f;
            if (rainFarPS != null) rainFarPS.transform.position = p + Vector3.up * 14f;
            snowPS.transform.position = p + Vector3.up * 8f;
        }

        Material MakeParticleMaterial(Texture2D tex)
        {
            string[] shaders =
            {
                "Universal Render Pipeline/Particles/Unlit",
                "Universal Render Pipeline/Particles/Simple Lit",
                "Universal Render Pipeline/Unlit",
                "Sprites/Default",
                "Legacy Shaders/Particles/Alpha Blended",
                "Hidden/Internal-Colored",
            };
            foreach (var name in shaders)
            {
                var s = Shader.Find(name);
                if (s == null) continue;

                var m = new Material(s);
                if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
                else if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
                if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f);
                if (m.HasProperty("_Blend")) m.SetFloat("_Blend", 0f);
                if (m.HasProperty("_SrcBlend")) m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                if (m.HasProperty("_DstBlend")) m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                if (m.HasProperty("_ZWrite")) m.SetInt("_ZWrite", 0);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = 3000;

                Logger.LogInfo("Weather shader: " + name);
                return m;
            }
            Logger.LogWarning("No particle shader found - rain/snow won't show.");
            return null;
        }

        // A thin streak: soft across its width, tapering to nothing at both ends
        static Texture2D StreakTex(int w, int h)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w * 2f - 1f;                    // -1..1 across
                float v = (y + 0.5f) / h;                              // 0..1 along
                float across = Mathf.Exp(-u * u * 4f);
                float along = Mathf.Pow(Mathf.Sin(v * Mathf.PI), 0.7f);
                t.SetPixel(x, y, new Color(1f, 1f, 1f, across * along));
            }
            t.Apply();
            return t;
        }

        static Texture2D SoftDot(int size)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            float c = (size - 1) / 2f;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float a = Mathf.Clamp01(1f - Vector2.Distance(new Vector2(x, y), new Vector2(c, c)) / c);
                t.SetPixel(x, y, new Color(1f, 1f, 1f, a * a));
            }
            t.Apply();
            return t;
        }
    }

    // Sits on the rain/snow particle systems and passes collision events to the plugin
    internal class WeatherCollisionRelay : MonoBehaviour
    {
        Plugin plugin;
        bool rain;
        ParticleSystem ps;
        readonly List<ParticleCollisionEvent> events = new List<ParticleCollisionEvent>();

        public void Init(Plugin p, bool isRain) { plugin = p; rain = isRain; ps = GetComponent<ParticleSystem>(); }

        void OnParticleCollision(GameObject other)
        {
            if (plugin == null || ps == null) return;
            int n = ps.GetCollisionEvents(other, events);
            plugin.OnWeatherHit(rain, events, n);
        }
    }
}
