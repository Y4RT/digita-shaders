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
        internal ConfigEntry<bool> windowResizable;

        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder sb, int max);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int idx);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int idx, IntPtr v);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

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
            if (Time.unscaledTime < nextWindowCheck) return;
            nextWindowCheck = Time.unscaledTime + 2f;   // also re-applies after switching fullscreen <-> windowed
            try
            {
                bool want = windowResizable.Value && Screen.fullScreenMode == FullScreenMode.Windowed;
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
                    : Screen.fullScreenMode != FullScreenMode.Windowed ? "Waiting: the game is fullscreen. Switch it to windowed (Alt+Enter) and drag the window edge."
                    : "On - drag the window edge or use the maximize button.";
            }
            catch (Exception e) { windowStatus = "Failed: " + e.Message; nextWindowCheck = Time.unscaledTime + 30f; }
        }

        void DrawWindowSection()
        {
            Section("Window");
            Toggle("Resizable window", windowResizable);
            GUILayout.Label(windowStatus.Length > 0 ? windowStatus : "...", sMuted);
        }
    }
}
