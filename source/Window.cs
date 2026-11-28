using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using UnityEngine;

namespace GTShaderMod
{
    // Resizable game window (Camera tab > Window). Gorilla Tag's window has no resize border; this adds the standard
    // Windows border and maximize button to it while the game is in WINDOWED mode. It does nothing in fullscreen.
    public partial class Plugin
    {
        internal ConfigEntry<bool> windowResizable, windowForce;
        internal ConfigEntry<int> windowSize;
        static readonly string[] WindowSizeNames = { "720p", "900p", "1080p", "1440p" };
        static readonly int[] WindowW = { 1280, 1600, 1920, 2560 }, WindowH = { 720, 900, 1080, 1440 };
        bool forceActive, haveOrigScreen, win32Forced;
        float forcedAt;
        int origW, origH, appliedSize = -1;
        FullScreenMode origMode;

        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder sb, int max);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int idx);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int idx, IntPtr v);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
        [DllImport("user32.dll")] static extern bool AdjustWindowRect(ref RECT r, uint style, bool menu);
        const long WS_POPUP = 0x80000000L, WS_OVERLAPPEDWINDOW = 0x00CF0000L;
        const uint SWP_SHOWWINDOW = 0x40;
        const int GWL_STYLE = -16;
        const long WS_THICKFRAME = 0x00040000, WS_MAXIMIZEBOX = 0x00010000;
        const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;

        IntPtr gameHwnd;
        bool windowApplied;
        float nextWindowCheck;
        string windowStatus = "";

        void BindWindowConfig()
        {
            windowResizable = B("Window", "Resizable", true, "Add a resize border and maximize button to the game window (windowed mode only)");
            windowForce     = B("Window", "Force Windowed", false, "Gorilla Tag starts fullscreen: switch it to a normal window so it can be resized");
            windowSize      = B("Window", "Size", 1, "0 = 1280x720, 1 = 1600x900, 2 = 1920x1080, 3 = 2560x1440 (used when Force Windowed is on)");
        }

        IntPtr FindGameWindow()
        {
            uint me = (uint)Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != me || !IsWindowVisible(h)) return true;
                var sb = new System.Text.StringBuilder(64);
                GetClassName(h, sb, 64);
                if (sb.ToString() == "UnityWndClass") { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        void UpdateWindow()
        {
            try { ApplyForcedWindow(); } catch (Exception e) { windowStatus = "Failed: " + e.Message; windowForce.Value = false; return; }
            if (Time.unscaledTime < nextWindowCheck) return;
            nextWindowCheck = Time.unscaledTime + 2f;   // also re-applies after switching fullscreen <-> windowed
            try
            {
                bool want = windowResizable.Value && (Screen.fullScreenMode == FullScreenMode.Windowed || win32Forced);
                if (gameHwnd == IntPtr.Zero) gameHwnd = FindGameWindow();
                if (gameHwnd == IntPtr.Zero) { windowStatus = "Couldn't find the game window."; return; }

                long style = GetWindowLongPtr64(gameHwnd, GWL_STYLE).ToInt64();
                bool has = (style & WS_THICKFRAME) != 0;
                if (want && !has)
                {
                    SetWindowLongPtr64(gameHwnd, GWL_STYLE, new IntPtr(style | WS_THICKFRAME | WS_MAXIMIZEBOX));
                    SetWindowPos(gameHwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                    windowApplied = true;
                    Logger.LogInfo("Window: resize border added");
                }
                else if (!want && has && windowApplied)
                {
                    SetWindowLongPtr64(gameHwnd, GWL_STYLE, new IntPtr(style & ~(WS_THICKFRAME | WS_MAXIMIZEBOX)));
                    SetWindowPos(gameHwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                    windowApplied = false;
                    Logger.LogInfo("Window: resize border removed");
                }
                windowStatus = !windowResizable.Value ? "Off."
                    : Screen.fullScreenMode != FullScreenMode.Windowed && !win32Forced ? "Waiting: the game is fullscreen. Turn on Force windowed above."
                    : "On - drag the window edge or use the maximize button.";
            }
            catch (Exception e) { windowStatus = "Failed: " + e.Message; nextWindowCheck = Time.unscaledTime + 30f; }
        }

        // The game is fullscreen by default. While "Force Windowed" is on, switch it to a window of the chosen size (once per
        // change, so dragging the window edge isn't undone). If Unity ignores Screen.SetResolution (the game forces
        // fullscreen), the window is turned into a normal Windows window directly instead.
        void ApplyForcedWindow()
        {
            if (windowForce.Value)
            {
                int i = Mathf.Clamp(windowSize.Value, 0, WindowW.Length - 1);
                if (i != appliedSize)
                {
                    if (!haveOrigScreen && Screen.fullScreenMode != FullScreenMode.Windowed) { origW = Screen.width; origH = Screen.height; origMode = Screen.fullScreenMode; haveOrigScreen = true; }
                    Screen.SetResolution(WindowW[i], WindowH[i], FullScreenMode.Windowed);
                    appliedSize = i;
                    forceActive = true;
                    win32Forced = false;
                    forcedAt = Time.unscaledTime;
                    Logger.LogInfo($"Window: asked Unity for windowed {WindowW[i]}x{WindowH[i]}");
                }
                else if (!win32Forced && Time.unscaledTime - forcedAt > 1.2f && Screen.fullScreenMode != FullScreenMode.Windowed)
                {
                    win32Forced = true;
                    if (gameHwnd == IntPtr.Zero) gameHwnd = FindGameWindow();
                    if (gameHwnd == IntPtr.Zero) { windowStatus = "Couldn't find the game window."; return; }
                    long style = GetWindowLongPtr64(gameHwnd, GWL_STYLE).ToInt64();
                    style = (style & ~WS_POPUP) | WS_OVERLAPPEDWINDOW;
                    SetWindowLongPtr64(gameHwnd, GWL_STYLE, new IntPtr(style));
                    var rc = new RECT { left = 0, top = 0, right = WindowW[i], bottom = WindowH[i] };
                    AdjustWindowRect(ref rc, (uint)style, false);
                    SetWindowPos(gameHwnd, IntPtr.Zero, 60, 60, rc.right - rc.left, rc.bottom - rc.top, SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
                    Logger.LogInfo($"Window: Unity stayed fullscreen, set the window style directly ({WindowW[i]}x{WindowH[i]})");
                }
            }
            else if (forceActive)
            {
                forceActive = false;
                appliedSize = -1;
                if (win32Forced && gameHwnd != IntPtr.Zero)
                {
                    long style = GetWindowLongPtr64(gameHwnd, GWL_STYLE).ToInt64();
                    SetWindowLongPtr64(gameHwnd, GWL_STYLE, new IntPtr((style & ~WS_OVERLAPPEDWINDOW) | WS_POPUP));
                    SetWindowPos(gameHwnd, IntPtr.Zero, 0, 0, origW > 0 ? origW : Screen.currentResolution.width, origH > 0 ? origH : Screen.currentResolution.height, SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
                    windowApplied = false;
                }
                win32Forced = false;
                if (haveOrigScreen) { Screen.SetResolution(origW, origH, origMode); haveOrigScreen = false; Logger.LogInfo("Window: back to " + origMode); }
            }
        }

        void DrawWindowSection()
        {
            Section("Window");
            Toggle("Force windowed", windowForce);
            if (windowForce.Value) Choice("Window size", windowSize, WindowSizeNames);
            Toggle("Resizable window", windowResizable);
            GUILayout.Label(windowStatus.Length > 0 ? windowStatus : "...", sMuted);
            GUILayout.Label($"Game screen now: {Screen.width}x{Screen.height} {Screen.fullScreenMode}", sMuted);
        }
    }
}
