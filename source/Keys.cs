using BepInEx;
using UnityEngine;

namespace GTShaderMod
{
    // Keyboard/mouse input that tries BepInEx's input wrapper first, then Unity's old Input.
    // If one of them isn't available in the game, it is skipped after the first failure.
    internal static class Keys
    {
        static bool bepinexBroken, legacyBroken;
        public static bool Typing;   // true while a menu text box has focus: game/mod hotkeys are ignored

        public static bool Down(KeyCode k)
        {
            if (k == KeyCode.None || Typing) return false;
            if (!bepinexBroken) { try { if (UnityInput.Current.GetKeyDown(k)) return true; } catch { bepinexBroken = true; } }
            if (!legacyBroken)  { try { if (Input.GetKeyDown(k)) return true; } catch { legacyBroken = true; } }
            return false;
        }

        public static bool Held(KeyCode k)
        {
            if (k == KeyCode.None || Typing) return false;
            if (!bepinexBroken) { try { if (UnityInput.Current.GetKey(k)) return true; } catch { bepinexBroken = true; } }
            if (!legacyBroken)  { try { if (Input.GetKey(k)) return true; } catch { legacyBroken = true; } }
            return false;
        }

        public static bool MouseHeld(int button)
        {
            if (!bepinexBroken) { try { if (UnityInput.Current.GetMouseButton(button)) return true; } catch { bepinexBroken = true; } }
            if (!legacyBroken)  { try { if (Input.GetMouseButton(button)) return true; } catch { legacyBroken = true; } }
            return false;
        }

        public static Vector3 MousePos()
        {
            if (!bepinexBroken) { try { return UnityInput.Current.mousePosition; } catch { bepinexBroken = true; } }
            if (!legacyBroken)  { try { return Input.mousePosition; } catch { legacyBroken = true; } }
            return Vector3.zero;
        }
    }
}
