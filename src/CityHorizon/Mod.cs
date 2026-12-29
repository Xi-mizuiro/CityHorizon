using System;
using ICities;
using UnityEngine;

namespace CityHorizon
{
    public class CityHorizonMod : IUserMod
    {
        public const string ModName = "City Horizon";
        public const string Version = "0.12.12";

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