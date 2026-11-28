using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;

namespace GTShaderMod
{
    // Performance test (Camera tab > Performance test).
    // It measures the frame time with your current settings, then with everything off, then turns each
    // feature off ONE AT A TIME and measures again. The difference is what that feature costs you.
    // Everything is put back exactly as it was when the test ends (or when you press Esc).
    // Stand still in a normal spot while it runs - moving around changes the numbers.
    public partial class Plugin
    {
        // Each step waits until the frame time has really settled (switching things can make the game
        // rebuild its renderer, which stalls for a while), then uses the MEDIAN frame time so single hitches don't count.
        const float PerfWindow = 0.5f;     // frame times are grouped in half-second windows
        const float PerfMinTime = 2.0f;    // never decide before this many seconds
        const float PerfMaxTime = 8.0f;    // give up waiting for it to settle after this long

        class PerfFeature { public string name; public ConfigEntryBase entry; public object off; }
        class PerfResult { public string name, text; public float ms, delta; public bool skipped; }
        class PerfGroup { public string name; public PerfFeature[] items; }

        List<PerfFeature> perfFeatures;
        List<PerfGroup> perfGroups;
        readonly List<PerfResult> perfGroupResults = new List<PerfResult>();
        readonly List<KeyValuePair<ConfigEntryBase, object>> perfCum = new List<KeyValuePair<ConfigEntryBase, object>>();
        float perfPrevMs, perfAllOffMs;
        readonly List<PerfResult> perfResults = new List<PerfResult>();
        bool perfRunning, perfApplied, perfSkipThis, perfMenuWasOpen, perfEnabledWas, perfHasResults;
        int perfStep, perfTotal, perfUnstable;
        float perfT, perfWinT, perfBaseMs, perfOffMs, perfRecheckMs, perfMaxDelta;
        readonly List<float> perfBuf = new List<float>(256);
        readonly List<float> perfMeds = new List<float>(16);
        string perfLabel = "", perfCurName = "", perfSummary1 = "", perfSummary2 = "", perfSummary3 = "", perfSummary4 = "", perfReport = "";
        ConfigEntryBase perfEntry;
        object perfSaved;

        // CPU time spent inside this mod (measured with a stopwatch around Update and OnGUI)
        long modTicks, uiTicks;
        float modMs, uiMs, uiMsOpen;

        void F(string name, ConfigEntryBase entry, object off)
        {
            perfFeatures.Add(new PerfFeature { name = name, entry = entry, off = off });
        }

        void BuildPerfFeatures()
        {
            perfFeatures = new List<PerfFeature>();
            F("Shader bundle (extra post pass)", useBundle, false);
            F("Bloom", bloomIntensity, 0f);
            F("Depth of field", dofEnabled, false);
            F("Motion blur", mbEnabled, false);
            F("Chromatic aberration", chromaticAberration, 0f);
            F("Film grain", filmGrain, 0f);
            F("Vignette", vignetteIntensity, 0f);
            F("Split toning", splitEnabled, false);
            F("ACES tonemapping", acesTonemap, false);
            F("Fog", fogEnabled, false);
            F("Gloss / reflections", glossEnabled, false);
            F("Wetness", wetness, 0f);
            F("Puddles", puddleAmount, 0f);
            F("Corner shadows (AO)", aoEnabled, false);
            F("Lighting changes", lightingEnabled, false);
            F("Quality override", qualityEnabled, false);
            F("Rain", rainEnabled, false);
            F("Snow", snowEnabled, false);
            F("Splashes", splashEnabled, false);
            F("Thunderstorm", stormEnabled, false);
            F("Sky style", skyStyle, 0);
            F("Sun rays", raysEnabled, false);
        }

        static PerfFeature PF(ConfigEntryBase e, object off) { return new PerfFeature { entry = e, off = off }; }

        // Groups are switched off one AFTER another (each row includes the ones above it). This reveals shared costs
        // that single switches can't: e.g. fog, gloss and AO all use the same full-screen pass, so the pass only goes
        // away once ALL of them are off.
        void BuildPerfGroups()
        {
            perfGroups = new List<PerfGroup>
            {
                new PerfGroup { name = "Weather (storm, snow, rain, splashes)", items = new[] { PF(stormEnabled, false), PF(snowEnabled, false), PF(rainEnabled, false), PF(splashEnabled, false) } },
                new PerfGroup { name = "Quality override", items = new[] { PF(qualityEnabled, false) } },
                new PerfGroup { name = "Lighting changes", items = new[] { PF(lightingEnabled, false) } },
                new PerfGroup { name = "World shader (fog, gloss, AO, wet, puddles, sky, sun rays)", items = new[] { PF(fogEnabled, false), PF(glossEnabled, false), PF(wetness, 0f), PF(puddleAmount, 0f), PF(aoEnabled, false), PF(skyStyle, 0), PF(raysEnabled, false) } },
                new PerfGroup { name = "Post effects (bloom, DOF, grading...)", items = new[] { PF(bloomIntensity, 0f), PF(dofEnabled, false), PF(mbEnabled, false), PF(chromaticAberration, 0f), PF(filmGrain, 0f), PF(vignetteIntensity, 0f), PF(splitEnabled, false), PF(acesTonemap, false) } },
                new PerfGroup { name = "Shader bundle", items = new[] { PF(useBundle, false) } },
            };
        }

        void RestoreCumulative()
        {
            if (perfCum.Count == 0) return;
            applyingPreset = true;
            try { foreach (var kv in perfCum) kv.Key.BoxedValue = kv.Value; }
            finally { applyingPreset = false; }
            perfCum.Clear();
            ApplyAll();
        }

        // Changes a setting without touching presets, then applies everything once
        void SetQuiet(ConfigEntryBase e, object v)
        {
            applyingPreset = true;
            try { e.BoxedValue = v; } finally { applyingPreset = false; }
            ApplyAll();
        }

        void StartPerfTest()
        {
            if (perfRunning) return;
            if (perfFeatures == null) BuildPerfFeatures();
            if (perfGroups == null) BuildPerfGroups();
            perfResults.Clear();
            perfGroupResults.Clear();
            perfCum.Clear();
            perfHasResults = false;
            perfTotal = perfFeatures.Count + perfGroups.Count + 3;   // your settings, everything off, each feature, each group, your settings again
            perfUnstable = 0;
            perfStep = 0; perfApplied = false; perfEntry = null; perfSkipThis = false;
            perfEnabledWas = enabledCfg.Value;
            if (!perfEnabledWas) SetQuiet(enabledCfg, true);   // test your settings as if the shader were on
            perfMenuWasOpen = menuOpen;
            if (menuOpen) ToggleMenu();                          // measure without the menu on screen
            perfRunning = true;
            perfLabel = "perf test starting - stand still (Esc cancels)";
            Logger.LogInfo("Perf test started");
        }

        void StopPerfTest() { if (perfRunning) EndPerfTest(true); }

        // Undo the change made for the previous step
        void RestorePerfChange()
        {
            if (perfEntry == null) return;
            var e = perfEntry; var v = perfSaved;
            perfEntry = null;
            SetQuiet(e, v);
        }

        int PerfFeatureCount { get { return perfFeatures.Count; } }

        void ApplyPerfStep()
        {
            RestorePerfChange();
            perfSkipThis = false;
            int nf = PerfFeatureCount, ng = perfGroups.Count;

            if (perfStep == 0) perfCurName = "Your settings";
            else if (perfStep == perfTotal - 1)
            {
                RestoreCumulative();
                perfCurName = "Your settings again (checks for drift)";
            }
            else if (perfStep == 1)
            {
                perfCurName = "Everything off";
                perfEntry = enabledCfg; perfSaved = true;
                SetQuiet(enabledCfg, false);
            }
            else if (perfStep < 2 + nf)
            {
                var f = perfFeatures[perfStep - 2];
                perfCurName = f.name;
                if (Equals(f.entry.BoxedValue, f.off)) perfSkipThis = true;   // already off, nothing to measure
                else
                {
                    perfEntry = f.entry; perfSaved = f.entry.BoxedValue;
                    SetQuiet(f.entry, f.off);
                }
            }
            else
            {
                var g = perfGroups[perfStep - 2 - nf];
                perfCurName = g.name;
                bool any = false;
                applyingPreset = true;
                try
                {
                    foreach (var it in g.items)
                        if (!Equals(it.entry.BoxedValue, it.off))
                        {
                            perfCum.Add(new KeyValuePair<ConfigEntryBase, object>(it.entry, it.entry.BoxedValue));
                            it.entry.BoxedValue = it.off;
                            any = true;
                        }
                }
                finally { applyingPreset = false; }
                if (any) ApplyAll(); else perfSkipThis = true;
            }
            perfLabel = "perf test " + (perfStep + 1) + "/" + perfTotal + ": " + perfCurName + "  (Esc cancels)";
        }

        void FinishPerfStep(float ms)
        {
            int nf = PerfFeatureCount;
            if (perfStep == 0) { perfBaseMs = ms; perfPrevMs = ms; }
            else if (perfStep == perfTotal - 1) perfRecheckMs = ms;
            else if (perfStep == 1) perfOffMs = ms;
            else if (perfStep < 2 + nf)
            {
                if (perfSkipThis) perfResults.Add(new PerfResult { name = perfCurName, skipped = true });
                else perfResults.Add(new PerfResult { name = perfCurName, ms = ms, delta = perfBaseMs - ms });
            }
            else
            {
                if (perfSkipThis) perfGroupResults.Add(new PerfResult { name = perfCurName, skipped = true });
                else
                {
                    perfGroupResults.Add(new PerfResult { name = perfCurName, ms = ms, delta = perfPrevMs - ms });
                    perfPrevMs = ms;
                }
                perfAllOffMs = perfPrevMs;
            }

            perfStep++;
            perfApplied = false;
            if (perfStep >= perfTotal) EndPerfTest(false);
        }

        // Called every frame from Update()
        void UpdatePerfTest()
        {
            if (!perfRunning) return;
            if (Keys.Down(KeyCode.Escape)) { EndPerfTest(true); return; }

            float dt = Time.unscaledDeltaTime;
            if (!perfApplied)
            {
                ApplyPerfStep();
                perfApplied = true;
                perfT = 0f; perfWinT = 0f;
                perfBuf.Clear(); perfMeds.Clear();
                return;
            }
            if (perfSkipThis) { FinishPerfStep(0f); return; }

            perfT += dt;
            perfWinT += dt;
            perfBuf.Add(dt);
            if (perfWinT < PerfWindow) return;

            // close this window: remember its median frame time
            perfBuf.Sort();
            perfMeds.Add(perfBuf[perfBuf.Count / 2] * 1000f);
            perfBuf.Clear();
            perfWinT = 0f;

            int n = perfMeds.Count;
            if (n < 3) return;
            float a = perfMeds[n - 1], b = perfMeds[n - 2], c = perfMeds[n - 3];
            float mn = Mathf.Min(a, Mathf.Min(b, c)), mx = Mathf.Max(a, Mathf.Max(b, c));
            float avg = (a + b + c) / 3f;
            if (perfT >= PerfMinTime && mx <= mn * 1.10f) { FinishPerfStep(avg); return; }   // settled
            if (perfT >= PerfMaxTime) { perfUnstable++; FinishPerfStep(avg); }               // never settled
        }

        void EndPerfTest(bool cancelled)
        {
            RestorePerfChange();
            RestoreCumulative();
            if (!perfEnabledWas) SetQuiet(enabledCfg, false);
            perfRunning = false;
            if (perfMenuWasOpen && !menuOpen) ToggleMenu();
            if (cancelled) { perfLabel = ""; Logger.LogInfo("Perf test cancelled"); return; }

            BuildPerfReport();
            perfHasResults = true;
            perfLabel = "";
        }

        static int FpsOf(float ms) { return ms > 0.01f ? Mathf.RoundToInt(1000f / ms) : 0; }

        void BuildPerfReport()
        {
            perfResults.Sort((a, b) =>
            {
                if (a.skipped != b.skipped) return a.skipped ? 1 : -1;
                return b.delta.CompareTo(a.delta);
            });

            perfMaxDelta = 0.1f;
            foreach (var list in new[] { perfResults, perfGroupResults })
                foreach (var r in list)
                {
                    if (r.skipped) { r.text = "off"; continue; }
                    if (r.delta > perfMaxDelta) perfMaxDelta = r.delta;
                    r.text = r.delta >= 0.05f ? "-" + r.delta.ToString("0.0") + " ms" : "none";
                }

            float total = perfBaseMs - perfOffMs;
            float maxD = 0f;
            foreach (var r in perfResults) if (!r.skipped && r.delta > maxD) maxD = r.delta;
            perfSummary1 = "Your settings: " + perfBaseMs.ToString("0.0") + " ms (" + FpsOf(perfBaseMs) + " fps).   Everything off: "
                         + perfOffMs.ToString("0.0") + " ms (" + FpsOf(perfOffMs) + " fps).";

            var top = new StringBuilder();
            int shown = 0;
            foreach (var r in perfResults)
            {
                if (r.skipped || r.delta < 0.3f || shown >= 3) continue;
                if (shown > 0) top.Append(", ");
                top.Append(r.name).Append(" (-").Append(r.delta.ToString("0.0")).Append(" ms)");
                shown++;
            }
            if (total < 1f && maxD >= 3f)
                perfSummary2 = "Warning: 'everything off' measured as slow as your settings, but single features saved time. That doesn't add up, so treat the numbers with care and run the test again.";
            else if (total < 1f)
                perfSummary2 = "The shader costs almost nothing here, so any slowdown is coming from the game or the map, not the mod.";
            else if (shown > 0)
                perfSummary2 = "The shader costs " + total.ToString("0.0") + " ms per frame in total. Biggest costs: " + top + ".";
            else
                perfSummary2 = "The shader costs " + total.ToString("0.0") + " ms per frame in total, spread over many small effects (no single big one).";

            // biggest group + the mod's own overhead
            PerfResult bigG = null;
            foreach (var r in perfGroupResults) if (!r.skipped && (bigG == null || r.delta > bigG.delta)) bigG = r;
            if (bigG != null && bigG.delta >= 1f)
                perfSummary2 += " Biggest group: " + bigG.name + " (-" + bigG.delta.ToString("0.0") + " ms).";
            float overhead = perfAllOffMs - perfOffMs;
            if (perfGroupResults.Count > 0 && overhead >= 1.5f)
                perfSummary2 += " With every effect off but the mod still switched on it is " + perfAllOffMs.ToString("0.0") + " ms ("
                              + FpsOf(perfAllOffMs) + " fps), " + overhead.ToString("0.0") + " ms more than 'everything off'.";

            perfSummary3 = "Mod scripts: " + modMs.ToString("0.00") + " ms per frame.   Menu drawing: " + uiMsOpen.ToString("0.00") + " ms per frame (while open).";

            perfSummary4 = "";
            float drift = Mathf.Abs(perfRecheckMs - perfBaseMs);
            if (drift > Mathf.Max(2f, perfBaseMs * 0.08f))
                perfSummary4 = "Note: your settings measured " + perfBaseMs.ToString("0.0") + " ms at the start but " + perfRecheckMs.ToString("0.0")
                             + " ms at the end, so differences under about " + drift.ToString("0.0") + " ms are just noise.";
            if (perfUnstable > 0)
                perfSummary4 += (perfSummary4.Length > 0 ? " " : "") + perfUnstable + " step(s) never settled (frame time kept changing), so those numbers are rough.";

            var sb = new StringBuilder();
            sb.AppendLine(MODNAME + " " + VERSION + " performance test");
            sb.AppendLine(perfSummary1);
            sb.AppendLine(perfSummary2);
            sb.AppendLine(perfSummary3);
            if (perfSummary4.Length > 0) sb.AppendLine(perfSummary4);
            sb.AppendLine("Your settings again at the end: " + perfRecheckMs.ToString("0.0") + " ms");
            sb.AppendLine("Frame time saved when each feature is turned off:");
            foreach (var r in perfResults)
                sb.AppendLine("  " + r.name + ": " + (r.skipped ? "already off" : r.text + "  (" + r.ms.ToString("0.0") + " ms)"));
            sb.AppendLine("Groups switched off one after another (each includes the ones above):");
            foreach (var r in perfGroupResults)
                sb.AppendLine("  " + r.name + ": " + (r.skipped ? "already off" : r.text + "  (now " + r.ms.ToString("0.0") + " ms)"));
            perfReport = sb.ToString();
            Logger.LogInfo(perfReport);
        }

        void PerfRow(PerfResult res)
        {
            Rect r = GUILayoutUtility.GetRect(10f, 22f, GUILayout.ExpandWidth(true), GUILayout.Height(22f));
            if (Event.current.type != EventType.Repaint || !Visible(r)) return;
            GUI.Label(new Rect(r.x, r.y, 190f, r.height), res.name, sLabel);
            float bx = r.x + 192f, bw = r.width - 192f - 66f;
            Fill(new Rect(bx, r.center.y - 2f, bw, 4f), Wh(0.10f));
            if (!res.skipped && res.delta > 0.01f)
            {
                float frac = Mathf.Clamp01(res.delta / perfMaxDelta);
                Fill(new Rect(bx, r.center.y - 2f, bw * frac, 4f), Color.Lerp(Theme.Accent, new Color(1f, 0.37f, 0.34f), frac));
            }
            GUI.Label(new Rect(r.xMax - 62f, r.y, 62f, r.height), res.text, sValue);
        }

        // ---------------- UI (called from the Camera tab) ----------------
        void DrawPerfSection()
        {
            Section("Performance test");
            if (perfRunning)
            {
                GUILayout.Label("Running " + (perfStep + 1) + "/" + perfTotal + ". Stand still. The menu is hidden during the test and returns when it finishes.", sMuted);
                if (GUILayout.Button("Cancel", sButton, GUILayout.Height(30))) { PlaySfx(Sfx.Click); EndPerfTest(true); }
                return;
            }

            if (GUILayout.Button("Run performance test (about 2 minutes)", sButton, GUILayout.Height(30))) { PlaySfx(Sfx.Click); StartPerfTest(); }
            GUILayout.Label("Measures what each effect costs in frame time. Stand still in a normal spot first. Your settings are restored afterwards.", sMuted);
            if (!perfHasResults) return;

            GUILayout.Space(6f);
            GUILayout.Label(perfSummary1, sMuted);
            GUILayout.Label(perfSummary2, sMuted);
            GUILayout.Label(perfSummary3, sMuted);
            if (perfSummary4.Length > 0) GUILayout.Label(perfSummary4, sMuted);
            GUILayout.Space(4f);

            GUILayout.Label("Each effect switched off by itself:", sMuted);
            foreach (var res in perfResults) PerfRow(res);
            GUILayout.Space(6f);
            GUILayout.Label("Groups switched off one after another (each row includes the ones above it):", sMuted);
            foreach (var res in perfGroupResults) PerfRow(res);

            GUILayout.Space(6f);
            if (GUILayout.Button("Copy results", sButton, GUILayout.Height(30)))
            {
                PlaySfx(Sfx.Click);
                GUIUtility.systemCopyBuffer = perfReport;
                savedUntil = Time.unscaledTime + 1.6f;
            }
            GUILayout.Label("Results are also written to the BepInEx log.", sMuted);
        }
    }
}
