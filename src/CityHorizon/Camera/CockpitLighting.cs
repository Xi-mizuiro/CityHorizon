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
    ///   * lowers the daytime baseline slightly so the cabin reads as part of the scene,
    ///   * at night adds a small, smoothly fading lift and gentle colour cast from nearby
    ///     road street lamps (sampled at 15 Hz plus a 1.5 m movement trigger, see StreetLampSampler).
    /// Night-time base visibility still comes from the game's own lighting falloff plus the
    /// small unlit fraction left in the car-cabin particle material (see
    /// CockpitBuilder.BuildMaterial). Screens, gauges, needles and button backlights are
    /// intentionally excluded from every gain.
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
        private const float ShadowSmoothSeconds = 0.12f;

        // Direct sun on a level surface is proportional to sunDir.y. Below ~5 degrees the
        // ambient sky light dominates and real shadows are nearly invisible; blend the shade
        // dimming in smoothly until the sun is ~17 degrees above the horizon.
        private const float MinShadowSunHeight = 0.08f;
        private const float FullShadowSunHeight = 0.30f;

        // Occlusion queries are cheap but not free; 12 Hz plus a 1.5 m movement trigger keeps
        // bridge/building shadows responsive at city speeds without probing every frame. The
        // 0.04 s floor caps the worst-case rate at ~25 Hz at extreme speeds. A 0.12 s smoothing
        // window hides the discrete probes while still changing faster than the eye notices.
        private const float OcclusionInterval = 1f / 12f;
        private const float OcclusionMinInterval = 0.04f;
        private const float OcclusionMoveSqr = 1.5f * 1.5f;
        private const float ShadowRayLength = 110f;

        // Night street-lamp lift: at 100% brightness this is +18% on the lit panels with a
        // slight warm/cool hue shift, so it reads as ambient lamplight rather than a headlight.
        // The default setting is 150% (+27%) for a clearer lift; players can tune it 0-300%.
        // The response is smoothed so lamps enter and leave the 28 m sampling band without
        // popping, even at highway speed.
        private const float LampMaxBoost = 0.18f;
        private const float LampBrightnessDefault = 150f;
        private const float LampBrightnessMax = 300f;
        private const float LampSmoothSeconds = 0.16f;

        // DayLightIntensity is 0 at 06:00 / 18:00 and negative at night. Street lamps fade
        // on around that zero crossing; match it so the boost never appears in daylight.
        private const float LampNightFadeStart = -0.02f;
        private const float LampNightFadeEnd = 0.02f;

        private static float s_scale = BaselineDim;
        private static float s_shadow = 1f;
        private static float s_shadowTarget = 1f;
        private static float s_nextQuery;
        private static float s_lastOcclusionQuery;
        private static Vector3 s_queryPos;
        private static bool s_queryValid;
        private static Color s_gain = Color.white;
        private static float s_lamp;
        private static Color s_lampTint = Color.white;
        private static int s_appliedCockpitRev = -1;
        private static int s_appliedRiderRev = -1;

        public static void Reset()
        {
            s_scale = BaselineDim;
            s_shadow = 1f;
            s_shadowTarget = 1f;
            s_queryValid = false;
            s_nextQuery = 0f;
            s_lastOcclusionQuery = 0f;
            s_gain = Color.white;
            s_lamp = 0f;
            s_lampTint = Color.white;
            StreetLampSampler.Reset();
            Apply();
        }

        /// <summary>Called once per frame while the cockpit overlay is on screen.</summary>
        public static void Update(Vector3 cameraWorldPos, float dt)
        {
            ModSettings cfg = null;
            try { cfg = ModSettings.Current; } catch { }
            bool adaptive = cfg == null || cfg.CockpitAdaptiveLighting;
            if (!adaptive)
            {
                // Master switch off: hold the lit panels at the fixed calibrated baseline and
                // skip exposure, shadow-ray and street-lamp work entirely.
                s_queryValid = false;
                s_shadow = 1f;
                s_shadowTarget = 1f;
                s_lamp = 0f;
                s_lampTint = Color.white;
                if (CockpitBuilder.LightingRevision != s_appliedCockpitRev ||
                    RiderCockpitBuilder.LightingRevision != s_appliedRiderRev ||
                    Mathf.Abs(s_scale - BaselineDim) > 0.0004f ||
                    Mathf.Abs(s_gain.r - 1f) > 0.0004f ||
                    Mathf.Abs(s_gain.g - 1f) > 0.0004f ||
                    Mathf.Abs(s_gain.b - 1f) > 0.0004f)
                {
                    s_scale = BaselineDim;
                    s_gain = Color.white;
                    Apply();
                }
                return;
            }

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
                bool timeDue = !s_queryValid || now >= s_nextQuery;
                bool movedFar = s_queryValid && (cameraWorldPos - s_queryPos).sqrMagnitude > OcclusionMoveSqr;
                if (timeDue || (movedFar && now >= s_lastOcclusionQuery + OcclusionMinInterval))
                {
                    s_nextQuery = now + OcclusionInterval;
                    s_lastOcclusionQuery = now;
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
            float smooth = Mathf.Clamp01(1f - Mathf.Exp(-Mathf.Max(0f, dt) / ShadowSmoothSeconds));
            s_shadow = Mathf.Lerp(s_shadow, s_shadowTarget, smooth);

            // Night street lamps: sample nearby road lamps only once the game's street
            // lighting curve has switched over, then blend their proximity into a small
            // lift and colour tint on the lit panels.
            bool streetLampLighting = cfg == null || cfg.CockpitStreetLampLighting;
            float nightFactor = streetLampLighting ? GetNightFactor(sunDir) : 0f;
            float lampBrightness = LampBrightnessDefault * 0.01f;
            if (cfg != null)
            {
                float b = cfg.CockpitStreetLampBrightness;
                if (!float.IsNaN(b) && !float.IsInfinity(b))
                    lampBrightness = Mathf.Clamp(b, 0f, LampBrightnessMax) * 0.01f;
            }
            float lampTarget = 0f;
            Color lampTintTarget = Color.white;
            if (nightFactor > 0.005f && lampBrightness > 0.001f)
            {
                float lampWeight;
                Color lampColor;
                StreetLampSampler.Sample(cameraWorldPos, out lampWeight, out lampColor);
                lampTarget = lampWeight * nightFactor * LampMaxBoost * lampBrightness;
                if (lampWeight > 0.0001f) lampTintTarget = lampColor;
            }
            float lampSmooth = Mathf.Clamp01(1f - Mathf.Exp(-Mathf.Max(0f, dt) / LampSmoothSeconds));
            s_lamp = Mathf.Lerp(s_lamp, lampTarget, lampSmooth);
            s_lampTint = Color.Lerp(s_lampTint, lampTintTarget, lampSmooth);

            float scale = BaselineDim * exposureScale * s_shadow;
            float gainR = 1f + s_lamp * s_lampTint.r;
            float gainG = 1f + s_lamp * s_lampTint.g;
            float gainB = 1f + s_lamp * s_lampTint.b;
            if (CockpitBuilder.LightingRevision != s_appliedCockpitRev ||
                RiderCockpitBuilder.LightingRevision != s_appliedRiderRev ||
                Mathf.Abs(scale - s_scale) > 0.0004f ||
                Mathf.Abs(gainR - s_gain.r) > 0.0004f ||
                Mathf.Abs(gainG - s_gain.g) > 0.0004f ||
                Mathf.Abs(gainB - s_gain.b) > 0.0004f)
            {
                s_scale = scale;
                s_gain = new Color(gainR, gainG, gainB, 1f);
                Apply();
            }
        }

        private static float GetNightFactor(Vector3 sunDir)
        {
            try
            {
                RenderManager rm = RenderManager.instance;
                if (rm != null && rm.lightSystem != null)
                {
                    float dayIntensity = rm.lightSystem.DayLightIntensity;
                    return 1f - Smooth01(Mathf.InverseLerp(LampNightFadeStart, LampNightFadeEnd, dayIntensity));
                }
            }
            catch { }
            // Fallback if the render manager is not available yet.
            return 1f - Smooth01(Mathf.InverseLerp(-0.02f, 0.10f, sunDir.y));
        }

        private static float Smooth01(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private static void Apply()
        {
            s_appliedCockpitRev = CockpitBuilder.LightingRevision;
            s_appliedRiderRev = RiderCockpitBuilder.LightingRevision;
            CockpitBuilder.ApplyCockpitLighting(s_scale, s_gain);
            RiderCockpitBuilder.ApplyCockpitLighting(s_scale, s_gain);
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