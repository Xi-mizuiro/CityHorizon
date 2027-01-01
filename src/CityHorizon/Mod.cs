using System;
using ICities;
using UnityEngine;

namespace CityHorizon
{
    public class CityHorizonMod : IUserMod
    {
        public const string ModName = "City Horizon";

        // Single source of truth is <Version> in CityHorizon.csproj: the SDK stamps it into the
        // assembly version (x.y.z -> x.y.z.0), so the displayed version always matches the build.
        private static string s_version;

        public static string Version
        {
            get
            {
                if (s_version == null)
                {
                    string v = null;
                    try
                    {
                        System.Version av = typeof(CityHorizonMod).Assembly.GetName().Version;
                        if (av != null)
                        {
                            v = av.Major + "." + av.Minor + "." + av.Build;
                            if (av.Revision > 0) v += "." + av.Revision;
                        }
                    }
                    catch { }
                    s_version = string.IsNullOrEmpty(v) ? "0.0.0" : v;
                }
                return s_version;
            }
        }

        public string Name
        {
            get { return ModName + " " + Version; }
        }

        public string Description
        {
            get
            {
                return "城市地平线 — 第一人称物理自由驾驶 / First-person physics driving. " +
                       "Press F9 to open the garage, F10 for settings.";
            }
        }

        public void OnEnabled()
        {
            Debug.Log("[CityHorizon] Mod enabled.");
            ModRuntime.Ensure();
        }

        public void OnDisabled()
        {
            Debug.Log("[CityHorizon] Mod disabled.");
            ModRuntime.Shutdown();
        }

        public void OnSettingsUI(UIHelperBase helper)
        {
            ModSettingsUI.Build(helper);
        }
    }
}