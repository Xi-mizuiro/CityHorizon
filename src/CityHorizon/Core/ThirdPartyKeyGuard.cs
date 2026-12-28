using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Shields global hotkeys owned by other mods that read input outside the base game's
    /// UIInput.keyShortcuts chain (which VanillaKeyGuard replaces). Some mods listen in their
    /// own OnGUI through SavedInputKey.IsPressed(Event.current), so the base-game shortcut sink
    /// cannot see their keys.
    ///
    /// Only mods with confirmed global hotkey conflicts are listed here. While City Horizon
    /// owns the keyboard (driving, one of our panels open, waiting for a key or placing a
    /// vehicle), the hotkey-bearing UI component is temporarily disabled and then restored to
    /// its previous enabled state. No settings or key bindings of the other mod are touched,
    /// and the lookup is reflection-based so a missing mod or renamed class fails silently.
    /// </summary>
    public static class ThirdPartyKeyGuard
    {
        private const string CinematicCameraButtonType = "CinematicCameraExtended.GUI.UIMainButton";

        private struct Target
        {
            public Behaviour Component;
            public bool WasEnabled;
        }

        private static readonly List<Target> s_targets = new List<Target>();
        private static Type s_cinematicCameraButtonType;
        private static bool s_suppressed;

        /// <summary>Disable third-party hotkey handlers for as long as City Horizon owns input.</summary>
        public static void Acquire()
        {
            if (s_suppressed) return;
            s_suppressed = true;
            try
            {
                // Cinematic Camera Extended listens for its toggle UI key (default C) inside
                // UIMainButton.OnGUI via SavedInputKey.IsPressed(Event.current). Disabling that
                // component stops the key from opening its window and mutating camera state
                // while we are driving.
                DisableCinematicCameraButton();
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("ThirdPartyKeyGuard", "ThirdPartyKeyGuard.Acquire: " + e.Message);
            }
        }

        /// <summary>Restore every component disabled by Acquire(). Safe to call every frame.</summary>
        public static void Release()
        {
            if (!s_suppressed)
            {
                s_targets.Clear();
                return;
            }
            s_suppressed = false;
            try
            {
                for (int i = 0; i < s_targets.Count; i++)
                {
                    Target t = s_targets[i];
                    if (t.Component != null) t.Component.enabled = t.WasEnabled;
                }
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("ThirdPartyKeyGuard", "ThirdPartyKeyGuard.Release: " + e.Message);
            }
            finally
            {
                s_targets.Clear();
            }
        }

        public static void Shutdown()
        {
            Release();
            s_cinematicCameraButtonType = null;
        }

        private static void DisableCinematicCameraButton()
        {
            Type type = ResolveCinematicCameraButtonType();
            if (type == null) return;

            UnityEngine.Object[] objects;
            try
            {
                objects = Resources.FindObjectsOfTypeAll(type);
            }
            catch
            {
                return;
            }
            if (objects == null) return;

            for (int i = 0; i < objects.Length; i++)
            {
                Behaviour component = objects[i] as Behaviour;
                if (component == null || !component.enabled) continue;
                s_targets.Add(new Target { Component = component, WasEnabled = true });
                component.enabled = false;
            }
        }

        private static Type ResolveCinematicCameraButtonType()
        {
            if (s_cinematicCameraButtonType != null) return s_cinematicCameraButtonType;
            try
            {
                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < assemblies.Length; i++)
                {
                    Assembly assembly = assemblies[i];
                    if (assembly == null) continue;
                    Type type = null;
                    try
                    {
                        type = assembly.GetType(CinematicCameraButtonType, false);
                    }
                    catch
                    {
                        continue;
                    }
                    if (type != null && typeof(Behaviour).IsAssignableFrom(type))
                    {
                        s_cinematicCameraButtonType = type;
                        return type;
                    }
                }
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("ThirdPartyKeyGuard", "ResolveCinematicCameraButtonType: " + e.Message);
            }
            return null;
        }
    }
}