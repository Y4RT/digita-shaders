using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace GTShaderMod
{
    // Sky tab: replaces the game's sky with a built-in sky style or your own 360 image, and adds sun rays.
    //
    // The sky is drawn by its own small pass that runs BEFORE transparent objects, so the game's clouds, rain and the
    // DIGITA storm still draw on top of it. If the game draws its own sky late and covers ours, switch "Sky layer" to
    // "On top": the world pass then replaces the sky after everything (clouds get covered too).
    //
    // Custom skies: put .png or .jpg files in BepInEx\plugins\GTShaderMod\skies\. Use equirectangular / 360 panorama
    // images (twice as wide as tall, e.g. 4096x2048). Pick "Custom image" and use < > to choose a file.
    public partial class Plugin
    {
        internal ConfigEntry<int> skyStyle, skyLayer;
        internal ConfigEntry<string> skyImage;
        internal ConfigEntry<float> skyBrightness, skyRotation, skyBlend;
        internal ConfigEntry<Color> skyTint;
        internal ConfigEntry<bool> raysEnabled, skyDebug, skyHideGame, skyAuto;
        internal ConfigEntry<string> skyHideNames, skyHideObjects, skyKeepObjects;
        internal ConfigEntry<float> raysIntensity, raysLength;
        internal ConfigEntry<Color> raysColor;

        internal static readonly string[] SkyStyleNames = { "Game sky", "Clear day", "Sunset", "Night", "Aurora", "Overcast", "Space", "Sakura", "Custom image" };
        const int SkyCustom = 8;
        // average colour of each style, used for gloss/puddle reflections so they match the new sky
        static readonly Color[] SkyAvg =
        {
            Color.clear, new Color(0.45f, 0.62f, 0.9f), new Color(0.85f, 0.45f, 0.4f), new Color(0.05f, 0.07f, 0.14f),
            new Color(0.05f, 0.2f, 0.18f), new Color(0.5f, 0.52f, 0.56f), new Color(0.06f, 0.04f, 0.1f), new Color(0.85f, 0.62f, 0.88f), Color.clear
        };
        static readonly float[] raySteps = { 40f, 24f, 12f };

        Shader bundledSkyShader;
        Material skyMat;
        ScriptableRendererFeature skyFeature;
        bool skyFeatureOn;

        static readonly int idSkyP = Shader.PropertyToID("_DG_SkyP");
        static readonly int idSkyTint = Shader.PropertyToID("_DG_SkyTint");
        static readonly int idSkyTex = Shader.PropertyToID("_DG_SkyTex");
        static readonly int idRays = Shader.PropertyToID("_DG_Rays");
        static readonly int idRaysCol = Shader.PropertyToID("_DG_RaysColor");

        readonly List<string> skyFiles = new List<string>();
        Texture2D skyTex;
        string skyTexName = "";
        Color skyTexAvg = new Color(0.5f, 0.6f, 0.8f);
        string skyImageStatus = "";

        string SkyDir => Path.Combine(Path.GetDirectoryName(Info.Location), "skies");

        void BindSkyConfig()
        {
            skyStyle      = B("Sky", "Style", 0, "0 Game sky, 1 Clear day, 2 Sunset, 3 Night, 4 Aurora, 5 Overcast, 6 Space, 7 Sakura, 8 Custom image");
            skyImage      = B("Sky", "Image", "", "File name in BepInEx\\plugins\\GTShaderMod\\skies (for Custom image)");
            skyBrightness = B("Sky", "Brightness", 1f, "0-3");
            skyTint       = B("Sky", "Tint", Color.white, "Colour multiplied over the sky");
            skyRotation   = B("Sky", "Rotation", 0f, "Turns clouds, stars and custom images (0-360)");
            skyBlend      = B("Sky", "Blend", 1f, "1 = new sky only, lower = mixed with the game's sky");
            skyLayer      = B("Sky", "Layer", 0, "0 = behind clouds (normal), 1 = on top (use if the sky doesn't change)");
            raysEnabled   = B("SunRays", "Enabled", false, "Light shafts from the sun through gaps in buildings, trees and clouds");
            raysIntensity = B("SunRays", "Intensity", 0.6f, "0-2");
            raysLength    = B("SunRays", "Length", 0.6f, "How far across the screen the rays reach (0.1-1)");
            raysColor     = B("SunRays", "Color", new Color(1f, 0.9f, 0.75f), "Ray colour (multiplied with the sun's colour)");
            skyDebug      = B("Sky", "Debug Sky Mask", false, "Paints everything the mod detects as sky pink (to check sky detection)");
            skyHideGame   = B("Sky", "Hide Game Sky", true, "Hide Gorilla Tag's own sky objects while a sky style is on");
            skyHideNames  = B("Sky", "Hide Names", "sky", "Comma-separated words. A big object whose name, material or shader contains one of them is hidden");
            skyAuto       = B("Sky", "Auto Detect Dome", true, "Also hide a huge model around you that is drawn from the inside and has no collider (how a sky dome looks), whatever its name");
            skyHideObjects = B("Sky", "Hide Objects", "", "Object names (separated by |) that are always hidden while a sky style is on. The Sky tab's Scan list fills this");
            skyKeepObjects = B("Sky", "Keep Objects", "", "Object names (separated by |) that are never hidden. The Sky tab's Scan list fills this");
            RefreshSkyFiles();
        }

        void FindSkyShader()
        {
            if (shaderBundle == null) return;
            foreach (var s in shaderBundle.LoadAllAssets<Shader>())
                if (s != null && s.name == "Hidden/DIGITA/Sky") { bundledSkyShader = s; break; }
            Crumb("sky shader: " + (bundledSkyShader != null ? "found" : "not in bundle"));
            if (bundledSkyShader == null)
                Logger.LogWarning("Sky: 'Hidden/DIGITA/Sky' is not in gtshader - the bundle is from an older version. Rebuild it in Unity and copy it next to the DLL.");
        }

        bool SkyShaderReady => bundledSkyShader != null && worldFxReady;

        // Second full-screen pass, before transparents, writing only where there is sky
        void SetupSkyPass(Type ftype)
        {
            if (skyFeature != null || bundledSkyShader == null || rendererData == null || ftype == null) return;
            try
            {
                skyMat = new Material(bundledSkyShader) { hideFlags = HideFlags.HideAndDontSave };
                var feat = ScriptableObject.CreateInstance(ftype) as ScriptableRendererFeature;
                if (feat == null) return;
                feat.name = "DigitaSky";
                bool ok = SetMember(feat, "passMaterial", skyMat);
                ok &= SetMember(feat, "passIndex", 0);
                ok &= SetMember(feat, "fetchColorBuffer", false);
                ok &= SetMember(feat, "injectionPoint", "BeforeRenderingTransparents");
                ok &= SetMember(feat, "requirements", ScriptableRenderPassInput.Depth);
                if (!ok) { Logger.LogWarning("Sky: renderer feature settings not found"); return; }
                rendererData.rendererFeatures.Add(feat);
                feat.SetActive(false);
                skyFeature = feat;
                skyFeatureOn = false;
                rendererData.SetDirty();
                Logger.LogInfo("Sky: sky pass added to the renderer");
            }
            catch (Exception e) { Logger.LogError("Sky: " + (e.InnerException ?? e).Message); }
        }

        // ---------------- custom images ----------------
        void RefreshSkyFiles()
        {
            skyFiles.Clear();
            try
            {
                Directory.CreateDirectory(SkyDir);
                foreach (var f in Directory.GetFiles(SkyDir))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".png" || ext == ".apng" || ext == ".jpg" || ext == ".jpeg" || IsVideoExt(ext)) skyFiles.Add(Path.GetFileName(f));
                }
                skyFiles.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e) { Logger.LogWarning("Sky folder: " + e.Message); }
            if (skyImage != null && skyImage.Value == "" && skyFiles.Count > 0) skyImage.Value = skyFiles[0];
        }

        static bool IsVideoExt(string ext) => ext == ".mp4" || ext == ".webm" || ext == ".mov" || ext == ".m4v" || ext == ".avi" || ext == ".wmv";

        static MethodInfo loadImageMethod;
        static bool loadImageResolved;

        // ImageConversion.LoadImage, found by reflection so the mod still builds without that module referenced
        static bool LoadImageInto(Texture2D tex, byte[] data)
        {
            if (!loadImageResolved)
            {
                loadImageResolved = true;
                var t = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
                if (t != null) loadImageMethod = t.GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) });
            }
            if (loadImageMethod == null) return false;
            return (bool)loadImageMethod.Invoke(null, new object[] { tex, data, false });
        }

        void EnsureSkyTexture()
        {
            if (skyStyle.Value != SkyCustom) return;
            string want = skyImage.Value ?? "";
            if (want == skyTexName) return;
            skyTexName = want;
            if (skyTex != null) { Destroy(skyTex); skyTex = null; }
            StopSkyVideo();
            if (want == "") { skyImageStatus = "No images or videos in the skies folder yet."; return; }

            string path = Path.Combine(SkyDir, want);
            try
            {
                if (!File.Exists(path)) { skyImageStatus = "File not found: " + want; return; }
                if (IsVideoExt(Path.GetExtension(path).ToLowerInvariant())) { StartSkyVideo(path, want); return; }
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);   // no mipmaps = no seam where the image wraps
                byte[] bytes = File.ReadAllBytes(path);
                if (!LoadImageInto(tex, bytes)) { Destroy(tex); skyImageStatus = "Couldn't read " + want + " (PNG, APNG, JPG or a video)"; return; }
                bool animated = IndexOf(bytes, new byte[] { (byte)'a', (byte)'c', (byte)'T', (byte)'L' }) > 0;
                tex.wrapModeU = TextureWrapMode.Repeat;
                tex.wrapModeV = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                tex.name = "DigitaSky_" + want;
                skyTex = tex;
                skyTexAvg = AverageColor(tex);
                skyImageStatus = $"{want}  ({tex.width}x{tex.height})" + (Mathf.Abs(tex.width - tex.height * 2) > tex.height / 4 ? " - not 2:1, may look stretched" : "")
                    + (animated ? " - animated PNG: only the first frame can be shown, use an .mp4/.webm for a moving sky" : "");
                Logger.LogInfo("Sky: loaded " + path);
            }
            catch (Exception e) { skyImageStatus = "Error loading " + want + ": " + e.Message; Logger.LogWarning("Sky: " + skyImageStatus); }
        }


        // ---------------- video skies ----------------
        // Uses Unity's VideoPlayer, found by reflection (UnityEngine.VideoModule), so the mod still builds without that
        // module referenced. The video is muted, loops, and plays into a RenderTexture that the sky shader samples like
        // a 360 image. Use an equirectangular (2:1) .mp4 (H.264) or .webm.
        Component skyVideo;
        RenderTexture skyVideoRT;
        string skyVideoName = "";
        float skyVideoStart;
        bool skyVideoPlaying;

        // position of pat within the first 4 KB of data (the APNG "acTL" chunk sits right after the header), or -1
        static int IndexOf(byte[] data, byte[] pat)
        {
            int end = Math.Min(data.Length, 4096) - pat.Length;
            for (int i = 0; i <= end; i++)
            {
                int j = 0;
                while (j < pat.Length && data[i + j] == pat[j]) j++;
                if (j == pat.Length) return i;
            }
            return -1;
        }

        Texture ActiveSkyTex => skyVideoPlaying && skyVideoRT != null ? (Texture)skyVideoRT : skyTex;

        void StartSkyVideo(string path, string name)
        {
            var vt = Type.GetType("UnityEngine.Video.VideoPlayer, UnityEngine.VideoModule");
            if (vt == null) { skyImageStatus = "This game build has no video support (UnityEngine.VideoModule is missing). Use a PNG/JPG."; return; }
            try
            {
                var go = new GameObject("GTShaderMod_SkyVideo") { hideFlags = HideFlags.HideAndDontSave };
                DontDestroyOnLoad(go);
                var vp = go.AddComponent(vt);
                bool ok = SetMember(vp, "playOnAwake", false);
                ok &= SetMember(vp, "source", 1);                       // VideoSource.Url
                ok &= SetMember(vp, "url", new Uri(path).AbsoluteUri);
                ok &= SetMember(vp, "isLooping", true);
                SetMember(vp, "audioOutputMode", 0);                    // muted
                SetMember(vp, "skipOnDrop", true);
                SetMember(vp, "aspectRatio", 5);                        // Stretch: fill the whole texture
                SetMember(vp, "renderMode", 2);                         // RenderTexture
                if (!ok) { Destroy(go); skyImageStatus = "Video player settings not found in this Unity version."; return; }
                skyVideo = vp;
                skyVideoName = name;
                skyVideoStart = Time.unscaledTime;
                skyVideoPlaying = false;
                vt.GetMethod("Prepare", Type.EmptyTypes).Invoke(vp, null);
                skyImageStatus = name + " - loading video...";
                Logger.LogInfo("Sky: opening video " + path);
            }
            catch (Exception e) { StopSkyVideo(); skyImageStatus = "Video error: " + (e.InnerException ?? e).Message; Logger.LogWarning("Sky: " + skyImageStatus); }
        }

        // per frame while a video sky is selected: waits for the video to be ready, then points it at a RenderTexture
        void UpdateSkyVideo()
        {
            if (skyVideo == null || skyVideoPlaying) return;
            try
            {
                object prepared = GetMember(skyVideo, "isPrepared");
                if (prepared is bool b && b)
                {
                    int w = 2048, h = 1024;
                    object ow = GetMember(skyVideo, "width"), oh = GetMember(skyVideo, "height");
                    if (ow != null && oh != null) { w = Mathf.Clamp(Convert.ToInt32(ow), 16, 4096); h = Mathf.Clamp(Convert.ToInt32(oh), 16, 4096); }
                    skyVideoRT = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "DigitaSkyVideo", useMipMap = false, wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                    skyVideoRT.Create();
                    SetMember(skyVideo, "targetTexture", skyVideoRT);
                    skyVideo.GetType().GetMethod("Play", Type.EmptyTypes).Invoke(skyVideo, null);
                    skyVideoPlaying = true;
                    skyTexAvg = new Color(0.5f, 0.6f, 0.8f);
                    skyImageStatus = $"{skyVideoName}  (video {w}x{h})" + (Mathf.Abs(w - h * 2) > h / 4 ? " - not 2:1, may look stretched" : "");
                    Logger.LogInfo("Sky: video playing " + skyVideoName);
                }
                else if (Time.unscaledTime - skyVideoStart > 15f)
                {
                    skyImageStatus = "Couldn't play " + skyVideoName + ". Windows can usually play H.264 .mp4 and VP8/VP9 .webm - try re-encoding it as H.264 .mp4.";
                    Logger.LogWarning("Sky: " + skyImageStatus);
                    StopSkyVideo(false);
                }
            }
            catch (Exception e) { skyImageStatus = "Video error: " + (e.InnerException ?? e).Message; Logger.LogWarning("Sky: " + skyImageStatus); StopSkyVideo(false); }
        }

        void StopSkyVideo(bool resetName = true)
        {
            if (skyVideo != null) { try { Destroy(skyVideo.gameObject); } catch { } skyVideo = null; }
            if (skyVideoRT != null) { skyVideoRT.Release(); Destroy(skyVideoRT); skyVideoRT = null; }
            skyVideoPlaying = false;
            skyVideoName = "";
        }

        static Color AverageColor(Texture2D t)
        {
            try
            {
                Color sum = Color.black; int n = 0;
                for (int y = 1; y < 8; y++)
                    for (int x = 0; x < 16; x++)
                    { sum += t.GetPixelBilinear((x + 0.5f) / 16f, 0.5f + y / 16f); n++; }   // upper half (the sky part)
                return sum / n;
            }
            catch { return new Color(0.5f, 0.6f, 0.8f); }
        }

        // ---------------- per frame (called from UpdateWorldFx) ----------------
        // Returns true if the world pass is needed for the sky or the sun rays.
        bool UpdateSkyFx(bool master, Color sunCol, Vector3 sunDir, ref Color reflSky)
        {
            int style = Mathf.Clamp(skyStyle.Value, 0, SkyStyleNames.Length - 1);
            bool skyOn = master && style > 0;
            if (skyOn) { EnsureSkyTexture(); UpdateSkyVideo(); }
            else if (skyVideo != null) StopSkyVideo();   // sky switched off: stop decoding the video
            if (style == SkyCustom && ActiveSkyTex == null) skyOn = false;
            bool early = skyOn && skyLayer.Value == 0 && skyFeature != null;
            bool late = skyOn && !early;
            bool rays = master && raysEnabled.Value && raysIntensity.Value > 0.001f;
            bool dbg = master && skyDebug.Value;

            if (early != skyFeatureOn && skyFeature != null) { skyFeatureOn = early; skyFeature.SetActive(early); }
            UpdateGameSkyHide(((skyOn && skyHideGame.Value) || dbg) && bundledSkyShader != null);   // dbg: the mask can only see sky once the game's dome (which writes depth) is hidden   // old bundle: never hide, or the sky would go black

            var skyP = new Vector4(skyOn ? style : 0f, skyBrightness.Value, skyRotation.Value * Mathf.Deg2Rad, Mathf.Clamp01(skyBlend.Value));
            Color tint = skyTint.Value;
            var tintV = new Vector4(tint.r, tint.g, tint.b, late ? 1f : 0f);
            Texture tex = ActiveSkyTex != null ? ActiveSkyTex : Texture2D.blackTexture;
            int pl = Mathf.Clamp(PerfLevelNow, 0, 2);
            var raysV = new Vector4(rays ? raysIntensity.Value : 0f, Mathf.Clamp(raysLength.Value, 0.1f, 1f), raySteps[pl], dbg ? 1f : 0f);
            Color rc = raysColor.Value;

            var sd = new Vector4(sunDir.x, sunDir.y, sunDir.z, 0f);
            SetSkyParams(worldMat, skyP, tintV, tex, sd);
            SetSkyParams(skyMat, skyP, tintV, tex, sd);
            if (worldMat != null)
            {
                worldMat.SetVector(idRays, raysV);
                worldMat.SetVector(idRaysCol, new Vector4(rc.r, rc.g, rc.b, 1f));
            }

            if (skyOn)
            {
                Color avg = style == SkyCustom ? skyTexAvg : SkyAvg[style];
                avg *= tint * skyBrightness.Value;
                reflSky = Color.Lerp(reflSky, avg, Mathf.Clamp01(skyBlend.Value));
            }
            return late || rays || dbg;
        }

        // ---------------- hiding the game's own sky ----------------
        // Gorilla Tag draws its sky as objects (domes/spheres), not as a Unity skybox, and those cover the sky we draw.
        // While a sky style is on, big renderers whose name, material or shader contains one of the "Hide Names" words
        // are switched off; they are switched back on when you go back to "Game sky" or turn this off.
        // Only objects at least MinSkySize across count, so small map pieces (e.g. platforms in Sky Jungle) are never hidden.
        const float MinSkySize = 150f;
        readonly List<Renderer> hiddenSky = new List<Renderer>();
        readonly HashSet<Renderer> hiddenSkySet = new HashSet<Renderer>();
        readonly List<string> hiddenSkyNames = new List<string>();
        float nextSkyScan;
        bool skyHideWasOn;
        bool skyRescanNow;
        string[] hideWords = new string[0];
        string hideWordsSrc;

        void UpdateGameSkyHide(bool on)
        {
            if (!on)
            {
                if (skyHideWasOn) RestoreGameSky();
                skyHideWasOn = false;
                return;
            }
            skyHideWasOn = true;
            for (int i = 0; i < hiddenSky.Count; i++) { var h = hiddenSky[i]; if (h != null && h.enabled) h.enabled = false; }
            float t = Time.unscaledTime;
            if (!skyRescanNow && t < nextSkyScan) return;
            skyRescanNow = false;
            nextSkyScan = t + 2f;   // new map zones load their own sky, and the game may switch ours back on

            if (RefreshHideLists()) RestoreGameSky();   // a list changed: start over

            var cam = PlayerCamera();
            bool haveCam = cam != null;
            Vector3 cp = haveCam ? cam.transform.position : Vector3.zero;

            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r == null || r is ParticleSystemRenderer) continue;
                if (hiddenSkySet.Contains(r)) { if (r.enabled) r.enabled = false; continue; }
                if (!r.enabled) continue;
                var b = r.bounds;
                float size = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                if (size < 3f) continue;
                bool smallObj = size < ListedMinSize;
                bool around = haveCam && AroundCamera(b, size, cp);
                if (smallObj)
                {
                    // small objects only count when they surround you AND are drawn as background (the classic sky sphere that follows your head)
                    if (!around) continue;
                    var m0 = r.sharedMaterial;
                    if (m0 == null || m0.renderQueue > 1000) continue;
                }
                string why = SkyHideReason(r, b, size, smallObj, haveCam, cp);
                if (why == null) continue;

                r.enabled = false;
                hiddenSky.Add(r);
                hiddenSkySet.Add(r);
                var m = r.sharedMaterial;
                hiddenSkyNames.Add($"{r.name} ({(m != null ? m.name : "no material")}, {why})");
                Logger.LogInfo($"Sky: hiding game sky object '{r.name}' size={size:0} material='{(m != null ? m.name : "?")}' because: {why}");
            }
        }


        // Re-reads the Hide Names / Hide Objects / Keep Objects settings. Returns true when one changed.
        bool RefreshHideLists()
        {
            if (hideWordsSrc == skyHideNames.Value && hideObjSrc == skyHideObjects.Value && keepObjSrc == skyKeepObjects.Value) return false;
            hideWordsSrc = skyHideNames.Value;
            hideObjSrc = skyHideObjects.Value;
            keepObjSrc = skyKeepObjects.Value;
            var w = new List<string>();
            foreach (var part in (hideWordsSrc ?? "").Split(','))
            {
                string x = part.Trim().ToLowerInvariant();
                if (x.Length > 0) w.Add(x);
            }
            hideWords = w.ToArray();
            hideObjSet = ParseNames(hideObjSrc);
            keepObjSet = ParseNames(keepObjSrc);
            return true;
        }

        // Why this renderer would be hidden as game sky (null = leave it alone). Shared by the hider and the diagnostics.
        string SkyHideReason(Renderer r, Bounds b, float size, bool smallObj, bool haveCam, Vector3 cp)
        {
            string lname = r.name.ToLowerInvariant();
            if (lname.StartsWith("gtshadermod")) return null;   // our own weather/clouds
            if (keepObjSet.Contains(lname)) return null;
            if (hideObjSet.Contains(lname)) return "on your hide list";
            if (!smallObj && size >= MinSkySize && hideWords.Length > 0 && IsSkyObject(r)) return "name/material says sky";
            if (skyAuto.Value && haveCam && LooksLikeSkyDome(r, b, size, cp)) return "looks like a sky dome";
            return null;
        }

        // ---- finding a sky dome without relying on its name ----
        // A sky dome is: huge, roughly round (not a flat ground plane), the player is inside it, nothing can collide with it,
        // and it is seen from the inside (inside-out mesh, front faces culled, flipped scale or drawn as background).
        const float ListedMinSize = 60f;       // objects on your hide list must be at least this big (so a small "Cube" is never hit by name)
        const float AutoMinSize = 200f;        // auto-detected domes must be at least this big
        HashSet<string> hideObjSet = new HashSet<string>(), keepObjSet = new HashSet<string>();
        string hideObjSrc, keepObjSrc;
        readonly Dictionary<int, bool> inwardCache = new Dictionary<int, bool>();

        static HashSet<string> ParseNames(string src)
        {
            var set = new HashSet<string>();
            foreach (var p in (src ?? "").Split('|'))
            {
                string x = p.Trim().ToLowerInvariant();
                if (x.Length > 0) set.Add(x);
            }
            return set;
        }

        static bool AroundCamera(Bounds b, float size, Vector3 camPos)
        {
            var wide = b; wide.Expand(Mathf.Max(1f, size * 0.1f));
            return wide.Contains(camPos);
        }

        static bool IsBackgroundQueue(Renderer r)
        {
            foreach (var m in r.sharedMaterials) if (m != null && m.renderQueue <= 1000) return true;
            return false;
        }

        bool LooksLikeSkyDome(Renderer r, Bounds b, float size, Vector3 camPos)
        {
            if (size < 3f) return false;
            if (!AroundCamera(b, size, camPos)) return false;                      // the player must be inside it
            if (r.GetComponent<Collider>() != null) return false;                  // map pieces have colliders, the sky doesn't
            if (IsBackgroundQueue(r)) return true;                                 // drawn as background around you: the classic sky sphere, any size

            if (size < AutoMinSize) return false;
            Vector3 e = b.size;
            if (Mathf.Min(e.x, Mathf.Min(e.y, e.z)) < size * 0.2f) return false;   // flat ground / long thin things aren't a dome

            Vector3 sc = r.transform.lossyScale;
            if (sc.x * sc.y * sc.z < 0f) return true;                              // flipped inside-out
            foreach (var m in r.sharedMaterials)
            {
                if (m == null) continue;
                if (m.HasProperty("_Cull") && Mathf.Approximately(m.GetFloat("_Cull"), 1f)) return true;   // front faces culled = seen from inside
                string sn = m.shader != null ? m.shader.name.ToLowerInvariant() : "";
                if (sn.Contains("skybox") || sn.Contains("panorama") || sn.Contains("cubemap") || sn.Contains("horizon")) return true;
            }
            return MeshFacesInward(r, b.center);
        }

        // true when most of the mesh's surface faces its own centre (needs a readable mesh)
        bool MeshFacesInward(Renderer r, Vector3 center)
        {
            int id = r.GetInstanceID();
            if (inwardCache.TryGetValue(id, out bool cached)) return cached;
            bool res = false;
            try
            {
                var mf = r.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                if (mesh != null && mesh.isReadable)
                {
                    var vs = mesh.vertices; var ns = mesh.normals;
                    if (vs.Length > 0 && ns.Length == vs.Length)
                    {
                        int step = Mathf.Max(1, vs.Length / 300), n = 0, inward = 0;
                        var t = r.transform;
                        for (int i = 0; i < vs.Length; i += step)
                        {
                            Vector3 p = t.TransformPoint(vs[i]);
                            Vector3 nrm = t.TransformDirection(ns[i]);
                            if (Vector3.Dot(nrm, center - p) > 0f) inward++;
                            n++;
                        }
                        res = n > 0 && inward >= n * 0.7f;
                    }
                }
            }
            catch { }
            inwardCache[id] = res;
            return res;
        }

        // ---- the Scan list in the Sky tab ----
        class SkyCand { public Renderer r; public string name, info; public bool around; public float size; }
        readonly List<SkyCand> skyCands = new List<SkyCand>();

        string skyScanStatus = "";

        void ScanSkyCandidates()
        {
            skyCands.Clear();
            var cam = PlayerCamera();
            Vector3 cp = cam != null ? cam.transform.position : Vector3.zero;
            int total = 0;
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r == null || r is ParticleSystemRenderer) continue;
                if (!r.enabled && !hiddenSkySet.Contains(r)) continue;
                if (r.name.StartsWith("GTShaderMod")) continue;
                total++;
                var b = r.bounds;
                float size = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                bool around = cam != null && AroundCamera(b, size, cp);
                bool bg = IsBackgroundQueue(r);
                // big things, anything drawn as background, and anything (3 m+) that surrounds you
                if (!(size >= ListedMinSize || bg || (around && size >= 3f))) continue;
                var m = r.sharedMaterial;
                bool col = r.GetComponent<Collider>() != null;
                skyCands.Add(new SkyCand
                {
                    r = r, name = r.name, size = size, around = around,
                    info = $"{size:0} m  ·  {(around ? "around you" : "nearby")}  ·  {(col ? "has collider" : "no collider")}  ·  {(bg ? "BACKGROUND queue  ·  " : "")}{(m != null && m.shader != null ? m.shader.name : "?")}"
                });
            }
            // most likely sky first: background queue, around you, no collider; then by size
            int Key(SkyCand x) => (x.info.Contains("BACKGROUND") ? 4 : 0) + (x.around ? 2 : 0) + (x.info.Contains("no collider") ? 1 : 0);
            skyCands.Sort((x, y) => { int kx = Key(x), ky = Key(y); return kx != ky ? ky.CompareTo(kx) : y.size.CompareTo(x.size); });
            if (skyCands.Count > 15) skyCands.RemoveRange(15, skyCands.Count - 15);

            skyScanStatus = $"Looked at {total} objects, {skyCands.Count} listed." + (cam == null ? " (No player camera found.)" : "");
            Logger.LogInfo("[SkyScan] " + skyScanStatus);
            foreach (var c in skyCands) Logger.LogInfo($"[SkyScan] '{c.name}'  {c.info}");
        }

        // Hide or show every object with this name from now on (remembered in the .cfg)
        void ToggleSkyObject(string name, bool currentlyHidden)
        {
            var hide = ParseNames(skyHideObjects.Value);
            var keep = ParseNames(skyKeepObjects.Value);
            string n = name.ToLowerInvariant();
            if (currentlyHidden) { hide.Remove(n); keep.Add(n); }
            else { keep.Remove(n); hide.Add(n); }
            skyHideObjects.Value = string.Join("|", hide);
            skyKeepObjects.Value = string.Join("|", keep);
            skyRescanNow = true;
        }

        bool IsSkyObject(Renderer r)
        {
            if (Has(r.name)) return true;
            foreach (var m in r.sharedMaterials)
            {
                if (m == null) continue;
                if (Has(m.name)) return true;
                if (m.shader != null && Has(m.shader.name)) return true;
            }
            return false;
        }

        bool Has(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            string l = s.ToLowerInvariant();
            foreach (var w in hideWords) if (l.Contains(w)) return true;
            return false;
        }

        void RestoreGameSky()
        {
            foreach (var r in hiddenSky) if (r != null) r.enabled = true;
            if (hiddenSky.Count > 0) Logger.LogInfo($"Sky: showing {hiddenSky.Count} game sky object(s) again");
            hiddenSky.Clear();
            hiddenSkySet.Clear();
            hiddenSkyNames.Clear();
        }

        // Diagnostics: what the bundle holds, whether the sky pass exists, and how this map draws its sky
        void DiagSky(Action<string> D)
        {
            RefreshHideLists();
            if (shaderBundle != null)
            {
                var names = new List<string>();
                foreach (var s in shaderBundle.LoadAllAssets<Shader>()) if (s != null) names.Add(s.name);
                D("gtshader contains shaders: " + (names.Count > 0 ? string.Join(", ", names) : "none"));
            }
            else D("gtshader: not loaded");
            D($"Sky shader: {(bundledSkyShader != null ? "found" : "MISSING (old gtshader - rebuild the bundle and copy it)")} | sky pass: {(skyFeature != null ? (skyFeatureOn ? "on" : "added, off") : "not added")}");
            D($"Sky settings: style={SkyStyleNames[Mathf.Clamp(skyStyle.Value, 0, SkyStyleNames.Length - 1)]} layer={(skyLayer.Value == 0 ? "Behind" : "On top")} image='{skyImage.Value}' ({skyImageStatus}) files={skyFiles.Count} rays={raysEnabled.Value}");
            D($"Hidden game sky objects ({hiddenSky.Count}): " + (hiddenSkyNames.Count > 0 ? string.Join(", ", hiddenSkyNames) : "none"));
            if (skyStyle.Value == 0) D("NOTE: Sky style is 'Game sky', so nothing is hidden and the sky mask / sun rays cannot see the game's sky dome. Pick another style (or turn on the debug mask) and run diagnostics again.");
            {
                var wc = PlayerCamera(); bool hc = wc != null; Vector3 wp = hc ? wc.transform.position : Vector3.zero;
                int would = 0;
                foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                {
                    if (r == null || r is ParticleSystemRenderer) continue;
                    if (!r.enabled && !hiddenSkySet.Contains(r)) continue;
                    var wb = r.bounds;
                    float wsz = Mathf.Max(wb.size.x, Mathf.Max(wb.size.y, wb.size.z));
                    if (wsz < 3f) continue;
                    bool small = wsz < ListedMinSize;
                    if (small && !(hc && AroundCamera(wb, wsz, wp) && IsBackgroundQueue(r))) continue;
                    string why = SkyHideReason(r, wb, wsz, small, hc, wp);
                    if (why == null) continue;
                    D($"Would hide as sky: '{r.name}' size={wsz:0} because: {why}{(hiddenSkySet.Contains(r) ? " (hidden now)" : "")}");
                    if (++would >= 15) break;
                }
                if (would == 0) D("Would hide as sky: nothing - no object matches the Hide Names / dome rules");
            }
            var sb = RenderSettings.skybox;
            D("RenderSettings.skybox: " + (sb != null ? $"'{sb.name}' shader '{(sb.shader != null ? sb.shader.name : "?")}'" : "none"));

            // Sky domes: very big renderers around the camera. If the map has one that writes depth, the depth-based sky
            // detection can't see the sky (the 'Show sky mask' debug view shows this).
            var cam = PlayerCamera();
            Vector3 cp = cam != null ? cam.transform.position : Vector3.zero;
            int found = 0;
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r == null || r is ParticleSystemRenderer || !r.enabled) continue;
                var b = r.bounds;
                float size = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                if (size < 300f) continue;
                var m = r.sharedMaterial;
                D($"Big object: '{r.name}' (parent '{(r.transform.parent != null ? r.transform.parent.name : "-")}') size={size:0} aroundCamera={b.Contains(cp)} " +
                  $"collider={(r.GetComponent<Collider>() != null)} layer={LayerMask.LayerToName(r.gameObject.layer)} shader='{(m != null && m.shader != null ? m.shader.name : "?")}' queue={(m != null ? m.renderQueue : -1)}");
                if (++found >= 15) break;
            }
            if (found == 0) D("Big objects: none (the sky is probably drawn as a skybox)");

            // Cameras: a game can draw its sky with a separate camera
            foreach (var c in Camera.allCameras)
            {
                if (c == null) continue;
                D($"Camera '{c.name}': clear={c.clearFlags} depth={c.depth:0} enabled={c.enabled} mask={c.cullingMask} target={(c.targetTexture != null ? "texture" : "screen")} far={c.farClipPlane:0}");
            }
            D($"Ambient: mode={RenderSettings.ambientMode} sun='{(RenderSettings.sun != null ? RenderSettings.sun.name : "none")}'");

            // Everything that surrounds you or is drawn as background, of ANY size (a sky sphere that follows your head is small)
            int near = 0;
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r == null || r is ParticleSystemRenderer || !r.enabled) continue;
                var b = r.bounds;
                float size = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                bool around = cam != null && AroundCamera(b, size, cp);
                bool bg = IsBackgroundQueue(r);
                if (!bg && !(around && size >= 3f)) continue;
                var m = r.sharedMaterial;
                D($"Around/background: '{r.name}' (parent '{(r.transform.parent != null ? r.transform.parent.name : "-")}') size={size:0.0} around={around} background={bg} " +
                  $"collider={(r.GetComponent<Collider>() != null)} layer={LayerMask.LayerToName(r.gameObject.layer)} mat='{(m != null ? m.name : "?")}' shader='{(m != null && m.shader != null ? m.shader.name : "?")}' queue={(m != null ? m.renderQueue : -1)} " +
                  $"texture='{(m != null && m.mainTexture != null ? m.mainTexture.name : "none")}'");
                if (++near >= 40) break;
            }
            if (near == 0) D("Around/background: nothing found");
        }

        static void SetSkyParams(Material m, Vector4 skyP, Vector4 tint, Texture tex, Vector4 sunDir)
        {
            if (m == null) return;
            m.SetVector(idSkyP, skyP);
            m.SetVector(idSkyTint, tint);
            m.SetTexture(idSkyTex, tex);
            m.SetVector(idSunDir, sunDir);
        }

        // ---------------- menu ----------------
        void DrawSky()
        {
            Section("Sky");
            if (!SkyShaderReady)
                GUILayout.Label(bundledSkyShader == null ? "Needs the updated 'gtshader' file - rebuild the bundle in Unity (see README)." : "World shader isn't ready (see World tab).", sMuted);

            int style = Mathf.Clamp(skyStyle.Value, 0, SkyStyleNames.Length - 1);
            if (Picker("Style", SkyStyleNames[style], out int dir))
                skyStyle.Value = (style + dir + SkyStyleNames.Length) % SkyStyleNames.Length;

            if (skyStyle.Value == SkyCustom)
            {
                string cur = skyImage.Value == "" ? "(none)" : skyImage.Value;
                if (Picker("Image", cur, out int d2) && skyFiles.Count > 0)
                {
                    int i = Mathf.Max(0, skyFiles.IndexOf(skyImage.Value));
                    skyImage.Value = skyFiles[(i + d2 + skyFiles.Count) % skyFiles.Count];
                }
                if (skyImageStatus.Length > 0) GUILayout.Label(skyImageStatus, ActiveSkyTex != null ? sStatusOk : sMuted);
                if (GUILayout.Button("Refresh image list", sButton, GUILayout.Height(30)))
                {
                    PlaySfx(Sfx.Click);
                    RefreshSkyFiles();
                    skyTexName = "\0";   // reload even if the name didn't change
                    applyPending = true;
                }
                GUILayout.Label("Put 360 panorama images (.png .apng .jpg) or videos (.mp4 H.264, .webm), 2:1 like 4096x2048, in BepInEx\\plugins\\GTShaderMod\\skies", sMuted);
            }

            Slider("Brightness", skyBrightness, 0f, 3f);
            Slider("Rotation", skyRotation, 0f, 360f, "0");
            Slider("Blend", skyBlend, 0f, 1f);
            ColorRow("Tint", skyTint);
            Choice("Sky layer", skyLayer, new[] { "Behind", "On top" });
            GUILayout.Label("Behind = clouds and rain stay in front of the sky. If the sky doesn't change, try On top.", sMuted);
            Toggle("Hide Gorilla Tag's sky", skyHideGame);
            if (skyStyle.Value == 0 && !skyDebug.Value)
                GUILayout.Label("Style is 'Game sky': the game's sky dome is left alone, so the mod can't see the sky. Pick another style above (or turn on the debug mask below).", sMuted);
            if (skyHideGame.Value && skyStyle.Value > 0)
                GUILayout.Label(hiddenSky.Count > 0 ? $"Hiding {hiddenSky.Count} game sky object(s)." : "No game sky objects found yet - run diagnostics and send the log.", hiddenSky.Count > 0 ? sStatusOk : sMuted);
            Toggle("Auto-detect sky dome", skyAuto);
            GUILayout.Label("Finds a huge round model around you with no collider that is drawn from the inside - how a sky dome looks - whatever it is called.", sMuted);
            if (GUILayout.Button("Scan for sky objects", sButton, GUILayout.Height(30)))
            {
                PlaySfx(Sfx.Click);
                ScanSkyCandidates();
            }
            if (skyScanStatus.Length > 0) GUILayout.Label(skyScanStatus + " The list is also in the log ([SkyScan] lines).", sMuted);
            if (skyCands.Count > 0)
            {
                GUILayout.Label("Big objects near you. Press Hide on the one that is the sky (a sky style must be picked above).", sMuted);
                foreach (var c in skyCands)
                {
                    bool isHidden = c.r != null && hiddenSkySet.Contains(c.r);
                    GUILayout.BeginHorizontal();
                    GUILayout.BeginVertical();
                    GUILayout.Label(c.name, sLabel);
                    GUILayout.Label(c.info, sMuted);
                    GUILayout.EndVertical();
                    if (GUILayout.Button(isHidden ? "Show" : "Hide", sButton, GUILayout.Width(70), GUILayout.Height(30)))
                    {
                        PlaySfx(Sfx.Click);
                        ToggleSkyObject(c.name, isHidden);
                    }
                    GUILayout.EndHorizontal();
                }
            }
            Toggle("Debug: show sky mask", skyDebug);
            GUILayout.Label("Pink = what the mod sees as sky. If the sky stays dark grey, the map's sky can't be detected - run diagnostics and send the log.", sMuted);

            Section("Sun rays");
            Toggle("Sun rays", raysEnabled);
            Slider("Intensity", raysIntensity, 0f, 2f);
            Slider("Length", raysLength, 0.1f, 1f);
            ColorRow("Ray color", raysColor);
            GUILayout.Label("Rays shine through gaps in trees, buildings and clouds when you look toward the sun.", sMuted);
        }

        GUIStyle sPick;
        int sPickTheme = -1;

        // "<  value  >" row. Returns true when an arrow was pressed; dir is -1 or +1.
        bool Picker(string label, string value, out int dir)
        {
            dir = 0;
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sLabel, GUILayout.Width(90f));
            if (GUILayout.Button("<", sButton, GUILayout.Width(32f), GUILayout.Height(28f))) dir = -1;
            if (sPick == null || sPickTheme != themeApplied) { sPick = new GUIStyle(sLabel) { alignment = TextAnchor.MiddleCenter }; sPickTheme = themeApplied; }
            GUILayout.Label(value, sPick, GUILayout.ExpandWidth(true), GUILayout.Height(28f));
            if (GUILayout.Button(">", sButton, GUILayout.Width(32f), GUILayout.Height(28f))) dir = 1;
            GUILayout.EndHorizontal();
            if (dir != 0) PlaySfx(Sfx.Click);
            return dir != 0;
        }
    }
}
