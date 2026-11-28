using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace GTShaderMod
{
    // Visual-only mod: post-processing, fog, weather particles and surface gloss.
    // It doesn't touch gameplay, movement or networking.
    [BepInPlugin(GUID, "Digita", VERSION)]
    public partial class Plugin : BaseUnityPlugin
    {
        public const string GUID = "com.yourname.gtshadermod";
        public const string VERSION = "0.9.21";
        public const string MODNAME = "DIGITA"; // name shown on the loading screen and menu

        // ---------------- Settings ----------------
        internal ConfigEntry<bool> enabledCfg;
        internal ConfigEntry<KeyboardShortcut> menuKey;
        internal ConfigEntry<bool> showHint;

        internal ConfigEntry<float> bloomIntensity, bloomThreshold, bloomScatter;
        internal ConfigEntry<Color> bloomTint;

        internal ConfigEntry<float> exposure, contrast, saturation, hueShift, temperature, wbTint;
        internal ConfigEntry<Color> colorFilter;
        internal ConfigEntry<bool> acesTonemap;

        internal ConfigEntry<float> vignetteIntensity, chromaticAberration, filmGrain;

        internal ConfigEntry<bool> glossEnabled;
        internal ConfigEntry<float> glossiness;

        internal ConfigEntry<bool> fogEnabled, legacyFog;
        internal ConfigEntry<Color> fogColor;
        internal ConfigEntry<float> fogDensity;

        internal ConfigEntry<bool> rainEnabled, snowEnabled;
        internal ConfigEntry<float> rainAmount, snowAmount;

        readonly List<ConfigEntryBase> allEntries = new List<ConfigEntryBase>();

        // ---------------- Post-processing ----------------
        GameObject volumeObject;
        Volume volume;
        Bloom bloom;
        ColorAdjustments colorAdjustments;
        WhiteBalance whiteBalance;
        Tonemapping tonemapping;
        Vignette vignette;
        ChromaticAberration chromatic;
        FilmGrain grain;
        DepthOfField dof;
        MotionBlur motionBlur;
        SplitToning splitToning;
        readonly System.Collections.Generic.HashSet<ConfigEntryBase> keepOnReset = new System.Collections.Generic.HashSet<ConfigEntryBase>();

        float nextCameraCheck;

        ConfigEntry<T> B<T>(string section, string key, T def, string desc)
        {
            var e = Config.Bind(section, key, def, desc);
            allEntries.Add(e);
            return e;
        }

        // Boot trail: each line is written to disk immediately, so if the game crashes the LAST line
        // in BepInEx\GTShaderMod_boot.log shows what it was doing.
        static string crumbPath;
        static readonly System.Collections.Generic.HashSet<string> crumbSeen = new System.Collections.Generic.HashSet<string>();
        static void Crumb(string msg)
        {
            try
            {
                if (crumbPath == null)
                {
                    crumbPath = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "GTShaderMod_boot.log");
                    System.IO.File.WriteAllText(crumbPath, "");
                }
                System.IO.File.AppendAllText(crumbPath, System.DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + "\r\n");
            }
            catch { }
        }
        static void CrumbOnce(string msg) { if (crumbSeen.Add(msg)) Crumb(msg); }

        void Awake()
        {
            Crumb("Awake start (v" + VERSION + ")");
            Config.SaveOnConfigSet = false; // don't write the file on every slider movement

            enabledCfg          = B("General", "Enabled", true, "Turn the shader on or off");
            menuKey             = B("General", "Menu Key", new KeyboardShortcut(KeyCode.Tab), "Key that opens/closes the menu");

            bloomIntensity      = B("Bloom", "Intensity", 1.2f, "Glow strength (0 = off)");
            bloomThreshold      = B("Bloom", "Threshold", 0.9f, "Brightness needed before things glow");
            bloomScatter        = B("Bloom", "Scatter", 0.7f, "How far the glow spreads (0-1)");
            bloomTint           = B("Bloom", "Tint", new Color(1f, 0.85f, 0.95f), "Glow color");

            exposure            = B("Color", "Exposure", 0.15f, "Brightness (-2 to 2)");
            contrast            = B("Color", "Contrast", 12f, "-100 to 100");
            saturation          = B("Color", "Saturation", 18f, "-100 to 100");
            hueShift            = B("Color", "Hue Shift", 0f, "-180 to 180");
            temperature         = B("Color", "Temperature", 0f, "Cool (-100) to warm (100)");
            wbTint              = B("Color", "Tint", 0f, "Green (-100) to magenta (100)");
            colorFilter         = B("Color", "Filter", new Color(1f, 0.96f, 0.98f), "Color over the whole screen");
            acesTonemap         = B("Color", "ACES Tonemapping", true, "Cinematic tone curve");

            vignetteIntensity   = B("Lens", "Vignette", 0.22f, "Dark screen edges (0-1)");
            chromaticAberration = B("Lens", "Chromatic Aberration", 0f, "Color fringing at edges (0-1)");
            filmGrain           = B("Lens", "Film Grain", 0f, "Grain (0-1)");

            glossEnabled        = B("Surfaces", "Gloss Enabled", false, "Make surfaces shinier");
            glossiness          = B("Surfaces", "Glossiness", 0.5f, "0 = original, 1 = mirror smooth");

            legacyFog           = B("Fog", "Legacy Fog", false, "Old fallback that edits the game's own fog when the world shader is missing. Crashes some setups, leave off");
            fogEnabled          = B("Fog", "Enabled", false, "Override the map's fog");
            fogColor            = B("Fog", "Color", new Color(0.95f, 0.8f, 0.9f), "Fog color");
            fogDensity          = B("Fog", "Density", 0.01f, "Fog thickness");

            rainEnabled         = B("Weather", "Rain", false, "Rain around you");
            rainAmount          = B("Weather", "Rain Amount", 0.5f, "0-1");
            snowEnabled         = B("Weather", "Snow", false, "Snow around you");
            snowAmount          = B("Weather", "Snow Amount", 0.5f, "0-1");

            showHint            = B("General", "Show Hint", true, "Small label in the corner showing the keys");
            BindFreecamConfig();
            BindBundleConfig();
            BindIntroConfig();
            BindWorldConfig();
            BindUiConfig();
            BindSoundConfig();
            BindPresetConfig();
            BindWeatherConfig();
            BindStormConfig();
            BindStreamConfig();
            BindWindowConfig();
            BindSkyConfig();

            foreach (ConfigEntryBase k in new ConfigEntryBase[] { menuKey, enabledCfg, freecamKey, showHint, showFps, useBundle, showIntro,
                                                                  themeIndex, windowOpacity, animSpeed, dragSmooth, soundsEnabled, soundVolume, activePresetName,
                                                                  qualityEnabled, renderScaleCfg, msaaCfg, shadowDistanceCfg, softShadowsCfg, hdrCfg, anisoCfg, perfLevel,
                                                                  streamEnabled, streamKey, streamPriority, streamHideOverlay,
                                                                  skyAuto, skyHideObjects, skyKeepObjects })
                keepOnReset.Add(k);

            BuildBuiltinPresets();
            Crumb("config bound");
            RefreshUserPresets();
            Crumb("presets listed");

            Config.Save();
            Config.SettingChanged += (_, args) =>
            {
                if (applyingPreset) return;   // a preset is being applied; it calls ApplyAll once at the end
                if (args.ChangedSetting != null && !keepOnReset.Contains(args.ChangedSetting)) presetDirty = true;
                applyPending = true;   // applied once per frame in Update (dragging a slider fires many events per frame)
            };
            SceneManager.sceneLoaded += OnSceneLoaded;

            Crumb("CreateVolume");
            CreateVolume();
            Crumb("CreateWeather");
            CreateWeather();
            Crumb("LoadShaderBundle");
            LoadShaderBundle();
            Crumb("ApplyAll");
            ApplyAll();
            Crumb("Awake done");
            Logger.LogInfo($"{MODNAME} {VERSION} loaded. Menu key: {menuKey.Value}");
        }

        bool applyPending;

        void ApplyAll()
        {
            CrumbOnce("ApplyAll: stream");  ApplyStream();   // first: it decides PerfLevelNow for the effects below
            CrumbOnce("ApplyAll: bundle");  ApplyBundle();
            CrumbOnce("ApplyAll: postfx");  ApplyPostFX();
            CrumbOnce("ApplyAll: quality"); ApplyQuality();
            CrumbOnce("ApplyAll: cameras"); SetupCameras();
            CrumbOnce("ApplyAll: fog");     ApplyFog();
            CrumbOnce("ApplyAll: weather"); ApplyWeather();
            CrumbOnce("ApplyAll: done");
            glossDirty = true;
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            fogApplied = false;   // new scene brings its own fog settings
            skyRescanNow = true;  // new scene may bring its own sky objects
            ApplyFog();
            glossDirty = true;
        }

        // ---------------- Post-processing ----------------
        void CreateVolume()
        {
            volumeObject = new GameObject("GTShaderMod_Volume");
            DontDestroyOnLoad(volumeObject);

            volume = volumeObject.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 100;

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            bloom            = profile.Add<Bloom>(true);
            colorAdjustments = profile.Add<ColorAdjustments>(true);
            whiteBalance     = profile.Add<WhiteBalance>(true);
            tonemapping      = profile.Add<Tonemapping>(true);
            vignette         = profile.Add<Vignette>(true);
            chromatic        = profile.Add<ChromaticAberration>(true);
            grain            = profile.Add<FilmGrain>(true);
            dof              = profile.Add<DepthOfField>(true);
            motionBlur       = profile.Add<MotionBlur>(true);
            splitToning      = profile.Add<SplitToning>(true);
            volume.profile = profile;
        }

        // Sets a post-processing parameter by name if this game's URP has it (older versions don't)
        static void OverrideVol(object vol, string field, object value)
        {
            try
            {
                object prm = GetMember(vol, field);
                if (prm == null) return;
                foreach (var m in prm.GetType().GetMethods())
                {
                    if (m.Name != "Override" || m.GetParameters().Length != 1) continue;
                    var pt = m.GetParameters()[0].ParameterType;
                    if (pt.IsEnum && value is string) { m.Invoke(prm, new object[] { System.Enum.Parse(pt, (string)value) }); return; }
                    if (pt.IsAssignableFrom(value.GetType())) { m.Invoke(prm, new object[] { value }); return; }
                }
            }
            catch { }
        }

        void ApplyPostFX()
        {
            if (volume == null) return;
            volume.weight = enabledCfg.Value ? 1f : 0f;
            volume.enabled = enabledCfg.Value;

            bloom.threshold.Override(bloomThreshold.Value);
            bloom.scatter.Override(Mathf.Clamp01(bloomScatter.Value));
            bloom.tint.Override(bloomTint.Value);
            int pl = Mathf.Clamp(PerfLevelNow, 0, 2);
            OverrideVol(bloom, "highQualityFiltering", pl == 0);
            OverrideVol(bloom, "downscale", pl == 0 ? "Half" : "Quarter");
            OverrideVol(bloom, "maxIterations", pl == 0 ? 6 : (pl == 1 ? 5 : 4));

            colorAdjustments.contrast.Override(contrast.Value);
            colorAdjustments.hueShift.Override(hueShift.Value);
            ApplyStormGrade();   // exposure, saturation, colour filter (+ storm darkness / lightning flash on top)

            whiteBalance.temperature.Override(temperature.Value);
            whiteBalance.tint.Override(wbTint.Value);

            tonemapping.mode.Override(acesTonemap.Value ? TonemappingMode.ACES : TonemappingMode.None);

            vignette.intensity.Override(Mathf.Clamp01(vignetteIntensity.Value));
            vignette.smoothness.Override(0.4f);
            chromatic.intensity.Override(pl >= 2 ? 0f : Mathf.Clamp01(chromaticAberration.Value));
            grain.type.Override(FilmGrainLookup.Thin1);
            grain.intensity.Override(pl >= 2 ? 0f : Mathf.Clamp01(filmGrain.Value));

            bool dofOn = dofEnabled.Value && pl < 2;
            dof.active = dofOn;
            dof.mode.Override(dofOn ? DepthOfFieldMode.Gaussian : DepthOfFieldMode.Off);
            dof.gaussianStart.Override(dofStart.Value);
            dof.gaussianEnd.Override(Mathf.Max(dofEnd.Value, dofStart.Value + 1f));
            dof.gaussianMaxRadius.Override(dofRadius.Value);

            bool mbOn = mbEnabled.Value && pl < 2;
            motionBlur.active = mbOn;
            motionBlur.intensity.Override(mbOn ? Mathf.Clamp01(mbIntensity.Value) : 0f);

            splitToning.active = splitEnabled.Value;
            splitToning.shadows.Override(splitShadows.Value);
            splitToning.highlights.Override(splitHighlights.Value);
            splitToning.balance.Override(splitBalance.Value);
        }

        // ---------------- Fog ----------------
        bool fogApplied, origFog;
        Color origFogColor;
        float origFogDensity;
        FogMode origFogMode;

        void ApplyFog()
        {
            bool want = enabledCfg.Value && fogEnabled.Value && !worldFxReady && legacyFog.Value;
            if (want)
            {
                if (!fogApplied)
                {
                    origFog = RenderSettings.fog;
                    origFogColor = RenderSettings.fogColor;
                    origFogDensity = RenderSettings.fogDensity;
                    origFogMode = RenderSettings.fogMode;
                    fogApplied = true;
                }
                RenderSettings.fog = true;
                RenderSettings.fogMode = FogMode.ExponentialSquared;
                RenderSettings.fogColor = fogColor.Value;
                RenderSettings.fogDensity = fogDensity.Value;
            }
            else if (fogApplied)
            {
                RenderSettings.fog = origFog;
                RenderSettings.fogColor = origFogColor;
                RenderSettings.fogDensity = origFogDensity;
                RenderSettings.fogMode = origFogMode;
                fogApplied = false;
            }
        }

        // ---------------- Glossiness ----------------
        // Raises the smoothness of materials that have a smoothness property.
        readonly Dictionary<Material, KeyValuePair<string, float>> glossOriginals = new Dictionary<Material, KeyValuePair<string, float>>();
        readonly HashSet<Material> noGlossProperty = new HashSet<Material>();
        bool glossDirty;
        float nextGlossApply, nextGlossRescan;

        void ApplyGloss()
        {
            // The world shader already does gloss for every surface, so editing every material (and scanning the
            // whole scene every few seconds, which causes frame hitches) is only needed as a fallback.
            bool on = enabledCfg.Value && glossEnabled.Value && !worldFxReady;

            if (on)
            {
                foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                {
                    if (r is ParticleSystemRenderer) continue;
                    foreach (var m in r.sharedMaterials)
                    {
                        if (m == null || glossOriginals.ContainsKey(m) || noGlossProperty.Contains(m)) continue;
                        string prop = m.HasProperty("_Smoothness") ? "_Smoothness"
                                    : m.HasProperty("_Glossiness") ? "_Glossiness" : null;
                        if (prop == null) { noGlossProperty.Add(m); continue; }
                        glossOriginals[m] = new KeyValuePair<string, float>(prop, m.GetFloat(prop));
                    }
                }
            }

            foreach (var kv in glossOriginals)
            {
                if (kv.Key == null) continue;
                float orig = kv.Value.Value;
                kv.Key.SetFloat(kv.Value.Key, on ? Mathf.Lerp(orig, 1f, glossiness.Value) : orig);
            }
        }

        // ---------------- Loop ----------------
        // Update/OnGUI are timed with a stopwatch so the performance test can tell how much CPU time the mod itself uses
        void Update()
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            UpdateInner();
            modTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }

        void UpdateInner()
        {
            CrumbOnce("first Update");
            if (applyPending) { applyPending = false; ApplyAll(); }
            UpdatePerfTest();
            if (Keys.Down(menuKey.Value.MainKey)) ToggleMenu();
            UpdateFreecam();
            UpdateWindow();
            UpdateStream();
            CrumbOnce("Update: freecam ok");
            UpdateDiagnostics();
            UpdateIntroClock();
            CrumbOnce("Update: intro clock ok");
            UpdateMenuAnim();
            UpdateWorldFx();
            CrumbOnce("Update: world fx ok");

            UpdateWeatherPosition();
            UpdateStorm();
            CrumbOnce("Update: weather pos ok");

            float t = Time.unscaledTime;

            if (glossDirty && t >= nextGlossApply)
            {
                glossDirty = false;
                nextGlossApply = t + 0.3f;
                CrumbOnce("ApplyGloss");
                ApplyGloss();
            }
            if (glossEnabled.Value && t >= nextGlossRescan)
            {
                nextGlossRescan = t + 10f; // pick up newly loaded map pieces
                glossDirty = true;
            }

            if (t < nextCameraCheck) return;
            nextCameraCheck = t + 1f;

            CrumbOnce("Update: cameras");
            SetupCameras();
            CrumbOnce("Update: lighting");
            UpdateLighting();
            CrumbOnce("Update: 1s checks ok");

            if (enabledCfg.Value && fogEnabled.Value && !worldFxReady && legacyFog.Value &&
                (!RenderSettings.fog || !Mathf.Approximately(RenderSettings.fogDensity, fogDensity.Value)))
                ApplyFog(); // the map changed fog, put ours back
        }

        // Gorilla Tag has no post-processing volumes of its own, so its cameras can be set to
        // only update the volume stack "via scripting" - the stack then freezes on whatever
        // values it had at startup and slider changes never reach the screen. Force it to
        // refresh every frame, and refresh it right now.
        bool loggedVolumeMode, camsWereOn, camReflectionResolved;
        System.Reflection.PropertyInfo volModeProp;
        System.Reflection.MethodInfo volUpdateMethod;
        readonly Dictionary<int, bool> origPostFx = new Dictionary<int, bool>();
        readonly Dictionary<int, object> origVolMode = new Dictionary<int, object>();
        readonly Dictionary<int, CameraOverrideOption> origDepthOpt = new Dictionary<int, CameraOverrideOption>();
        readonly HashSet<int> camConfigured = new HashSet<int>();

        void ResolveCameraReflection()
        {
            camReflectionResolved = true;
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            volModeProp = typeof(UniversalAdditionalCameraData).GetProperty("volumeFrameworkUpdateMode", f);
            volUpdateMethod = typeof(UniversalAdditionalCameraData).GetMethod("UpdateVolumeStack", f, null, System.Type.EmptyTypes, null);
            if (volModeProp == null || !volModeProp.CanWrite) Logger.LogWarning("Volume update mode property not found");
        }

        // Gorilla Tag has no post-processing volumes of its own, so its cameras can be set to
        // only update the volume stack "via scripting" - the stack then freezes on whatever
        // values it had at startup and slider changes never reach the screen. While the shader is
        // ON we force EveryFrame; while it is OFF we put every camera back exactly how the game had it,
        // so "off" costs nothing. Called once a second and after every settings change; the
        // expensive reflection work only happens the first time a camera is seen.
        void SetupCameras()
        {
            if (volumeObject == null) return;

            if (!enabledCfg.Value)
            {
                if (camsWereOn) RestoreCameras();
                return;
            }
            camsWereOn = true;
            if (!camReflectionResolved) ResolveCameraReflection();

            int ourLayerBit = 1 << volumeObject.layer;
            foreach (var cam in Camera.allCameras)
            {
                var data = cam.GetUniversalAdditionalCameraData();
                if (data == null) continue;
                int id = cam.GetInstanceID();

                if (!origPostFx.ContainsKey(id)) origPostFx[id] = data.renderPostProcessing;
                data.renderPostProcessing = true;           // cheap: re-assert every time in case the game resets it
                data.volumeLayerMask |= ourLayerBit;

                // Depth of field reads the camera depth texture, which this game's URP setup may not produce on its own
                // (the fog/gloss/AO pass asks for it, but only while it is running). Ask for it whenever DOF is on.
                if (!origDepthOpt.ContainsKey(id)) origDepthOpt[id] = data.requiresDepthOption;
                if (dofEnabled.Value && PerfLevelNow < 2) data.requiresDepthOption = CameraOverrideOption.On;
                else data.requiresDepthOption = origDepthOpt[id];

                if (camConfigured.Contains(id)) continue;   // the rest only needs doing once per camera
                camConfigured.Add(id);
                try
                {
                    if (volModeProp != null && volModeProp.CanWrite)
                    {
                        object every = System.Enum.Parse(volModeProp.PropertyType, "EveryFrame");
                        object cur = volModeProp.GetValue(data);
                        if (!origVolMode.ContainsKey(id)) origVolMode[id] = cur;
                        if (!loggedVolumeMode) Logger.LogInfo($"Volume update mode on '{cam.name}': {cur} -> EveryFrame");
                        if (!cur.Equals(every)) volModeProp.SetValue(data, every);
                    }
                    if (volUpdateMethod != null) volUpdateMethod.Invoke(data, null);
                }
                catch (System.Exception e)
                {
                    if (!loggedVolumeMode) Logger.LogWarning("Volume refresh failed: " + (e.InnerException ?? e).Message);
                }
            }
            loggedVolumeMode = true;
        }

        // Shader switched off: give every camera back its original post-processing settings
        void RestoreCameras()
        {
            camsWereOn = false;
            camConfigured.Clear();
            foreach (var cam in Camera.allCameras)
            {
                var data = cam.GetUniversalAdditionalCameraData();
                if (data == null) continue;
                int id = cam.GetInstanceID();
                try
                {
                    bool pp;
                    if (origPostFx.TryGetValue(id, out pp)) data.renderPostProcessing = pp;
                    CameraOverrideOption dopt;
                    if (origDepthOpt.TryGetValue(id, out dopt)) data.requiresDepthOption = dopt;
                    object mode;
                    if (volModeProp != null && volModeProp.CanWrite && origVolMode.TryGetValue(id, out mode)) volModeProp.SetValue(data, mode);
                }
                catch (System.Exception e) { Logger.LogWarning("Camera restore failed: " + e.Message); }
            }
        }

        internal void ResetToDefaults()
        {
            foreach (var e in allEntries)
                if (!keepOnReset.Contains(e))
                    e.BoxedValue = e.DefaultValue;
        }

        void OnApplicationQuit() { StreamQuit(); StopSkyVideo(); Config.Save(); }

        void OnDestroy()
        {
            Config.Save();
            if (volumeObject != null) Destroy(volumeObject);
            if (worldMat != null) Destroy(worldMat);
        }
    }
}
