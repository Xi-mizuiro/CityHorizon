using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityHorizon
{
    /// <summary>
    /// First-person handlebar cockpit for two- and three-wheeled vehicles.
    ///
    /// The stock car cabin cannot be reused for a bicycle, scooter or auto-rickshaw, and the
    /// ordinary vehicle mesh is hidden in first-person view, so this builder provides a small,
    /// self-lit rider overlay: handlebar, grips, brake levers, mirrors and an instrument pod.
    /// It lives in the same eye-local space as the car cockpit (origin = rider eye, +Z forward,
    /// +Y up) and keeps every vertex beyond the 0.5 m driving near plane. Geometry and
    /// materials are cached statically and shared across spawns; only transforms are animated.
    /// </summary>
    internal static partial class RiderCockpitBuilder
    {
        private const int SegmentsPerCorner = 6;

        private static readonly Dictionary<string, Mesh> s_meshes = new Dictionary<string, Mesh>();
        private static Material s_rubber, s_rubberRib, s_satinBlack, s_charcoal, s_alu;
        private static Material s_mirror, s_glass, s_cyan, s_white;
        private static Material s_screen;
        private static ClusterLcdController s_riderLcd;
        private static bool s_materialsTried;
        private static Material s_railAccent, s_railAmber, s_railRed, s_railKey, s_railAlu, s_railAuxL, s_railAuxR;
        private static bool s_railMaterialsTried;

        private struct AlbedoEntry
        {
            public Material Mat;
            public Color Base;
        }

        private static readonly List<AlbedoEntry> s_litAlbedoMaterials = new List<AlbedoEntry>();
        // Bumped when a new lit cab/rider material is registered; see CockpitBuilder.LightingRevision.
        internal static int LightingRevision { get; private set; }

        /// <summary>
        /// Applies the shared cockpit lighting gain (exposure follow + sun-shadow dimming +
        /// baseline calibration + a subtle night street-lamp lift/tint, see CockpitLighting)
        /// to the lit cab/rider albedo only. Emission (button backlights, displays, indicator
        /// colours) is left untouched so those elements keep reading as self-lit at night,
        /// in shadow and beside street lamps.
        /// </summary>
        internal static void ApplyCockpitLighting(float scale, Color tint)
        {
            float s = Mathf.Clamp(scale, 0.05f, 4f);
            for (int i = 0; i < s_litAlbedoMaterials.Count; i++)
            {
                AlbedoEntry entry = s_litAlbedoMaterials[i];
                if (entry.Mat == null) continue;
                try
                {
                    if (entry.Mat.HasProperty("_Color"))
                        entry.Mat.SetColor("_Color", new Color(
                            entry.Base.r * s * tint.r,
                            entry.Base.g * s * tint.g,
                            entry.Base.b * s * tint.b,
                            entry.Base.a));
                }
                catch { }
            }
        }

        // 0 = bicycle, 1 = scooter / e-moped, 2 = auto-rickshaw trike.
        private const int KindBike = 0;
        private const int KindScooter = 1;
        private const int KindTrike = 2;

        public static CockpitVisual Build(Transform vehicleRoot, VehicleSpec spec)
        {
            CockpitVisual vis = new CockpitVisual();
            vis.IsRider = true;
            vis.MaxSpeedKmh = spec.BaseMaxSpeed * 3.6f;
            vis.IdleRpm = spec.IdleRpm;
            vis.RedlineRpm = spec.RedlineRpm;

            int kind = spec.WheelCount >= 3 ? KindTrike : (spec.IsBicycle ? KindBike : KindScooter);
            float barY = kind == KindBike ? -0.265f : (kind == KindScooter ? -0.270f : -0.280f);
            float barZ = kind == KindBike ? 0.600f : (kind == KindScooter ? 0.610f : 0.620f);

            GameObject root = new GameObject("RiderCockpitOverlay");
            root.transform.SetParent(vehicleRoot, false);
            root.transform.localPosition = spec.EyeLocal;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            vis.Root = root;

            EnsureMaterials();

            // Steering assembly (rotates about the handlebar centre with road steering angle).
            GameObject pivot = new GameObject("RiderSteerPivot");
            pivot.transform.SetParent(root.transform, false);
            pivot.transform.localPosition = new Vector3(0f, barY, barZ);
            pivot.transform.localRotation = Quaternion.identity;
            vis.SteerPivot = pivot.transform;
            BuildHandlebar(pivot.transform, kind);
            BuildFrontBody(root.transform, kind, barY, barZ);

            // Handlebar-mounted instruments: the pod, cycle computer and mirrors all turn with the
            // bars as one assembly, so there is no seam or detached gauge when steering at low speed.
            if (kind == KindBike)
                BuildBikeComputer(pivot.transform, vis);
            else
                BuildDashPod(pivot.transform, kind, vis);

            return vis;
        }

        private static void BuildHandlebar(Transform pivot, int kind)
        {
            bool bike = kind == KindBike;
            float halfW = bike ? 0.288f : (kind == KindScooter ? 0.308f : 0.334f);
            float centerHalf = bike ? 0.075f : (kind == KindScooter ? 0.095f : 0.105f);
            float backSweep = bike ? 0.014f : (kind == KindScooter ? 0.016f : 0.016f);
            float gripBack = 0.018f;
            float rise = bike ? 0.010f : 0.012f;
            float tubeR = bike ? 0.0125f : 0.014f;
            float gripLen = bike ? 0.112f : 0.118f;
            float gripR = bike ? 0.017f : 0.020f;
            float gripX0 = halfW - gripLen;

            // Centre bar and swept outer tubes.
            AddCylinder(pivot, "BarCenter", new Vector3(-centerHalf, 0f, 0f), new Vector3(centerHalf, 0f, 0f),
                tubeR, s_satinBlack);
            Vector3 gripStartL = new Vector3(-gripX0, rise, -backSweep);
            Vector3 gripStartR = new Vector3(gripX0, rise, -backSweep);
            AddCylinder(pivot, "BarOuterL", new Vector3(-centerHalf, 0f, 0f), gripStartL, tubeR, s_satinBlack);
            AddCylinder(pivot, "BarOuterR", new Vector3(centerHalf, 0f, 0f), gripStartR, tubeR, s_satinBlack);

            // Grips: rubber sleeve, raised ribs, satin end caps.
            Vector3 gripEndL = new Vector3(-halfW, rise + 0.0015f, -backSweep - gripBack);
            Vector3 gripEndR = new Vector3(halfW, rise + 0.0015f, -backSweep - gripBack);
            AddCylinder(pivot, "GripL", gripStartL, gripEndL, gripR, s_rubber);
            AddCylinder(pivot, "GripR", gripStartR, gripEndR, gripR, s_rubber);
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 a = side < 0 ? gripStartL : gripStartR;
                Vector3 b = side < 0 ? gripEndL : gripEndR;
                Vector3 dir = (b - a).normalized;
                float len = Vector3.Distance(a, b);
                for (int r = 1; r <= 4; r++)
                {
                    float t = len * (0.18f + 0.20f * (r - 1));
                    Vector3 c0 = a + dir * t;
                    Vector3 c1 = a + dir * (t + 0.007f);
                    AddCylinder(pivot, "GripRib", c0, c1, gripR + 0.0016f, s_rubberRib);
                }
                // End cap sits just outside the grip end.
                Vector3 capA = b - dir * 0.002f;
                Vector3 capB = b + dir * 0.008f;
                AddCylinder(pivot, "GripCap", capA, capB, gripR + 0.0012f, s_alu);
                AddSphere(pivot, "GripCapDome", capB + dir * 0.002f, (gripR + 0.0012f) * 1.55f, s_alu, 0.55f);

                // Brake lever: clamp block + slim forged blade + ball tip.
                Vector3 clampPos = side < 0
                    ? new Vector3(-(gripX0 - 0.012f), rise, -backSweep + 0.004f)
                    : new Vector3(gripX0 - 0.012f, rise, -backSweep + 0.004f);
                AddRoundedBox(pivot, "LeverClamp", clampPos, Quaternion.identity,
                    0.032f, 0.030f, 0.036f, 0.010f, 0.005f, s_satinBlack);
                Vector3 leverA = clampPos + new Vector3(side * 0.004f, -0.004f, 0.014f);
                Vector3 leverB = new Vector3(side * (halfW - 0.014f), rise - 0.036f, -backSweep + 0.080f);
                AddCylinder(pivot, "BrakeLever", leverA, leverB, 0.0056f, s_alu);
                AddSphere(pivot, "BrakeLeverTip", leverB, 0.0155f, s_alu, 0.60f);
            }

            // Steering column / stem disappearing below the view.
            float stemR = bike ? 0.017f : (kind == KindScooter ? 0.024f : 0.026f);
            Vector3 stemBottom = new Vector3(0f, -0.310f, -0.072f);
            AddCylinder(pivot, "SteerColumn", new Vector3(0f, -0.010f, -0.008f), stemBottom, stemR, s_satinBlack);
            if (!bike)
            {
                // Lower collar and a clean top cap.
                Vector3 collarA = new Vector3(0f, -0.070f, -0.024f);
                Vector3 collarB = new Vector3(0f, -0.108f, -0.035f);
                AddCylinder(pivot, "SteerCollar", collarA, collarB, stemR + 0.011f, s_charcoal);
                AddCylinder(pivot, "SteerTopCap", new Vector3(0f, 0.006f, 0f), new Vector3(0f, 0.014f, 0f),
                    0.026f, s_alu);
                // Rounded handlebar nacelle wrapping the centre bar.
                float nacW = kind == KindScooter ? 0.246f : 0.300f;
                float nacH = kind == KindScooter ? 0.086f : 0.096f;
                float nacD = kind == KindScooter ? 0.112f : 0.126f;
                AddRoundedBox(pivot, "BarNacelle", new Vector3(0f, 0.003f, -0.006f), Quaternion.identity,
                    nacW, nacH, nacD, 0.034f, 0.013f, s_charcoal);
                // Restrained satin accent strip along the rider-facing side of the nacelle.
                AddRoundedBox(pivot, "NacelleTrim", new Vector3(0f, -0.014f, -nacD * 0.5f - 0.004f),
                    Quaternion.identity, nacW * 0.42f, 0.007f, 0.008f, 0.0035f, 0.002f, s_alu);
                AddRoundedBox(pivot, "NacelleDot", new Vector3(nacW * 0.24f, 0.020f, -nacD * 0.5f - 0.002f),
                    Quaternion.identity, 0.012f, 0.012f, 0.006f, 0.006f, 0.0015f, s_cyan);

                // Mirrors on slim stalks; heads angled a few degrees toward the rider's eyes.
                float stalkX = kind == KindScooter ? 0.155f : 0.180f;
                float mirrorX = kind == KindScooter ? 0.340f : 0.372f;
                float mirrorY = kind == KindScooter ? 0.155f : 0.162f;
                float mirrorZ = 0.024f;
                float headW = kind == KindScooter ? 0.116f : 0.124f;
                float headH = kind == KindScooter ? 0.070f : 0.076f;
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 basePos = new Vector3(side * stalkX, 0.024f, -0.012f);
                    Vector3 topPos = new Vector3(side * (mirrorX - side * 0.010f), mirrorY - headH * 0.34f, mirrorZ);
                    AddCylinder(pivot, "MirrorStalk", basePos, topPos, 0.0062f, s_satinBlack);
                    AddCylinder(pivot, "MirrorBase", basePos - new Vector3(side * 0.008f, 0f, 0f),
                        basePos + new Vector3(side * 0.008f, 0f, 0f), 0.014f, s_charcoal);
                    float yaw = side * 12f;
                    Quaternion headRot = Quaternion.Euler(5f, yaw, 0f);
                    Vector3 headPos = new Vector3(side * mirrorX, mirrorY, mirrorZ);
                    GameObject head = AddRoundedBox(pivot, "MirrorHead", headPos, headRot,
                        headW, headH, 0.030f, 0.024f, 0.009f, s_charcoal);
                    // Mirror glass: slightly inset in a rounded bezel, proud of the housing face by ~1 mm.
                    AddRoundedBox(head.transform, "MirrorGlass", new Vector3(0f, 0f, -0.0155f),
                        Quaternion.identity, headW - 0.018f, headH - 0.018f, 0.003f, 0.018f, 0.001f, s_mirror);
                }
            }
            else
            {
                // Bicycle: low-profile stem top cap and a tiny bell on the left.
                AddCylinder(pivot, "StemCap", new Vector3(0f, 0.007f, 0f), new Vector3(0f, 0.015f, 0f),
                    0.019f, s_alu);
                Vector3 bellPos = new Vector3(-centerHalf - 0.050f, tubeR + 0.008f, 0f);
                AddSphere(pivot, "Bell", bellPos, 0.040f, s_alu, 0.50f);
                AddCylinder(pivot, "BellLever", bellPos + new Vector3(0.012f, 0.006f, 0.010f),
                    bellPos + new Vector3(0.030f, 0.002f, 0.022f), 0.0045f, s_satinBlack);
            }
        }

        private static void BuildBikeComputer(Transform pivot, CockpitVisual vis)
        {
            // Compact cycle computer sitting just above the stem, tilted toward the rider. The
            // positions are pivot-local so the computer turns together with the handlebar.
            Vector3 pos = new Vector3(0f, 0.054f, 0.050f);
            Quaternion rot = Quaternion.Euler(20f, 0f, 0f);
            AddCylinder(pivot, "ComputerMount", new Vector3(0f, 0.014f, 0.004f),
                pos + new Vector3(0f, -0.018f, 0.010f), 0.010f, s_satinBlack);
            GameObject housing = AddRoundedBox(pivot, "CycleComputer", pos, rot,
                0.090f, 0.056f, 0.028f, 0.016f, 0.007f, s_charcoal);
            AddRoundedBox(housing.transform, "CycleGlass", new Vector3(0f, 0f, -0.0142f),
                Quaternion.identity, 0.074f, 0.040f, 0.0022f, 0.010f, 0.0008f, s_glass);
            // Minimal self-lit readout: a speed-proportional bar and three status pips.
            const float trackW = 0.054f;
            AddRoundedBox(housing.transform, "CycleBarTrack", new Vector3(0f, -0.008f, -0.0158f),
                Quaternion.identity, trackW, 0.0055f, 0.0014f, 0.0025f, 0.0003f, s_satinBlack);
            GameObject fill = AddRoundedBox(housing.transform, "CycleBarFill", new Vector3(-0.027f, -0.008f, -0.0164f),
                Quaternion.identity, trackW, 0.0055f, 0.0014f, 0.0025f, 0.0003f, s_cyan);
            vis.SpeedBarFill = fill.transform;
            vis.SpeedBarTrackWidth = trackW;
            for (int i = 0; i < 3; i++)
            {
                AddRoundedBox(housing.transform, "CyclePip", new Vector3(-0.022f + i * 0.012f, 0.011f, -0.0162f),
                    Quaternion.identity, 0.006f, 0.006f, 0.0014f, 0.003f, 0.0003f,
                    i == 2 ? s_white : s_cyan);
            }
        }

        private static void BuildDashPod(Transform pivot, int kind, CockpitVisual vis)
        {
            bool scooter = kind == KindScooter;
            float podW = scooter ? 0.170f : 0.210f;
            float podH = scooter ? 0.116f : 0.142f;
            float podD = scooter ? 0.040f : 0.044f;
            Vector3 pos = new Vector3(0f, scooter ? 0.084f : 0.093f, 0.030f);
            Quaternion rot = Quaternion.Euler(16f, 0f, 0f);
            AddCylinder(pivot, "PodMount", new Vector3(0f, 0.040f, 0.002f),
                pos + rot * new Vector3(0f, -podH * 0.36f, 0.012f), scooter ? 0.016f : 0.018f, s_satinBlack);
            GameObject housing = AddRoundedBox(pivot, "DashPod", pos, rot,
                podW, podH, podD, 0.025f, 0.010f, s_charcoal);
            // Screen aspect follows the 512x344 rider cluster texture (1.488 : 1).
            float screenW = scooter ? 0.140f : 0.178f;
            float screenH = screenW / 1.488f;
            float screenY = scooter ? 0.004f : 0.006f;
            float screenZ = -podD * 0.5f - 0.0010f;
            EnsureScreen(vis.MaxSpeedKmh, false);
            Mesh screenMesh = GetRoundedPrismMesh(screenW, screenH, 0.0022f, 0.010f, 0.0006f);
            AddMeshObject(housing.transform, "DashScreen", screenMesh,
                new Vector3(0f, screenY, screenZ), Quaternion.identity, s_screen);
            // Thin satin lip below the display, inside the lower bezel.
            float lipY = screenY - screenH * 0.5f - 0.0055f;
            AddRoundedBox(housing.transform, "PodLip", new Vector3(0f, lipY, screenZ - 0.0012f),
                Quaternion.identity, podW * 0.30f, 0.0040f, 0.004f, 0.0018f, 0.0008f, s_alu);
            vis.BindLcd(s_riderLcd);
            if (s_riderLcd != null)
                s_riderLcd.UpdateFromCockpit(0f, vis.IdleRpm, "", true);
        }

        /// <summary>
        /// Fixed front bodywork framing the lower edge of the rider view. The stock scooter and
        /// trike mesh bundles the rider, so it has to stay hidden in first person; this compact
        /// cowl (and the bicycle's stem/fork/fender) closes the visual gap below the bars so the
        /// rider never looks straight down at bare road with a floating handlebar.
        /// </summary>
        private static void BuildFrontBody(Transform root, int kind, float barY, float barZ)
        {
            if (kind == KindBike)
            {
                // Head tube, fork crown/legs and front fender peeking below the stem.
                AddCylinder(root, "BikeHeadTube", new Vector3(0f, barY + 0.004f, barZ - 0.014f),
                    new Vector3(0f, barY - 0.105f, barZ - 0.034f), 0.023f, s_charcoal);
                for (int side = -1; side <= 1; side += 2)
                {
                    AddCylinder(root, "BikeForkLeg", new Vector3(side * 0.052f, barY - 0.070f, barZ - 0.030f),
                        new Vector3(side * 0.060f, -0.520f, barZ - 0.050f), 0.0125f, s_satinBlack);
                }
                AddRoundedBox(root, "BikeForkCrown", new Vector3(0f, barY - 0.074f, barZ - 0.029f),
                    Quaternion.Euler(-4f, 0f, 0f), 0.135f, 0.026f, 0.036f, 0.012f, 0.006f, s_charcoal);
                AddRoundedBox(root, "BikeFender", new Vector3(0f, -0.462f, barZ + 0.042f),
                    Quaternion.Euler(18f, 0f, 0f), 0.116f, 0.022f, 0.250f, 0.011f, 0.007f, s_charcoal);
                return;
            }

            bool scooter = kind == KindScooter;
            // Front apron / leg shield — a single clean dark cowl with a fine satin accent, kept
            // wide and low enough to read as the vehicle's own front body instead of a panel.
            float cowlW = scooter ? 0.420f : 0.470f;
            float cowlH = scooter ? 0.520f : 0.500f;
            float cowlTop = barY - 0.020f;
            Vector3 pos = new Vector3(0f, cowlTop - cowlH * 0.5f, barZ + 0.205f);
            Quaternion rot = Quaternion.Euler(-9f, 0f, 0f);
            AddRoundedBox(root, "FrontApron", pos, rot, cowlW, cowlH, 0.044f, 0.105f, 0.016f, s_charcoal);
            // Inset centre spine breaks up the large surface without adding visual noise.
            AddRoundedBox(root, "ApronSpine", pos + rot * new Vector3(0f, 0.012f, -0.0245f),
                rot, cowlW * 0.46f, cowlH * 0.84f, 0.006f, 0.040f, 0.003f, s_satinBlack);
            AddRoundedBox(root, "ApronAccent", pos + rot * new Vector3(0f, cowlH * 0.365f, -0.0295f),
                rot, cowlW * 0.22f, 0.009f, 0.005f, 0.0045f, 0.0015f, s_alu);
            AddRoundedBox(root, "ApronDot", pos + rot * new Vector3(cowlW * 0.15f, cowlH * 0.365f, -0.030f),
                rot, 0.013f, 0.013f, 0.005f, 0.0065f, 0.0015f, s_cyan);
        }

        public static void EnsureScreen(float maxSpeedKmh, bool bicycle)
        {
            EnsureMaterials();
            if (s_riderLcd == null)
            {
                s_riderLcd = new ClusterLcdController(512, 344, true, maxSpeedKmh, bicycle);
                Shader sh = FindShader("Unlit/Texture", "Unlit/Transparent", "Diffuse");
                s_screen = new Material(sh);
                s_screen.name = "RiderDashScreen";
                s_screen.mainTexture = s_riderLcd.Texture;
                if (s_screen.HasProperty("_MainTex")) s_screen.SetTexture("_MainTex", s_riderLcd.Texture);
                if (s_screen.HasProperty("_Color")) s_screen.SetColor("_Color", Color.white);
                if (s_screen.HasProperty("_TintColor")) s_screen.SetColor("_TintColor", Color.white);
            }
            else
            {
                s_riderLcd.SetRiderContext(maxSpeedKmh, bicycle);
            }
        }

        private static void EnsureMaterials()
        {
            if (s_materialsTried) return;
            s_materialsTried = true;
            try
            {
                s_rubber = MakeMaterial("RiderRubber", new Color(0.032f, 0.035f, 0.039f), 0.70f, 0.0f, 0.18f);
                s_rubberRib = MakeMaterial("RiderRubberRib", new Color(0.058f, 0.062f, 0.068f), 0.70f, 0.0f, 0.22f);
                s_satinBlack = MakeMaterial("RiderSatinBlack", new Color(0.055f, 0.060f, 0.068f), 0.85f, 0.18f, 0.42f);
                s_charcoal = MakeMaterial("RiderCharcoal", new Color(0.105f, 0.116f, 0.130f), 0.85f, 0.22f, 0.48f);
                s_alu = MakeMaterial("RiderAlu", new Color(0.56f, 0.60f, 0.64f), 0.46f, 0.78f, 0.58f);
                s_mirror = MakeMirrorMaterial();
                s_glass = MakeMaterial("RiderGlass", new Color(0.016f, 0.022f, 0.028f), 0.55f, 0.25f, 0.88f);
                s_cyan = MakeMaterial("RiderCyan", new Color(0.20f, 0.74f, 0.81f), 1.00f, 0.10f, 0.45f);
                s_white = MakeMaterial("RiderWhite", new Color(0.78f, 0.82f, 0.84f), 0.90f, 0.05f, 0.35f);
            }
            catch (Exception e)
            {
                CHLog.Warn("Rider cockpit materials failed: " + e.Message);
            }
        }

        private static Material MakeMirrorMaterial()
        {
            // A tiny baked horizon reflection: dark road below, a softened skyline band at the
            // horizon and muted dusk sky above. Reads as glass at arm's length without a mirror pass.
            const int w = 32, h = 32;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            Color32[] px = new Color32[w * h];
            Color road0 = new Color(0.060f, 0.074f, 0.090f);
            Color road1 = new Color(0.125f, 0.150f, 0.172f);
            Color horizon = new Color(0.285f, 0.345f, 0.400f);
            Color skyTop = new Color(0.225f, 0.295f, 0.370f);
            for (int y = 0; y < h; y++)
            {
                float v = y / (float)(h - 1); // v=0 bottom (road), v=1 top (sky)
                Color c;
                if (v < 0.48f)
                    c = Color.Lerp(road0, road1, v / 0.48f);
                else if (v < 0.55f)
                    c = Color.Lerp(road1, horizon, (v - 0.48f) / 0.07f);
                else
                    c = Color.Lerp(horizon, skyTop, (v - 0.55f) / 0.45f);
                for (int x = 0; x < w; x++)
                {
                    // Faint diagonal sheen keeps the tinted plate from looking like flat paint.
                    float diag = Mathf.Clamp01(1f - Mathf.Abs(x / (float)(w - 1) - v * 0.75f - 0.10f) * 7f);
                    Color outC = c + new Color(0.030f, 0.035f, 0.040f, 0f) * diag;
                    outC.a = 1f;
                    px[y * w + x] = outC;
                }
            }
            tex.name = "RiderMirrorGradient";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels32(px);
            tex.Apply(false, true);
            Shader sh = FindShader("Unlit/Texture", "Unlit/Transparent", "Diffuse");
            Material m = new Material(sh);
            m.name = "RiderMirror";
            m.mainTexture = tex;
            if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
            if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
            if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", Color.white);
            return m;
        }

        private static void EnsureRailMaterials()
        {
            if (s_railMaterialsTried) return;
            s_railMaterialsTried = true;
            EnsureMaterials();
            try
            {
                s_railAccent = MakeMaterial("RailAmbientAccent", new Color(0.15f, 0.46f, 0.57f), 0.82f, 0.10f, 0.52f);
                s_railAmber = MakeMaterial("RailAmber", new Color(0.72f, 0.46f, 0.18f), 0.78f, 0.05f, 0.46f);
                s_railRed = MakeMaterial("RailEmergencyRed", new Color(0.62f, 0.105f, 0.085f), 0.70f, 0.06f, 0.46f);
                s_railKey = MakeMaterial("RailKeyCap", new Color(0.20f, 0.22f, 0.245f), 0.42f, 0.12f, 0.42f);
                s_railAlu = MakeMaterial("RailAluTrim", new Color(0.42f, 0.46f, 0.50f), 0.32f, 0.72f, 0.60f);
                s_railAuxL = MakeRailAuxMaterial("RailAuxLeft", false);
                s_railAuxR = MakeRailAuxMaterial("RailAuxRight", true);
            }
            catch (Exception e)
            {
                CHLog.Warn("Rail cockpit materials failed: " + e.Message);
            }
        }

        private static float RailSegDistPx(float x, float y, float ax, float ay, float bx, float by)
        {
            float vx = bx - ax, vy = by - ay;
            float wx = x - ax, wy = y - ay;
            float len2 = vx * vx + vy * vy;
            float t = len2 > 1e-4f ? Mathf.Clamp01((wx * vx + wy * vy) / len2) : 0f;
            float dx = x - (ax + vx * t);
            float dy = y - (ay + vy * t);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private static Color RailMix(Color c, Color target, float a)
        {
            a = Mathf.Clamp01(a);
            return new Color(c.r + (target.r - c.r) * a, c.g + (target.g - c.g) * a,
                c.b + (target.b - c.b) * a, 1f);
        }

        private static Material MakeRailAuxMaterial(string name, bool right)
        {
            // Dim auxiliary cab displays: restrained cyan/amber telemetry shapes, no fake text.
            const int w = 256, h = 128;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            Color32[] px = new Color32[w * h];
            Color bg0 = new Color(0.010f, 0.019f, 0.030f);
            Color bg1 = new Color(0.028f, 0.052f, 0.070f);
            Color grid = new Color(0.070f, 0.155f, 0.190f);
            Color cyan = new Color(0.16f, 0.50f, 0.60f);
            Color cyanDim = new Color(0.065f, 0.20f, 0.255f);
            Color amber = new Color(0.62f, 0.39f, 0.14f);
            Color white = new Color(0.58f, 0.66f, 0.69f);

            float[] routeX = right ? null : new float[] { 28f, 82f, 112f, 164f, 190f, 230f };
            float[] routeY = right ? null : new float[] { 32f, 32f, 62f, 62f, 92f, 92f };

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float fx = x, fy = y;
                    float u = x / (float)(w - 1);
                    float v = y / (float)(h - 1);
                    Color c = Color.Lerp(bg0, bg1, Mathf.Clamp01(v * 0.95f + 0.12f * Mathf.Sin(u * 3.14159f)));
                    if ((x & 31) == 0 || (y & 31) == 0)
                        c = RailMix(c, grid, 0.55f);

                    if (!right)
                    {
                        float d = float.MaxValue;
                        for (int i = 0; i < routeX.Length - 1; i++)
                            d = Mathf.Min(d, RailSegDistPx(fx, fy, routeX[i], routeY[i], routeX[i + 1], routeY[i + 1]));
                        float band = Mathf.Clamp01((10f - d) / 8f);
                        c = RailMix(c, cyanDim, band * 0.30f);
                        float glow = Mathf.Exp(-d / 8.5f);
                        c = RailMix(c, cyanDim, glow * 0.60f);
                        float line = Mathf.Clamp01((2.6f - d) / 1.8f);
                        c = RailMix(c, cyan, line * 0.92f);
                        for (int i = 0; i < routeX.Length; i++)
                        {
                            if (i == 1 || i == 3) continue;
                            float dx = fx - routeX[i], dy = fy - routeY[i];
                            float sd = Mathf.Sqrt(dx * dx + dy * dy);
                            if (sd < 4.6f)
                            {
                                c = RailMix(c, new Color(0.018f, 0.032f, 0.045f), Mathf.Clamp01((4.6f - sd) / 1.2f));
                                if (sd < 3.0f)
                                    c = RailMix(c, i == 4 ? amber : white, Mathf.Clamp01((3.0f - sd) / 1.2f) * 0.95f);
                            }
                        }
                        // Bottom progress bar and tick marks.
                        if (fy >= 15f && fy <= 21f)
                        {
                            float bx = Mathf.Clamp01((fx - 28f) / 176f);
                            if (bx > 0f && bx < 1f)
                            {
                                c = RailMix(c, cyanDim, 0.70f);
                                float fill = Mathf.Clamp01((fx - 28f) / 92f);
                                c = RailMix(c, cyan, fill * 0.80f);
                            }
                        }
                        if (fy >= 10f && fy <= 25f && ((x - 28) % 22) == 0)
                            c = RailMix(c, grid, 0.85f);
                        if (Mathf.Abs(fy - 18f) <= 1f && Mathf.Abs(fx - 120f) <= 1f)
                            c = RailMix(c, white, 0.90f);
                    }
                    else
                    {
                        // Three horizontal telemetry bars.
                        float[] barLen = new float[] { 46f, 84f, 60f };
                        int[] barY = new int[] { 82, 58, 34 };
                        for (int b = 0; b < 3; b++)
                        {
                            float by0 = barY[b], by1 = barY[b] + 8f;
                            if (fx >= 30f && fx <= 158f && fy >= by0 && fy <= by1)
                            {
                                c = RailMix(c, cyanDim, 0.42f);
                                if (fx <= 30f + barLen[b])
                                    c = RailMix(c, b == 0 ? amber : cyan, 0.82f);
                                if (Mathf.Abs(fy - by1) <= 0.7f)
                                    c = RailMix(c, new Color(0.015f, 0.028f, 0.040f), 0.65f);
                            }
                            if (((x - 30) % 16) == 0 && fy >= by0 - 2f && fy <= by1 + 2f && fx >= 28f && fx <= 162f)
                                c = RailMix(c, grid, 0.75f);
                        }
                        // Right-hand status matrix, deliberately sparse and low-luminance.
                        int col = fx < 194f ? 0 : (fx < 222f ? 1 : -1);
                        if (col >= 0)
                        {
                            float rx = col == 0 ? 180f : 208f;
                            int row = (int)((fy - 28f) / 18f);
                            if (row >= 0 && row < 4 && fy >= 28f + row * 18f && fy <= 28f + row * 18f + 9f
                                && fx >= rx && fx <= rx + 11f)
                            {
                                bool lit = (col == 0 && (row == 0 || row == 2)) || (col == 1 && row == 1);
                                Color sc = col == 0 ? cyan : (row == 1 ? amber : white);
                                c = RailMix(c, lit ? sc : cyanDim, lit ? 0.80f : 0.45f);
                            }
                        }
                        // Thin top rule and three status pips.
                        if (Mathf.Abs(fy - 110f) <= 0.7f && fx >= 28f && fx <= 230f)
                            c = RailMix(c, grid, 0.80f);
                        for (int p = 0; p < 3; p++)
                        {
                            float pxp = 34f + p * 16f, pyp = 117f;
                            float dx = fx - pxp, dy = fy - pyp;
                            float pd = Mathf.Sqrt(dx * dx + dy * dy);
                            if (pd < 3.2f)
                                c = RailMix(c, p == 1 ? amber : cyan, Mathf.Clamp01((3.2f - pd) / 1.1f) * 0.85f);
                        }
                    }

                    // Soft panel vignette keeps the displays recessed rather than glowing like neon.
                    float ex = (u - 0.5f) * 2f, ey = (v - 0.5f) * 2f;
                    float vig = 1f - 0.20f * Mathf.Clamp01(ex * ex * 0.55f + ey * ey * 0.45f);
                    c.r *= vig; c.g *= vig; c.b *= vig;
                    c.a = 1f;
                    px[y * w + x] = c;
                }
            }
            tex.name = name + "Texture";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels32(px);
            tex.Apply(false, true);
            Shader sh = FindShader("Unlit/Texture", "Unlit/Transparent", "Diffuse");
            Material m = new Material(sh);
            m.name = name;
            m.mainTexture = tex;
            if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
            if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
            if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", Color.white);
            return m;
        }

        private static Material MakeMaterial(string name, Color baseColor, float emissionStrength, float metallic, float smoothness)
        {
            Shader sh = Shader.Find("Standard");
            bool standard = sh != null;
            if (!standard) sh = Shader.Find("Legacy Shaders/Diffuse");
            if (sh == null) sh = Shader.Find("Diffuse");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            Material m = new Material(sh);
            m.name = name;
            Color col = baseColor;
            if (!standard && sh != null && sh.name != "Standard")
                col = new Color(Mathf.Clamp01(baseColor.r * 1.8f + 0.05f),
                    Mathf.Clamp01(baseColor.g * 1.8f + 0.05f), Mathf.Clamp01(baseColor.b * 1.8f + 0.05f), 1f);
            m.color = col;
            if (m.HasProperty("_Color"))
            {
                m.SetColor("_Color", col);
                AlbedoEntry entry = new AlbedoEntry();
                entry.Mat = m;
                entry.Base = col;
                s_litAlbedoMaterials.Add(entry);
                LightingRevision++;
            }
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (standard && m.HasProperty("_EmissionColor"))
            {
                Color e = baseColor * emissionStrength;
                e.a = 1f;
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", e);
                try { m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None; } catch { }
            }
            return m;
        }

        private static Shader FindShader(string a, string b, string c)
        {
            Shader sh = null;
            try { sh = Shader.Find(a); } catch { }
            if (sh == null) { try { sh = Shader.Find(b); } catch { } }
            if (sh == null) { try { sh = Shader.Find(c); } catch { } }
            if (sh == null) { try { sh = Shader.Find("Diffuse"); } catch { } }
            return sh;
        }

        // ------------------------------------------------------------------------------------
        // Geometry helpers
        // ------------------------------------------------------------------------------------

        private static void ConfigureRenderer(Renderer r, Material mat)
        {
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            try { r.lightProbeUsage = LightProbeUsage.Off; } catch { }
            try { r.reflectionProbeUsage = ReflectionProbeUsage.Off; } catch { }
        }

        private static GameObject AddMeshObject(Transform parent, string name, Mesh mesh, Vector3 pos, Quaternion rot, Material mat)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = Vector3.one;
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            ConfigureRenderer(mr, mat);
            return go;
        }

        private static GameObject AddRoundedBox(Transform parent, string name, Vector3 pos, Quaternion rot,
            float w, float h, float d, float r, float bevel, Material mat)
        {
            Mesh mesh = GetRoundedPrismMesh(w, h, d, r, bevel);
            return AddMeshObject(parent, name, mesh, pos, rot, mat);
        }

        private static Mesh GetRoundedPrismMesh(float w, float h, float d, float r, float bevel)
        {
            string key = string.Format(CultureInfo.InvariantCulture, "rp_{0:F4}_{1:F4}_{2:F4}_{3:F4}_{4:F4}",
                w, h, d, r, bevel);
            Mesh mesh;
            if (s_meshes.TryGetValue(key, out mesh) && mesh != null) return mesh;
            mesh = BuildRoundedPrism(w, h, d, r, bevel);
            s_meshes[key] = mesh;
            return mesh;
        }

        private static Vector2 RingPoint(float hw, float hh, float rr, int cornerIndex, int j, int seg)
        {
            float a0 = (-90f + cornerIndex * 90f) * Mathf.Deg2Rad;
            float a = a0 + (90f * j / seg) * Mathf.Deg2Rad;
            float cx = (cornerIndex == 0 || cornerIndex == 1) ? hw - rr : -hw + rr;
            float cy = (cornerIndex == 0 || cornerIndex == 3) ? -hh + rr : hh - rr;
            return new Vector2(cx + rr * Mathf.Cos(a), cy + rr * Mathf.Sin(a));
        }

        private static Vector2 RingNormal(int cornerIndex, int j, int seg)
        {
            float a = (-90f + cornerIndex * 90f + 90f * j / seg) * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(a), Mathf.Sin(a));
        }

        /// <summary>
        /// Rounded-rectangle prism whose front face points local -Z (toward the rider camera).
        /// Front and back edges carry a small chamfer so housings read as solid, radiused parts
        /// rather than boxes with sharp corners. UVs on the caps map 0..1 across the face.
        /// </summary>
        private static Mesh BuildRoundedPrism(float w, float h, float d, float r, float bevel)
        {
            float hw = w * 0.5f, hh = h * 0.5f;
            float rClamped = Mathf.Clamp(r, 0.0005f, Mathf.Min(hw, hh) - 0.0005f);
            float bevelClamped = Mathf.Clamp(bevel, 0f, Mathf.Min(d * 0.45f, Mathf.Min(hw, hh) * 0.65f));
            int seg = SegmentsPerCorner;
            int perim = 4 * (seg + 1);

            List<Vector3> verts = new List<Vector3>(perim * 8 + 16);
            List<Vector3> norms = new List<Vector3>(perim * 8 + 16);
            List<Vector2> uvs = new List<Vector2>(perim * 8 + 16);
            List<int> tris = new List<int>(perim * 16 + 32);

            float zFront = -d * 0.5f;
            float zBack = d * 0.5f;
            bool hasBevel = bevelClamped > 1e-4f;

            // Ring definition: inset from the outer outline, z position.
            int ringCount = hasBevel ? 4 : 2;
            float[] inset = hasBevel ? new float[] { bevelClamped, 0f, 0f, bevelClamped } : new float[] { 0f, 0f };
            float[] zs = hasBevel ? new float[] { zFront, zFront + bevelClamped, zBack - bevelClamped, zBack }
                : new float[] { zFront, zBack };

            // Cache ring 2D points.
            Vector2[][] ringPts = new Vector2[ringCount][];
            for (int k = 0; k < ringCount; k++)
            {
                float iw = hw - inset[k];
                float ih = hh - inset[k];
                float rr = Mathf.Max(0.0004f, rClamped - inset[k]);
                ringPts[k] = new Vector2[perim];
                for (int c = 0; c < 4; c++)
                    for (int j = 0; j <= seg; j++)
                        ringPts[k][c * (seg + 1) + j] = RingPoint(iw, ih, rr, c, j, seg);
            }

            // Strips between consecutive rings, front -> back.
            for (int k = 0; k < ringCount - 1; k++)
            {
                Vector2[] pa = ringPts[k];
                Vector2[] pb = ringPts[k + 1];
                float za = zs[k], zb = zs[k + 1];
                int baseIdx = verts.Count;
                float cos = 1f, sina = 0f, cosb = 1f, sinb = 0f;
                if (hasBevel && k == 0) { cos = 0.70710678f; sina = -0.70710678f; cosb = 1f; sinb = 0f; }
                else if (hasBevel && k == ringCount - 2) { cos = 1f; sina = 0f; cosb = 0.70710678f; sinb = 0.70710678f; }
                for (int c = 0; c < 4; c++)
                {
                    for (int j = 0; j <= seg; j++)
                    {
                        int pi = c * (seg + 1) + j;
                        Vector2 nn = RingNormal(c, j, seg);
                        Vector3 na = new Vector3(nn.x * cos, nn.y * cos, sina);
                        Vector3 nb = new Vector3(nn.x * cosb, nn.y * cosb, sinb);
                        verts.Add(new Vector3(pa[pi].x, pa[pi].y, za)); norms.Add(na.normalized);
                        uvs.Add(new Vector2((pa[pi].x + hw) / w, (pa[pi].y + hh) / h));
                        verts.Add(new Vector3(pb[pi].x, pb[pi].y, zb)); norms.Add(nb.normalized);
                        uvs.Add(new Vector2((pb[pi].x + hw) / w, (pb[pi].y + hh) / h));
                    }
                }
                // Ring points c*(seg+1)+j: all consecutive pairs around perimeter are connected;
                // we inserted duplicate endpoint pairs per corner, so connect within each corner
                // arc and connect corner end -> next corner start with straight quads.
                for (int c = 0; c < 4; c++)
                {
                    int cNext = (c + 1) % 4;
                    for (int j = 0; j < seg; j++)
                        AddStripQuad(tris, baseIdx, c * (seg + 1) + j, c * (seg + 1) + j + 1);
                    // Straight edge of the rounded rectangle between corner arcs.
                    AddStripQuad(tris, baseIdx, c * (seg + 1) + seg, cNext * (seg + 1) + 0);
                }
            }

            // Caps. Front cap faces -Z, back cap faces +Z.
            AddCap(verts, norms, uvs, tris, ringPts[0], zs[0], hw - inset[0], hh - inset[0], true);
            int last = ringCount - 1;
            AddCap(verts, norms, uvs, tris, ringPts[last], zs[last], hw - inset[last], hh - inset[last], false);

            Mesh mesh = new Mesh();
            mesh.name = "RiderRoundedPrism";
            mesh.vertices = verts.ToArray();
            mesh.normals = norms.ToArray();
            mesh.uv = uvs.ToArray();
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AddStripQuad(List<int> tris, int baseIdx, int i0, int i1)
        {
            // Each perimeter point was pushed as a pair: [A_i, B_i] at baseIdx + 2*pi.
            int a0 = baseIdx + i0 * 2, b0 = a0 + 1;
            int a1 = baseIdx + i1 * 2, b1 = a1 + 1;
            // Winding: (A_i, A_next, B_i), (A_next, B_next, B_i) -> outward normals.
            tris.Add(a0); tris.Add(a1); tris.Add(b0);
            tris.Add(a1); tris.Add(b1); tris.Add(b0);
        }

        private static void AddCap(List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris,
            Vector2[] ring, float z, float faceHw, float faceHh, bool front)
        {
            int n = ring.Length;
            int baseIdx = verts.Count;
            Vector3 normal = front ? new Vector3(0f, 0f, -1f) : new Vector3(0f, 0f, 1f);
            verts.Add(new Vector3(0f, 0f, z)); norms.Add(normal); uvs.Add(new Vector2(0.5f, 0.5f));
            for (int i = 0; i < n; i++)
            {
                verts.Add(new Vector3(ring[i].x, ring[i].y, z));
                norms.Add(normal);
                uvs.Add(new Vector2((ring[i].x + faceHw) / (faceHw * 2f), (ring[i].y + faceHh) / (faceHh * 2f)));
            }
            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                // Perimeter is CCW in XY. Front (-Z) uses clockwise as seen from the camera; back (+Z) uses CCW.
                if (front) { tris.Add(baseIdx); tris.Add(baseIdx + 1 + next); tris.Add(baseIdx + 1 + i); }
                else { tris.Add(baseIdx); tris.Add(baseIdx + 1 + i); tris.Add(baseIdx + 1 + next); }
            }
        }

        private static GameObject AddCylinder(Transform parent, string name, Vector3 a, Vector3 b, float radius, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Collider col = go.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);
            go.name = name;
            go.transform.SetParent(parent, false);
            Vector3 delta = b - a;
            float len = delta.magnitude;
            if (len < 1e-5f) { delta = Vector3.up; len = 0.001f; }
            go.transform.localPosition = (a + b) * 0.5f;
            go.transform.localRotation = Quaternion.FromToRotation(Vector3.up, delta / len);
            go.transform.localScale = new Vector3(radius * 2f, len * 0.5f, radius * 2f);
            MeshRenderer mr = go.GetComponent<MeshRenderer>();
            if (mr != null) ConfigureRenderer(mr, mat);
            return go;
        }

        private static GameObject AddSphere(Transform parent, string name, Vector3 pos, float diameter, Material mat, float flattenY)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Collider col = go.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = new Vector3(diameter, diameter * flattenY, diameter);
            MeshRenderer mr = go.GetComponent<MeshRenderer>();
            if (mr != null) ConfigureRenderer(mr, mat);
            return go;
        }
    }
}