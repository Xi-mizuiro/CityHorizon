using UnityEngine;

namespace CityHorizon
{
    internal static partial class RiderCockpitBuilder
    {
        /// <summary>
        /// Modern flat-nose truck cab: left-hand driver position, panoramic windshield, a slightly
        /// deeper charcoal dashboard with mechanical cues: a bigger 25 degree steering wheel, low
        /// LCD with a segmented telemetry pod, physical rocker bank, park-brake valve and cup holder.
        /// </summary>
        internal static CockpitVisual BuildTruck(Transform vehicleRoot, VehicleSpec spec)
        {
            CockpitVisual vis = CreateHeavyVisual(vehicleRoot, spec, "TruckCockpitOverlay");
            float left, right;
            HeavyExtents(spec, out left, out right);

            BuildHeavyShell(vis.Root.transform, left, right, true);

            // Main instrument pod, low behind the wheel.
            BuildHeavyCluster(vis.Root.transform, new Vector3(0.015f, -0.313f, 0.850f), 14f,
                0.270f, 0.156f, 0.065f, 0.200f);

            // Bigger, thicker-rim truck wheel; the top rim stays below the -15 degree sight line.
            BuildHeavySteeringWheel(vis.Root.transform, vis,
                new Vector3(0f, -0.452f, 0.678f), 25f,
                0.238f, 0.016f, 0.040f, 0.024f, new Vector3(0.112f, 0.100f, 0.050f));

            // Left dashboard air vent.
            BuildHeavyVent(vis.Root.transform, "TruckLeftVent",
                new Vector3(-0.400f, -0.335f, 0.845f), Quaternion.Euler(14f, -12f, 0f),
                0.130f, 0.085f);

            // Segmentation / air-pressure telemetry pod to the right of the cluster.
            GameObject tel = HeavyGroup(vis.Root.transform, "TruckTelemetryPod",
                new Vector3(0.292f, -0.337f, 0.845f), Quaternion.Euler(14f, 12f, 0f));
            AddRoundedBox(tel.transform, "TruckTelemetryHousing", Vector3.zero, Quaternion.identity,
                0.175f, 0.100f, 0.045f, 0.020f, 0.009f, s_charcoal);
            AddRoundedBox(tel.transform, "TruckTelemetryBezel", new Vector3(0f, 0.003f, -0.0235f),
                Quaternion.identity, 0.152f, 0.077f, 0.006f, 0.012f, 0.0025f, s_satinBlack);
            Mesh telMesh = GetRoundedPrismMesh(0.138f, 0.069f, 0.0022f, 0.006f, 0.0005f);
            Material telMat = s_heavyTelemetryScreen != null ? s_heavyTelemetryScreen
                : (s_heavyRouteScreen != null ? s_heavyRouteScreen : s_screen);
            AddMeshObject(tel.transform, "TruckTelemetryScreen", telMesh,
                new Vector3(0f, 0.003f, -0.0280f), Quaternion.identity, telMat);
            AddRoundedBox(tel.transform, "TruckTelemetryBrow", new Vector3(0f, 0.042f, -0.0285f),
                Quaternion.identity, 0.155f, 0.0045f, 0.010f, 0.0020f, 0.0008f, HeavyAlu);

            // Physical switch deck: raised charcoal plate recessed into the top of the dash.
            GameObject panel = HeavyGroup(vis.Root.transform, "TruckSwitchPanel",
                new Vector3(0.580f, -0.377f, 0.805f), Quaternion.Euler(-7f, 0f, 0f));
            AddRoundedBox(panel.transform, "TruckSwitchPlate", Vector3.zero, Quaternion.Euler(90f, 0f, 0f),
                0.400f, 0.210f, 0.028f, 0.030f, 0.010f, s_charcoal);
            AddRoundedBox(panel.transform, "TruckSwitchTrim", new Vector3(0f, 0.0155f, 0.094f),
                Quaternion.Euler(90f, 0f, 0f), 0.360f, 0.006f, 0.004f, 0.002f, 0.0008f, HeavyAlu);

            float[] colX = new float[] { -0.155f, -0.090f, -0.025f, 0.040f };
            float[] rowZ = new float[] { -0.045f, 0.010f };
            for (int r = 0; r < 2; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    bool lit = (r == 0 && c == 0) || (r == 0 && c == 3) || (r == 1 && c == 1) || (r == 1 && c == 3);
                    Material ledMat = (r == 1 && c == 3) ? HeavyRed
                        : ((r == 1 && c == 1) ? HeavyAmber : HeavyAccent);
                    AddHeavyKey(panel.transform, "TruckRocker",
                        new Vector3(colX[c], 0.019f, rowZ[r]), Quaternion.Euler(90f, 0f, 0f),
                        0.040f, 0.022f, HeavyKey, lit, ledMat);
                }
            }

            // Park-brake valve: yellow pull knob on a short stem, classic truck mechanical cue.
            AddCylinder(panel.transform, "TruckParkBrakeBase", new Vector3(0.140f, 0.014f, -0.015f),
                new Vector3(0.140f, 0.032f, -0.015f), 0.026f, s_satinBlack);
            AddCylinder(panel.transform, "TruckParkBrakeStem", new Vector3(0.140f, 0.032f, -0.015f),
                new Vector3(0.140f, 0.054f, -0.015f), 0.009f, HeavyAlu);
            AddCylinder(panel.transform, "TruckParkBrakeKnob", new Vector3(0.140f, 0.052f, -0.015f),
                new Vector3(0.140f, 0.076f, -0.015f), 0.0235f, s_heavyYellow != null ? s_heavyYellow : HeavyAmber);
            AddSphere(panel.transform, "TruckParkBrakeKnobCap", new Vector3(0.140f, 0.076f, -0.015f),
                0.047f, s_heavyYellow != null ? s_heavyYellow : HeavyAmber, 0.32f);

            // Cup holder ring on the deck edge.
            float cupX = 0.940f, cupZ = 0.790f;
            AddCylinder(vis.Root.transform, "TruckCupWell", new Vector3(cupX, -0.372f, cupZ),
                new Vector3(cupX, -0.350f, cupZ), 0.039f, s_rubber);
            Mesh ringMesh = GetTorusMesh(0.048f, 0.0065f, 32, 8);
            AddMeshObject(vis.Root.transform, "TruckCupRing", ringMesh,
                new Vector3(cupX, -0.349f, cupZ), Quaternion.Euler(90f, 0f, 0f), s_satinBlack);

            // Far-right vent completes the wide deck when the player glances across the cab.
            float rvx = Mathf.Min(1.260f, right - 0.280f);
            BuildHeavyVent(vis.Root.transform, "TruckRightVent",
                new Vector3(rvx, -0.335f, 0.845f), Quaternion.Euler(14f, 18f, 0f),
                0.140f, 0.085f);

            return vis;
        }
    }
}