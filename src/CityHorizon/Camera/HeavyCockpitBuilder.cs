using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Simplified modern first-person cab for large road vehicles (bus/truck) and rail stock.
    /// Provides a windshield frame, plain dashboard/console and a single speed display — no car
    /// steering wheel. Shares the eye-local layout and cached geometry helpers with the rider
    /// builder so everything stays beyond the 0.5 m driving near plane.
    /// </summary>
    internal static partial class RiderCockpitBuilder
    {
        public static CockpitVisual BuildHeavy(Transform vehicleRoot, VehicleSpec spec)
        {
            CockpitVisual vis = new CockpitVisual();
            vis.IsCab = true;
            vis.MaxSpeedKmh = spec != null ? spec.BaseMaxSpeed * 3.6f : 90f;
            vis.IdleRpm = spec != null ? spec.IdleRpm : 650f;
            vis.RedlineRpm = spec != null ? spec.RedlineRpm : 2800f;

            GameObject root = new GameObject("HeavyCockpitOverlay");
            root.transform.SetParent(vehicleRoot, false);
            root.transform.localPosition = spec != null ? spec.EyeLocal : Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            vis.Root = root;

            EnsureMaterials();

            // ---- Dashboard mass + lower firewall (closes the view beneath the console) ----
            AddRoundedBox(root.transform, "CabDashTop", new Vector3(0f, -0.235f, 0.88f),
                Quaternion.Euler(9f, 0f, 0f), 1.46f, 0.105f, 0.42f, 0.045f, 0.020f, s_charcoal);
            AddRoundedBox(root.transform, "CabDashFront", new Vector3(0f, -0.53f, 0.685f),
                Quaternion.Euler(-5f, 0f, 0f), 1.44f, 0.66f, 0.060f, 0.055f, 0.022f, s_satinBlack);
            AddRoundedBox(root.transform, "CabDashCrest", new Vector3(0f, -0.175f, 0.905f),
                Quaternion.Euler(9f, 0f, 0f), 1.38f, 0.020f, 0.055f, 0.010f, 0.004f, s_satinBlack);

            // ---- Console pod, tilted toward the driver, with the shared speed/gear LCD ----
            float tilt = 14f;
            Quaternion podRot = Quaternion.Euler(tilt, 0f, 0f);
            Vector3 podPos = new Vector3(0f, -0.115f, 0.745f);
            GameObject pod = AddRoundedBox(root.transform, "CabConsole", podPos, podRot,
                0.62f, 0.31f, 0.050f, 0.040f, 0.016f, s_charcoal);
            EnsureScreen(vis.MaxSpeedKmh, false);
            const float screenW = 0.27f;
            const float screenH = screenW / 1.488f;
            Mesh screenMesh = GetRoundedPrismMesh(screenW, screenH, 0.0025f, 0.012f, 0.0006f);
            AddMeshObject(pod.transform, "CabScreen", screenMesh,
                new Vector3(0f, 0.060f, -0.0265f), Quaternion.identity, s_screen);
            // Thin trim strip + four soft-key pips below the display.
            AddRoundedBox(pod.transform, "CabScreenLip", new Vector3(0f, -0.047f, -0.0272f),
                Quaternion.identity, 0.10f, 0.004f, 0.004f, 0.0018f, 0.0008f, s_alu);
            for (int i = 0; i < 4; i++)
            {
                AddRoundedBox(pod.transform, "CabKey", new Vector3(-0.09f + i * 0.060f, -0.076f, -0.0270f),
                    Quaternion.identity, 0.040f, 0.016f, 0.006f, 0.007f, 0.002f,
                    i == 0 ? s_alu : s_satinBlack);
            }
            vis.BindLcd(s_riderLcd);
            if (s_riderLcd != null)
                s_riderLcd.UpdateFromCockpit(0f, vis.IdleRpm, "N", true);

            // ---- Side vents and plain control pods (no car steering wheel) ----
            for (int side = -1; side <= 1; side += 2)
            {
                GameObject vent = AddRoundedBox(root.transform, "CabVent",
                    new Vector3(side * 0.49f, -0.188f, 0.775f), podRot,
                    0.20f, 0.105f, 0.032f, 0.022f, 0.009f, s_satinBlack);
                for (int s = 0; s < 3; s++)
                {
                    AddRoundedBox(vent.transform, "VentSlat", new Vector3(0f, -0.026f + s * 0.026f, -0.0170f),
                        Quaternion.identity, 0.155f, 0.008f, 0.004f, 0.003f, 0.001f, s_charcoal);
                }
                AddRoundedBox(root.transform, "CabPodBase",
                    new Vector3(side * 0.38f, -0.238f, 0.700f), podRot,
                    0.16f, 0.055f, 0.070f, 0.022f, 0.010f, s_charcoal);
                AddRoundedBox(root.transform, "CabPodGrip",
                    new Vector3(side * 0.38f, -0.205f, 0.688f), podRot,
                    0.085f, 0.018f, 0.032f, 0.008f, 0.004f, s_alu);
                AddRoundedBox(root.transform, "CabPodLed",
                    new Vector3(side * 0.325f, -0.235f, 0.6655f), podRot,
                    0.014f, 0.008f, 0.004f, 0.003f, 0.0008f, side < 0 ? s_cyan : s_white);
            }

            // ---- Windshield frame: cowl, A-pillars, roof header and side sills ----
            AddRoundedBox(root.transform, "CabCowl", new Vector3(0f, -0.105f, 0.965f),
                Quaternion.Euler(8f, 0f, 0f), 1.52f, 0.085f, 0.24f, 0.040f, 0.018f, s_satinBlack);
            AddRoundedBox(root.transform, "CabHeader", new Vector3(0f, 0.372f, 0.940f),
                Quaternion.identity, 1.36f, 0.095f, 0.105f, 0.040f, 0.016f, s_charcoal);
            for (int side = -1; side <= 1; side += 2)
            {
                AddRoundedBox(root.transform, "CabPillar", new Vector3(side * 0.635f, 0.135f, 0.930f),
                    Quaternion.Euler(0f, side * -4f, side * 9f), 0.070f, 0.520f, 0.075f, 0.026f, 0.012f, s_charcoal);
                AddRoundedBox(root.transform, "CabSill", new Vector3(side * 0.760f, -0.235f, 0.760f),
                    Quaternion.identity, 0.070f, 0.210f, 0.520f, 0.030f, 0.012f, s_satinBlack);
            }

            return vis;
        }
    }
}