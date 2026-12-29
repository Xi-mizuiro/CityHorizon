using UnityEngine;

namespace CityHorizon
{
    internal static partial class RiderCockpitBuilder
    {
        /// <summary>
        /// Low-floor city bus cab: left-hand driver position with a full-width panoramic glass,
        /// a low sweeping charcoal dashboard, a large thin-rim 20 degree wheel, the main LCD
        /// tucked behind the wheel, and a small route/fare terminal on the right deck.
        /// </summary>
        internal static CockpitVisual BuildBus(Transform vehicleRoot, VehicleSpec spec)
        {
            CockpitVisual vis = CreateHeavyVisual(vehicleRoot, spec, "BusCockpitOverlay");
            float left, right;
            HeavyExtents(spec, out left, out right);

            BuildHeavyShell(vis.Root.transform, left, right, false);

            // Main instrument pod, low behind the wheel; its top sits below the clear sight line.
            BuildHeavyCluster(vis.Root.transform, new Vector3(0.020f, -0.310f, 0.835f), 16f,
                0.256f, 0.156f, 0.060f, 0.200f);

            // Large, low-angled bus steering wheel; enters the frame only from the bottom.
            BuildHeavySteeringWheel(vis.Root.transform, vis,
                new Vector3(0f, -0.430f, 0.668f), 20f,
                0.222f, 0.015f, 0.036f, 0.022f, new Vector3(0.105f, 0.095f, 0.048f));

            // Left air vent on the lower dashboard wing; outboard of the cluster at normal view.
            BuildHeavyVent(vis.Root.transform, "BusLeftVent",
                new Vector3(-0.400f, -0.335f, 0.845f), Quaternion.Euler(14f, -12f, 0f),
                0.130f, 0.085f);

            // Small route / ticket terminal on the right deck, turned toward the driver. Its
            // compact housing sits on the deck with the screen and D/N/R keys clear of the top.
            GameObject route = HeavyGroup(vis.Root.transform, "BusRoutePod",
                new Vector3(0.600f, -0.319f, 0.825f), Quaternion.Euler(15f, 22f, 0f));
            AddRoundedBox(route.transform, "BusRouteHousing", Vector3.zero, Quaternion.identity,
                0.270f, 0.152f, 0.052f, 0.030f, 0.013f, s_charcoal);
            AddRoundedBox(route.transform, "BusRouteBezel", new Vector3(0f, 0.016f, -0.029f),
                Quaternion.identity, 0.236f, 0.113f, 0.006f, 0.015f, 0.0028f, s_satinBlack);
            Mesh routeMesh = GetRoundedPrismMesh(0.205f, 0.1025f, 0.0025f, 0.008f, 0.0006f);
            Material routeMat = s_heavyRouteScreen != null ? s_heavyRouteScreen : s_screen;
            AddMeshObject(route.transform, "BusRouteScreen", routeMesh,
                new Vector3(0f, 0.016f, -0.0325f), Quaternion.identity, routeMat);
            AddRoundedBox(route.transform, "BusRouteBrow", new Vector3(0f, 0.0695f, -0.032f),
                Quaternion.identity, 0.214f, 0.0045f, 0.010f, 0.0020f, 0.0008f, HeavyAlu);

            // D / N / R buttons under the display; only the active-range lamp is lit.
            for (int i = 0; i < 3; i++)
            {
                float kx = -0.044f + i * 0.044f;
                AddHeavyKey(route.transform, "BusRangeKey", new Vector3(kx, -0.0535f, -0.0315f),
                    Quaternion.identity, 0.032f, 0.017f, HeavyKey, i == 0, HeavyAccent);
            }

            // Fare box / card reader on the far-right deck; seen only when looking across the cab.
            GameObject fare = HeavyGroup(vis.Root.transform, "BusFareUnit",
                new Vector3(0.980f, -0.330f, 0.810f), Quaternion.Euler(0f, -28f, 0f));
            AddRoundedBox(fare.transform, "BusFareBody", Vector3.zero, Quaternion.identity,
                0.115f, 0.105f, 0.115f, 0.026f, 0.010f, s_charcoal);
            AddRoundedBox(fare.transform, "BusFareTop", new Vector3(0f, 0.056f, 0f), Quaternion.identity,
                0.085f, 0.012f, 0.085f, 0.018f, 0.005f, s_satinBlack);
            AddRoundedBox(fare.transform, "BusFareSlot", new Vector3(0f, 0.063f, 0f), Quaternion.identity,
                0.050f, 0.005f, 0.022f, 0.008f, 0.002f, s_rubber);
            AddRoundedBox(fare.transform, "BusFarePad", new Vector3(0f, 0.012f, -0.061f), Quaternion.identity,
                0.072f, 0.052f, 0.008f, 0.016f, 0.003f, HeavyKey);
            AddRoundedBox(fare.transform, "BusFarePadLed", new Vector3(0f, 0.044f, -0.062f), Quaternion.identity,
                0.048f, 0.006f, 0.004f, 0.002f, 0.001f, HeavyAccent);

            return vis;
        }
    }
}
