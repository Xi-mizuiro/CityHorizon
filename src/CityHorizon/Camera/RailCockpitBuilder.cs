using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Dedicated first-person cab for rail stock. Kept separate from the bus/truck heavy cab:
    /// an open panoramic windshield frame, low wrap-around desk and low-mounted displays keep the
    /// track ahead visible while still giving the cab a modern EMU/metro identity.
    /// Authored in eye-local space (origin = driver eye, +Z forward, +Y up); all geometry stays
    /// outside the camera's 0.5 m near clip plane.
    /// </summary>
    internal static partial class RiderCockpitBuilder
    {
        private static Material RailAlu
        {
            get { return s_railAlu != null ? s_railAlu : s_alu; }
        }

        public static CockpitVisual BuildRail(Transform vehicleRoot, VehicleSpec spec)
        {
            CockpitVisual vis = new CockpitVisual();
            vis.IsCab = true;
            vis.MaxSpeedKmh = spec != null ? spec.BaseMaxSpeed * 3.6f : 90f;
            vis.IdleRpm = spec != null ? spec.IdleRpm : 650f;
            vis.RedlineRpm = spec != null ? spec.RedlineRpm : 2800f;

            GameObject root = new GameObject("RailCockpitOverlay");
            root.transform.SetParent(vehicleRoot, false);
            root.transform.localPosition = spec != null ? spec.EyeLocal : Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            vis.Root = root;

            EnsureRailMaterials();
            EnsureScreen(vis.MaxSpeedKmh, false);
            vis.BindLcd(s_riderLcd);
            if (s_riderLcd != null)
                s_riderLcd.UpdateFromCockpit(0f, vis.IdleRpm, "N", true);

            BuildRailWindshield(root.transform);
            BuildRailFootwell(root.transform);

            GameObject centerConsole, leftWing, rightWing;
            BuildRailDesk(root.transform, out centerConsole, out leftWing, out rightWing);
            BuildRailDisplays(root.transform);
            BuildRailControls(centerConsole.transform, leftWing.transform, rightWing.transform);

            return vis;
        }

        private static GameObject RailGroup(Transform parent, string name, Vector3 pos, Quaternion rot)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = Vector3.one;
            return go;
        }

        private static void BuildRailWindshield(Transform root)
        {
            // Slim perimeter frame only: header and pillars sit at or beyond the standard 62 deg
            // view cone, while the low cowl leaves the rails ahead visible.
            AddRoundedBox(root, "RailCowl", new Vector3(0f, -0.345f, 0.940f), Quaternion.Euler(6f, 0f, 0f),
                1.90f, 0.075f, 0.085f, 0.025f, 0.010f, s_satinBlack);
            AddRoundedBox(root, "RailHeader", new Vector3(0f, 0.755f, 0.925f), Quaternion.identity,
                1.90f, 0.060f, 0.075f, 0.022f, 0.009f, s_satinBlack);
            AddRoundedBox(root, "RailRoof", new Vector3(0f, 0.768f, 0.000f), Quaternion.identity,
                1.86f, 0.035f, 1.80f, 0.020f, 0.008f, s_charcoal);

            for (int side = -1; side <= 1; side += 2)
            {
                AddRoundedBox(root, "RailAPillar", new Vector3(side * 0.885f, 0.202f, 0.920f),
                    Quaternion.Euler(0f, side * -4f, side * 4f),
                    0.055f, 1.115f, 0.065f, 0.020f, 0.009f, s_satinBlack);
                AddRoundedBox(root, "RailPillarFoot", new Vector3(side * 0.890f, -0.315f, 0.918f),
                    Quaternion.identity, 0.110f, 0.090f, 0.095f, 0.028f, 0.010f, s_satinBlack);
                AddRoundedBox(root, "RailRoofCorner", new Vector3(side * 0.885f, 0.752f, 0.900f),
                    Quaternion.identity, 0.100f, 0.070f, 0.090f, 0.020f, 0.008f, s_satinBlack);
                // Roof rail and side sill run past the B pillar so the rounded ends of all
                // three members overlap instead of meeting at a bevel-only butt joint.
                AddRoundedBox(root, "RailRoofRail", new Vector3(side * 0.905f, 0.754f, 0.375f),
                    Quaternion.identity, 0.068f, 0.058f, 1.09f, 0.020f, 0.008f, s_satinBlack);
                AddRoundedBox(root, "RailSideSill", new Vector3(side * 0.905f, -0.330f, 0.375f),
                    Quaternion.identity, 0.070f, 0.048f, 1.15f, 0.020f, 0.008f, s_satinBlack);
                // B pillar extends into both the roof slab (top) and the side sill/door lower
                // (bottom), so no visible gap opens up after the edge bevels.
                AddRoundedBox(root, "RailBPillar", new Vector3(side * 0.905f, 0.208f, -0.075f),
                    Quaternion.identity, 0.060f, 1.115f, 0.070f, 0.020f, 0.008f, s_satinBlack);
                AddRoundedBox(root, "RailDoorLower", new Vector3(side * 0.950f, -0.705f, 0.360f),
                    Quaternion.identity, 0.050f, 0.73f, 1.12f, 0.020f, 0.008f, s_charcoal);
                AddRoundedBox(root, "RailDoorCard", new Vector3(side * 0.920f, -0.555f, 0.400f),
                    Quaternion.identity, 0.016f, 0.28f, 0.78f, 0.030f, 0.004f, s_charcoal);
            }

            // Continuous low-luminance ambient line along the windshield base.
            AddRoundedBox(root, "RailAmbientLine", new Vector3(0f, -0.306f, 0.932f),
                Quaternion.Euler(6f, 0f, 0f), 1.58f, 0.0045f, 0.006f, 0.0020f, 0.0008f, s_railAccent);

            // Compact wiper parked horizontally along the lower-right edge of the glass.
            AddRoundedBox(root, "RailWiperMount", new Vector3(0.835f, -0.294f, 0.925f),
                Quaternion.Euler(6f, 0f, 0f), 0.064f, 0.034f, 0.050f, 0.014f, 0.006f, s_satinBlack);
            AddCylinder(root, "RailWiperHub", new Vector3(0.835f, -0.285f, 0.948f),
                new Vector3(0.835f, -0.285f, 0.916f), 0.0185f, s_satinBlack);
            AddCylinder(root, "RailWiperHubCap", new Vector3(0.835f, -0.285f, 0.916f),
                new Vector3(0.835f, -0.285f, 0.909f), 0.0085f, RailAlu);
            AddCylinder(root, "RailWiperArm", new Vector3(0.830f, -0.280f, 0.905f),
                new Vector3(0.575f, -0.268f, 0.940f), 0.0034f, s_satinBlack);
            AddCylinder(root, "RailWiperBlade", new Vector3(0.862f, -0.270f, 0.942f),
                new Vector3(0.535f, -0.263f, 0.946f), 0.0028f, s_rubber);
            AddSphere(root, "RailWiperJoint", new Vector3(0.575f, -0.268f, 0.938f), 0.012f, s_satinBlack, 0.8f);
        }

        private static void BuildRailFootwell(Transform root)
        {
            // Full-width dashboard deck bridges the windshield cowl and the console wings so no
            // terrain can be seen through the gap underneath the screens and cowl.
            AddRoundedBox(root, "RailDashDeck", new Vector3(0f, -0.418f, 0.810f), Quaternion.Euler(-3f, 0f, 0f),
                1.92f, 0.075f, 0.340f, 0.030f, 0.012f, s_satinBlack);

            // Full-width firewall, footwell floor and side returns close the cabin from below so
            // looking down never reveals the track or terrain through the dashboard.
            AddRoundedBox(root, "RailFirewall", new Vector3(0f, -0.940f, 0.690f), Quaternion.identity,
                1.92f, 1.04f, 0.080f, 0.045f, 0.018f, s_satinBlack);
            AddRoundedBox(root, "RailFloor", new Vector3(0f, -1.080f, -0.0425f), Quaternion.identity,
                1.90f, 0.040f, 1.435f, 0.030f, 0.012f, s_rubber);

            // Rear bulkhead seals the cab behind the driver (0.66 m behind the eye, outside the
            // 0.5 m near clip), with the same dark glass / aluminium language as the cab front.
            AddRoundedBox(root, "RailRearBulkhead", new Vector3(0f, -0.154f, -0.700f), Quaternion.identity,
                1.84f, 1.832f, 0.070f, 0.040f, 0.014f, s_charcoal);
            AddRoundedBox(root, "RailRearWindowFrame", new Vector3(0f, 0.215f, -0.657f), Quaternion.identity,
                1.440f, 0.510f, 0.018f, 0.045f, 0.008f, s_satinBlack);
            AddRoundedBox(root, "RailRearWindow", new Vector3(0f, 0.215f, -0.651f), Quaternion.identity,
                1.380f, 0.450f, 0.012f, 0.036f, 0.004f, s_glass);
            AddRoundedBox(root, "RailRearTrim", new Vector3(0f, -0.305f, -0.663f), Quaternion.identity,
                1.180f, 0.010f, 0.014f, 0.0035f, 0.0012f, RailAlu);
            for (int side = -1; side <= 1; side += 2)
            {
                AddRoundedBox(root, "RailRearQuarter", new Vector3(side * 0.925f, -0.690f, -0.405f),
                    Quaternion.identity, 0.060f, 0.780f, 0.630f, 0.026f, 0.009f, s_charcoal);
                AddRoundedBox(root, "RailRearSideSill", new Vector3(side * 0.905f, -0.330f, -0.405f),
                    Quaternion.identity, 0.070f, 0.048f, 0.630f, 0.020f, 0.008f, s_satinBlack);
            }
            AddRoundedBox(root, "RailLowerFascia", new Vector3(0f, -0.700f, 0.646f), Quaternion.identity,
                1.24f, 0.42f, 0.024f, 0.030f, 0.010f, s_charcoal);
            AddRoundedBox(root, "RailLowerTrim", new Vector3(0f, -0.494f, 0.632f), Quaternion.identity,
                1.10f, 0.008f, 0.012f, 0.003f, 0.001f, RailAlu);

            for (int side = -1; side <= 1; side += 2)
            {
                for (int i = 0; i < 3; i++)
                {
                    AddRoundedBox(root, "RailFasciaVent", new Vector3(side * 0.420f, -0.640f - i * 0.030f, 0.630f),
                        Quaternion.identity, 0.240f, 0.008f, 0.008f, 0.003f, 0.001f, s_satinBlack);
                }
            }

            // Driver deadman pedal and left footrest, angled out of the rubber floor.
            GameObject pedal = RailGroup(root, "RailDeadmanPedalRig", new Vector3(-0.220f, -0.985f, 0.300f),
                Quaternion.Euler(68f, -3f, 0f));
            AddRoundedBox(pedal.transform, "RailDeadmanPedal", Vector3.zero, Quaternion.identity,
                0.135f, 0.240f, 0.024f, 0.022f, 0.008f, s_satinBlack);
            AddRoundedBox(pedal.transform, "RailPedalHinge", new Vector3(0f, 0.122f, -0.010f),
                Quaternion.identity, 0.130f, 0.012f, 0.014f, 0.004f, 0.0015f, RailAlu);
            for (int i = 0; i < 3; i++)
            {
                AddRoundedBox(pedal.transform, "RailPedalRib",
                    new Vector3(0f, -0.060f + i * 0.050f, -0.014f), Quaternion.identity,
                    0.108f, 0.012f, 0.006f, 0.005f, 0.002f, s_rubber);
            }
            AddRoundedBox(root, "RailPedalPedestal", new Vector3(-0.220f, -0.995f, 0.425f),
                Quaternion.Euler(-18f, 0f, 0f), 0.085f, 0.120f, 0.060f, 0.020f, 0.008f, s_satinBlack);

            GameObject footrest = RailGroup(root, "RailFootrestRig", new Vector3(-0.460f, -1.000f, 0.300f),
                Quaternion.Euler(60f, -4f, 0f));
            AddRoundedBox(footrest.transform, "RailFootrest", Vector3.zero, Quaternion.identity,
                0.200f, 0.260f, 0.022f, 0.030f, 0.008f, s_satinBlack);
            for (int i = 0; i < 3; i++)
            {
                AddRoundedBox(footrest.transform, "RailFootrestRib",
                    new Vector3(0f, -0.060f + i * 0.060f, -0.013f), Quaternion.identity,
                    0.160f, 0.012f, 0.006f, 0.005f, 0.002f,
                    s_railKey != null ? s_railKey : s_charcoal);
            }
            AddRoundedBox(root, "RailFootrestSupport", new Vector3(-0.460f, -1.030f, 0.395f),
                Quaternion.Euler(-12f, -4f, 0f), 0.140f, 0.085f, 0.050f, 0.015f, 0.006f, s_satinBlack);
        }

        private static void BuildRailDesk(Transform root, out GameObject centerConsole,
            out GameObject leftWing, out GameObject rightWing)
        {
            centerConsole = RailGroup(root, "RailCenterConsole", new Vector3(0f, -0.405f, 0.800f),
                Quaternion.Euler(-5f, 0f, 0f));
            AddRoundedBox(centerConsole.transform, "RailDeskCenter", Vector3.zero, Quaternion.Euler(90f, 0f, 0f),
                0.68f, 0.32f, 0.065f, 0.040f, 0.014f, s_charcoal);
            AddRoundedBox(centerConsole.transform, "RailDeskCenterLip", new Vector3(0f, 0.0345f, -0.158f),
                Quaternion.identity, 0.600f, 0.006f, 0.010f, 0.003f, 0.001f, RailAlu);
            AddRoundedBox(root, "RailDeskCenterKick", new Vector3(0f, -0.555f, 0.735f),
                Quaternion.Euler(7f, 0f, 0f), 0.62f, 0.26f, 0.16f, 0.050f, 0.015f, s_satinBlack);

            leftWing = RailGroup(root, "RailLeftConsole", new Vector3(-0.49f, -0.390f, 0.740f),
                Quaternion.Euler(-12f, -18f, 0f));
            AddRoundedBox(leftWing.transform, "RailDeskWingL", Vector3.zero, Quaternion.Euler(90f, 0f, 0f),
                0.48f, 0.30f, 0.058f, 0.038f, 0.013f, s_charcoal);
            AddRoundedBox(leftWing.transform, "RailDeskWingLipL", new Vector3(0f, 0.0305f, -0.148f),
                Quaternion.identity, 0.42f, 0.0055f, 0.009f, 0.0028f, 0.001f, RailAlu);

            rightWing = RailGroup(root, "RailRightConsole", new Vector3(0.49f, -0.390f, 0.740f),
                Quaternion.Euler(-12f, 18f, 0f));
            AddRoundedBox(rightWing.transform, "RailDeskWingR", Vector3.zero, Quaternion.Euler(90f, 0f, 0f),
                0.48f, 0.30f, 0.058f, 0.038f, 0.013f, s_charcoal);
            AddRoundedBox(rightWing.transform, "RailDeskWingLipR", new Vector3(0f, 0.0305f, -0.148f),
                Quaternion.identity, 0.42f, 0.0055f, 0.009f, 0.0028f, 0.001f, RailAlu);

            for (int side = -1; side <= 1; side += 2)
            {
                AddRoundedBox(root, "RailDeskWingKick", new Vector3(side * 0.52f, -0.545f, 0.675f),
                    Quaternion.Euler(0f, side * 18f, 0f), 0.34f, 0.27f, 0.15f, 0.045f, 0.014f, s_satinBlack);
            }

            GameObject leftOuter = RailGroup(root, "RailLeftOuterConsole", new Vector3(-0.79f, -0.415f, 0.590f),
                Quaternion.Euler(-6f, -30f, 0f));
            AddRoundedBox(leftOuter.transform, "RailDeskOuterL", Vector3.zero, Quaternion.Euler(90f, 0f, 0f),
                0.27f, 0.32f, 0.052f, 0.036f, 0.012f, s_charcoal);
            AddRoundedBox(root, "RailOuterKickL", new Vector3(-0.84f, -0.550f, 0.470f),
                Quaternion.Euler(0f, -30f, 0f), 0.22f, 0.24f, 0.16f, 0.040f, 0.012f, s_satinBlack);

            GameObject rightOuter = RailGroup(root, "RailRightOuterConsole", new Vector3(0.790f, -0.415f, 0.590f),
                Quaternion.Euler(-6f, 30f, 0f));
            AddRoundedBox(rightOuter.transform, "RailDeskOuterR", Vector3.zero, Quaternion.Euler(90f, 0f, 0f),
                0.27f, 0.32f, 0.052f, 0.036f, 0.012f, s_charcoal);
            AddRoundedBox(root, "RailOuterKickR", new Vector3(0.84f, -0.550f, 0.470f),
                Quaternion.Euler(0f, 30f, 0f), 0.22f, 0.24f, 0.16f, 0.040f, 0.012f, s_satinBlack);
        }

        private static void BuildRailDisplays(Transform root)
        {
            const float tilt = 18f;
            Quaternion podRot = Quaternion.Euler(tilt, 0f, 0f);

            // Centre primary display: the shared live speed / gear LCD.
            GameObject centerPod = RailGroup(root, "RailCenterPod", new Vector3(0f, -0.300f, 0.850f), podRot);
            AddRoundedBox(centerPod.transform, "Housing", Vector3.zero, Quaternion.identity,
                0.360f, 0.230f, 0.050f, 0.030f, 0.012f, s_charcoal);
            AddRoundedBox(centerPod.transform, "Face", new Vector3(0f, 0f, -0.0260f), Quaternion.identity,
                0.300f, 0.200f, 0.006f, 0.015f, 0.003f, s_satinBlack);
            Mesh mainScreen = GetRoundedPrismMesh(0.268f, 0.180f, 0.0025f, 0.012f, 0.0006f);
            AddMeshObject(centerPod.transform, "MainScreen", mainScreen,
                new Vector3(0f, 0.008f, -0.0300f), Quaternion.identity, s_screen != null ? s_screen : s_white);
            AddRoundedBox(centerPod.transform, "Brow", new Vector3(0f, 0.104f, -0.030f), Quaternion.identity,
                0.300f, 0.006f, 0.014f, 0.0030f, 0.0012f, RailAlu);

            // Left/right auxiliary screens curve inward toward the driver, still below eye line.
            for (int side = -1; side <= 1; side += 2)
            {
                GameObject pod = RailGroup(root, side < 0 ? "RailLeftPod" : "RailRightPod",
                    new Vector3(side * 0.370f, -0.295f, 0.800f),
                    Quaternion.Euler(tilt, side * 20f, 0f));
                AddRoundedBox(pod.transform, "Housing", Vector3.zero, Quaternion.identity,
                    0.300f, 0.190f, 0.045f, 0.026f, 0.010f, s_charcoal);
                AddRoundedBox(pod.transform, "Face", new Vector3(0f, 0f, -0.0235f), Quaternion.identity,
                    0.255f, 0.160f, 0.006f, 0.013f, 0.0025f, s_satinBlack);
                Material auxMat = side < 0 ? s_railAuxL : s_railAuxR;
                if (auxMat == null) auxMat = s_screen != null ? s_screen : s_white;
                Mesh auxMesh = GetRoundedPrismMesh(0.220f, 0.148f, 0.0025f, 0.010f, 0.0006f);
                AddMeshObject(pod.transform, "AuxScreen", auxMesh,
                    new Vector3(0f, 0.003f, -0.0270f), Quaternion.identity, auxMat);
                AddRoundedBox(pod.transform, "Brow", new Vector3(0f, 0.0835f, -0.0245f), Quaternion.identity,
                    0.255f, 0.005f, 0.014f, 0.0025f, 0.0010f, RailAlu);
            }
        }

        private static void BuildRailControls(Transform centerConsole, Transform leftWing, Transform rightWing)
        {
            // Right side of the centre desk: emergency stop mushroom. Left side: rotary mode knob.
            AddRoundedBox(centerConsole, "RailEStopBase", new Vector3(0.265f, 0.044f, -0.110f),
                Quaternion.Euler(90f, 0f, 0f), 0.085f, 0.085f, 0.024f, 0.040f, 0.010f, s_satinBlack);
            AddCylinder(centerConsole, "RailEStopCollar", new Vector3(0.265f, 0.052f, -0.110f),
                new Vector3(0.265f, 0.064f, -0.110f), 0.034f, RailAlu);
            AddCylinder(centerConsole, "RailEStopStem", new Vector3(0.265f, 0.060f, -0.110f),
                new Vector3(0.265f, 0.078f, -0.110f), 0.018f, s_satinBlack);
            Material eStopRed = s_railRed != null ? s_railRed : s_white;
            AddCylinder(centerConsole, "RailEStopCap", new Vector3(0.265f, 0.076f, -0.110f),
                new Vector3(0.265f, 0.090f, -0.110f), 0.031f, eStopRed);
            AddSphere(centerConsole, "RailEStopCapTop", new Vector3(0.265f, 0.090f, -0.110f),
                0.062f, eStopRed, 0.32f);

            AddCylinder(centerConsole, "RailModeKnobBase", new Vector3(-0.265f, 0.0325f, -0.110f),
                new Vector3(-0.265f, 0.047f, -0.110f), 0.027f, s_satinBlack);
            AddCylinder(centerConsole, "RailModeKnob", new Vector3(-0.265f, 0.047f, -0.110f),
                new Vector3(-0.265f, 0.061f, -0.110f), 0.022f, RailAlu);
            AddCylinder(centerConsole, "RailModeKnobFace", new Vector3(-0.265f, 0.061f, -0.110f),
                new Vector3(-0.265f, 0.064f, -0.110f), 0.015f, s_satinBlack);

            // Right wing keypad: recessed tray with low-profile backlit soft keys and status LEDs.
            AddRoundedBox(rightWing, "RailKeypadPlate", new Vector3(0.120f, 0.033f, 0.026f),
                Quaternion.Euler(90f, 0f, 0f), 0.156f, 0.120f, 0.008f, 0.018f, 0.003f, s_satinBlack);
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 4; col++)
                {
                    Vector3 kp = new Vector3(0.120f - 0.054f + col * 0.036f, 0.0420f, -0.008f + row * 0.034f);
                    AddRoundedBox(rightWing, "RailKey", kp, Quaternion.Euler(90f, 0f, 0f),
                        0.028f, 0.026f, 0.010f, 0.006f, 0.002f, s_railKey != null ? s_railKey : s_charcoal);
                    bool lit = (row == 0 && col == 1) || (row == 1 && col == 3) || (row == 2 && col == 0);
                    bool amberLit = row == 0 && col == 3;
                    if (lit || amberLit)
                    {
                        Material led = amberLit ? (s_railAmber != null ? s_railAmber : s_white)
                            : (s_railAccent != null ? s_railAccent : s_cyan);
                        AddRoundedBox(rightWing, "RailKeyLed",
                            kp + new Vector3(-0.004f, 0.0058f, 0f), Quaternion.Euler(90f, 0f, 0f),
                            0.013f, 0.006f, 0.0015f, 0.0010f, 0.0004f, led);
                    }
                }
            }

            // Left wing: short master controller lever on a low plinth, with a few soft keys.
            // Offset outboard/forward of the left pod so the plinth no longer clips into the
            // display housing and the lever stays clear of the screen from the driver's view.
            Transform master = RailGroup(leftWing, "RailMasterRig",
                new Vector3(-0.100f, 0f, 0.010f), Quaternion.identity).transform;
            AddRoundedBox(master, "RailMasterBase", new Vector3(0f, 0.040f, -0.010f),
                Quaternion.Euler(90f, 0f, 0f), 0.105f, 0.150f, 0.022f, 0.030f, 0.010f, s_satinBlack);
            AddCylinder(master, "RailMasterStem", new Vector3(0f, 0.048f, 0.015f),
                new Vector3(0f, 0.132f, -0.020f), 0.0115f, RailAlu);
            AddCylinder(master, "RailMasterCollar", new Vector3(0f, 0.127f, -0.017f),
                new Vector3(0f, 0.138f, -0.023f), 0.0255f, s_satinBlack);
            AddCylinder(master, "RailMasterGrip", new Vector3(0f, 0.136f, -0.022f),
                new Vector3(0f, 0.194f, -0.049f), 0.0220f, s_rubber);
            AddSphere(master, "RailMasterCap", new Vector3(0f, 0.198f, -0.051f),
                0.043f, s_satinBlack, 0.65f);

            for (int i = 0; i < 3; i++)
            {
                Vector3 kp = new Vector3(-0.140f + i * 0.036f, 0.0345f, -0.100f);
                AddRoundedBox(leftWing, "RailLeftKey", kp, Quaternion.Euler(90f, 0f, 0f),
                    0.025f, 0.024f, 0.010f, 0.006f, 0.002f, s_railKey != null ? s_railKey : s_charcoal);
                if (i == 2)
                {
                    AddRoundedBox(leftWing, "RailLeftKeyLed", kp + new Vector3(-0.003f, 0.0058f, 0f),
                        Quaternion.Euler(90f, 0f, 0f), 0.012f, 0.006f, 0.0015f, 0.0010f, 0.0004f,
                        s_railAccent != null ? s_railAccent : s_cyan);
                }
            }
        }
    }
}