using System;
using ColossalFramework.Math;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Drives the lit cockpit surfaces (body panels, trim, cab shell) from the city lighting:
    ///   * follows Theme Mixer 2 / world exposure softly instead of cancelling it completely,
    ///   * dims the cabin while the vehicle sits in direct-sun shadow (bridges, tunnels,
    ///     building shade) using cheap CPU ray casts against the city grids,
    ///   * scales that shadow dimming with sun height, because near sunset the sun's direct
    ///     contribution on level surfaces is tiny and its shadows carry almost no visible
    ///     contrast in the scene; without the roll-off the cabin snapped 40% darker in long
    ///     low-sun shadows (interchange ramps, distant buildings) that are barely visible outside,
    ///   * lowers the daytime baseline slightly so the cabin reads as part of the scene.
    /// Night-time visibility comes from the game's own lighting falloff plus the small unlit
    /// fraction left in the car-cabin particle material (see CockpitBuilder.BuildMaterial).
    /// Screens, gauges, needles and button backlights are intentionally excluded.
    /// </summary>
    internal static class CockpitLighting
    {
        // Daytime baseline: lit panels are 14% darker than the old calibration, which read
        // noticeably brighter than the surrounding street at default exposure.
        private const float BaselineDim = 0.86f;

        // How much of the world exposure change the cabin follows: 0 = fully cancelled,
        // 1 = raw world exposure. 0.35 keeps Theme Mixer 2 exposure from washing out the
        // calibrated cabin while still letting the cabin breathe with the scene.
        private const float ExposureResponse = 0.35f;

        // Shadowed daylight: at full direct sun 40% darker than open sun. Night sun is already
        // off, so this only modulates the daytime direct light and never stacks on night.
        private const float ShadowFloor = 0.60f;
        private const float ShadowSmoothSeconds = 0.22f;

        // Direct sun on a level surface is proportional to sunDir.y. Below ~5 degrees the
        // ambient sky light dominates and real shadows are nearly invisible; blend the shade
        // dimming in smoothly until the sun is ~17 degrees above the horizon.
        private const float MinShadowSunHeight = 0.08f;
        private const float FullShadowSunHeight = 0.30f;

        // Occlusion queries are cheap but not free; 8 Hz plus a small spatial dead-band is
        // indistinguishable from per-frame checks after the 0.22 s smoothing.
        private const float OcclusionInterval = 0.125f;
        private const float OcclusionMoveSqr = 4f;
        private const float ShadowRayLength = 110f;

        private static float s_scale = BaselineDim;
        private static float s_shadow = 1f;
        private static float s_shadowTarget = 1f;
        private static float s_nextQuery;
        private static Vector3 s_queryPos;
        private static bool s_queryValid;

        public static void Reset()
        {
            s_scale = BaselineDim;
            s_shadow = 1f;
            s_shadowTarget = 1f;
            s_queryValid = false;
            s_nextQuery = 0f;
            Apply();
        }

        /// <summary>Called once per frame while the cockpit overlay is on screen.</summary>
        public static void Update(Vector3 cameraWorldPos, float dt)
        {
            DayNightProperties dnp = DayNightProperties.instance;
            float exposure = 1f;
            Vector3 sunDir = new Vector3(0.32f, 0.77f, -0.56f);
            bool sunUp = false;
            if (dnp != null)
            {
                try
                {
                    exposure = Mathf.Clamp(dnp.m_Exposure, 0.05f, 20f);
                    sunDir = dnp.sunDir;
                    sunUp = sunDir.y > MinShadowSunHeight;
                }
                catch { }
            }

            float exposureScale = Mathf.Pow(exposure, ExposureResponse - 1f);

            if (sunUp)
            {
                float now = Time.unscaledTime;
                if (!s_queryValid || now >= s_nextQuery ||
                    (cameraWorldPos - s_queryPos).sqrMagnitude > OcclusionMoveSqr)
                {
                    s_nextQuery = now + OcclusionInterval;
                    s_queryPos = cameraWorldPos;
                    s_queryValid = true;
                    bool shaded = IsSunOccluded(cameraWorldPos, sunDir);
                    // Match the visible strength of direct-sun shadows: near sunset long
                    // geometric shadows are still detected, but they should barely tint the cabin.
                    float shadeStrength = Smooth01(Mathf.InverseLerp(MinShadowSunHeight, FullShadowSunHeight, sunDir.y));
                    s_shadowTarget = shaded ? 1f - (1f - ShadowFloor) * shadeStrength : 1f;
                }
            }
            else
            {
                s_queryValid = false;
                s_shadowTarget = 1f;
            }

            // Frame-rate independent exponential approach.
            float k = 1f - Mathf.Exp(-Mathf.Max(0f, dt) / ShadowSmoothSeconds);
            s_shadow = Mathf.Lerp(s_shadow, s_shadowTarget, Mathf.Clamp01(k));

            float scale = BaselineDim * exposureScale * s_shadow;
            if (Mathf.Abs(scale - s_scale) > 0.0004f)
            {
                s_scale = scale;
                Apply();
            }
        }

        private static float Smooth01(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private static void Apply()
        {
            CockpitBuilder.ApplyCockpitLighting(s_scale);
            RiderCockpitBuilder.ApplyCockpitLighting(s_scale);
        }

        private static bool IsSunOccluded(Vector3 worldPos, Vector3 sunDir)
        {
            try
            {
                Vector3 dir = sunDir.normalized;
                if (dir.y <= 0.05f) return false;
                // Start a little above the eye point so the ray does not graze the road deck
                // the vehicle is parked on.
                Vector3 origin = worldPos + Vector3.up * 0.18f;
                Vector3 end = origin + dir * ShadowRayLength;
                Segment3 ray = new Segment3(origin, end);

                try
                {
                    BuildingManager bm = BuildingManager.instance;
                    if (bm != null)
                    {
                        Vector3 hit;
                        ushort buildingIndex;
                        if (bm.RayCast(ray, ItemClass.Service.None, ItemClass.SubService.None,
                            ItemClass.Layer.None, Building.Flags.None, out hit, out buildingIndex))
                            return true;
                    }
                }
                catch { }

                try
                {
                    NetManager nm = NetManager.instance;
                    if (nm != null)
                    {
                        Vector3 hit;
                        ushort nodeIndex;
                        ushort segmentIndex;
                        float side;
                        if (nm.RayCast(null, ray, 0f, false,
                            ItemClass.Service.None, ItemClass.Service.None,
                            ItemClass.SubService.None, ItemClass.SubService.None,
                            ItemClass.Layer.None, ItemClass.Layer.None,
                            NetNode.Flags.None, NetSegment.Flags.None,
                            out hit, out nodeIndex, out segmentIndex, out side))
                            return true;
                    }
                }
                catch { }

                try
                {
                    TerrainManager tm = TerrainManager.instance;
                    if (tm != null)
                    {
                        Vector3 hit;
                        if (tm.RayCast(ray, out hit))
                            return true;
                    }
                }
                catch { }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("CockpitLighting.IsSunOccluded", e);
            }
            return false;
        }
    }
}