using System;
using System.Globalization;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Shared construction kit for the dedicated bus and truck first-person cabs. Both vehicles
    /// sit with the driver on the left, so the cabin is built around the real left-seat extents
    /// (the dashboard, deck, firewall and floor stretch right across the much wider vehicle body)
    /// while every screen, ledge and steering-wheel rim stays below the default sight line.
    /// </summary>
    internal static partial class RiderCockpitBuilder
    {
        private static Material s_heavyAccent, s_heavyAmber, s_heavyRed, s_heavyKey, s_heavyAlu, s_heavyYellow;
        private static Material s_heavyRouteScreen, s_heavyTelemetryScreen;
        private static bool s_heavyMaterialsTried;

        private static Material HeavyAccent
        {
            get { return s_heavyAccent != null ? s_heavyAccent : s_cyan; }
        }

        private static Material HeavyAmber
        {
            get { return s_heavyAmber != null ? s_heavyAmber : s_white; }
        }

        private static Material HeavyRed
        {
            get { return s_heavyRed != null ? s_heavyRed : s_white; }
        }

        private static Material HeavyKey
        {
            get { return s_heavyKey != null ? s_heavyKey : s_charcoal; }
        }

        private static Material HeavyAlu
        {
            get { return s_heavyAlu != null ? s_heavyAlu : s_alu; }
        }

        private static void EnsureHeavyMaterials()
        {
            if (s_heavyMaterialsTried) return;
            s_heavyMaterialsTried = true;
            EnsureMaterials();
            try
            {
                s_heavyAccent = MakeMaterial("HeavyAmbientAccent", new Color(0.15f, 0.46f, 0.57f), 0.82f, 0.10f, 0.52f);
                s_heavyAmber = MakeMaterial("HeavyAmber", new Color(0.72f, 0.46f, 0.18f), 0.76f, 0.05f, 0.46f);
                s_heavyRed = MakeMaterial("HeavySignalRed", new Color(0.62f, 0.105f, 0.085f), 0.66f, 0.06f, 0.44f);
                s_heavyKey = MakeMaterial("HeavyKeyCap", new Color(0.19f, 0.205f, 0.225f), 0.40f, 0.12f, 0.42f);
                s_heavyAlu = MakeMaterial("HeavyAluTrim", new Color(0.42f, 0.46f, 0.50f), 0.30f, 0.72f, 0.59f);
                s_heavyYellow = MakeMaterial("HeavyParkBrakeYellow", new Color(0.62f, 0.47f, 0.12f), 0.34f, 0.05f, 0.40f);
                s_heavyRouteScreen = MakeRailAuxMaterial("HeavyBusRouteDisplay", false);
                s_heavyTelemetryScreen = MakeRailAuxMaterial("HeavyTruckTelemetryDisplay", true);
            }
            catch (Exception e)
            {
                CHLog.Warn("Heavy cockpit materials failed: " + e.Message);
            }
        }

        private static GameObject HeavyGroup(Transform parent, string name, Vector3 pos, Quaternion rot)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = Vector3.one;
            return go;
        }

        /// <summary>
        /// Left/right cabin extents measured from the driver eye in vehicle-local X. EyeLocal is
        /// authored at the left seat, so the left wall sits close to the camera and the right side
        /// stretches across the rest of the cab; clamping keeps unusual model bounds sane.
        /// </summary>
        private static void HeavyExtents(VehicleSpec spec, out float left, out float right)
        {
            float le = -0.62f, re = 1.70f;
            if (spec != null && spec.Width > 1.0f)
            {
                float l = spec.BoundsMin.x - spec.EyeLocal.x;
                float r = spec.BoundsMax.x - spec.EyeLocal.x;
                if (l < -0.25f) le = l;
                if (r > 0.60f) re = r;
            }
            left = -Mathf.Clamp(-le, 0.60f, 0.74f);
            right = Mathf.Clamp(re, 1.25f, 2.05f);
        }

        private static CockpitVisual CreateHeavyVisual(Transform vehicleRoot, VehicleSpec spec, string rootName)
        {
            CockpitVisual vis = new CockpitVisual();
            vis.IsCab = true;
            vis.MaxSpeedKmh = spec != null ? spec.BaseMaxSpeed * 3.6f : 90f;
            vis.IdleRpm = spec != null ? spec.IdleRpm : 650f;
            vis.RedlineRpm = spec != null ? spec.RedlineRpm : 2800f;

            GameObject root = new GameObject(rootName);
            root.transform.SetParent(vehicleRoot, false);
            root.transform.localPosition = spec != null ? spec.EyeLocal : Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            vis.Root = root;

            EnsureHeavyMaterials();
            EnsureScreen(vis.MaxSpeedKmh, false);
            vis.BindLcd(s_riderLcd);
            if (s_riderLcd != null)
                s_riderLcd.UpdateFromCockpit(0f, vis.IdleRpm, "N", true);
            return vis;
        }

        // ------------------------------------------------------------------------------------
        // Cabin shell: panoramic frame, closed dash/footwell and left-side door
        // ------------------------------------------------------------------------------------

        private static void BuildHeavyShell(Transform root, float left, float right, bool truck)
        {
            float mid = (left + right) * 0.5f;
            float width = right - left;
            float wallL = left + 0.028f;
            float wallR = right - 0.028f;

            // Windshield perimeter: low cowl, pillars at the outer extremes and a high header so
            // the default 62 degree view stays completely open above the dashboard.
            AddRoundedBox(root, "HeavyCowl", new Vector3(mid, -0.342f, 0.940f), Quaternion.Euler(5f, 0f, 0f),
                width, 0.070f, 0.085f, 0.025f, 0.010f, s_satinBlack);
            AddRoundedBox(root, "HeavyHeader", new Vector3(mid, 0.755f, 0.935f), Quaternion.identity,
                width, 0.055f, 0.075f, 0.022f, 0.009f, s_satinBlack);
            AddRoundedBox(root, "HeavyRoof", new Vector3(mid, 0.768f, 0.025f), Quaternion.identity,
                Mathf.Max(1.0f, width - 0.02f), 0.035f, 1.86f, 0.020f, 0.008f, s_charcoal);

            for (int side = -1; side <= 1; side += 2)
            {
                float wallX = side < 0 ? wallL : wallR;
                float innerX = wallX - side * 0.025f;
                float pilX = side < 0 ? left + 0.040f : right - 0.040f;
                float footX = side < 0 ? left + 0.036f : right - 0.040f;

                AddRoundedBox(root, "HeavyAPillar", new Vector3(pilX, 0.208f, 0.922f),
                    Quaternion.Euler(0f, side * -2.5f, side * 3.0f),
                    0.050f, 1.105f, 0.060f, 0.018f, 0.008f, s_satinBlack);
                AddRoundedBox(root, "HeavyPillarFoot", new Vector3(footX, -0.315f, 0.918f),
                    Quaternion.identity, 0.100f, 0.090f, 0.095f, 0.028f, 0.010f, s_satinBlack);
                AddRoundedBox(root, "HeavyRoofCorner", new Vector3(pilX, 0.752f, 0.900f),
                    Quaternion.identity, 0.100f, 0.070f, 0.090f, 0.020f, 0.008f, s_satinBlack);
                // Roof rail and side sill run past the B pillar so the rounded ends of all
                // three members overlap instead of meeting at a bevel-only butt joint.
                AddRoundedBox(root, "HeavyRoofRail", new Vector3(wallX, 0.754f, 0.375f),
                    Quaternion.identity, 0.065f, 0.055f, 1.14f, 0.020f, 0.008f, s_satinBlack);
                AddRoundedBox(root, "HeavySideSill", new Vector3(wallX, -0.330f, 0.375f),
                    Quaternion.identity, 0.065f, 0.045f, 1.15f, 0.020f, 0.008f, s_satinBlack);
                // B pillar extends into both the roof slab (top) and the side sill (bottom),
                // so no visible gap opens up after the edge bevels.
                AddRoundedBox(root, "HeavyBPillar", new Vector3(wallX, 0.208f, -0.100f),
                    Quaternion.identity, 0.055f, 1.113f, 0.065f, 0.020f, 0.008f, s_satinBlack);
                AddRoundedBox(root, "HeavyDoorLower", new Vector3(wallX, -0.705f, 0.360f),
                    Quaternion.identity, 0.050f, 0.73f, 1.12f, 0.020f, 0.008f, s_charcoal);
                AddRoundedBox(root, "HeavyDoorCard", new Vector3(innerX - side * 0.008f, -0.555f, 0.400f),
                    Quaternion.identity, 0.016f, 0.28f, 0.76f, 0.030f, 0.004f, s_charcoal);

                // Rear lower quarter panel and sill extension tie the door lower to the rear
                // bulkhead; above the beltline stays open as the side window.
                AddRoundedBox(root, "HeavyRearQuarter", new Vector3(wallX, -0.690f, -0.415f),
                    Quaternion.identity, 0.065f, 0.780f, 0.650f, 0.026f, 0.009f, s_charcoal);
                AddRoundedBox(root, "HeavyRearSideSill", new Vector3(wallX, -0.330f, -0.415f),
                    Quaternion.identity, 0.065f, 0.045f, 0.650f, 0.020f, 0.008f, s_satinBlack);
                // Slim satin pull bar on the door card; reads as a grab handle without a bright slab.
                AddRoundedBox(root, "HeavyDoorPull",
                    new Vector3(innerX - side * 0.020f, -0.455f, 0.610f), Quaternion.identity,
                    0.018f, 0.020f, 0.200f, 0.008f, 0.003f, HeavyAlu);
            }

            // Low-luminance ambient line along the cowl base, biased right toward the open side.
            float lineW = Mathf.Min(width - 0.16f, 1.85f);
            float lineMinX = left + lineW * 0.5f + 0.06f;
            float lineMaxX = right - lineW * 0.5f - 0.06f;
            float lineX = Mathf.Clamp(0.28f, lineMinX, Mathf.Max(lineMinX, lineMaxX));
            AddRoundedBox(root, "HeavyAmbientLine", new Vector3(lineX, -0.304f, 0.928f),
                Quaternion.Euler(5f, 0f, 0f), lineW, 0.0045f, 0.006f, 0.0020f, 0.0008f, HeavyAccent);

            // Full-proportion single wiper (~63 cm blade) parked low along the bottom of the
            // right-hand glass. On the truck the blade sweeps left across the clear lower-right
            // pane (its parked sight line sits just above the telemetry pod). On the bus it sits
            // right of the taller route terminal so the blade is never cut in half behind the pod.
            float hubX = truck
                ? 0.84f
                : Mathf.Min(Mathf.Max(right - 0.215f, 1.49f), right - 0.20f);
            AddRoundedBox(root, "HeavyWiperMount", new Vector3(hubX, -0.300f, 0.922f),
                Quaternion.Euler(5f, 0f, 0f), 0.064f, 0.030f, 0.050f, 0.014f, 0.006f, s_satinBlack);
            AddCylinder(root, "HeavyWiperHub", new Vector3(hubX, -0.300f, 0.946f),
                new Vector3(hubX, -0.300f, 0.912f), 0.0185f, s_satinBlack);
            AddCylinder(root, "HeavyWiperHubCap", new Vector3(hubX, -0.300f, 0.912f),
                new Vector3(hubX, -0.300f, 0.905f), 0.0085f, HeavyAlu);
            AddCylinder(root, "HeavyWiperArm", new Vector3(hubX - 0.004f, -0.294f, 0.915f),
                new Vector3(hubX - 0.550f, -0.289f, 0.938f), 0.0034f, s_satinBlack);
            AddCylinder(root, "HeavyWiperBlade", new Vector3(hubX + 0.060f, -0.2885f, 0.937f),
                new Vector3(hubX - 0.575f, -0.287f, 0.943f), 0.0028f, s_rubber);
            AddSphere(root, "HeavyWiperJoint", new Vector3(hubX - 0.550f, -0.2885f, 0.9375f),
                0.012f, s_satinBlack, 0.8f);

            // Dashboard deck: bridges the cowl to the cabin and leaves z < 0.74 clear for the
            // steering wheel and column. Closed firewall/floor below never expose the road.
            AddRoundedBox(root, "HeavyDashDeck", new Vector3(mid, -0.407f, 0.860f), Quaternion.Euler(-3f, 0f, 0f),
                Mathf.Max(1.0f, width - 0.02f), 0.075f, 0.250f, 0.030f, 0.012f, s_satinBlack);
            AddRoundedBox(root, "HeavyFirewall", new Vector3(mid, -0.940f, 0.770f), Quaternion.identity,
                width, 1.04f, 0.080f, 0.045f, 0.018f, s_satinBlack);
            AddRoundedBox(root, "HeavyFloor", new Vector3(mid, -1.080f, 0.005f), Quaternion.identity,
                Mathf.Max(1.0f, width - 0.02f), 0.040f, 1.610f, 0.030f, 0.012f, s_rubber);

            // Rear bulkhead closes the cab behind the driver.  It sits 0.68 m behind the eye so
            // looking back never reaches into the 0.5 m near-clip hole, and it joins the roof,
            // floor and rear quarter panels into one sealed shell.
            float rearW = Mathf.Max(1.0f, width - 0.04f);
            AddRoundedBox(root, "HeavyRearBulkhead", new Vector3(mid, -0.154f, -0.720f), Quaternion.identity,
                rearW, 1.832f, 0.070f, 0.040f, 0.014f, s_charcoal);
            float rearWinW = Mathf.Min(Mathf.Max(0.86f, rearW * 0.62f), 1.46f);
            AddRoundedBox(root, "HeavyRearWindowFrame", new Vector3(mid, 0.215f, -0.677f), Quaternion.identity,
                rearWinW + 0.060f, 0.510f, 0.018f, 0.045f, 0.008f, s_satinBlack);
            AddRoundedBox(root, "HeavyRearWindow", new Vector3(mid, 0.215f, -0.671f), Quaternion.identity,
                rearWinW, 0.450f, 0.012f, 0.036f, 0.004f, s_glass);
            AddRoundedBox(root, "HeavyRearTrim", new Vector3(mid, -0.305f, -0.683f), Quaternion.identity,
                Mathf.Max(0.50f, rearWinW - 0.10f), 0.010f, 0.014f, 0.0035f, 0.0012f, HeavyAlu);

            float pfLeft = Mathf.Max(left + 0.08f, -0.50f);
            float pfRight = Mathf.Min(right - 0.10f, 0.95f);
            if (pfRight - pfLeft < 0.70f)
            {
                pfLeft = mid - 0.40f;
                pfRight = mid + 0.40f;
            }
            float pfW = pfRight - pfLeft;
            float pfCx = (pfLeft + pfRight) * 0.5f;
            AddRoundedBox(root, "HeavyLowerFascia", new Vector3(pfCx, -0.700f, 0.718f), Quaternion.identity,
                pfW, 0.42f, 0.026f, 0.030f, 0.010f, s_charcoal);
            AddRoundedBox(root, "HeavyLowerTrim", new Vector3(pfCx, -0.494f, 0.704f), Quaternion.identity,
                Mathf.Max(0.30f, pfW - 0.12f), 0.008f, 0.012f, 0.003f, 0.001f, HeavyAlu);

            float ventOff = Mathf.Min(0.40f, Mathf.Max(0.18f, pfW * 0.31f));
            for (int side = -1; side <= 1; side += 2)
            {
                for (int i = 0; i < 3; i++)
                {
                    AddRoundedBox(root, "HeavyFasciaVent",
                        new Vector3(pfCx + side * ventOff, -0.640f - i * 0.030f, 0.701f),
                        Quaternion.identity, 0.220f, 0.008f, 0.008f, 0.003f, 0.001f, s_satinBlack);
                }
            }

            BuildHeavyPedals(root);

            if (truck)
            {
                // Cab assist handle bolted to the left A-pillar: slim satin bar, rubber grip and
                // two angled stand-offs that disappear into the pillar so it never floats.
                float ghX = left + 0.072f, ghZ = 0.868f;
                AddCylinder(root, "TruckGrabHandle",
                    new Vector3(ghX, -0.100f, ghZ),
                    new Vector3(ghX, 0.260f, ghZ), 0.0135f, s_charcoal);
                AddCylinder(root, "TruckGrabHandleGrip",
                    new Vector3(ghX, -0.030f, ghZ),
                    new Vector3(ghX, 0.190f, ghZ), 0.0165f, s_rubber);
                AddSphere(root, "TruckGrabHandleCap", new Vector3(ghX, -0.100f, ghZ),
                    0.030f, s_charcoal, 0.80f);
                AddCylinder(root, "TruckGrabBracketTop",
                    new Vector3(ghX, 0.245f, ghZ),
                    new Vector3(left + 0.044f, 0.245f, 0.906f), 0.0095f, HeavyAlu);
                AddCylinder(root, "TruckGrabBracketBottom",
                    new Vector3(ghX, -0.085f, ghZ),
                    new Vector3(left + 0.044f, -0.085f, 0.906f), 0.0095f, HeavyAlu);
            }
        }

        private static void BuildHeavyPedals(Transform root)
        {
            float brakeX = -0.115f, gasX = 0.105f;

            GameObject brake = HeavyGroup(root, "HeavyBrakePedalRig",
                new Vector3(brakeX, -0.975f, 0.345f), Quaternion.Euler(66f, -3f, 0f));
            AddRoundedBox(brake.transform, "HeavyBrakePedal", Vector3.zero, Quaternion.identity,
                0.120f, 0.220f, 0.024f, 0.022f, 0.008f, s_satinBlack);
            AddRoundedBox(brake.transform, "HeavyBrakeHinge", new Vector3(0f, 0.112f, -0.010f),
                Quaternion.identity, 0.112f, 0.012f, 0.014f, 0.004f, 0.0015f, HeavyAlu);
            for (int i = 0; i < 3; i++)
            {
                AddRoundedBox(brake.transform, "HeavyBrakeRib",
                    new Vector3(0f, -0.060f + i * 0.048f, -0.014f), Quaternion.identity,
                    0.096f, 0.012f, 0.006f, 0.005f, 0.002f, s_rubber);
            }
            AddRoundedBox(root, "HeavyBrakePedestal", new Vector3(brakeX, -0.995f, 0.430f),
                Quaternion.Euler(-18f, 0f, 0f), 0.080f, 0.120f, 0.060f, 0.020f, 0.008f, s_satinBlack);

            GameObject gas = HeavyGroup(root, "HeavyGasPedalRig",
                new Vector3(gasX, -0.985f, 0.345f), Quaternion.Euler(54f, 2f, 0f));
            AddRoundedBox(gas.transform, "HeavyGasPedal", Vector3.zero, Quaternion.identity,
                0.082f, 0.240f, 0.020f, 0.018f, 0.006f, s_charcoal);
            AddRoundedBox(gas.transform, "HeavyGasHinge", new Vector3(0f, 0.120f, -0.009f),
                Quaternion.identity, 0.074f, 0.011f, 0.012f, 0.0035f, 0.0012f, HeavyAlu);
            for (int i = 0; i < 4; i++)
            {
                AddRoundedBox(gas.transform, "HeavyGasRib",
                    new Vector3(0f, -0.072f + i * 0.046f, -0.012f), Quaternion.identity,
                    0.060f, 0.010f, 0.005f, 0.004f, 0.0015f, s_rubber);
            }
            AddRoundedBox(root, "HeavyGasPedestal", new Vector3(gasX, -1.005f, 0.455f),
                Quaternion.Euler(-10f, 2f, 0f), 0.058f, 0.085f, 0.050f, 0.017f, 0.006f, s_satinBlack);

            GameObject rest = HeavyGroup(root, "HeavyFootrestRig",
                new Vector3(-0.330f, -1.000f, 0.300f), Quaternion.Euler(60f, -4f, 0f));
            AddRoundedBox(rest.transform, "HeavyFootrest", Vector3.zero, Quaternion.identity,
                0.165f, 0.230f, 0.022f, 0.030f, 0.008f, s_satinBlack);
            for (int i = 0; i < 3; i++)
            {
                AddRoundedBox(rest.transform, "HeavyFootrestRib",
                    new Vector3(0f, -0.055f + i * 0.055f, -0.013f), Quaternion.identity,
                    0.130f, 0.011f, 0.006f, 0.0045f, 0.0018f, HeavyKey);
            }
            AddRoundedBox(root, "HeavyFootrestSupport", new Vector3(-0.330f, -1.030f, 0.390f),
                Quaternion.Euler(-12f, -4f, 0f), 0.120f, 0.080f, 0.050f, 0.015f, 0.006f, s_satinBlack);
        }

        // ------------------------------------------------------------------------------------
        // Dashboard instruments, steering wheel, vents and keys
        // ------------------------------------------------------------------------------------

        private static GameObject BuildHeavyCluster(Transform root, Vector3 pos, float tilt,
            float housingW, float housingH, float housingD, float screenW)
        {
            GameObject pod = HeavyGroup(root, "HeavyCluster", pos, Quaternion.Euler(tilt, 0f, 0f));
            float screenH = screenW / 1.488f;
            float bezelW = housingW - 0.028f;
            float bezelH = screenH + 0.010f;
            AddRoundedBox(pod.transform, "HeavyClusterHousing", Vector3.zero, Quaternion.identity,
                housingW, housingH, housingD, 0.026f, 0.012f, s_charcoal);
            AddRoundedBox(pod.transform, "HeavyClusterBezel",
                new Vector3(0f, 0f, -housingD * 0.5f - 0.002f), Quaternion.identity,
                bezelW, bezelH, 0.006f, 0.014f, 0.0028f, s_satinBlack);
            Mesh screenMesh = GetRoundedPrismMesh(screenW, screenH, 0.0025f, 0.010f, 0.0006f);
            AddMeshObject(pod.transform, "HeavyClusterScreen", screenMesh,
                new Vector3(0f, 0f, -housingD * 0.5f - 0.0055f), Quaternion.identity, s_screen);
            return pod;
        }

        private static GameObject BuildHeavySteeringWheel(Transform root, CockpitVisual vis,
            Vector3 center, float tilt, float rimRadius, float tubeRadius,
            float spokeWidth, float spokeThickness, Vector3 hubSize)
        {
            // Fixed, tilted wheel frame; the child spin transform rotates about its local Z axle.
            GameObject rig = HeavyGroup(root, "HeavySteerRig", center, Quaternion.Euler(tilt, 0f, 0f));
            GameObject spin = HeavyGroup(rig.transform, "HeavySteerWheel", Vector3.zero, Quaternion.identity);
            vis.CabSteerWheel = spin.transform;

            Mesh rimMesh = GetTorusMesh(rimRadius, tubeRadius, 48, 10);
            AddMeshObject(spin.transform, "HeavySteerRim", rimMesh, Vector3.zero, Quaternion.identity, s_rubber);

            // Three restrained spokes: left/right slightly below horizontal plus a down spoke.
            float[] angles = new float[] { 0f, 180f, 270f };
            float innerR = Mathf.Max(hubSize.x, hubSize.y) * 0.42f;
            float outerR = rimRadius - tubeRadius * 0.35f;
            float spokeLen = Mathf.Max(0.06f, outerR - innerR);
            float spokeMid = (outerR + innerR) * 0.5f;
            for (int i = 0; i < angles.Length; i++)
            {
                float a = angles[i] * Mathf.Deg2Rad;
                Vector3 p = new Vector3(Mathf.Cos(a) * spokeMid, Mathf.Sin(a) * spokeMid, 0.004f);
                AddRoundedBox(spin.transform, "HeavySteerSpoke", p,
                    Quaternion.Euler(0f, 0f, angles[i]),
                    spokeLen, spokeWidth, spokeThickness, spokeWidth * 0.36f, spokeThickness * 0.30f, s_satinBlack);
            }

            // Compact hub with a thin satin inlay; no oversized airbag dome.
            AddRoundedBox(spin.transform, "HeavySteerHub", new Vector3(0f, 0f, -0.008f),
                Quaternion.identity, hubSize.x, hubSize.y, hubSize.z, hubSize.x * 0.36f, hubSize.z * 0.30f, s_charcoal);
            AddRoundedBox(spin.transform, "HeavySteerHubInlay", new Vector3(0f, 0f, -0.008f - hubSize.z * 0.5f - 0.001f),
                Quaternion.identity, hubSize.x * 0.46f, hubSize.y * 0.12f, 0.005f, 0.0025f, 0.0010f, HeavyAlu);

            // Column and collar stay fixed behind the rotating wheel and disappear into the firewall.
            AddCylinder(rig.transform, "HeavySteerColumn", new Vector3(0f, 0f, 0.030f),
                new Vector3(0f, 0f, 0.235f), 0.038f, s_satinBlack);
            AddCylinder(rig.transform, "HeavySteerColumnCollar", new Vector3(0f, 0f, 0.032f),
                new Vector3(0f, 0f, 0.060f), 0.050f, s_charcoal);

            // Short indicator / wiper stalks behind the rim.
            for (int side = -1; side <= 1; side += 2)
            {
                AddRoundedBox(rig.transform, "HeavySteerStalk",
                    new Vector3(side * 0.115f, 0.010f, 0.088f),
                    Quaternion.Euler(0f, side * -12f, side * -6f),
                    0.110f, 0.024f, 0.032f, 0.011f, 0.005f, s_satinBlack);
                AddRoundedBox(rig.transform, "HeavySteerStalkTip",
                    new Vector3(side * 0.162f, 0.010f, 0.098f),
                    Quaternion.Euler(0f, side * -12f, side * -6f),
                    0.014f, 0.020f, 0.024f, 0.006f, 0.0025f, HeavyKey);
            }
            return rig;
        }

        private static GameObject BuildHeavyVent(Transform root, string name, Vector3 pos, Quaternion rot,
            float w, float h)
        {
            GameObject vent = HeavyGroup(root, name, pos, rot);
            AddRoundedBox(vent.transform, "Housing", Vector3.zero, Quaternion.identity,
                w, h, 0.032f, 0.020f, 0.008f, s_satinBlack);
            for (int s = 0; s < 3; s++)
            {
                AddRoundedBox(vent.transform, "Slat",
                    new Vector3(0f, -h * 0.25f + s * h * 0.25f, -0.0170f),
                    Quaternion.identity, w * 0.78f, h * 0.075f, 0.004f, h * 0.03f, 0.0012f, s_charcoal);
            }
            return vent;
        }

        private static void AddHeavyKey(Transform parent, string name, Vector3 pos, Quaternion rot,
            float w, float h, Material mat, bool led, Material ledMat)
        {
            AddRoundedBox(parent, name, pos, rot, w, h, 0.010f, Mathf.Min(w, h) * 0.24f, 0.002f, mat);
            if (led && ledMat != null)
            {
                AddRoundedBox(parent, name + "Led",
                    pos + rot * new Vector3(-w * 0.12f, h * 0.18f, -0.0054f),
                    rot, w * 0.44f, h * 0.18f, 0.0015f, h * 0.05f, 0.0004f, ledMat);
            }
        }

        // ------------------------------------------------------------------------------------
        // Cached smooth torus (steering wheel rims and cup-holder ring)
        // ------------------------------------------------------------------------------------

        private static Mesh GetTorusMesh(float majorR, float tubeR, int majorSeg, int minorSeg)
        {
            string key = string.Format(CultureInfo.InvariantCulture, "tor_{0:F4}_{1:F4}_{2}_{3}",
                majorR, tubeR, majorSeg, minorSeg);
            Mesh mesh;
            if (s_meshes.TryGetValue(key, out mesh) && mesh != null) return mesh;

            int count = majorSeg * minorSeg;
            Vector3[] verts = new Vector3[count];
            Vector3[] norms = new Vector3[count];
            Vector2[] uvs = new Vector2[count];
            for (int i = 0; i < majorSeg; i++)
            {
                float a = 2f * Mathf.PI * i / majorSeg;
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                for (int j = 0; j < minorSeg; j++)
                {
                    float b = 2f * Mathf.PI * j / minorSeg;
                    float cb = Mathf.Cos(b), sb = Mathf.Sin(b);
                    float rr = majorR + tubeR * cb;
                    int idx = i * minorSeg + j;
                    verts[idx] = new Vector3(rr * ca, rr * sa, tubeR * sb);
                    norms[idx] = new Vector3(cb * ca, cb * sa, sb).normalized;
                    uvs[idx] = new Vector2(i / (float)majorSeg, j / (float)minorSeg);
                }
            }

            int[] tris = new int[count * 6];
            int t = 0;
            for (int i = 0; i < majorSeg; i++)
            {
                int i1 = (i + 1) % majorSeg;
                for (int j = 0; j < minorSeg; j++)
                {
                    int j1 = (j + 1) % minorSeg;
                    int a0 = i * minorSeg + j;
                    int a1 = i1 * minorSeg + j;
                    int b0 = i * minorSeg + j1;
                    int b1 = i1 * minorSeg + j1;
                    tris[t++] = a0; tris[t++] = a1; tris[t++] = b0;
                    tris[t++] = a1; tris[t++] = b1; tris[t++] = b0;
                }
            }

            mesh = new Mesh();
            mesh.name = "RiderTorus";
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            s_meshes[key] = mesh;
            return mesh;
        }
    }
}
