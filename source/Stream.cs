using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using UnityEngine;

namespace GTShaderMod
{
    // Stream mode (Camera tab > Stream mode, or F8).
    //
    // It does NOT change any of your game or graphics settings. It makes Windows give Gorilla Tag more of the PC
    // while you share your screen, which is when Windows normally starts holding the game back:
    //   - Process priority: Above normal or High, so the game's threads win over background apps.
    //   - No power throttling: when you click into Discord, the game becomes a background window and Windows 11 can
    //     put it in "efficiency mode" (slower CPU, lower clock). Stream mode opts the game out of that.
    //   - Precise timer: asks Windows for a 1 ms timer (and opts out of Windows ignoring that request for windows
    //     that aren't in focus), so frames are paced evenly instead of in 15 ms chunks.
    //   - Keeps rendering at full speed when the game window isn't focused (run in background).
    // Turning it off puts all of that back the way it was.
    public partial class Plugin
    {
        internal ConfigEntry<bool> streamEnabled, streamHideOverlay;
        internal ConfigEntry<int> streamPriority;
        internal ConfigEntry<KeyboardShortcut> streamKey;

        bool streamActive;
        bool origBackground;
        ProcessPriorityClass origPriority = ProcessPriorityClass.Normal;
        bool priorityOk, throttleOk, timerOk;
        int appliedPriority = -1;

        // Kept so the rest of the mod builds unchanged; stream mode no longer lowers effects
        internal int PerfLevelNow => perfLevel.Value;

        // ---- Windows calls ----
        [StructLayout(LayoutKind.Sequential)]
        struct PowerThrottlingState { public uint Version, ControlMask, StateMask; }
        const int ProcessPowerThrottling = 4;
        const uint ThrottleExecutionSpeed = 0x1, ThrottleIgnoreTimerResolution = 0x4;

        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottlingState info, uint size);
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

        void BindStreamConfig()
        {
            streamEnabled     = B("Stream", "Enabled", false, "Stream mode: give the game more of the PC while screen sharing (no settings are changed)");
            streamKey         = B("Stream", "Key", new KeyboardShortcut(KeyCode.F8), "Toggle stream mode");
            streamPriority    = B("Stream", "Priority", 0, "0 = Above normal, 1 = High (High can make Discord's own stream choppier on weaker CPUs)");
            streamHideOverlay = B("Stream", "Hide Overlay", false, "Hide the DIGITA corner pill so it isn't on stream (menu still opens)");
        }

        void UpdateStream()
        {
            if (Keys.Down(streamKey.Value.MainKey))
            {
                streamEnabled.Value = !streamEnabled.Value;   // the settings-changed event applies it next frame
                Status(streamEnabled.Value ? "Stream mode ON" : "Stream mode off");
                PlaySfx(streamEnabled.Value ? Sfx.On : Sfx.Off);
            }
        }

        // Called from ApplyAll (after any setting changes) and once at startup
        void ApplyStream()
        {
            if (streamEnabled.Value)
            {
                if (!streamActive) BeginStream();
                int pr = Mathf.Clamp(streamPriority.Value, 0, 1);
                if (pr != appliedPriority) { SetPriority(pr == 1 ? ProcessPriorityClass.High : ProcessPriorityClass.AboveNormal); appliedPriority = pr; }
            }
            else if (streamActive) EndStream();
            hintDirty = true;
        }

        void BeginStream()
        {
            streamActive = true;
            appliedPriority = -1;
            origBackground = Application.runInBackground;
            Application.runInBackground = true;
            try { origPriority = Process.GetCurrentProcess().PriorityClass; } catch { origPriority = ProcessPriorityClass.Normal; }

            throttleOk = SetThrottle(true);
            try { timerOk = timeBeginPeriod(1) == 0; } catch { timerOk = false; }
            Logger.LogInfo($"Stream mode on (power throttling off: {throttleOk}, 1 ms timer: {timerOk})");
        }

        void EndStream()
        {
            streamActive = false;
            SetPriority(origPriority);
            appliedPriority = -1;
            if (throttleOk) SetThrottle(false);
            if (timerOk) { try { timeEndPeriod(1); } catch { } }
            throttleOk = timerOk = false;
            Application.runInBackground = origBackground;
            Logger.LogInfo("Stream mode off (priority and Windows power settings restored)");
        }

        void SetPriority(ProcessPriorityClass p)
        {
            try { Process.GetCurrentProcess().PriorityClass = p; priorityOk = true; }
            catch (Exception e) { priorityOk = false; Logger.LogWarning("Could not set process priority: " + e.Message); }
        }

        // on = opt the game out of efficiency mode and of timer throttling; off = let Windows decide again
        bool SetThrottle(bool on)
        {
            try
            {
                var st = new PowerThrottlingState
                {
                    Version = 1,
                    ControlMask = on ? (ThrottleExecutionSpeed | ThrottleIgnoreTimerResolution) : 0u,
                    StateMask = 0u,
                };
                return SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref st, (uint)Marshal.SizeOf(typeof(PowerThrottlingState)));
            }
            catch { return false; }   // older Windows: nothing to opt out of
        }

        // called from Plugin.OnApplicationQuit
        void StreamQuit()
        {
            if (streamActive) EndStream();
        }

        string StreamInfo()
        {
            if (!streamActive) return "Off. Turn on before you start sharing in Discord.";
            string s = "On - " + (priorityOk ? (streamPriority.Value == 1 ? "High" : "Above normal") + " priority" : "priority not changed");
            if (throttleOk) s += ", no power throttling";
            if (timerOk) s += ", 1 ms timer";
            return s;
        }

        void DrawStreamSection()
        {
            Section("Stream mode");
            Toggle("Stream mode", streamEnabled);
            GUILayout.Label(StreamInfo(), streamActive ? sStatusOk : sMuted);
            Choice("Priority", streamPriority, new[] { "Above", "High" });
            Toggle("Hide corner pill", streamHideOverlay);
            GUILayout.Label("Doesn't change any of your settings. Key: " + streamKey.Value.MainKey + ".", sMuted);
            GUILayout.Label("In Discord, share the Gorilla Tag WINDOW (not your whole screen), and turn on hardware acceleration / H.264 in Voice & Video.", sMuted);
            if (freecamOn) GUILayout.Label("Freecam draws the world a second time - turn it off while streaming for more FPS.", sMuted);
        }
    }
}
