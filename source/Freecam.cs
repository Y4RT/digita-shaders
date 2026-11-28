using System;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace GTShaderMod
{
    // Freecam for previewing the shader: a separate camera that draws to the PC monitor
    // while your gorilla (and the headset view) stay where they are.
    // Only works while you're NOT in a room, e.g. in the stump before joining.
    public partial class Plugin
    {
        internal ConfigEntry<KeyboardShortcut> freecamKey;
        internal ConfigEntry<float> freecamSpeed;

        Camera freecam;
        internal bool freecamOn;
        float yaw, pitch;
        Vector3 lastMouse;
        bool looking;

        internal string statusText = "";
        float statusUntil;
        float nextRoomCheck;
        internal bool roomBlocked = true;

        void BindFreecamConfig()
        {
            freecamKey   = B("Freecam", "Key", new KeyboardShortcut(KeyCode.F3), "Toggle freecam (offline only)");
            freecamSpeed = B("Freecam", "Speed", 5f, "Fly speed");
        }

        void Status(string msg)
        {
            statusText = msg;
            statusUntil = Time.unscaledTime + 4f;
            Logger.LogInfo(msg);
        }

        internal bool ShowStatus => Time.unscaledTime < statusUntil;

        void UpdateFreecam()
        {
            float t = Time.unscaledTime;
            if (t >= nextRoomCheck)
            {
                nextRoomCheck = t + 0.5f;
                roomBlocked = RoomCheck.InRoom() != false; // unknown counts as "in a room"
                if (freecamOn && roomBlocked)
                {
                    SetFreecam(false);
                    Status("Freecam turned off - you joined a room.");
                }
            }

            if (Keys.Down(freecamKey.Value.MainKey)) SetFreecam(!freecamOn);
            if (!freecamOn || freecam == null) return;

            // Look: hold right mouse button and move the mouse
            if (Keys.MouseHeld(1))
            {
                Vector3 m = Keys.MousePos();
                if (looking)
                {
                    Vector3 d = m - lastMouse;
                    yaw += d.x * 0.15f;
                    pitch = Mathf.Clamp(pitch - d.y * 0.15f, -89f, 89f);
                }
                lastMouse = m;
                looking = true;
            }
            else looking = false;

            var tr = freecam.transform;
            tr.rotation = Quaternion.Euler(pitch, yaw, 0f);

            // Move: WASD, E/Space up, Q/Ctrl down, Shift fast, Alt slow
            Vector3 move = Vector3.zero;
            if (Keys.Held(KeyCode.W)) move += tr.forward;
            if (Keys.Held(KeyCode.S)) move -= tr.forward;
            if (Keys.Held(KeyCode.D)) move += tr.right;
            if (Keys.Held(KeyCode.A)) move -= tr.right;
            if (Keys.Held(KeyCode.E) || Keys.Held(KeyCode.Space)) move += Vector3.up;
            if (Keys.Held(KeyCode.Q) || Keys.Held(KeyCode.LeftControl)) move -= Vector3.up;

            float speed = freecamSpeed.Value;
            if (Keys.Held(KeyCode.LeftShift)) speed *= 3f;
            if (Keys.Held(KeyCode.LeftAlt)) speed *= 0.25f;

            if (move.sqrMagnitude > 0f)
                tr.position += move.normalized * speed * Time.unscaledDeltaTime;
        }

        internal void SetFreecam(bool on)
        {
            if (on)
            {
                if (roomBlocked)
                {
                    Status("Freecam only works before you join a room (e.g. in the stump).");
                    return;
                }

                var player = PlayerCamera();
                if (freecam == null)
                {
                    var go = new GameObject("GTShaderMod_Freecam");
                    DontDestroyOnLoad(go);
                    freecam = go.AddComponent<Camera>();
                }

                if (player != null)
                {
                    freecam.transform.position = player.transform.position;
                    Vector3 e = player.transform.eulerAngles;
                    yaw = e.y;
                    pitch = e.x > 180f ? e.x - 360f : e.x;
                    freecam.nearClipPlane = player.nearClipPlane;
                    freecam.farClipPlane = player.farClipPlane;
                    freecam.cullingMask = player.cullingMask;
                    freecam.clearFlags = player.clearFlags;
                    freecam.backgroundColor = player.backgroundColor;
                    freecam.depth = player.depth + 50f;
                }

                freecam.fieldOfView = 80f;
                freecam.stereoTargetEye = StereoTargetEyeMask.None; // monitor only, not the headset
                freecam.targetTexture = null;

                var data = freecam.GetUniversalAdditionalCameraData();
                data.renderPostProcessing = true;
                data.volumeLayerMask |= 1 << volumeObject.layer;

                freecam.gameObject.SetActive(true);
                freecamOn = true;
                Status("Freecam ON - hold right mouse to look, WASD to fly");
            }
            else
            {
                if (freecam != null) freecam.gameObject.SetActive(false);
                if (freecamOn) Status("Freecam off");
                freecamOn = false;
            }
        }

        Camera PlayerCamera()
        {
            var main = Camera.main;
            if (main != null && main != freecam) return main;
            foreach (var c in Camera.allCameras)
                if (c != freecam && c.enabled && c.targetTexture == null) return c;
            return null;
        }

        // Camera that weather and effects should follow
        Camera ViewCamera() => freecamOn && freecam != null ? freecam : PlayerCamera();
    }

    // Finds out if the player is in a multiplayer room, without a hard dependency on the
    // game's networking DLLs. Returns null if it can't tell.
    internal static class RoomCheck
    {
        static PropertyInfo photonInRoom;
        static object netSystemInstance;
        static PropertyInfo netSystemInRoom;
        static Type netSystemType;

        public static bool? InRoom()
        {
            if (netSystemType == null && photonInRoom == null) Search(); // retry until the game's code is loaded

            try
            {
                if (netSystemType != null)
                {
                    if (netSystemInstance == null) netSystemInstance = GetStatic(netSystemType, "Instance");
                    if (netSystemInstance != null && netSystemInRoom != null)
                        return (bool)netSystemInRoom.GetValue(netSystemInstance);
                }
                if (photonInRoom != null)
                    return (bool)photonInRoom.GetValue(null);
            }
            catch { }
            return null;
        }

        static void Search()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    var ns = asm.GetType("NetworkSystem", false);
                    if (ns != null && netSystemType == null)
                    {
                        netSystemType = ns;
                        netSystemInRoom = ns.GetProperty("InRoom", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    }
                    var pn = asm.GetType("Photon.Pun.PhotonNetwork", false);
                    if (pn != null && photonInRoom == null)
                        photonInRoom = pn.GetProperty("InRoom", BindingFlags.Public | BindingFlags.Static);
                }
                catch { }
            }
        }

        static object GetStatic(Type t, string name)
        {
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var p = t.GetProperty(name, f);
            if (p != null) return p.GetValue(null);
            var fi = t.GetField(name, f);
            return fi?.GetValue(null);
        }
    }
}
