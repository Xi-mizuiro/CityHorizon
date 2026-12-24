using ColossalFramework.UI;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>No-op shortcut sink that temporarily replaces the game's GameKeyShortcuts handler.</summary>
    public class NullKeyShortcuts : UIKeyShortcuts
    {
        protected override void OnProcessKeyEvent(EventType eventType, KeyCode keyCode, EventModifiers modifiers)
        {
            // Intentionally swallow every key event.
        }
    }

    /// <summary>
    /// Per-frame shield for base-game keyboard shortcuts (Space pause, Alpha1-3 sim speed, Escape
    /// pause menu). UIInput forwards IMGUI key events to its keyShortcuts component; swapping in a
    /// NullKeyShortcuts for the frame(s) where our mod owns the key stops the vanilla reaction
    /// without touching any other game state. Always restored before the next frame's decision.
    /// </summary>
    public static class VanillaKeyGuard
    {
        private static UIInput s_input;
        private static GameObject s_sinkGo;
        private static UIKeyShortcuts s_sink;
        private static UIKeyShortcuts s_original;
        private static bool s_suppressed;

        private static bool EnsureInput()
        {
            if (s_input != null) return true;
            try
            {
                UIInput[] all = Resources.FindObjectsOfTypeAll<UIInput>();
                for (int i = 0; i < all.Length; i++)
                {
                    UIInput inp = all[i];
                    if (inp == null) continue;
                    if (inp.keyShortcuts != null)
                    {
                        s_input = inp;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool EnsureSink()
        {
            if (s_sink != null) return true;
            try
            {
                s_sinkGo = new GameObject("CityHorizon_KeySink");
                Object.DontDestroyOnLoad(s_sinkGo);
                s_sink = s_sinkGo.AddComponent<NullKeyShortcuts>();
            }
            catch { s_sink = null; }
            return s_sink != null;
        }

        /// <summary>Make the game ignore every key shortcut for the remainder of this frame.</summary>
        public static void SuppressFrame()
        {
            if (s_suppressed) return;
            try
            {
                if (!EnsureInput() || !EnsureSink()) return;
                UIKeyShortcuts cur = s_input.keyShortcuts;
                if (cur == null || cur == s_sink)
                {
                    s_suppressed = true;
                    return;
                }
                s_original = cur;
                s_input.keyShortcuts = s_sink;
                s_suppressed = true;
            }
            catch { }
        }

        /// <summary>Hand keyboard shortcuts back to the game. Safe to call every frame.</summary>
        public static void Restore()
        {
            if (!s_suppressed) return;
            s_suppressed = false;
            try
            {
                if (s_input != null && s_input.keyShortcuts == s_sink)
                    s_input.keyShortcuts = s_original;
            }
            catch { }
            s_original = null;
        }

        public static void Shutdown()
        {
            Restore();
            try
            {
                if (s_sinkGo != null) Object.Destroy(s_sinkGo);
            }
            catch { }
            s_sinkGo = null;
            s_sink = null;
            s_input = null;
        }
    }
}