using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace GTShaderMod
{
    // Writes the game's graphics setup to BepInEx/LogOutput.log (lines start with [Diag])
    // so we can see why some effects don't show up.
    public partial class Plugin
    {
        bool diagDone;

        void UpdateDiagnostics()
        {
            if (!diagDone && Time.unscaledTime > 15f)
            {
                diagDone = true;
                RunDiagnostics();
            }
        }

        // One line saying whether depth of field is really running, and if not, why (shown under the DOF settings and in the log)
        internal string DofStatus()
        {
            try
            {
                if (!enabledCfg.Value) return "off - the mod is switched off";
                if (!dofEnabled.Value) return "off - 'Blur the distance' is switched off";
                if (PerfLevelNow >= 2) return "OFF - Performance level is VR; set it to High or Mid (Performance tab)";
                if (!postFxActive) return "OFF - post-processing bundle not active (" + postFxStatus + ")";
                object res = bundledPPD != null ? GetMember(bundledPPD, "shaders") : null;
                object sh = res != null ? GetMember(res, "gaussianDepthOfFieldPS") : null;
                string shader = sh != null ? "blur shader ok" : "BLUR SHADER MISSING from gtshader";
                var st = VolumeManager.instance.stack.GetComponent<DepthOfField>();
                var cam = PlayerCamera();
                string depth = "?";
                if (cam != null) { var d = cam.GetUniversalAdditionalCameraData(); if (d != null) depth = d.requiresDepthTexture ? "yes" : "NO"; }
                return $"running={st.IsActive()} mode={st.mode.value} start={st.gaussianStart.value:0} end={st.gaussianEnd.value:0} radius={st.gaussianMaxRadius.value:0.0} | {shader} | camera depth texture: {depth}";
            }
            catch (System.Exception e) { return "status failed: " + e.Message; }
        }

        internal void RunDiagnostics()
        {
            void D(string s) => Logger.LogInfo("[Diag] " + s);
            try
            {
                D("===== GT Shader diagnostics v" + VERSION + " =====");
                D("Post-processing bundle: " + postFxStatus);
                D("World shader (fog/gloss/AO): " + worldStatus);
                D("Depth of field: " + DofStatus());
                D("Unity " + Application.unityVersion + " | Graphics " + SystemInfo.graphicsDeviceType);

                var rp = GraphicsSettings.currentRenderPipeline;
                D("Render pipeline: " + (rp != null ? rp.name + " (" + rp.GetType().Name + ")" : "NONE (built-in)"));

                if (rp is UniversalRenderPipelineAsset urp)
                {
                    D($"HDR={urp.supportsHDR} renderScale={urp.renderScale} colorGrading={urp.colorGradingMode}");
                    var f = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList",
                        BindingFlags.NonPublic | BindingFlags.Instance);
                    if (f?.GetValue(urp) is ScriptableRendererData[] list)
                    {
                        foreach (var d in list)
                        {
                            if (d == null) { D("Renderer data: null"); continue; }
                            string pp = d is UniversalRendererData ud
                                ? (ud.postProcessData != null ? ud.postProcessData.name : "NULL (post-processing removed)")
                                : "n/a";
                            D($"Renderer data: {d.name} ({d.GetType().Name}) postProcessData={pp}");
                        }
                    }
                    else D("Renderer data list: not readable");
                }

                foreach (var n in new[] {
                    "Hidden/Universal Render Pipeline/UberPost",
                    "Hidden/Universal Render Pipeline/Bloom",
                    "Hidden/Universal Render Pipeline/FinalPost" })
                    D($"Shader '{n}': {(Shader.Find(n) != null ? "found" : "MISSING")}");

                foreach (var cam in Camera.allCameras)
                {
                    try
                    {
                        var data = cam.GetUniversalAdditionalCameraData();
                        D($"Camera '{cam.name}' depth={cam.depth} eye={cam.stereoTargetEye} target={(cam.targetTexture != null ? cam.targetTexture.name : "screen")} " +
                          $"clear={cam.clearFlags} far={cam.farClipPlane:0} " +
                          (data == null ? "(no URP data)" :
                          $"post={data.renderPostProcessing} volumeMask={data.volumeLayerMask.value} renderType={data.renderType} " +
                          $"volumeUpdate={typeof(UniversalAdditionalCameraData).GetProperty("volumeFrameworkUpdateMode", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(data)}"));
                    }
                    catch (System.Exception e) { D($"Camera '{cam?.name}': {e.Message}"); }
                }

                try
                {
                    var stack = VolumeManager.instance.stack;
                    var sb = stack?.GetComponent<Bloom>(); var sca = stack?.GetComponent<ColorAdjustments>();
                    D($"Volume stack: bloom={(sb != null ? sb.intensity.value.ToString() : "n/a")} saturation={(sca != null ? sca.saturation.value.ToString() : "n/a")} (ours: {bloomIntensity.Value}, {saturation.Value})");
                }
                catch (System.Exception e) { D("Volume stack: " + e.Message); }

                try { DiagSky(D); } catch (System.Exception e) { D("Sky diagnostics failed: " + e.Message); }

                D($"Fog: on={RenderSettings.fog} mode={RenderSettings.fogMode} density={RenderSettings.fogDensity}");

                // Most-used shaders in the current scene
                var counts = new Dictionary<Shader, int>();
                var sample = new Dictionary<Shader, Material>();
                foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                {
                    if (r is ParticleSystemRenderer) continue;
                    foreach (var m in r.sharedMaterials)
                    {
                        if (m == null || m.shader == null) continue;
                        counts.TryGetValue(m.shader, out int c);
                        counts[m.shader] = c + 1;
                        if (!sample.ContainsKey(m.shader)) sample[m.shader] = m;
                    }
                }
                foreach (var kv in counts.OrderByDescending(k => k.Value).Take(10))
                {
                    var m = sample[kv.Key];
                    string props = string.Join(",", new[] { "_Smoothness", "_Glossiness", "_BaseColor", "_Color", "_BaseMap", "_MainTex" }
                        .Where(p => m.HasProperty(p)));
                    D($"Shader used {kv.Value}x: '{kv.Key.name}' props=[{props}] keywords=[{string.Join(" ", m.shaderKeywords)}]");
                }
                D("===== end diagnostics =====");
            }
            catch (System.Exception e)
            {
                Logger.LogError("[Diag] failed: " + e);
            }
        }
    }
}
