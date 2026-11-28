using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace GTShaderMod
{
    // Built-in looks + presets you save yourself (one small text file each in BepInEx/config/GTShaderMod_presets).
    // The current preset shows as a tag in the menu header; click it for a dropdown.
    public partial class Plugin
    {
        internal ConfigEntry<string> activePresetName;

        readonly List<KeyValuePair<string, Action>> builtinPresets = new List<KeyValuePair<string, Action>>();
        readonly List<string> userPresets = new List<string>();
        bool presetDropdown, presetDirty, applyingPreset, typingNow;
        string presetNameInput = "";
        string presetMsg = "";
        float presetMsgUntil;
        Vector2 presetScroll;
        Rect tagRect;

        static string PresetDir { get { return Path.Combine(Paths.ConfigPath, "GTShaderMod_presets"); } }
        static string PresetPath(string n) { return Path.Combine(PresetDir, n + ".txt"); }

        void BindPresetConfig()
        {
            activePresetName = B("UI", "Active Preset", "Default", "Name of the last preset you applied (shown in the menu header)");
        }

        void P(string name, Action apply) { builtinPresets.Add(new KeyValuePair<string, Action>(name, apply)); }

        void BuildBuiltinPresets()
        {
            P("Default", () => { });
            P("Realistic", () =>
            {
                bloomIntensity.Value = 0.8f; bloomThreshold.Value = 0.9f;
                exposure.Value = 0.1f; contrast.Value = 18f; saturation.Value = 8f; temperature.Value = 4f;
                colorFilter.Value = Color.white; vignetteIntensity.Value = 0.25f; filmGrain.Value = 0.08f;
                aoEnabled.Value = true; aoAmount.Value = 0.7f; aoRadius.Value = 0.7f;
                glossEnabled.Value = true; glossiness.Value = 0.35f; glossFresnel.Value = 0.45f;
                fogEnabled.Value = true; fogDensity.Value = 0.006f; fogStart.Value = 15f; fogSky.Value = 0.35f;
                fogColor.Value = new Color(0.72f, 0.8f, 0.9f);
                splitEnabled.Value = true; splitBalance.Value = 10f;
                dofEnabled.Value = true; dofStart.Value = 25f; dofEnd.Value = 90f; dofRadius.Value = 2f;
            });
            P("Pastel Dream", () =>
            {
                bloomIntensity.Value = 1.6f; bloomThreshold.Value = 0.8f; bloomTint.Value = new Color(1f, 0.85f, 0.95f);
                exposure.Value = 0.25f; contrast.Value = -5f; saturation.Value = 10f; temperature.Value = 5f;
                colorFilter.Value = new Color(1f, 0.95f, 0.98f); vignetteIntensity.Value = 0.15f;
            });
            P("Neon Night", () =>
            {
                bloomIntensity.Value = 3.5f; bloomThreshold.Value = 0.6f; bloomScatter.Value = 0.8f;
                bloomTint.Value = new Color(0.6f, 0.9f, 1f);
                exposure.Value = -0.3f; contrast.Value = 30f; saturation.Value = 45f; temperature.Value = -20f;
                colorFilter.Value = Color.white; chromaticAberration.Value = 0.25f; vignetteIntensity.Value = 0.35f;
                glossEnabled.Value = true; glossiness.Value = 0.6f; wetness.Value = 0.4f;
            });
            P("Dark & Moody", () =>
            {
                bloomIntensity.Value = 0.6f; exposure.Value = -0.5f; contrast.Value = 25f; saturation.Value = -25f;
                temperature.Value = -10f; colorFilter.Value = Color.white; vignetteIntensity.Value = 0.45f; filmGrain.Value = 0.25f;
                fogEnabled.Value = true; fogDensity.Value = 0.02f; fogColor.Value = new Color(0.25f, 0.28f, 0.32f);
                aoEnabled.Value = true; aoAmount.Value = 0.8f;
            });
            P("Golden Sunset", () =>
            {
                bloomIntensity.Value = 2f; bloomTint.Value = new Color(1f, 0.8f, 0.55f);
                exposure.Value = 0.1f; contrast.Value = 15f; saturation.Value = 20f; temperature.Value = 35f; wbTint.Value = 5f;
                colorFilter.Value = new Color(1f, 0.9f, 0.8f); vignetteIntensity.Value = 0.25f;
                fogEnabled.Value = true; fogDensity.Value = 0.008f; fogColor.Value = new Color(1f, 0.7f, 0.45f); fogSunGlow.Value = 0.8f;
            });
            P("Rainy Day", () =>
            {
                rainEnabled.Value = true; rainAmount.Value = 0.7f;
                exposure.Value = -0.2f; contrast.Value = 5f; saturation.Value = -20f; temperature.Value = -15f;
                colorFilter.Value = Color.white;
                fogEnabled.Value = true; fogDensity.Value = 0.015f; fogColor.Value = new Color(0.55f, 0.6f, 0.65f);
                glossEnabled.Value = true; glossiness.Value = 0.5f; wetness.Value = 0.7f;
                puddleAmount.Value = 0.6f;
            });
            P("Thunderstorm", () =>
            {
                stormEnabled.Value = true; stormIntensity.Value = 0.8f; stormFrequency.Value = 0.55f; stormDarkness.Value = 0.6f;
                rainColor.Value = new Color(0.75f, 0.85f, 1f); lightningColor.Value = new Color(0.75f, 0.82f, 1f);
                exposure.Value = -0.1f; contrast.Value = 15f; saturation.Value = -10f; temperature.Value = -20f;
                colorFilter.Value = Color.white; vignetteIntensity.Value = 0.4f;
                fogEnabled.Value = true; fogDensity.Value = 0.012f; fogColor.Value = new Color(0.3f, 0.34f, 0.4f); fogSky.Value = 0.2f;
                glossEnabled.Value = true; glossiness.Value = 0.5f; wetness.Value = 0.7f; puddleAmount.Value = 0.6f;
            });
            P("Snow Day", () =>
            {
                snowEnabled.Value = true; snowAmount.Value = 0.6f;
                bloomIntensity.Value = 1.5f; exposure.Value = 0.3f; saturation.Value = -5f; temperature.Value = -25f;
                colorFilter.Value = Color.white;
                fogEnabled.Value = true; fogDensity.Value = 0.01f; fogColor.Value = new Color(0.9f, 0.93f, 1f);
            });
            P("Foggy Morning", () =>
            {
                exposure.Value = 0.05f; contrast.Value = 8f; saturation.Value = -8f; temperature.Value = -8f;
                colorFilter.Value = Color.white; vignetteIntensity.Value = 0.2f;
                fogEnabled.Value = true; fogDensity.Value = 0.02f; fogStart.Value = 2f; fogHeightFalloff.Value = 0.08f;
                fogColor.Value = new Color(0.82f, 0.86f, 0.9f); fogSky.Value = 0.7f; fogSunGlow.Value = 0.6f;
                aoEnabled.Value = true;
            });

        }

        // ---------------- Applying ----------------
        void ApplyBuiltinPreset(string name, Action apply)
        {
            applyingPreset = true;
            try { ResetToDefaults(); apply(); }
            finally { applyingPreset = false; }
            ApplyAll();
            activePresetName.Value = name;
            presetDirty = false;
            PlaySfx(Sfx.Preset);
        }

        void ApplyUserPreset(string name)
        {
            string[] lines;
            try { lines = File.ReadAllLines(PresetPath(name)); }
            catch { Flash("Couldn't read '" + name + "'"); RefreshUserPresets(); return; }

            var map = new Dictionary<string, string>();
            foreach (var line in lines)
            {
                int i = line.IndexOf('=');
                if (i > 0) map[line.Substring(0, i)] = line.Substring(i + 1);
            }

            applyingPreset = true;
            try
            {
                foreach (var e in allEntries)
                {
                    if (keepOnReset.Contains(e)) continue;
                    string v;
                    if (map.TryGetValue(e.Definition.Section + "|" + e.Definition.Key, out v))
                    {
                        try { e.BoxedValue = TomlTypeConverter.ConvertToValue(v, e.SettingType); }
                        catch { e.BoxedValue = e.DefaultValue; }
                    }
                    else e.BoxedValue = e.DefaultValue;
                }
            }
            finally { applyingPreset = false; }
            ApplyAll();
            activePresetName.Value = name;
            presetDirty = false;
            PlaySfx(Sfx.Preset);
        }

        // ---------------- Saving / deleting ----------------
        static string CleanName(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").Trim())
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_') sb.Append(c);
            string r = sb.ToString().Trim();
            return r.Length > 24 ? r.Substring(0, 24).Trim() : r;
        }

        void RefreshUserPresets()
        {
            userPresets.Clear();
            try
            {
                if (Directory.Exists(PresetDir))
                    foreach (var f in Directory.GetFiles(PresetDir, "*.txt"))
                        userPresets.Add(Path.GetFileNameWithoutExtension(f));
                userPresets.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e) { Logger.LogWarning("Presets: " + e.Message); }
        }

        void SaveClicked()
        {
            string name = CleanName(presetNameInput);
            if (name.Length == 0) { Flash("Type a name first"); return; }
            foreach (var b in builtinPresets)
                if (string.Equals(b.Key, name, StringComparison.OrdinalIgnoreCase)) { Flash("'" + name + "' is a built-in preset name"); return; }

            try
            {
                Directory.CreateDirectory(PresetDir);
                var sb = new StringBuilder();
                foreach (var e in allEntries)
                {
                    if (keepOnReset.Contains(e)) continue;
                    sb.Append(e.Definition.Section).Append('|').Append(e.Definition.Key).Append('=')
                      .AppendLine(TomlTypeConverter.ConvertToString(e.BoxedValue, e.SettingType));
                }
                File.WriteAllText(PresetPath(name), sb.ToString());
            }
            catch (Exception ex) { Flash("Couldn't save: " + ex.Message); return; }

            RefreshUserPresets();
            activePresetName.Value = name;
            presetDirty = false;
            presetNameInput = "";
            GUI.FocusControl("");
            Flash("Saved '" + name + "'");
            PlaySfx(Sfx.Preset);
        }

        void DeleteUserPreset(string name)
        {
            try { File.Delete(PresetPath(name)); } catch { }
            RefreshUserPresets();
            if (activePresetName.Value == name) activePresetName.Value = "Custom";
            Flash("Deleted '" + name + "'");
            PlaySfx(Sfx.Off);
        }

        void Flash(string msg) { presetMsg = msg; presetMsgUntil = Time.unscaledTime + 3f; }

        // ---------------- UI ----------------
        void DrawPresetTag()
        {
            string label = activePresetName.Value + (presetDirty ? "*" : "") + (presetDropdown ? "  ^" : "  v");
            if (GUILayout.Button(label, presetDropdown ? sTagOn : sTag))
            {
                presetDropdown = !presetDropdown;
                if (presetDropdown) RefreshUserPresets();
                windowRect.height = 0;
                PlaySfx(Sfx.Tab);
            }
            if (Event.current.type == EventType.Repaint) tagRect = GUILayoutUtility.GetLastRect();
        }

        void DrawPresetDropdown()
        {
            if (!presetDropdown) return;
            GUILayout.BeginVertical(sDrop);

            int rows = builtinPresets.Count + userPresets.Count + 2;
            presetScroll = GUILayout.BeginScrollView(presetScroll, false, false, GUIStyle.none, GUIStyle.none, GUIStyle.none,
                                                     GUILayout.Height(Mathf.Min(240f, rows * 27f + 8f)));

            GUILayout.Label("BUILT-IN", sMuted);
            foreach (var bp in builtinPresets)
                if (GUILayout.Button(bp.Key, activePresetName.Value == bp.Key ? sDropItemOn : sDropItem))
                    ApplyBuiltinPreset(bp.Key, bp.Value);

            GUILayout.Space(4);
            GUILayout.Label("SAVED", sMuted);
            DrawUserPresetList(false);
            GUILayout.EndScrollView();

            GUILayout.Space(4);
            DrawSaveRow("dgPresetName");
            GUILayout.EndVertical();
        }

        void DrawUserPresetList(bool asButtons)
        {
            if (userPresets.Count == 0)
            {
                GUILayout.Label("Nothing saved yet. Name your current settings below and press Save.", sMuted);
                return;
            }
            string del = null, load = null;
            foreach (var n in userPresets)
            {
                bool on = activePresetName.Value == n;
                GUILayout.BeginHorizontal();
                bool clicked = asButtons
                    ? GUILayout.Button(n, on ? sTabOn : sButton, GUILayout.Height(30))
                    : GUILayout.Button(n, on ? sDropItemOn : sDropItem);
                if (clicked) load = n;
                if (GUILayout.Button("x", asButtons ? sButton : sTab, GUILayout.Width(28), GUILayout.Height(asButtons ? 30 : 22))) del = n;
                GUILayout.EndHorizontal();
            }
            if (load != null) ApplyUserPreset(load);
            if (del != null) DeleteUserPreset(del);
        }

        void DrawSaveRow(string ctrl)
        {
            var ev = Event.current;
            bool focused = GUI.GetNameOfFocusedControl() == ctrl;
            bool enter = focused && ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter);
            bool esc = focused && ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape;

            GUILayout.BeginHorizontal();
            GUI.SetNextControlName(ctrl);
            presetNameInput = GUILayout.TextField(presetNameInput ?? "", 24, sInput, GUILayout.Height(28));
            if (GUILayout.Button("Save current", sButton, GUILayout.Width(110), GUILayout.Height(28)) || enter) SaveClicked();
            GUILayout.EndHorizontal();

            if (GUI.GetNameOfFocusedControl() == ctrl)
            {
                typingNow = true;
                if (esc || ev.type == EventType.MouseDown) GUI.FocusControl("");   // a click anywhere else leaves the box
            }
            if (Time.unscaledTime < presetMsgUntil) GUILayout.Label(presetMsg, sMuted);
        }
    }
}
