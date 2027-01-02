using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;
using UnityEngine;

namespace CityHorizon
{
    [Serializable]
    public class ModSettings
    {
        // XmlSerializer construction walks metadata and is surprisingly costly; reuse one instance
        // for every save (settings sliders and every exit from driving used to allocate a new one).
        private static XmlSerializer s_saveSerializer;
        private const string SaveTempSuffix = ".tmp";
        private const string SaveBackupSuffix = ".bak";
        // ---- General / collision ----
        public bool CollisionEnabled = true;      // master switch (X in game)
        public bool CollideBuildings = true;      // default ON
        public bool CollideVehicles = false;      // default OFF
        public bool CollidePedestrians = false;   // default OFF
        // Bumped when the collision sub-switch defaults change so old XML configs migrate once.
        public int CollisionDefaultsVersion = 0;

        // ---- Driving / input ----
        public float SteeringSensitivity = 1.0f;
        public float SteeringMaxAngle = 35f;
        public float SteeringSpeedFactor = 1.0f;
        public float KeyboardSteerTime = 0.14f;
        public float KeyboardReturnTime = 0.16f;
        public float GamepadDeadzone = 0.12f;
        public float GamepadCurve = 1.6f;
        public float ThrottleResponse = 0.06f;
        public float BrakeResponse = 0.06f;
        public float AccelerationScale = 1.0f;
        public float SpeedScale = 1.0f;
        // Match vanilla AI traffic speed scale: City Horizon's dashboard and internal driving physics
        // stay in real km/h, but the world displacement of the driven vehicle is multiplied by 2.16
        // (108 km/h actual per 50 km/h displayed; vanilla road = 8 * speedLimit * 3.75 * 3.6, and rail
        // uses the same 3.75 Hz / 13.5 km/h-per-unit scale). On by default.
        public bool MatchVanillaTrafficSpeed = true;
        public const float VanillaTrafficSpeedScale = 108f / 50f;
        // Bumped when driving defaults change so old XML configs migrate once.
        public int DrivingDefaultsVersion = 0;
        // Brake lamps follow the driver's service brake pedal only by default; this optional
        // switch also lights them while the handbrake / panel auto-hold is applied. Off by default.
        public bool HandbrakeBrakeLight = false;
        // While driving with the map / garage / settings panel open: whether your own vehicle
        // freezes in place, whether the city simulation also pauses, and (when the vehicle is
        // not frozen) whether the panel hold brakes automatically / also pulls the handbrake.
        public bool MenuPauseVehicle = true;
        public bool MenuPauseSimulation = false;
        public bool MenuAutoBrake = true;
        public bool MenuBrakeHandbrake = false;
        // Freeze only your own vehicle while the game window is unfocused; the city keeps running.
        // On by default.
        public bool PauseVehicleOnFocusLoss = true;
        // Master switch for the stock vehicle light channels. Off keeps the stock paint
        // material/shader and only zeroes _LightState / emergency blink so every lamp is off.
        public bool VehicleStockLights = true;
        // Master switch for cockpit lighting: exposure follow, sun-shadow dimming and the
        // night street-lamp lift. Off keeps the lit panels at their fixed calibration
        // brightness; self-lit displays/gauges are unaffected either way. On by default.
        public bool CockpitAdaptiveLighting = true;
        // At night, let nearby road street lamps add a subtle lift and colour cast to the
        // lit cockpit panels (self-lit displays/gauges stay untouched). On by default.
        public bool CockpitStreetLampLighting = true;
        // Street-lamp brightness as a percentage of the original lamp lift (100% = old look).
        // Default 150% makes the lift slightly clearer; 0 turns it off without disabling the
        // street-lamp sampling toggle checks.
        public float CockpitStreetLampBrightness = 150f;
        // Keep turn signals and emergency/warning flashes running on real time while the city
        // simulation is paused. On by default; off restores vanilla's frozen-in-pause lamps.
        public bool PauseLightsActive = true;
        // Rebindable keyboard keys, indexed by (int)GameAction (see GameKeys.cs).
        public int[] Keys = GameKeys.Defaults();

        // ---- Physics ----
        // Master switch for everything water-related: surface sampling, slow-sink physics,
        // underwater visuals and water-aware manual reset. Off restores the old behaviour
        // (driving freely underwater) and skips all water work entirely. On by default.
        public bool WaterPhysicsEnabled = true;
        public float Grip = 1.0f;
        public float SuspensionStiffness = 1.0f;
        public float SuspensionDamping = 1.0f;
        public float Downforce = 0.35f;
        public float AbsStrength = 0.9f;
        public float TcStrength = 0.6f;
        public float EscStrength = 0.35f;

        // ---- Per-vehicle tuning (defaults match the shipped 0.12.2-0.12.9 tuning) ----
        // Heavy trucks, buses and tall high-CG vans: percent of stock CG height,
        // percent of static rollover threshold used as the cornering lateral-accel cap,
        // anti-roll bar stiffness as a multiple of springK, and roll angular damping.
        public float HeavyCgHeightPercent = 100f;     // 80 .. 120
        public float HeavyLateralCapPercent = 80f;    // 50 .. 90 (trucks / tall vans)
        public float BusLateralCapPercent = 85f;      // 50 .. 90 (buses: slightly less intervention)
        public float HeavyAntiRollStiffness = 0.75f;  // 0.45 .. 1.20
        public float HeavyRollDamping = 2.10f;        // 1.35 .. 3.50
        // Bumped when a heavy-vehicle stock default changes so an untouched old default migrates once.
        public int HeavyTuningDefaultsVersion = 0;
        // Relative to the stock class power factors (Truck 2.40x, Bus 1.85x).
        public float TruckPowerPercent = 100f;        // 60 .. 160
        public float BusPowerPercent = 100f;          // 70 .. 150
        // Rail stock top-speed multiplier and emergency (Space) brake strength vs service brake.
        public float RailSpeedPercent = 100f;         // 50 .. 150
        public float RailEmergencyBrake = 2.0f;       // 1.20 .. 3.00
        // Emergency vehicle top speeds in km/h.
        public float FireTruckTopSpeedKmh = 110f;     // 85 .. 140
        public float AmbulanceTopSpeedKmh = 145f;     // 125 .. 180
        public float PoliceCarTopSpeedKmh = 200f;     // 160 .. 240

        // ---- Camera ----
        public int DefaultView = 0; // 0 cockpit, 1 hood, 2 bumper, 3 chase, 4 roof, 5 close chase, 6 drone, 7 side, 8 wheel, 9 orbit
        public float CockpitFov = 62f;
        public float ExternalFov = 62f;   // base vertical FOV for exterior views
        public float ChaseDistance = 1f;  // chase-family distance multiplier
        public float ChaseHeight = 1f;    // chase-family height multiplier
        public bool LookIntoTurn = true;  // chase camera leans toward the corner
        public float SpeedFov = 15f;
        // Speed-gated driving motion blur (high speed only; default on, default strength 100%).
        public bool MotionBlurEnabled = true;
        public float MotionBlurStrength = 100f;
        public float MouseSensitivity = 2.0f;
        public float GamepadLookSensitivity = 150f;
        public float ArrowLookSensitivity = 120f;
        // Rescaled so the old 0.5 feel is now 1.0 (new value = old value * 2, internal amplitude halved).
        public float CameraShake = 1.0f;
        // Standalone switch for the camera / cabin micro-vibration; keeps existing shake feel when on.
        public bool CameraShakeEnabled = true;
        // Keep camera / cabin shake running while the vehicle is fully airborne (all wheels off the ground).
        // On by default (matches the existing behaviour); off keeps the view steady in mid-air.
        public bool CameraShakeInAir = true;
        // Bumped when camera defaults change so old XML configs migrate once.
        public int CameraDefaultsVersion = 0;
        public float CameraPitchEffect = 1.0f;
        public float CameraRollEffect = 1.0f;
        public float LookRecenterTime = 0.35f;
        public float LookRecenterDelay = 1f;
        public float SeatOffsetX = 0f;
        public float SeatOffsetY = 0f;
        public float SeatOffsetZ = 0f;
        public float CockpitScale = 1.0f;
        // Centre screen + digital cluster clock source: false = local PC time, true = city game time.
        public bool ScreenClockGameTime = false;
        public bool HideHud = false;
        // Bottom full-width key-hint strip shown while driving. On by default.
        public bool ShowShortcutHints = true;
        // Driving HUD enters/exits by sliding in from the screen edges (otherwise fades). On by default.
        public bool HudFlyInAnim = true;
        public bool SpeedNumberAnim = true;
        public bool GearNumberAnim = true;
        // Smooth transition animations for the mod UI (buttons, checkboxes, panels, tabs, toasts, turn card).
        public bool UiAnimations = true;
        // ---- Tire effects (skid marks + light tire smoke) ----
        public bool SkidMarksEnabled = true;
        public float SkidMarkStrength = 70f;   // 20 .. 100 (%)
        public bool TireSmokeEnabled = true;
        // What the map camera does when leaving the vehicle:
        // 0 = restore the pre-drive map position (original behaviour)
        // 1 = stay at the car's end position, keeping the pre-drive map angle/zoom (default)
        // 2 = stay at the car's end position, matching the last driving frame's heading/pitch as closely as the map camera allows
        public int ExitViewMode = 1;

        // ---- Navigation & map ----
        public bool MinimapEnabled = true;
        public bool MinimapHeadingUp = true;   // default: car-up rotating minimap
        public bool MinimapAutoZoom = true;    // pull the minimap out at speed
        public bool MapShowBuildings = true;   // vector building footprints on the full map (fade out when zoomed far)
        public bool MapColorBuildings = true;  // colour footprints by building type (off = neutral slate)
        public bool MapBuildingTrail = false;  // legacy effect: stretch old cache edges + crossfade during pan rebuilds
        public float MinimapScale = 1.0f;      // 0.8 .. 1.4

        // ---- 3D route guide ----
        public bool GuidelineEnabled = true;    // master switch for the in-world guide ribbon
        public bool GuidelineChevrons = true;   // flowing direction markers on the ribbon
        public bool GuidelineComets = true;     // true = flowing light shuttles, false = classic chevrons
        public bool GuidelineDestHalo = true;   // pulsing halo at the destination
        public float GuidelineRange = 80f;      // visible guide length ahead, metres (45 .. 120)
        public float GuidelineBrightness = 85f; // opacity percent (35 .. 100)

        // ---- Misc ----
        public int Language = 0; // 0 auto, 1 中文, 2 English
        public int LastVehicle = -1;
        // Garage paint selections: prefab name -> original colour channel (1..3; missing = factory 0).
        public List<VehiclePaintChoice> VehiclePaints = new List<VehiclePaintChoice>();
        // Standalone launcher button position (negative = default: Esc column on the right).
        public float LauncherX = -1f;
        public float LauncherY = -1f;
        // Fold the launcher button into the Unified UI panel when UnifiedUILib is present.
        // Off by default: use the native right-hand Esc-column button like FPSCamera / IOperateIt.
        public bool LauncherFoldUui = false;

        [XmlIgnore]
        public bool Dirty;

        /// <summary>Read-only snapshot of the field defaults, shared by the UI reset buttons and the global reset.</summary>
        internal static readonly ModSettings Default = new ModSettings();

        private static ModSettings s_current;
        private static readonly object s_lock = new object();

        public static ModSettings Current
        {
            get
            {
                if (s_current == null)
                {
                    lock (s_lock)
                    {
                        if (s_current == null)
                            s_current = LoadOrDefault();
                    }
                }
                return s_current;
            }
        }

        public static string SettingsPath
        {
            get
            {
                string baseDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Colossal Order");
                string dir = Path.Combine(baseDir, "Cities_Skylines");
                return Path.Combine(dir, "CityHorizon.xml");
            }
        }

        private static ModSettings TryLoadFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (FileStream fs = File.OpenRead(path))
                {
                    XmlSerializer ser = new XmlSerializer(typeof(ModSettings));
                    return (ModSettings)ser.Deserialize(fs);
                }
            }
            catch (Exception e)
            {
                CHLog.Warn("Could not load settings from " + path + ": " + e.Message);
                return null;
            }
        }

        private static ModSettings LoadOrDefault()
        {
            string path = SettingsPath;
            ModSettings s = TryLoadFile(path);
            bool loaded = s != null;
            bool recovered = false;
            if (!loaded)
            {
                // Fall back to the copy kept by the atomic save when the main file is missing
                // (an interrupted swap) or unreadable (corruption / external edit).
                s = TryLoadFile(path + SaveBackupSuffix);
                if (s != null) { loaded = true; recovered = true; }
                else CHLog.Warn("Could not load settings, using defaults.");
            }

            if (s == null)
                s = new ModSettings();

            if (loaded)
            {
                bool migrated = false;
                if (s.CollisionDefaultsVersion < 2)
                {
                    // One-time migration to the split collision switches: buildings ON, vehicles OFF, pedestrians OFF.
                    s.CollisionDefaultsVersion = 2;
                    s.CollideBuildings = true;
                    s.CollideVehicles = false;
                    s.CollidePedestrians = false;
                    migrated = true;
                    CHLog.Info("Migrated collision switches to split defaults (buildings ON, vehicles OFF, pedestrians OFF).");
                }
                if (s.CameraDefaultsVersion < 2)
                {
                    // Camera shake scale was rebased: old 0.5 feel is now 1.0 (new = old * 2).
                    // Old untouched default 1.0 lands on the new default 1.0 instead of 2.0;
                    // custom values are doubled to keep their original feel.
                    float v = s.CameraShake;
                    if (!float.IsNaN(v) && !float.IsInfinity(v))
                    {
                        if (Math.Abs(v - 1.0f) < 0.0001f)
                            s.CameraShake = 1.0f;
                        else
                            s.CameraShake = Mathf.Clamp(v * 2f, 0f, 4f);
                    }
                    s.CameraDefaultsVersion = 2;
                    migrated = true;
                    CHLog.Info("Migrated camera shake to the rebased scale (old 0.5 = new 1.0, max 4).");
                }
                if (s.CameraDefaultsVersion < 3)
                {
                    // Speed FOV boost stock default raised from 10 to 15 degrees (max 40).
                    // Migrate untouched old stock value only; custom values stay intact.
                    float v = s.SpeedFov;
                    if (!float.IsNaN(v) && !float.IsInfinity(v) && Math.Abs(v - 10f) < 0.01f)
                        s.SpeedFov = 15f;
                    s.CameraDefaultsVersion = 3;
                    migrated = true;
                    CHLog.Info("Migrated speed FOV boost stock value (10 -> 15 degrees).");
                }
                if (s.CameraDefaultsVersion < 4)
                {
                    // Motion blur stock default raised from 50% to 100% and the slider cap from
                    // 100% to 200%. Migrate only the untouched old stock value; custom stays intact.
                    float mb = s.MotionBlurStrength;
                    if (!float.IsNaN(mb) && !float.IsInfinity(mb) && Math.Abs(mb - 50f) < 0.01f)
                        s.MotionBlurStrength = 100f;
                    s.CameraDefaultsVersion = 4;
                    migrated = true;
                    CHLog.Info("Migrated motion blur strength stock value (50% -> 100%, cap 200%).");
                }
                if (s.CameraDefaultsVersion < 5)
                {
                    // Exit camera stock default switched from "Restore original" (0) to
                    // "Stay · Map camera" (1). A saved 0 is indistinguishable from an untouched
                    // stock value, so players who deliberately picked "Restore original" before
                    // 0.17.11 are moved to 1 once as well (called out in the release notes).
                    if (s.ExitViewMode == 0) s.ExitViewMode = 1;
                    s.CameraDefaultsVersion = 5;
                    migrated = true;
                    CHLog.Info("Migrated exit camera stock default (Restore original -> Stay · Map camera).");
                }
                if (s.HeavyTuningDefaultsVersion < 1)
                {
                    // Heavy-vehicle lateral cap stock moved from 75% to 80% of the static
                    // rollover threshold (slightly less intrusive, more natural cornering).
                    // Migrate untouched old stock values only; custom values stay intact.
                    float v = s.HeavyLateralCapPercent;
                    if (!float.IsNaN(v) && !float.IsInfinity(v) && Math.Abs(v - 75f) < 0.01f)
                        s.HeavyLateralCapPercent = 80f;
                    s.HeavyTuningDefaultsVersion = 1;
                    migrated = true;
                    CHLog.Info("Migrated heavy-vehicle lateral stability cap stock value (75% -> 80%).");
                }
                if (s.DrivingDefaultsVersion < 1)
                {
                    // Vanilla traffic speed matching stock default switched from off to on
                    // (world motion ×2.16). A saved false is indistinguishable from an
                    // untouched stock value, so old configs are migrated once; the switch can
                    // still be turned off again in settings afterwards.
                    s.MatchVanillaTrafficSpeed = true;
                    s.DrivingDefaultsVersion = 1;
                    migrated = true;
                    CHLog.Info("Migrated match vanilla traffic speed stock default (off -> on, world motion x2.16).");
                }
                // A settings file recovered from the backup copy is written back to the main
                // path on the next save opportunity.
                if (migrated || recovered) s.Dirty = true;
            }
            s.Sanitize();
            if (!loaded)
            {
                s.CollisionDefaultsVersion = 2;
                s.CameraDefaultsVersion = 5;
                s.HeavyTuningDefaultsVersion = 1;
                s.DrivingDefaultsVersion = 1;
            }
            return s;
        }

        public void Sanitize()
        {
            SteeringSensitivity = Clamp(SteeringSensitivity, 0.3f, 2.5f, 1.0f);
            SteeringMaxAngle = Clamp(SteeringMaxAngle, 20f, 50f, 35f);
            SteeringSpeedFactor = Clamp(SteeringSpeedFactor, 0f, 2.5f, 1.0f);
            KeyboardSteerTime = Clamp(KeyboardSteerTime, 0.03f, 0.6f, 0.14f);
            KeyboardReturnTime = Clamp(KeyboardReturnTime, 0.03f, 0.8f, 0.16f);
            GamepadDeadzone = Clamp(GamepadDeadzone, 0f, 0.4f, 0.12f);
            GamepadCurve = Clamp(GamepadCurve, 1f, 3f, 1.6f);
            ThrottleResponse = Clamp(ThrottleResponse, 0f, 0.4f, 0.06f);
            BrakeResponse = Clamp(BrakeResponse, 0f, 0.4f, 0.06f);
            AccelerationScale = Clamp(AccelerationScale, 0.3f, 3f, 1.0f);
            SpeedScale = Clamp(SpeedScale, 0.4f, 4f, 1.0f);
            Keys = GameKeys.Sanitized(Keys);
            GameKeys.MigrateLegacyDefaults(Keys);

            Grip = Clamp(Grip, 0.4f, 2.5f, 1.0f);
            SuspensionStiffness = Clamp(SuspensionStiffness, 0.4f, 2.5f, 1.0f);
            SuspensionDamping = Clamp(SuspensionDamping, 0.4f, 2.5f, 1.0f);
            Downforce = Clamp(Downforce, 0f, 2.5f, 0.35f);
            AbsStrength = Clamp(AbsStrength, 0f, 1f, 0.9f);
            TcStrength = Clamp(TcStrength, 0f, 1f, 0.6f);
            EscStrength = Clamp(EscStrength, 0f, 1f, 0.35f);

            HeavyCgHeightPercent = Clamp(HeavyCgHeightPercent, 80f, 120f, 100f);
            HeavyLateralCapPercent = Clamp(HeavyLateralCapPercent, 50f, 90f, 80f);
            BusLateralCapPercent = Clamp(BusLateralCapPercent, 50f, 90f, 85f);
            HeavyAntiRollStiffness = Clamp(HeavyAntiRollStiffness, 0.45f, 1.20f, 0.75f);
            HeavyRollDamping = Clamp(HeavyRollDamping, 1.35f, 3.50f, 2.10f);
            TruckPowerPercent = Clamp(TruckPowerPercent, 60f, 160f, 100f);
            BusPowerPercent = Clamp(BusPowerPercent, 70f, 150f, 100f);
            RailSpeedPercent = Clamp(RailSpeedPercent, 50f, 150f, 100f);
            RailEmergencyBrake = Clamp(RailEmergencyBrake, 1.20f, 3.00f, 2.0f);
            FireTruckTopSpeedKmh = Clamp(FireTruckTopSpeedKmh, 85f, 140f, 110f);
            AmbulanceTopSpeedKmh = Clamp(AmbulanceTopSpeedKmh, 125f, 180f, 145f);
            PoliceCarTopSpeedKmh = Clamp(PoliceCarTopSpeedKmh, 160f, 240f, 200f);

            if (DefaultView < 0 || DefaultView >= DriveCamera.ViewCount) DefaultView = 0;
            CockpitFov = Clamp(CockpitFov, 45f, 105f, 62f);
            ExternalFov = Clamp(ExternalFov, 45f, 100f, 62f);
            ChaseDistance = Clamp(ChaseDistance, 0.7f, 1.5f, 1f);
            ChaseHeight = Clamp(ChaseHeight, 0.7f, 1.5f, 1f);
            SpeedFov = Clamp(SpeedFov, 0f, 40f, 15f);
            MotionBlurStrength = Clamp(MotionBlurStrength, 0f, 200f, 100f);
            MouseSensitivity = Clamp(MouseSensitivity, 0.2f, 8f, 2.0f);
            GamepadLookSensitivity = Clamp(GamepadLookSensitivity, 30f, 360f, 150f);
            ArrowLookSensitivity = Clamp(ArrowLookSensitivity, 30f, 360f, 120f);
            CameraShake = Clamp(CameraShake, 0f, 4f, 1.0f);
            CameraPitchEffect = Clamp(CameraPitchEffect, 0f, 2.5f, 1.0f);
            CameraRollEffect = Clamp(CameraRollEffect, 0f, 2.5f, 1.0f);
            LookRecenterTime = Clamp(LookRecenterTime, 0.05f, 2.0f, 0.35f);
            LookRecenterDelay = Clamp(LookRecenterDelay, 0f, 5.0f, 1f);
            SeatOffsetX = Clamp(SeatOffsetX, -0.5f, 0.5f, 0f);
            SeatOffsetY = Clamp(SeatOffsetY, -0.35f, 0.35f, 0f);
            SeatOffsetZ = Clamp(SeatOffsetZ, -0.6f, 0.6f, 0f);
            CockpitScale = Clamp(CockpitScale, CockpitVisual.MinCockpitScale, 1.4f, 1.0f);
            SkidMarkStrength = Clamp(SkidMarkStrength, 20f, 100f, 70f);
            if (ExitViewMode < 0 || ExitViewMode > 2) ExitViewMode = 1;
            CockpitStreetLampBrightness = Clamp(CockpitStreetLampBrightness, 0f, 300f, 150f);
            MinimapScale = Clamp(MinimapScale, 0.8f, 1.4f, 1.0f);
            GuidelineRange = Clamp(GuidelineRange, 45f, 120f, 80f);
            GuidelineBrightness = Clamp(GuidelineBrightness, 35f, 100f, 85f);
            if (Language < 0 || Language > 2) Language = 0;
            if (VehiclePaints == null)
            {
                VehiclePaints = new List<VehiclePaintChoice>();
            }
            else
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < VehiclePaints.Count;)
                {
                    VehiclePaintChoice pc = VehiclePaints[i];
                    if (pc == null || string.IsNullOrEmpty(pc.Prefab) || pc.Channel <= 0 || pc.Channel > 3
                        || !seen.Add(pc.Prefab))
                    {
                        VehiclePaints.RemoveAt(i);
                        continue;
                    }
                    i++;
                }
            }
            if (float.IsNaN(LauncherX) || float.IsInfinity(LauncherX) || LauncherX < 0f) LauncherX = -1f;
            if (float.IsNaN(LauncherY) || float.IsInfinity(LauncherY) || LauncherY < 0f) LauncherY = -1f;
        }

        private static float Clamp(float v, float min, float max, float fallback)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) v = fallback;
            if (v < min) v = min;
            else if (v > max) v = max;
            // Sliders expose 0.01 precision; keep stored values equal to what the UI shows.
            return (float)(Math.Round((double)v * 100.0, MidpointRounding.AwayFromZero) / 100.0);
        }

        public int GetPaintChannel(string prefab)
        {
            if (string.IsNullOrEmpty(prefab) || VehiclePaints == null) return 0;
            for (int i = 0; i < VehiclePaints.Count; i++)
            {
                VehiclePaintChoice pc = VehiclePaints[i];
                if (pc != null && string.Equals(pc.Prefab, prefab, StringComparison.Ordinal))
                    return (pc.Channel >= 0 && pc.Channel <= 3) ? pc.Channel : 0;
            }
            return 0;
        }

        /// <summary>Stores a garage paint choice; channel 0 is the factory default and removes the entry.</summary>
        public void SetPaintChannel(string prefab, int channel)
        {
            if (string.IsNullOrEmpty(prefab)) return;
            if (channel < 0 || channel > 3) channel = 0;
            if (VehiclePaints == null) VehiclePaints = new List<VehiclePaintChoice>();
            for (int i = 0; i < VehiclePaints.Count; i++)
            {
                VehiclePaintChoice pc = VehiclePaints[i];
                if (pc == null) continue;
                if (!string.Equals(pc.Prefab, prefab, StringComparison.Ordinal)) continue;
                if (channel == 0)
                {
                    VehiclePaints.RemoveAt(i);
                    Dirty = true;
                }
                else if (pc.Channel != channel)
                {
                    pc.Channel = channel;
                    Dirty = true;
                }
                return;
            }
            if (channel != 0)
            {
                VehiclePaintChoice pc = new VehiclePaintChoice();
                pc.Prefab = prefab;
                pc.Channel = channel;
                VehiclePaints.Add(pc);
                Dirty = true;
            }
        }

        public void Save()
        {
            string path = SettingsPath;
            string tmp = path + SaveTempSuffix;
            string bak = path + SaveBackupSuffix;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                if (s_saveSerializer == null)
                    s_saveSerializer = new XmlSerializer(typeof(ModSettings));

                // Write the complete file to a sibling temp file first, then swap it into place,
                // so a crash or forced exit mid-write can never leave a truncated settings file.
                using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    s_saveSerializer.Serialize(fs, this);
                }

                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(tmp, path, bak);
                    }
                    catch (Exception)
                    {
                        // No atomic replace on this volume: keep the old file as .bak while the
                        // new one takes its place (LoadOrDefault falls back to .bak if interrupted).
                        if (File.Exists(bak)) File.Delete(bak);
                        File.Move(path, bak);
                        File.Move(tmp, path);
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
                Dirty = false;
            }
            catch (Exception e)
            {
                try
                {
                    // Never delete the new copy if the old one already moved out of the way.
                    if (!File.Exists(path) && File.Exists(tmp)) File.Move(tmp, path);
                    else if (File.Exists(tmp)) File.Delete(tmp);
                }
                catch { }
                CHLog.Warn("Could not save settings: " + e.Message);
            }
        }

        public void ResetToDefaults()
        {
            ModSettings d = Default;
            CollisionEnabled = d.CollisionEnabled;
            CollideBuildings = d.CollideBuildings;
            CollideVehicles = d.CollideVehicles;
            CollidePedestrians = d.CollidePedestrians;
            CollisionDefaultsVersion = 2;
            CameraDefaultsVersion = 5;
            SteeringSensitivity = d.SteeringSensitivity;
            SteeringMaxAngle = d.SteeringMaxAngle;
            SteeringSpeedFactor = d.SteeringSpeedFactor;
            KeyboardSteerTime = d.KeyboardSteerTime;
            KeyboardReturnTime = d.KeyboardReturnTime;
            GamepadDeadzone = d.GamepadDeadzone;
            GamepadCurve = d.GamepadCurve;
            ThrottleResponse = d.ThrottleResponse;
            BrakeResponse = d.BrakeResponse;
            AccelerationScale = d.AccelerationScale;
            SpeedScale = d.SpeedScale;
            MatchVanillaTrafficSpeed = d.MatchVanillaTrafficSpeed;
            DrivingDefaultsVersion = 1;
            HandbrakeBrakeLight = d.HandbrakeBrakeLight;
            MenuPauseVehicle = d.MenuPauseVehicle;
            MenuPauseSimulation = d.MenuPauseSimulation;
            MenuAutoBrake = d.MenuAutoBrake;
            MenuBrakeHandbrake = d.MenuBrakeHandbrake;
            PauseVehicleOnFocusLoss = d.PauseVehicleOnFocusLoss;
            VehicleStockLights = d.VehicleStockLights;
            CockpitAdaptiveLighting = d.CockpitAdaptiveLighting;
            CockpitStreetLampLighting = d.CockpitStreetLampLighting;
            CockpitStreetLampBrightness = d.CockpitStreetLampBrightness;
            PauseLightsActive = d.PauseLightsActive;
            Keys = GameKeys.Defaults();
            WaterPhysicsEnabled = d.WaterPhysicsEnabled;
            Grip = d.Grip;
            SuspensionStiffness = d.SuspensionStiffness;
            SuspensionDamping = d.SuspensionDamping;
            Downforce = d.Downforce;
            AbsStrength = d.AbsStrength;
            TcStrength = d.TcStrength;
            EscStrength = d.EscStrength;
            HeavyCgHeightPercent = d.HeavyCgHeightPercent;
            HeavyLateralCapPercent = d.HeavyLateralCapPercent;
            BusLateralCapPercent = d.BusLateralCapPercent;
            HeavyAntiRollStiffness = d.HeavyAntiRollStiffness;
            HeavyRollDamping = d.HeavyRollDamping;
            HeavyTuningDefaultsVersion = 1;
            TruckPowerPercent = d.TruckPowerPercent;
            BusPowerPercent = d.BusPowerPercent;
            RailSpeedPercent = d.RailSpeedPercent;
            RailEmergencyBrake = d.RailEmergencyBrake;
            FireTruckTopSpeedKmh = d.FireTruckTopSpeedKmh;
            AmbulanceTopSpeedKmh = d.AmbulanceTopSpeedKmh;
            PoliceCarTopSpeedKmh = d.PoliceCarTopSpeedKmh;
            DefaultView = d.DefaultView;
            CockpitFov = d.CockpitFov;
            ExternalFov = d.ExternalFov;
            ChaseDistance = d.ChaseDistance;
            ChaseHeight = d.ChaseHeight;
            LookIntoTurn = d.LookIntoTurn;
            SpeedFov = d.SpeedFov;
            MotionBlurEnabled = d.MotionBlurEnabled;
            MotionBlurStrength = d.MotionBlurStrength;
            MouseSensitivity = d.MouseSensitivity;
            GamepadLookSensitivity = d.GamepadLookSensitivity;
            ArrowLookSensitivity = d.ArrowLookSensitivity;
            CameraShake = d.CameraShake;
            CameraShakeEnabled = d.CameraShakeEnabled;
            CameraShakeInAir = d.CameraShakeInAir;
            CameraPitchEffect = d.CameraPitchEffect;
            CameraRollEffect = d.CameraRollEffect;
            LookRecenterTime = d.LookRecenterTime;
            LookRecenterDelay = d.LookRecenterDelay;
            SeatOffsetX = d.SeatOffsetX;
            SeatOffsetY = d.SeatOffsetY;
            SeatOffsetZ = d.SeatOffsetZ;
            CockpitScale = d.CockpitScale;
            ScreenClockGameTime = d.ScreenClockGameTime;
            HideHud = d.HideHud;
            ShowShortcutHints = d.ShowShortcutHints;
            HudFlyInAnim = d.HudFlyInAnim;
            SpeedNumberAnim = d.SpeedNumberAnim;
            GearNumberAnim = d.GearNumberAnim;
            UiAnimations = d.UiAnimations;
            SkidMarksEnabled = d.SkidMarksEnabled;
            SkidMarkStrength = d.SkidMarkStrength;
            TireSmokeEnabled = d.TireSmokeEnabled;
            ExitViewMode = d.ExitViewMode;
            MinimapEnabled = d.MinimapEnabled;
            MinimapHeadingUp = d.MinimapHeadingUp;
            MinimapAutoZoom = d.MinimapAutoZoom;
            MapShowBuildings = d.MapShowBuildings;
            MapColorBuildings = d.MapColorBuildings;
            MapBuildingTrail = d.MapBuildingTrail;
            MinimapScale = d.MinimapScale;
            GuidelineEnabled = d.GuidelineEnabled;
            GuidelineChevrons = d.GuidelineChevrons;
            GuidelineComets = d.GuidelineComets;
            GuidelineDestHalo = d.GuidelineDestHalo;
            GuidelineRange = d.GuidelineRange;
            GuidelineBrightness = d.GuidelineBrightness;
            Language = d.Language;
            VehiclePaints = new List<VehiclePaintChoice>();
            LauncherX = d.LauncherX;
            LauncherY = d.LauncherY;
            LauncherFoldUui = d.LauncherFoldUui;
            Dirty = true;
        }
    }
}