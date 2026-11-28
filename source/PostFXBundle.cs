using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace GTShaderMod
{
    public partial class Plugin
    {
        internal ConfigEntry<bool> useBundle;

        AssetBundle shaderBundle;
        PostProcessData bundledPPD, originalPPD;
        UniversalRendererData rendererData;
        internal string postFxStatus = "not loaded";
        internal bool postFxActive;

        void BindBundleConfig()
        {
            useBundle = B("General", "Use Shader Bundle", true, "Load the 'gtshader' file to enable bloom/color effects");
        }

        void LoadShaderBundle()
        {
            string path = Path.Combine(Path.GetDirectoryName(Info.Location), "gtshader");
            if (!File.Exists(path))
            {
                postFxStatus = "missing 'gtshader' file next to the DLL";
                Logger.LogWarning("Post-processing: " + postFxStatus + " (" + path + ")");
                return;
            }

            shaderBundle = AssetBundle.LoadFromFile(path);
            if (shaderBundle == null)
            {
                postFxStatus = "couldn't load 'gtshader' (built with the wrong Unity version?)";
                Logger.LogError("Post-processing: " + postFxStatus);
                return;
            }

            var found = shaderBundle.LoadAllAssets<PostProcessData>();
            if (found.Length == 0)
            {
                postFxStatus = "'gtshader' has no PostProcessData inside";
                Logger.LogError("Post-processing: " + postFxStatus);
                return;
            }
            bundledPPD = found[0];
            Crumb("bundle loaded, finding world shader");
            FindWorldShader();
            Crumb("world shader: " + (bundledWorldShader != null ? "found" : "not in bundle"));

            rendererData = GetRendererData();
            if (rendererData == null)
            {
                postFxStatus = "couldn't find the game's URP renderer";
                Logger.LogError("Post-processing: " + postFxStatus);
                return;
            }

            originalPPD = rendererData.postProcessData;
            Logger.LogInfo("Post-processing: loaded '" + bundledPPD.name + "' from gtshader");
            Crumb("ApplyBundle");
            ApplyBundle();
            Crumb("SetupWorldPass");
            SetupWorldPass();
            Crumb("SetupWorldPass done: " + worldStatus);
        }

        void ApplyBundle()
        {
            if (rendererData == null || bundledPPD == null) return;

            bool on = enabledCfg.Value && useBundle.Value;
            var want = on ? bundledPPD : originalPPD;
            if (rendererData.postProcessData != want)
            {
                SetPostProcessData(rendererData, want);
                rendererData.SetDirty();
                ForceRendererRebuild();
            }
            postFxActive = on;
            postFxStatus = on ? "active" : "off";
        }

        string SetPostProcessData(UniversalRendererData data, PostProcessData value)
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            string used = "nothing";

            var prop = typeof(UniversalRendererData).GetProperty("postProcessData", all);
            if (prop != null && prop.CanWrite)
            {
                try { prop.SetValue(data, value); used = "property"; }
                catch (System.Exception e) { Logger.LogWarning("postProcessData property set failed: " + e.InnerException?.Message); }
            }

            if (data.postProcessData != value)
            {
                for (var t = typeof(UniversalRendererData); t != null && t != typeof(ScriptableObject); t = t.BaseType)
                {
                    foreach (var f in t.GetFields(all | BindingFlags.DeclaredOnly))
                    {
                        if (f.FieldType != typeof(PostProcessData)) continue;
                        f.SetValue(data, value);
                        used = "field " + t.Name + "." + f.Name;
                    }
                }
            }

            bool ok = data.postProcessData == value;
            Logger.LogInfo($"Post-processing: set via {used} -> renderer now has {(data.postProcessData != null ? data.postProcessData.name : "NULL")} ({(ok ? "OK" : "FAILED")})");

            if (!ok)
            {
                foreach (var f in typeof(UniversalRendererData).GetFields(all))
                    Logger.LogInfo($"  field {f.FieldType.Name} {f.Name}");
                foreach (var p in typeof(UniversalRendererData).GetProperties(all))
                    Logger.LogInfo($"  prop {p.PropertyType.Name} {p.Name} canWrite={p.CanWrite}");
            }
            return used;
        }

        void ForceRendererRebuild()
        {
            try
            {
                var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                if (urp == null) return;
                var m = typeof(UniversalRenderPipelineAsset).GetMethod("DestroyRenderers",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                if (m != null && m.GetParameters().Length == 0)
                {
                    Crumb("DestroyRenderers...");
                    m.Invoke(urp, null);
                    Crumb("DestroyRenderers ok");
                    Logger.LogInfo("Post-processing: renderers rebuilt");
                }
            }
            catch (System.Exception e) { Logger.LogWarning("Renderer rebuild failed: " + e.Message); }
        }

        internal static UniversalRendererData GetRendererData()
        {
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)) return null;
            var f = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList",
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (f?.GetValue(urp) is ScriptableRendererData[] list)
                foreach (var d in list)
                    if (d is UniversalRendererData ud) return ud;
            return null;
        }
    }
}
