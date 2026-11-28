using System;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace GTShaderMod
{
    // Real fog, glossy reflections and ambient occlusion for every surface, drawn as one full-screen
    // pass that reads the depth buffer (so it works no matter what shaders the map uses).
    // Also holds the lighting and quality settings.
    public partial class Plugin
    {
        // Fog
        internal ConfigEntry<float> fogStart, fogHeightFalloff, fogBaseHeight, fogSky, fogSunGlow;
        // Gloss
        internal ConfigEntry<float> glossShine, glossFresnel, glossMirror, wetness;
        internal ConfigEntry<bool> glossDebug;
        // Ambient occlusion
        internal ConfigEntry<bool> aoEnabled;
        internal ConfigEntry<float> aoAmount, aoRadius;
        // Lighting
        internal ConfigEntry<bool> lightingEnabled;
        internal ConfigEntry<float> sunIntensity, ambientIntensity, shadowStrength;
        internal ConfigEntry<Color> sunTint;
        // Quality
        internal ConfigEntry<bool> qualityEnabled, softShadowsCfg, hdrCfg, anisoCfg;
        internal ConfigEntry<float> renderScaleCfg, shadowDistanceCfg;
        internal ConfigEntry<int> msaaCfg;
        // Performance: 0 = High quality, 1 = Balanced, 2 = VR 72 fps
        internal ConfigEntry<int> perfLevel;
        // Extra post effects
        internal ConfigEntry<bool> dofEnabled, mbEnabled, splitEnabled;
        internal ConfigEntry<float> dofStart, dofEnd, dofRadius, mbIntensity, splitBalance;
        internal ConfigEntry<Color> splitShadows, splitHighlights;

        Shader bundledWorldShader;
        Material worldMat;
        ScriptableRendererFeature worldFeature;
        bool worldFeatureOn;
        internal bool worldFxReady;
        internal string worldStatus = "not loaded";

        static readonly int idFogColor = Shader.PropertyToID("_DG_FogColor");
        static readonly int idFog = Shader.PropertyToID("_DG_Fog");
        static readonly int idFog2 = Shader.PropertyToID("_DG_Fog2");
        static readonly int idGloss = Shader.PropertyToID("_DG_Gloss");
        static readonly int idGloss2 = Shader.PropertyToID("_DG_Gloss2");
        static readonly int idPuddle = Shader.PropertyToID("_DG_Puddle");
        static readonly int idSunDir = Shader.PropertyToID("_DG_SunDir");
        static readonly int idSunCol = Shader.PropertyToID("_DG_SunColor");
        static readonly int idSky = Shader.PropertyToID("_DG_SkyColor");

        void BindWorldConfig()
        {
            fogStart         = B("Fog", "Start Distance", 5f, "Meters before fog begins");
            fogHeightFalloff = B("Fog", "Height Falloff", 0.0f, "0 = same everywhere, higher = fog hugs the ground");
            fogBaseHeight    = B("Fog", "Base Height", 0f, "Height where ground fog is thickest");
            fogSky           = B("Fog", "Sky Fog", 0.5f, "How much the sky is tinted by fog");
            fogSunGlow       = B("Fog", "Sun Glow", 0.3f, "Fog glows toward the sun");

            glossShine       = B("Surfaces", "Shininess", 48f, "Size of the highlight (higher = tighter)");
            glossFresnel     = B("Surfaces", "Edge Reflection", 0.5f, "Sky reflection at glancing angles");
            glossMirror      = B("Surfaces", "Mirror Look", 1.0f, "0 = soft plastic gloss, 1 = sharp glassy/mirror reflections (screen-space)");
            glossDebug       = B("Surfaces", "Debug Normals", false, "Shows surface normals as colours (to check gloss is working)");
            wetness          = B("Surfaces", "Wetness", 0f, "Wet look: darker and shinier everywhere");

            aoEnabled        = B("AmbientOcclusion", "Enabled", false, "Darkens corners and crevices");
            aoAmount         = B("AmbientOcclusion", "Amount", 0.6f, "0-1");
            aoRadius         = B("AmbientOcclusion", "Radius", 0.6f, "Meters");

            lightingEnabled  = B("Lighting", "Enabled", false, "Adjust the sun and ambient light");
            sunIntensity     = B("Lighting", "Sun Intensity", 1f, "Multiplier");
            sunTint          = B("Lighting", "Sun Tint", Color.white, "Multiplies the sun color");
            ambientIntensity = B("Lighting", "Ambient Intensity", 1f, "Multiplier");
            shadowStrength   = B("Lighting", "Shadow Strength", 1f, "0-1");

            qualityEnabled   = B("Quality", "Enabled", false, "Override the game's graphics quality");
            renderScaleCfg   = B("Quality", "Render Scale", 1f, "Higher = sharper but slower");
            msaaCfg          = B("Quality", "MSAA", 2, "Edge smoothing: 0 off, 1 = 2x, 2 = 4x, 3 = 8x");
            shadowDistanceCfg = B("Quality", "Shadow Distance", 60f, "Meters");
            softShadowsCfg   = B("Quality", "Soft Shadows", true, "Smoother shadow edges");
            hdrCfg           = B("Quality", "HDR", false, "Brighter highlights, much better bloom");
            anisoCfg         = B("Quality", "Sharp Textures", true, "Anisotropic filtering");

            perfLevel        = B("Performance", "Level", 2, "0 = High quality, 1 = Balanced, 2 = VR 72 fps (cheaper reflections, shorter range, lighter rain, no DOF/motion blur/grain/chromatic)");

            dofEnabled       = B("DepthOfField", "Enabled", false, "Blur far away things");
            dofStart         = B("DepthOfField", "Start", 15f, "Meters where blur starts");
            dofEnd           = B("DepthOfField", "End", 70f, "Meters where blur is full");
            dofRadius        = B("DepthOfField", "Max Blur", 2f, "1-8");
            mbEnabled        = B("MotionBlur", "Enabled", false, "Blur while turning (can feel odd in VR)");
            mbIntensity      = B("MotionBlur", "Intensity", 0.3f, "0-1");
            splitEnabled     = B("SplitToning", "Enabled", false, "Different tint in shadows and highlights");
            splitShadows     = B("SplitToning", "Shadows", new Color(0.35f, 0.5f, 0.9f), "Shadow tint");
            splitHighlights  = B("SplitToning", "Highlights", new Color(1f, 0.8f, 0.6f), "Highlight tint");
            splitBalance     = B("SplitToning", "Balance", 0f, "-100 to 100");
        }

        // ---------------- Loading the shader and adding the pass ----------------
        void FindWorldShader()
        {
            if (shaderBundle == null) return;
            foreach (var s in shaderBundle.LoadAllAssets<Shader>())
                if (s != null && s.name == "Hidden/DIGITA/World") { bundledWorldShader = s; break; }
            FindSkyShader();
            if (bundledWorldShader == null)
                worldStatus = "no world shader in 'gtshader' - rebuild the bundle with the new Unity script";
        }

        void SetupWorldPass()
        {
            if (worldFeature != null) return;
            if (bundledWorldShader == null || rendererData == null) return;

            try
            {
                Crumb("world: looking for FullScreenPassRendererFeature");
                var ftype = typeof(UniversalRendererData).Assembly.GetType("UnityEngine.Rendering.Universal.FullScreenPassRendererFeature");
                if (ftype == null)
                {
                    worldStatus = "this game's URP has no FullScreenPassRendererFeature";
                    Logger.LogWarning("World: " + worldStatus);
                    return;
                }

                Crumb("world: creating material");
                worldMat = new Material(bundledWorldShader) { hideFlags = HideFlags.HideAndDontSave };
                var feat = ScriptableObject.CreateInstance(ftype) as ScriptableRendererFeature;
                if (feat == null) { worldStatus = "couldn't create the renderer feature"; Logger.LogWarning("World: " + worldStatus); return; }
                feat.name = "DigitaWorld";
                Crumb("world: feature created");

                bool ok = SetMember(feat, "passMaterial", worldMat);
                ok &= SetMember(feat, "passIndex", 0);
                ok &= SetMember(feat, "fetchColorBuffer", true);
                ok &= SetMember(feat, "injectionPoint", "BeforeRenderingPostProcessing");
                ok &= SetMember(feat, "requirements", ScriptableRenderPassInput.Depth);
                if (!ok)
                {
                    worldStatus = "renderer feature settings not found (see log)";
                    DumpMembers(ftype);
                    return;
                }

                Crumb("world: settings applied, adding feature");
                rendererData.rendererFeatures.Add(feat);
                feat.SetActive(false);
                worldFeature = feat;
                worldFeatureOn = false;
                SetupSkyPass(ftype);
                rendererData.SetDirty();
                Crumb("world: feature added, rebuilding");
                ForceRendererRebuild();

                worldFxReady = true;
                worldStatus = "ready";
                Logger.LogInfo("World: fog/gloss/AO pass added to the renderer");
            }
            catch (Exception e)
            {
                worldStatus = "failed: " + (e.InnerException ?? e).Message;
                Logger.LogError("World: " + worldStatus);
            }
        }

        static bool SetMember(object o, string name, object value)
        {
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            try
            {
                var t = o.GetType();
                Type mt = null; FieldInfo fi = t.GetField(name, f); PropertyInfo pi = null;
                if (fi != null) mt = fi.FieldType;
                else
                {
                    pi = t.GetProperty(name, f);
                    if (pi == null || !pi.CanWrite) return false;
                    mt = pi.PropertyType;
                }

                object v = value;
                if (mt.IsEnum)
                {
                    if (value is string) v = Enum.Parse(mt, (string)value);
                    else if (value is Enum) v = Enum.ToObject(mt, Convert.ToInt32(value));
                    else v = Enum.ToObject(mt, value);
                }
                else if (!mt.IsInstanceOfType(value))
                    v = Convert.ChangeType(value, mt);

                if (fi != null) fi.SetValue(o, v); else pi.SetValue(o, v);
                return true;
            }
            catch { return false; }
        }

        static object GetMember(object o, string name)
        {
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            try
            {
                var fi = o.GetType().GetField(name, f);
                if (fi != null) return fi.GetValue(o);
                var pi = o.GetType().GetProperty(name, f);
                if (pi != null && pi.CanRead) return pi.GetValue(o);
            }
            catch { }
            return null;
        }

        void DumpMembers(Type t)
        {
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            foreach (var fi in t.GetFields(f)) Logger.LogInfo($"  World field {fi.FieldType.Name} {fi.Name}");
            foreach (var pi in t.GetProperties(f)) Logger.LogInfo($"  World prop {pi.PropertyType.Name} {pi.Name}");
        }

        // ---------------- Per-frame update ----------------
        Light sunLight;
        float nextSunSearch;

        Light FindSun()
        {
            if (sunLight != null) return sunLight;
            sunLight = RenderSettings.sun;
            if (sunLight == null && Time.unscaledTime >= nextSunSearch)
            {
                nextSunSearch = Time.unscaledTime + 3f;
                foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l != null && l.type == LightType.Directional && l.enabled) { sunLight = l; break; }
            }
            return sunLight;
        }

        static readonly float[] ssrSteps = { 32f, 16f, 8f };
        static readonly float[] maxDist  = { 80f, 55f, 40f };
        static readonly float[] aoTaps   = { 8f, 4f, 4f };

        void UpdateWorldFx()
        {
            if (!worldFxReady || worldMat == null || worldFeature == null) return;

            bool master = enabledCfg.Value;
            bool fog = master && fogEnabled.Value;
            bool gloss = master && glossEnabled.Value;
            bool wet = master && wetness.Value > 0.001f;
            bool ao = master && aoEnabled.Value;
            bool puddle = master && puddleAmount.Value > 0.001f;
            bool any = fog || gloss || wet || ao || puddle;

            var sun = FindSun();
            Vector3 dir = new Vector3(0.35f, 0.8f, 0.45f).normalized;
            Color sunCol = Color.white;
            if (sun != null)
            {
                dir = -sun.transform.forward;
                sunCol = sun.color * Mathf.Clamp(sun.intensity, 0.2f, 1.5f);
            }
            Color sky = Color.Lerp(RenderSettings.ambientSkyColor, new Color(0.55f, 0.7f, 0.95f), 0.5f);
            any |= UpdateSkyFx(master, sunCol, dir, ref sky);   // sky styles + sun rays (also drives the separate sky pass)

            if (any != worldFeatureOn) { worldFeatureOn = any; worldFeature.SetActive(any); }
            if (!any) return;

            Color fc = StormFogColor(fogColor.Value);   // darkens in a storm, flashes with lightning
            worldMat.SetVector(idFogColor, new Vector4(fc.r, fc.g, fc.b, 1f));
            worldMat.SetVector(idFog, new Vector4(fogDensity.Value, fogStart.Value, fogHeightFalloff.Value, fog ? 1f : 0f));
            worldMat.SetVector(idFog2, new Vector4(fogBaseHeight.Value, fogSky.Value, fogSunGlow.Value, 0f));
            worldMat.SetVector(idGloss, new Vector4(gloss ? glossiness.Value * 2f : 0f, glossShine.Value, glossFresnel.Value, ao ? aoAmount.Value : 0f));
            worldMat.SetVector(idGloss2, new Vector4(aoRadius.Value, wet ? wetness.Value : 0f, glossDebug.Value ? 1f : 0f, glossMirror.Value));
            // x puddle amount, y reflection ray steps, z max effect distance (m), w AO samples
            int pl = Mathf.Clamp(PerfLevelNow, 0, 2);
            worldMat.SetVector(idPuddle, new Vector4(puddle ? puddleAmount.Value : 0f, ssrSteps[pl], maxDist[pl], aoTaps[pl]));
            worldMat.SetVector(idSunDir, new Vector4(dir.x, dir.y, dir.z, 0f));
            worldMat.SetVector(idSunCol, new Vector4(sunCol.r, sunCol.g, sunCol.b, 1f));
            worldMat.SetVector(idSky, new Vector4(sky.r, sky.g, sky.b, 1f));
        }

        // ---------------- Lighting ----------------
        bool lightBaseSaved;
        float baseSunIntensity, baseAmbient, baseShadowStrength;
        Color baseSunColor;
        Light lightBaseOwner;

        void UpdateLighting()
        {
            var sun = FindSun();
            bool on = enabledCfg.Value && lightingEnabled.Value;

            if (on)
            {
                if (sun != null)
                {
                    if (!lightBaseSaved || lightBaseOwner != sun)
                    {
                        lightBaseOwner = sun;
                        baseSunIntensity = sun.intensity; baseSunColor = sun.color; baseShadowStrength = sun.shadowStrength;
                    }
                    sun.intensity = baseSunIntensity * sunIntensity.Value;
                    sun.color = baseSunColor * sunTint.Value;
                    sun.shadowStrength = Mathf.Clamp01(shadowStrength.Value);
                }
                if (!lightBaseSaved) { baseAmbient = RenderSettings.ambientIntensity; }
                lightBaseSaved = true;
                RenderSettings.ambientIntensity = baseAmbient * ambientIntensity.Value;
            }
            else if (lightBaseSaved)
            {
                if (lightBaseOwner != null)
                {
                    lightBaseOwner.intensity = baseSunIntensity;
                    lightBaseOwner.color = baseSunColor;
                    lightBaseOwner.shadowStrength = baseShadowStrength;
                }
                RenderSettings.ambientIntensity = baseAmbient;
                lightBaseSaved = false;
            }
        }

        // ---------------- Quality ----------------
        readonly System.Collections.Generic.Dictionary<string, object> qualityOriginals = new System.Collections.Generic.Dictionary<string, object>();
        bool qualityApplied;
        int origAniso = -1;

        void ApplyQuality()
        {
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp == null) return;
            bool on = enabledCfg.Value && qualityEnabled.Value;

            if (on)
            {
                int[] msaaValues = { 1, 2, 4, 8 };
                Q(urp, "renderScale", renderScaleCfg.Value);
                Q(urp, "msaaSampleCount", msaaValues[Mathf.Clamp(msaaCfg.Value, 0, 3)]);
                Q(urp, "shadowDistance", shadowDistanceCfg.Value);
                Q(urp, "supportsSoftShadows", softShadowsCfg.Value);
                Q(urp, "supportsHDR", hdrCfg.Value);
                if (origAniso < 0) origAniso = (int)QualitySettings.anisotropicFiltering;
                QualitySettings.anisotropicFiltering = anisoCfg.Value ? AnisotropicFiltering.ForceEnable : (AnisotropicFiltering)origAniso;
                qualityApplied = true;
            }
            else if (qualityApplied)
            {
                foreach (var kv in qualityOriginals) SetMember(urp, kv.Key, kv.Value);
                if (origAniso >= 0) QualitySettings.anisotropicFiltering = (AnisotropicFiltering)origAniso;
                qualityApplied = false;
            }
        }

        void Q(UniversalRenderPipelineAsset urp, string prop, object value)
        {
            if (!qualityOriginals.ContainsKey(prop))
            {
                var cur = GetMember(urp, prop);
                if (cur != null) qualityOriginals[prop] = cur;
            }
            if (!SetMember(urp, prop, value)) Logger.LogWarning("Quality: couldn't set " + prop);
        }
    }
}
