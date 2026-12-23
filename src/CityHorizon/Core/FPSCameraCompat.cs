using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Best-effort interoperability with the popular FPSCamera (Continued) mod.
    /// City Horizon's Driving camera runs at execution order 20000 and therefore overrides
    /// the final camera transform; if FPSCamera happens to be active when entering the car
    /// we simply leave it alone and restore our own state on exit. FPSCamera is MIT-licensed;
    /// no code is copied here.
    /// </summary>
    public static class FPSCameraCompat
    {
        private static bool s_warned;

        public static bool IsInstalled()
        {
            try
            {
                return Type.GetType("FPSCamera.Utils.ModSupport, FPSCamera") != null
                       || Type.GetType("FPSCamera.FPSCameraMod, FPSCamera") != null;
            }
            catch
            {
                return false;
            }
        }

        public static void SuspendIfActive()
        {
            if (!s_warned && IsInstalled())
            {
                s_warned = true;
                CHLog.Info("FPSCamera detected. City Horizon takes over the camera while driving; exit FPSCamera mode if controls feel conflicted.");
            }
        }

        public static void ResumeIfSuspended()
        {
            // Nothing to do: we never modify FPSCamera's own state.
        }
    }
}