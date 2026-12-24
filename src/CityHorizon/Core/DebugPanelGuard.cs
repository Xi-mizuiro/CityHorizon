using System;
using ColossalFramework.UI;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// The base game's "Debug Output" (error log) window toggles on F7 by default
    /// (DefaultSettings.debugOuput -> DebugOutputPanel.Update -> SavedInputKey.IsKeyUp, which
    /// reads raw Input.GetKeyUp).
    ///
    /// That window sits outside the UIKeyShortcuts chain VanillaKeyGuard shields. Since 0.1.5
    /// City Horizon's own defaults avoid the base-game F-row keys (Garage = F9, Settings = F10),
    /// so by default F7 belongs to the vanilla error log again and is NOT intercepted here.
    /// This guard only matters when the player rebinds one of our actions onto F7 themselves:
    /// in LateUpdate (after every Update, still before the frame is rendered) we check whether
    /// a key bound to a City Horizon action was released this frame; if the vanilla panel's
    /// visibility flipped during that frame, we flip it back. Keys that are NOT assigned to
    /// City Horizon (F7 in the default layout) keep their vanilla debug-console behaviour.
    /// </summary>
    [DefaultExecutionOrder(-30000)]
    public class DebugPanelGuard : MonoBehaviour
    {
        private DebugOutputPanel m_panel;
        private bool m_hasPrev;
        private bool m_prevVisible;

        private void LateUpdate()
        {
            try
            {
                if (m_panel == null)
                {
                    UIDynamicPanels lib = UIView.library;
                    if (lib != null && lib.isInitialized)
                    {
                        m_panel = lib.Get<DebugOutputPanel>("DebugOutputPanel");
                        if (m_panel == null) m_panel = UnityEngine.Object.FindObjectOfType<DebugOutputPanel>();
                    }
                    if (m_panel == null) return;
                }

                bool nowVisible = m_panel.component.isVisible;
                if (!m_hasPrev)
                {
                    m_hasPrev = true;
                    m_prevVisible = nowVisible;
                    return;
                }

                if (nowVisible != m_prevVisible && BoundKeyReleased())
                {
                    // The vanilla DebugOutputPanel toggled itself on one of our keys this frame:
                    // flip it straight back so City Horizon's key never touches the error log.
                    if (m_prevVisible) DebugOutputPanel.Show();
                    else UIView.library.Hide("DebugOutputPanel");
                    nowVisible = m_panel.component.isVisible;
                }
                m_prevVisible = nowVisible;
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("DebugPanelGuard", "DebugPanelGuard.LateUpdate: " + e.Message);
            }
        }

        private static bool BoundKeyReleased()
        {
            ModSettings s = ModSettings.Current;
            if (s == null) return false;
            int[] keys = s.Keys;
            if (keys == null) return false;
            for (int i = 0; i < keys.Length; i++)
            {
                int v = keys[i];
                if (!GameKeys.IsBindable(v)) continue;
                if (Input.GetKeyUp((KeyCode)v)) return true;
            }
            return false;
        }
    }
}