using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    public enum VehicleClass
    {
        Car = 0,
        Van = 1,
        Bus = 2,
        Truck = 3,
        Other = 4,
        TwoWheeler = 5,
        Trike = 6,
        Rail = 7
    }

    public enum RailKind
    {
        None = 0,
        Tram = 1,
        Metro = 2,
        Train = 3,
        Monorail = 4,
        CableCar = 5
    }

    public enum EmergencyVehicleKind
    {
        None = 0,
        FireTruck = 1,
        Ambulance = 2,
        PoliceCar = 3
    }

    public class VehicleEntry
    {
        public int Index;
        public VehicleInfo Info;
        public string DisplayName;      // English prefab display name
        public string DisplayNameZh;    // Chinese display name
        public string PrefabName;
        public VehicleClass Class;
        // Deduplicated factory paint palette (original colour channels 0..3), built once per catalog scan.
        public VehiclePaint.Swatch[] PaintPalette;

        // Prebuilt garage search keys (see VehicleSearch.Prepare).
        internal string SearchZh;
        internal string SearchEn;
        internal string SearchPinyin;
        internal string SearchPinyinAlt;
        internal string SearchInitials;

        public string LocalName
        {
            get { return I18n.IsChinese && !string.IsNullOrEmpty(DisplayNameZh) ? DisplayNameZh : DisplayName; }
        }
    }

    public class VehicleSpec
    {
        public VehicleInfo Info;
        public string DisplayName;
        public string DisplayNameZh;
        public VehicleClass Class;

        public string LocalName
        {
            get { return I18n.IsChinese && !string.IsNullOrEmpty(DisplayNameZh) ? DisplayNameZh : DisplayName; }
        }

        // Geometry (local space, +Z forward, +Y up, origin at ground center)
        public Vector3 BoundsMin;
        public Vector3 BoundsMax;
        public Vector3 BoundsCenter;
        public float Length;
        public float Width;
        public float Height;
        public float HalfLength;
        public float HalfWidth;

        // Wheels: front axle entries first, then the rear axle, each ordered left-to-right.
        // Four-wheelers use 0=FL, 1=FR, 2=RL, 3=RR; trikes use 3 entries and two-wheelers 2.
        public Vector3[] WheelLocal = new Vector3[4];
        public float[] WheelRadius = new float[4];
        public bool[] IsFront = new bool[4];
        public int WheelCount = 4;
        public bool IsBicycle;
        public float WheelBase;
        public float Track;
        public float AvgRadius;
        public bool IsTrolleybus;
        public RailKind Rail = RailKind.None;
        public bool IsRail { get { return Rail != RailKind.None; } }
        public bool IsRiderVehicle { get { return WheelCount <= 3 && !IsRail; } }
        /// <summary>Large road vehicles (bus/truck) and rail stock use the simplified cab overlay
        /// (windshield, dashboard, speed screen) instead of the passenger-car cockpit.</summary>
        public bool IsHeavyVehicle { get { return IsRail || Class == VehicleClass.Bus || Class == VehicleClass.Truck; } }
        /// <summary>Tall van-based vehicles (ambulance, campers, high-roof vans) whose high CG needs
        /// the same rollover protection as heavy trucks.</summary>
        public bool IsHighCgVan;
        /// <summary>Heavy road vehicles that use the lower CG height, stiffer anti-roll setup and
        /// rollover-safe lateral acceleration cap: trucks, buses and tall high-CG vans.</summary>
        public bool UsesHeavyRollStability
        {
            get { return Class == VehicleClass.Truck || Class == VehicleClass.Bus || IsHighCgVan; }
        }
        /// <summary>Stock center-of-mass height as a fraction of vehicle height (used by the live CG slider).</summary>
        public float ComFrac;
        /// <summary>Emergency-vehicle preset identity and its stock (before the settings slider) top speed.</summary>
        public EmergencyVehicleKind EmergencyKind;
        public float EmergencyBaseSpeedKmh;

        // Inertia / mass
        public float Mass;
        public float InvMass;
        public float InertiaX; // pitch
        public float InertiaY; // yaw
        public float InertiaZ; // roll
        public float InvInertiaX;
        public float InvInertiaY;
        public float InvInertiaZ;
        public Vector3 ComLocal;

        // Suspension
        public float SpringK;
        public float SpringC;
        public float Travel;
        public float AnchorHeight; // local y of the top mount

        // Vehicle-class base performance (live multipliers in ModSettings apply on top)
        public float BaseMaxSpeed;    // m/s
        public float BaseAccel;       // m/s^2
        public float BaseBrakeDecel;  // m/s^2
        public float BaseMaxSteerRad; // rad at standstill
        public float GripFront;
        public float GripRear;
        public float DriveBiasFront;  // 0..1 torque share to front axle
        public float BrakeBiasFront;  // 0..1
        public float SlipPeakFront;   // rad
        public float SlipPeakRear;    // rad
        public float DragCoeff;       // F = DragCoeff * v^2
        public float DownforceCoeff;  // F = DownforceCoeff * v^2
        public float RollingCoeff;    // F = RollingCoeff * Fz
        public float MaxLeanRad;      // two-wheelers: visual/dynamic cornering lean limit
        public float MaxLatAccel;     // trikes: rollover-safe lateral cap; heavy road vehicles: 100% static rollover threshold (m/s^2)

        // Drivetrain
        public float IdleRpm;
        public float RedlineRpm;
        public float ShiftUpRpm;
        public float ShiftDownRpm;
        public float PeakTorqueRpm;
        public float[] GearRatios;
        public float FinalDrive;
        public float ReverseRatio;
        public float PeakTorque;
        public float ReverseSpeedFactor = 0.20f;

        // Camera anchors
        public Vector3 EyeLocal;
        public Vector3 HoodLocal;
        public Vector3 BumperLocal;

        public static VehicleSpec FromInfo(VehicleInfo info, out string error)
        {
            error = null;
            if (info == null) { error = "null info"; return null; }
            if (info.m_mesh == null) { error = "no mesh"; return null; }
            if (info.m_material == null) { error = "no material"; return null; }

            Bounds b = info.m_mesh.bounds;
            Vector3 size = b.size;
            bool bicycleFlag = VehicleIsBicycle(info);
            RailKind railKind = RailKindOf(info);
            bool isRail = railKind != RailKind.None;
            List<Vector4> validTyres = CollectValidTyres(info);
            bool micro = !isRail && (bicycleFlag || validTyres.Count == 2 || validTyres.Count == 3
                || (size.x >= 0.40f && size.x < 0.90f && size.z >= 1.00f && size.z < 2.30f && size.y >= 0.55f && size.y < 2.20f));
            bool badBounds;
            if (isRail)
                badBounds = size.x < 0.8f || size.y < 0.8f || size.z < 1.5f || size.x > 7f || size.y > 8f || size.z > 45f;
            else if (micro)
                badBounds = size.x < 0.40f || size.y < 0.55f || size.z < 1.00f || size.x > 6f || size.y > 7f || size.z > 30f;
            else
                badBounds = size.x < 0.8f || size.y < 0.6f || size.z < 1.5f || size.x > 6f || size.y > 7f || size.z > 30f;
            if (badBounds)
            {
                error = "suspicious bounds " + size;
                return null;
            }

            VehicleSpec s = new VehicleSpec();
            s.Info = info;
            s.IsBicycle = bicycleFlag;
            s.Rail = railKind;
            s.IsTrolleybus = VehicleIsTrolleybus(info);
            if (isRail)
            {
                // Rail stock is posed directly on the track centreline with its mesh bottom-centre
                // as origin, so every camera anchor is expressed in that clean local frame.
                s.BoundsMin = new Vector3(-size.x * 0.5f, 0f, -size.z * 0.5f);
                s.BoundsMax = new Vector3(size.x * 0.5f, size.y, size.z * 0.5f);
                s.BoundsCenter = new Vector3(0f, size.y * 0.5f, 0f);
                s.Length = size.z;
                s.Width = size.x;
                s.Height = size.y;
                s.HalfLength = size.z * 0.5f;
                s.HalfWidth = size.x * 0.5f;
                BuildRailWheels(s);
                s.Class = VehicleClass.Rail;
                s.DisplayName = PrettyName(info);
                s.DisplayNameZh = VehicleNames.ToZh(s.DisplayName);
                ApplyRailPreset(s);
                s.EyeLocal = new Vector3(0f, s.Height * 0.72f, s.Length * 0.34f);
                s.HoodLocal = new Vector3(0f, s.Height * 0.88f, s.HalfLength - s.Length * 0.12f);
                s.BumperLocal = new Vector3(0f, s.Height * 0.32f, s.HalfLength + 0.05f);
                return s;
            }

            s.BoundsMin = b.min;
            s.BoundsMax = b.max;
            s.BoundsCenter = b.center;
            s.Length = size.z;
            s.Width = size.x;
            s.Height = size.y;
            s.HalfLength = size.z * 0.5f;
            s.HalfWidth = size.x * 0.5f;

            BuildWheels(s, info, validTyres);
            s.Class = Classify(info, s.Length, s.Height, s.WheelCount);
            s.DisplayName = PrettyName(info);
            s.DisplayNameZh = VehicleNames.ToZh(s.DisplayName);

            ApplyClassPreset(s);
            ComputeDrivetrain(s);

            // Camera anchors
            float minY = b.min.y;
            float maxZ = b.max.z;
            float cx = b.center.x;
            switch (s.Class)
            {
                case VehicleClass.TwoWheeler:
                    // Rider sits on the centreline, looking over the handlebar. Assets such as the
                    // stock scooter bundle the rider into the mesh, so 88% of the bounds is the eye;
                    // a bare frame/bicycle without a baked rider needs a realistic standing eye height.
                    float wheelEye = minY + s.Height * 0.88f;
                    if (s.Height < 1.45f) wheelEye = Mathf.Max(wheelEye, minY + 1.50f);
                    s.EyeLocal = new Vector3(s.ComLocal.x, wheelEye, b.center.z - s.Length * 0.16f);
                    break;
                case VehicleClass.Trike:
                    // Stand-up three-wheelers (Personal Electric Transport Ride, 1.2 m tall) do not
                    // include the rider in their bounds; keep the camera at standing eye height
                    // instead of sinking it to 0.72 * mesh height.
                    float trikeEye = Mathf.Max(minY + s.Height * 0.72f, minY + 1.50f);
                    s.EyeLocal = new Vector3(s.ComLocal.x, trikeEye, b.center.z - s.Length * 0.08f);
                    break;
                case VehicleClass.Bus:
                    s.EyeLocal = new Vector3(cx - s.Width * 0.26f, minY + s.Height * 0.70f, maxZ - s.Length * 0.24f);
                    break;
                case VehicleClass.Truck:
                    s.EyeLocal = new Vector3(cx - s.Width * 0.24f, minY + s.Height * 0.69f, maxZ - s.Length * 0.25f);
                    break;
                case VehicleClass.Van:
                    s.EyeLocal = new Vector3(cx - s.Width * 0.20f, minY + s.Height * 0.68f, maxZ - s.Length * 0.30f);
                    break;
                default:
                    s.EyeLocal = new Vector3(cx - s.Width * 0.17f, minY + s.Height * 0.66f, maxZ - s.Length * 0.44f);
                    break;
            }

            if (s.IsRiderVehicle)
            {
                s.HoodLocal = new Vector3(s.ComLocal.x, minY + s.Height * (s.Class == VehicleClass.Trike ? 0.78f : 0.80f), maxZ - s.Length * 0.16f);
                s.BumperLocal = new Vector3(s.ComLocal.x, minY + s.Height * 0.32f, maxZ + 0.05f);
            }
            else
            {
                s.HoodLocal = new Vector3(cx, minY + s.Height * 0.90f, maxZ - s.Length * 0.26f);
                s.BumperLocal = new Vector3(cx, minY + s.Height * 0.30f, maxZ + 0.06f);
            }

            return s;
        }

        private static bool VehicleIsBicycle(VehicleInfo info)
        {
            try { return (info.m_vehicleType & VehicleInfo.VehicleType.Bicycle) != 0; }
            catch { return false; }
        }

        private static bool VehicleIsTrolleybus(VehicleInfo info)
        {
            try { return (info.m_vehicleType & VehicleInfo.VehicleType.Trolleybus) != 0; }
            catch { return false; }
        }

        internal static RailKind RailKindOf(VehicleInfo info)
        {
            try
            {
                VehicleInfo.VehicleType t = info.m_vehicleType;
                // Trolley poles are separate auxiliary VehicleInfo prefabs carrying both pole flags;
                // they must never be mistaken for rail stock or driven on their own.
                if ((t & (VehicleInfo.VehicleType.TrolleybusLeftPole | VehicleInfo.VehicleType.TrolleybusRightPole)) != 0)
                    return RailKind.None;
                if ((t & VehicleInfo.VehicleType.Tram) != 0) return RailKind.Tram;
                if ((t & VehicleInfo.VehicleType.Metro) != 0) return RailKind.Metro;
                if ((t & VehicleInfo.VehicleType.Train) != 0) return RailKind.Train;
                if ((t & VehicleInfo.VehicleType.Monorail) != 0) return RailKind.Monorail;
                if ((t & VehicleInfo.VehicleType.CableCar) != 0) return RailKind.CableCar;
            }
            catch { }
            return RailKind.None;
        }

        private static void BuildRailWheels(VehicleSpec s)
        {
            // Bogie anchors in the bottom-centre local frame; only used by camera helpers (the
            // rail model itself never runs tyre physics or wheel rig rendering).
            float y = Mathf.Max(0.25f, s.Height * 0.14f);
            float halfBase = Mathf.Max(0.55f, s.Length * 0.30f);
            float halfTrack = Mathf.Max(0.30f, s.Width * 0.32f);
            float r = 0.42f;
            SetWheel(s, 0, new Vector4(-halfTrack, y, halfBase, r), true);
            SetWheel(s, 1, new Vector4(halfTrack, y, halfBase, r), true);
            SetWheel(s, 2, new Vector4(-halfTrack, y, -halfBase, r), false);
            SetWheel(s, 3, new Vector4(halfTrack, y, -halfBase, r), false);
            s.WheelCount = 4;
            s.WheelBase = halfBase * 2f;
            s.Track = halfTrack * 2f;
            s.AvgRadius = r;
        }

        private static void ApplyRailPreset(VehicleSpec s)
        {
            float vol = Mathf.Max(1f, s.Length * s.Width * s.Height);
            float mass;
            float vmaxKmh, accel, brake, idle, redline, peakRpm;
            switch (s.Rail)
            {
                case RailKind.Tram:
                    mass = Mathf.Clamp(vol * 100f, 14000f, 48000f);
                    vmaxKmh = 70f; accel = 1.55f; brake = 4.4f;
                    idle = 650f; redline = 2600f; peakRpm = 1500f;
                    break;
                case RailKind.Metro:
                    mass = Mathf.Clamp(vol * 105f, 26000f, 90000f);
                    vmaxKmh = 130f; accel = 1.75f; brake = 4.5f;
                    idle = 700f; redline = 3000f; peakRpm = 1800f;
                    break;
                case RailKind.Train:
                    mass = Mathf.Clamp(vol * 115f, 38000f, 160000f);
                    // Only four train engines enter the garage: intercity (Train Engine), classic
                    // (Train01 Engine), and the two cargo engines. Keep their caps distinct so
                    // freight does not run as fast as the passenger stock.
                    if (s.DisplayName != null && s.DisplayName.IndexOf("Cargo", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        vmaxKmh = 140f; accel = 1.00f; brake = 3.6f;
                    }
                    else if (s.DisplayName != null && s.DisplayName.IndexOf("Train01", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        vmaxKmh = 180f; accel = 1.10f; brake = 3.6f;
                    }
                    else
                    {
                        vmaxKmh = 200f; accel = 1.15f; brake = 3.6f;
                    }
                    idle = 420f; redline = 2200f; peakRpm = 1200f;
                    break;
                case RailKind.Monorail:
                    mass = Mathf.Clamp(vol * 90f, 14000f, 48000f);
                    vmaxKmh = 80f; accel = 1.75f; brake = 4.8f;
                    idle = 650f; redline = 2800f; peakRpm = 1600f;
                    break;
                default: // CableCar: slow scenic rope-hauled car
                    mass = Mathf.Clamp(vol * 120f, 2800f, 9000f);
                    vmaxKmh = 24f; accel = 0.85f; brake = 2.0f;
                    idle = 450f; redline = 1800f; peakRpm = 900f;
                    break;
            }

            s.Mass = mass;
            s.InvMass = 1f / mass;
            s.ComLocal = new Vector3(0f, s.Height * 0.42f, 0f);
            s.BaseMaxSpeed = vmaxKmh / 3.6f;
            s.BaseAccel = accel;
            s.BaseBrakeDecel = brake;
            s.BaseMaxSteerRad = 0f;
            s.GripFront = 1f;
            s.GripRear = 1f;
            s.DriveBiasFront = 0.5f;
            s.BrakeBiasFront = 0.5f;
            s.SlipPeakFront = 0.14f;
            s.SlipPeakRear = 0.14f;
            s.DragCoeff = 0.16f * s.Width * s.Height * 0.5f * 1.2f;
            s.DownforceCoeff = 0f;
            s.RollingCoeff = 0.0022f;
            s.IdleRpm = idle;
            s.RedlineRpm = redline;
            s.ShiftUpRpm = redline * 0.9f;
            s.ShiftDownRpm = idle * 1.4f;
            s.PeakTorqueRpm = peakRpm;
            s.GearRatios = new float[] { 1f };
            s.FinalDrive = 1f;
            s.ReverseRatio = 1f;
            s.PeakTorque = accel * mass * Mathf.Max(0.35f, s.Width * 0.25f);

            s.InertiaX = Mathf.Max(1f, mass / 12f * (s.Height * s.Height + s.Length * s.Length) * 0.9f);
            s.InertiaY = Mathf.Max(1f, mass / 12f * (s.Width * s.Width + s.Length * s.Length) * 0.95f);
            s.InertiaZ = Mathf.Max(1f, mass / 12f * (s.Width * s.Width + s.Height * s.Height) * 0.95f);
            s.InvInertiaX = 1f / s.InertiaX;
            s.InvInertiaY = 1f / s.InertiaY;
            s.InvInertiaZ = 1f / s.InertiaZ;
            s.SpringK = mass * 4f;
            s.SpringC = mass * 0.5f;
            s.Travel = 0.05f;
            s.AnchorHeight = s.Height * 0.14f + 0.05f;
        }

        private static List<Vector4> CollectValidTyres(VehicleInfo info)
        {
            List<Vector4> valid = new List<Vector4>();
            Vector4[] tyres = null;
            try
            {
                if (info != null && info.m_generatedInfo != null)
                    tyres = info.m_generatedInfo.m_tyres;
            }
            catch { }
            if (tyres == null) return valid;
            for (int i = 0; i < tyres.Length; i++)
            {
                Vector4 t = tyres[i];
                if (float.IsNaN(t.x) || float.IsNaN(t.y) || float.IsNaN(t.z) || float.IsNaN(t.w)) continue;
                if (t.w < 0.05f || t.w > 1.5f) continue;
                valid.Add(t);
            }
            return valid;
        }

        private static VehicleClass Classify(VehicleInfo info, float length, float height, int wheelCount)
        {
            if (wheelCount == 2) return VehicleClass.TwoWheeler;
            if (wheelCount == 3) return VehicleClass.Trike;

            bool catBus = false;
            bool catTruck = false;
            try
            {
                VehicleInfo.VehicleCategory cat = info.vehicleCategory;
                catBus = (cat & (VehicleInfo.VehicleCategory.Bus | VehicleInfo.VehicleCategory.Trolleybus)) != 0;
                catTruck = (cat & VehicleInfo.VehicleCategory.CargoTruck) != 0;
            }
            catch { }

            if (catBus || length >= 8.5f) return VehicleClass.Bus;
            if (catTruck || length >= 6.4f) return VehicleClass.Truck;
            if (length >= 4.75f || height >= 1.95f) return VehicleClass.Van;
            return VehicleClass.Car;
        }

        public static string PrettyName(VehicleInfo info)
        {
            string n = null;
            try
            {
                n = PrefabCollection<VehicleInfo>.PrefabName((uint)info.m_prefabDataIndex);
            }
            catch { }
            if (string.IsNullOrEmpty(n)) n = info.name;
            if (string.IsNullOrEmpty(n)) n = "Vehicle";
            n = n.Replace('_', ' ').Trim();
            return n;
        }

        private static void BuildWheels(VehicleSpec s, VehicleInfo info, List<Vector4> valid)
        {
            bool built = false;
            int wc = 4;

            if (valid.Count == 2)
            {
                // Two-wheeler: front tyre is the leading one, rear tyre the trailing one.
                List<Vector4> sorted = new List<Vector4>(valid);
                sorted.Sort(delegate(Vector4 a, Vector4 b) { return b.z.CompareTo(a.z); });
                if (Mathf.Abs(sorted[0].z - sorted[1].z) > 0.30f)
                {
                    SetWheel(s, 0, sorted[0], true);
                    SetWheel(s, 1, sorted[1], false);
                    wc = 2;
                    built = true;
                }
            }
            else if (valid.Count == 3)
            {
                // Three-wheeler: split at the larger fore/aft gap to find the single front wheel
                // (common TukTuk: 1 front + 2 rear) or the front pair (reverse trike: 2 front + 1 rear).
                List<Vector4> sorted = new List<Vector4>(valid);
                sorted.Sort(delegate(Vector4 a, Vector4 b) { return b.z.CompareTo(a.z); });
                float gapFrontSingle = sorted[0].z - sorted[1].z;
                float gapFrontPair = sorted[1].z - sorted[2].z;
                int frontGang = gapFrontSingle >= gapFrontPair ? 1 : 2;
                float splitGap = Mathf.Max(gapFrontSingle, gapFrontPair);
                if (splitGap > 0.30f)
                {
                    List<Vector4> front = new List<Vector4>(frontGang);
                    List<Vector4> rear = new List<Vector4>(3 - frontGang);
                    for (int i = 0; i < 3; i++)
                    {
                        if (i < frontGang) front.Add(sorted[i]);
                        else rear.Add(sorted[i]);
                    }
                    front.Sort(delegate(Vector4 a, Vector4 b) { return a.x.CompareTo(b.x); });
                    rear.Sort(delegate(Vector4 a, Vector4 b) { return a.x.CompareTo(b.x); });
                    int idx = 0;
                    for (int i = 0; i < front.Count; i++) SetWheel(s, idx++, front[i], true);
                    for (int i = 0; i < rear.Count; i++) SetWheel(s, idx++, rear[i], false);
                    wc = 3;
                    built = true;
                }
            }
            else if (valid.Count >= 4)
            {
                // Standard four-wheeler (trucks may list more tyres; keep the two frontmost and
                // two rearmost just as before so the established handling is unchanged).
                List<Vector4> sorted = new List<Vector4>(valid);
                sorted.Sort(delegate(Vector4 a, Vector4 b) { return b.z.CompareTo(a.z); });
                Vector4 f1 = sorted[0];
                Vector4 f2 = sorted[1];
                Vector4 r1 = sorted[sorted.Count - 1];
                Vector4 r2 = sorted[sorted.Count - 2];

                // Order each pair by x.
                Vector4 fl = f1.x <= f2.x ? f1 : f2;
                Vector4 fr = f1.x <= f2.x ? f2 : f1;
                Vector4 rl = r1.x <= r2.x ? r1 : r2;
                Vector4 rr = r1.x <= r2.x ? r2 : r1;

                if (Mathf.Abs(fl.x - fr.x) > 0.2f && Mathf.Abs(rl.x - rr.x) > 0.2f &&
                    Mathf.Abs((fl.z + fr.z) * 0.5f - (rl.z + rr.z) * 0.5f) > 0.6f)
                {
                    SetWheel(s, 0, fl, true);
                    SetWheel(s, 1, fr, true);
                    SetWheel(s, 2, rl, false);
                    SetWheel(s, 3, rr, false);
                    wc = 4;
                    built = true;
                }
            }

            if (!built)
            {
                float radius = 0.32f;
                float y = radius;
                if (valid.Count > 0)
                {
                    float sum = 0f, sumY = 0f;
                    for (int i = 0; i < valid.Count; i++) { sum += valid[i].w; sumY += valid[i].y; }
                    radius = Mathf.Clamp(sum / valid.Count, 0.18f, 0.7f);
                    y = Mathf.Max(radius, sumY / valid.Count);
                }
                else
                {
                    radius = Mathf.Clamp(s.Height * 0.16f, 0.20f, 0.55f);
                    y = radius;
                }

                float cx = s.BoundsCenter.x;
                float cz = s.BoundsCenter.z;
                bool narrow = s.IsBicycle || (s.Width < 0.95f && s.Length < 2.35f && s.Height < 2.20f);
                if (narrow)
                {
                    // No usable tyre table (or a single-valid-tyre edge case): build a virtual
                    // single-track layout on the centreline so two-wheelers still work.
                    float halfBase = Mathf.Max(0.55f, s.Length * 0.30f);
                    SetWheel(s, 0, new Vector4(cx, y, cz + halfBase, radius), true);
                    SetWheel(s, 1, new Vector4(cx, y, cz - halfBase, radius), false);
                    wc = 2;
                }
                else
                {
                    float halfTrack = Mathf.Max(0.35f, s.Width * 0.40f);
                    float halfBase = Mathf.Max(0.8f, s.Length * 0.30f);
                    SetWheel(s, 0, new Vector4(cx - halfTrack, y, cz + halfBase, radius), true);
                    SetWheel(s, 1, new Vector4(cx + halfTrack, y, cz + halfBase, radius), true);
                    SetWheel(s, 2, new Vector4(cx - halfTrack, y, cz - halfBase, radius), false);
                    SetWheel(s, 3, new Vector4(cx + halfTrack, y, cz - halfBase, radius), false);
                    wc = 4;
                }
            }

            s.WheelCount = wc;
            float frontZSum = 0f, rearZSum = 0f, radiusSum = 0f;
            int frontCount = 0, rearCount = 0;
            float minX = float.MaxValue, maxX = float.MinValue;
            for (int i = 0; i < wc; i++)
            {
                radiusSum += s.WheelRadius[i];
                minX = Mathf.Min(minX, s.WheelLocal[i].x);
                maxX = Mathf.Max(maxX, s.WheelLocal[i].x);
                if (s.IsFront[i]) { frontZSum += s.WheelLocal[i].z; frontCount++; }
                else { rearZSum += s.WheelLocal[i].z; rearCount++; }
            }
            float frontZ = frontCount > 0 ? frontZSum / frontCount : s.BoundsCenter.z + 0.5f;
            float rearZ = rearCount > 0 ? rearZSum / rearCount : s.BoundsCenter.z - 0.5f;
            s.WheelBase = Mathf.Max(0.6f, frontZ - rearZ);
            if (wc == 4)
            {
                float trackL = Mathf.Abs(s.WheelLocal[1].x - s.WheelLocal[0].x);
                float trackR = Mathf.Abs(s.WheelLocal[3].x - s.WheelLocal[2].x);
                s.Track = Mathf.Max(0.4f, (trackL + trackR) * 0.5f);
            }
            else
            {
                s.Track = Mathf.Max(0f, maxX - minX);
            }
            s.AvgRadius = wc > 0 ? radiusSum / wc : 0.32f;
        }

        private static void SetWheel(VehicleSpec s, int i, Vector4 v, bool front)
        {
            s.WheelLocal[i] = new Vector3(v.x, Mathf.Max(v.y, v.w), v.z);
            s.WheelRadius[i] = v.w;
            s.IsFront[i] = front;
        }

        private static void ApplyClassPreset(VehicleSpec s)
        {
            float length = s.Length, width = s.Width, height = s.Height;
            float vol = length * width * height;

            float freq, travel, comFrac;
            float vmaxKmh, accel, brake, steerDeg;
            float gripF, gripR, driveBias, brakeBias;
            float idle, redline, shiftUp, shiftDown, peakRpm;
            float[] gears;
            float mass;
            float maxLeanDeg = 0f;
            int wheelCount = Mathf.Clamp(s.WheelCount, 2, 4);

            switch (s.Class)
            {
                case VehicleClass.TwoWheeler:
                    if (s.IsBicycle)
                    {
                        // Pedal/e-assist bicycle: light, single-speed, strong low-speed steering,
                        // leans into corners like a real single-track vehicle.
                        mass = Mathf.Clamp(vol * 55f, 45f, 90f);
                        freq = 2.20f; travel = 0.11f; comFrac = 0.34f;
                        vmaxKmh = 24f; accel = 1.65f; brake = 5.2f; steerDeg = 30f;
                        gripF = 0.95f; gripR = 0.96f; driveBias = 0f; brakeBias = 0.66f;
                        idle = 0f; redline = 4200f; shiftUp = 4300f; shiftDown = 0f; peakRpm = 2600f;
                        gears = new float[] { 1.00f };
                        maxLeanDeg = 32f;
                    }
                    else
                    {
                        // Motor/e-scooter and personal electric transport: one-speed direct drive.
                        mass = Mathf.Clamp(vol * 90f, 85f, 220f);
                        freq = 2.05f; travel = 0.12f; comFrac = 0.31f;
                        vmaxKmh = 52f; accel = 2.85f; brake = 7.8f; steerDeg = 30f;
                        gripF = 1.05f; gripR = 1.06f; driveBias = 0f; brakeBias = 0.62f;
                        idle = 800f; redline = 7500f; shiftUp = 7600f; shiftDown = 1000f; peakRpm = 3000f;
                        gears = new float[] { 1.00f };
                        maxLeanDeg = 34f;
                    }
                    break;

                case VehicleClass.Trike:
                    if (length < 1.8f && width < 1.2f)
                    {
                        // Compact stand-up three-wheeler (Personal Electric Transport Ride): light
                        // direct-drive single-speed with two front wheels and one rear wheel.
                        mass = Mathf.Clamp(vol * 110f, 95f, 220f);
                        freq = 2.12f; travel = 0.115f; comFrac = 0.32f;
                        vmaxKmh = 48f; accel = 2.65f; brake = 7.8f; steerDeg = 35f;
                        gripF = 1.03f; gripR = 1.06f; driveBias = 0f; brakeBias = 0.64f;
                        idle = 800f; redline = 7000f; shiftUp = 7100f; shiftDown = 1000f; peakRpm = 3200f;
                        gears = new float[] { 1.00f };
                    }
                    else
                    {
                        // Auto-rickshaw / three-wheel delivery trike: wide rear axle, single front
                        // steering wheel, rear-wheel drive and a modest city speed.
                        mass = Mathf.Clamp(vol * 110f, 340f, 900f);
                        freq = 2.00f; travel = 0.13f; comFrac = 0.33f;
                        vmaxKmh = 54f; accel = 2.45f; brake = 7.2f; steerDeg = 35f;
                        gripF = 1.02f; gripR = 1.05f; driveBias = 0f; brakeBias = 0.62f;
                        idle = 850f; redline = 6000f; shiftUp = 5500f; shiftDown = 1800f; peakRpm = 3400f;
                        gears = new float[] { 3.10f, 1.85f, 1.25f, 1.00f };
                    }
                    break;

                case VehicleClass.Bus:
                    // Low-floor chassis, engine and batteries sit low in a bus, so its effective CG
                    // is no higher relative to the body than a tall van's. The old 42% value put
                    // the CG far above the rollover-safe envelope for narrow tracks / double-deckers.
                    mass = Mathf.Clamp(vol * 150f, 6500f, 24000f);
                    freq = 1.35f; travel = 0.25f; comFrac = 0.32f;
                    vmaxKmh = 90f; accel = 1.65f; brake = 5.8f; steerDeg = 39f;
                    gripF = 0.95f; gripR = 1.00f; driveBias = 0.08f; brakeBias = 0.62f;
                    idle = 650f; redline = 2900f; shiftUp = 2600f; shiftDown = 1350f; peakRpm = 1600f;
                    gears = new float[] { 3.00f, 1.85f, 1.25f, 0.95f, 0.74f };
                    break;

                case VehicleClass.Truck:
                    mass = Mathf.Clamp(vol * 140f, 2500f, 24000f);
                    freq = 1.35f; travel = 0.25f; comFrac = 0.30f;
                    vmaxKmh = 85f; accel = 1.50f; brake = 5.2f; steerDeg = 36f;
                    gripF = 0.95f; gripR = 1.02f; driveBias = 0.08f; brakeBias = 0.62f;
                    idle = 650f; redline = 2800f; shiftUp = 2500f; shiftDown = 1400f; peakRpm = 1500f;
                    // Wide-spread 6-speed box: the 4.30 first gear and 0.77 overdrive keep the
                    // loaded truck pulling on hills without sacrificing the 85 km/h cruise.
                    gears = new float[] { 4.30f, 2.65f, 1.75f, 1.22f, 0.94f, 0.77f };
                    break;

                case VehicleClass.Van:
                    mass = Mathf.Clamp(vol * 115f, 1200f, 3800f);
                    freq = 1.55f; travel = 0.22f; comFrac = 0.40f;
                    vmaxKmh = 125f; accel = 3.10f; brake = 8.2f; steerDeg = 33f;
                    gripF = 1.00f; gripR = 1.05f; driveBias = 0.85f; brakeBias = 0.64f;
                    idle = 750f; redline = 5200f; shiftUp = 4800f; shiftDown = 1800f; peakRpm = 3200f;
                    gears = new float[] { 3.20f, 2.00f, 1.40f, 1.00f, 0.78f };
                    break;

                default: // Car / Other
                    mass = Mathf.Clamp(vol * 115f, 800f, 2800f);
                    freq = 1.75f; travel = 0.20f; comFrac = 0.36f;
                    vmaxKmh = 160f; accel = 4.6f; brake = 9.5f; steerDeg = 34f;
                    gripF = 1.08f; gripR = 1.10f; driveBias = 0.35f; brakeBias = 0.64f;
                    idle = 800f; redline = 6800f; shiftUp = 6300f; shiftDown = 2500f; peakRpm = 4600f;
                    gears = new float[] { 3.40f, 2.15f, 1.55f, 1.18f, 0.93f, 0.76f };
                    break;
            }

            // Emergency vehicles get a modest top-speed boost over their base class ceiling.
            // The settings sliders adjust these values live (via EmergencyBaseSpeedKmh and
            // EmergencyKind), so the stock defaults below stay exactly as shipped.
            s.EmergencyKind = EmergencyVehicleKind.None;
            s.EmergencyBaseSpeedKmh = 0f;
            string dn = s.DisplayName;
            if (string.Equals(dn, "Fire Truck", StringComparison.OrdinalIgnoreCase))
            {
                vmaxKmh = 110f;
                s.EmergencyKind = EmergencyVehicleKind.FireTruck;
                s.EmergencyBaseSpeedKmh = 110f;
            }
            else if (string.Equals(dn, "Ambulance", StringComparison.OrdinalIgnoreCase))
            {
                vmaxKmh = 145f;
                s.EmergencyKind = EmergencyVehicleKind.Ambulance;
                s.EmergencyBaseSpeedKmh = 145f;
            }
            else if (string.Equals(dn, "Police Car", StringComparison.OrdinalIgnoreCase))
            {
                vmaxKmh = 200f;
                s.EmergencyKind = EmergencyVehicleKind.PoliceCar;
                s.EmergencyBaseSpeedKmh = 200f;
            }

            // Tall van-based bodies (ambulance, camper vans, high-roof delivery/food vans) carry
            // their mass much higher than a passenger car while riding on a narrow track. Give
            // them the same low-CG / rollover-margin treatment as trucks, without touching normal
            // low-roof vans, SUVs or cars that happen to share the Van class.
            if (s.Class == VehicleClass.Van && height >= 2.4f)
            {
                s.IsHighCgVan = true;
                comFrac = 0.32f;
            }

            s.Mass = mass;
            s.InvMass = 1f / mass;

            // Center of mass: above the ground, laterally centered between the actual wheel contact
            // patches. Model origins are not guaranteed to sit on the wheel centerline (e.g. the
            // Sports-car prefab has its wheels at x = -0.85 / +0.81, so a hardcoded x = 0 leaves the
            // COM 2 cm to the right, creating a steady right-hand pull under drive torque and an
            // unstable right-hand spin once the rear wheels lock). Using the wheel midpoint keeps
            // the static left/right loads and drive-force moments balanced for every vehicle model.
            float wheelCenterX = 0f, wheelCenterZ = 0f;
            for (int i = 0; i < wheelCount; i++)
            {
                wheelCenterX += s.WheelLocal[i].x;
                wheelCenterZ += s.WheelLocal[i].z;
            }
            wheelCenterX /= wheelCount;
            wheelCenterZ /= wheelCount;
            if (float.IsNaN(wheelCenterX) || float.IsInfinity(wheelCenterX)) wheelCenterX = 0f;
            if (float.IsNaN(wheelCenterZ) || float.IsInfinity(wheelCenterZ)) wheelCenterZ = 0f;
            float minY = s.BoundsMin.y;
            // Four-wheelers keep their established origin-relative longitudinal COM; smaller
            // multi-wheel layouts use the actual wheel centroid so single-front trikes and
            // two-wheelers naturally carry their mass between the real contact patches.
            float comZ = wheelCount < 4 ? wheelCenterZ : 0f;
            s.ComFrac = comFrac;
            s.ComLocal = new Vector3(wheelCenterX, minY + height * comFrac, comZ);
            s.MaxLeanRad = maxLeanDeg * Mathf.Deg2Rad;
            if (wheelCount == 3)
            {
                // Static rollover threshold of a three-wheeler scales with half-track / COM height.
                // Keep full-lock cornering below 60% of it so the single-wheel axle cannot lift in
                // normal driving; narrow, short stand-up trikes get a much lower lateral cap than
                // wide auto-rickshaws automatically.
                float comHeight = Mathf.Max(0.25f, s.ComLocal.y - minY);
                float halfTrack = Mathf.Max(0.25f, s.Track * 0.5f);
                s.MaxLatAccel = 0.60f * 9.81f * halfTrack / comHeight;
            }
            else if (s.UsesHeavyRollStability && wheelCount == 4)
            {
                // Heavy trucks, buses and tall high-CG vans (ambulance/campers) have a high CG
                // and often a narrow rear track, so their static rollover threshold is below the
                // ~1 g lateral grip the tyres can generate. Store the full static threshold here
                // (using the narrower axle as the conservative support width); PlayerVehicle
                // applies the live class-specific percentage cap at runtime (truck 80%, bus 85%).
                float frontHalfTrack = Mathf.Abs(s.WheelLocal[0].x - s.WheelLocal[1].x) * 0.5f;
                float rearHalfTrack = Mathf.Abs(s.WheelLocal[2].x - s.WheelLocal[3].x) * 0.5f;
                float halfTrack = Mathf.Min(frontHalfTrack, rearHalfTrack);
                float comHeight = Mathf.Max(0.35f, s.ComLocal.y - minY);
                s.MaxLatAccel = halfTrack > 0.2f ? 9.81f * halfTrack / comHeight : 0f;
            }
            else s.MaxLatAccel = 0f;

            float ix = mass / 12f * (height * height + length * length) * 0.90f;
            float iy = mass / 12f * (width * width + length * length) * 0.95f;
            float iz = mass / 12f * (width * width + height * height) * 0.95f;
            s.InertiaX = Mathf.Max(ix, mass * 0.25f);
            s.InertiaY = Mathf.Max(iy, mass * 0.25f);
            s.InertiaZ = Mathf.Max(iz, mass * 0.25f);
            s.InvInertiaX = 1f / s.InertiaX;
            s.InvInertiaY = 1f / s.InertiaY;
            s.InvInertiaZ = 1f / s.InertiaZ;

            float omega = 2f * Mathf.PI * freq;
            float perWheelMass = mass / wheelCount;
            s.SpringK = perWheelMass * omega * omega;
            s.SpringC = 2f * 0.55f * Mathf.Sqrt(s.SpringK * perWheelMass);
            s.Travel = travel;

            float maxWheelY = 0f;
            for (int i = 0; i < wheelCount; i++)
                maxWheelY = Mathf.Max(maxWheelY, s.WheelLocal[i].y);
            s.AnchorHeight = maxWheelY + travel; // local y of spring top mount

            s.BaseMaxSpeed = vmaxKmh / 3.6f;
            s.BaseAccel = accel;
            s.BaseBrakeDecel = brake;
            s.BaseMaxSteerRad = steerDeg * Mathf.Deg2Rad;
            s.GripFront = gripF;
            s.GripRear = gripR;
            s.DriveBiasFront = driveBias;
            s.BrakeBiasFront = brakeBias;
            s.SlipPeakFront = 0.14f;
            s.SlipPeakRear = 0.135f;
            s.DragCoeff = 0.42f * width * height * 0.85f * 1.2f * 0.5f; // ~0.21*Cd*A
            s.DownforceCoeff = 0.00045f * mass;
            s.RollingCoeff = 0.014f;

            s.IdleRpm = idle;
            s.RedlineRpm = redline;
            s.ShiftUpRpm = shiftUp;
            s.ShiftDownRpm = shiftDown;
            s.PeakTorqueRpm = peakRpm;
            s.GearRatios = gears;
        }

        private static void ComputeDrivetrain(VehicleSpec s)
        {
            float r = Mathf.Max(0.1f, s.AvgRadius);
            float topGear = s.GearRatios[s.GearRatios.Length - 1];
            float redlineRad = s.RedlineRpm * 2f * Mathf.PI / 60f;
            s.FinalDrive = (redlineRad * r) / (s.BaseMaxSpeed * topGear * 0.98f);
            if (float.IsNaN(s.FinalDrive) || s.FinalDrive <= 0f) s.FinalDrive = 4f;
            s.ReverseRatio = 3.1f;

            // Peak torque is sized so both launch acceleration and top-speed drag are satisfiable.
            float vmax = s.BaseMaxSpeed;
            float dragAtMax = s.DragCoeff * vmax * vmax;
            float rollAtMax = s.RollingCoeff * s.Mass * 9.81f;
            float wheelPower = (dragAtMax + rollAtMax) * vmax;
            float peakRpmRad = s.PeakTorqueRpm * 2f * Mathf.PI / 60f;
            float powerTorque = (wheelPower / 0.85f) / Mathf.Max(1f, peakRpmRad);
            float accelTorque = s.BaseAccel * s.Mass * r / Mathf.Max(0.1f, s.GearRatios[0] * s.FinalDrive * 0.90f * 0.95f);
            // Default (1.0x) drivetrain calibration: scale power per vehicle class so the stock
            // feel is responsive without maxing the acceleration slider. The AccelerationScale
            // setting still multiplies on top of this at runtime (0.3x .. 3.0x).
            float classPowerScale;
            switch (s.Class)
            {
                case VehicleClass.Bus: classPowerScale = 1.85f; break;
                case VehicleClass.Truck: classPowerScale = 2.40f; break;
                case VehicleClass.Van: classPowerScale = 1.60f; break;
                case VehicleClass.TwoWheeler: classPowerScale = 1.15f; break;
                case VehicleClass.Trike: classPowerScale = 1.20f; break;
                default: classPowerScale = 1.80f; break; // Car / Other
            }
            s.PeakTorque = Mathf.Max(accelTorque, powerTorque * 1.02f) * classPowerScale;
            if (float.IsNaN(s.PeakTorque) || s.PeakTorque <= 0f) s.PeakTorque = 300f;
        }
    }

    public static class VehicleCatalog
    {
        public static List<VehicleEntry> Build()
        {
            List<VehicleEntry> list = new List<VehicleEntry>();
            try
            {
                int count = PrefabCollection<VehicleInfo>.LoadedCount();
                List<VehicleInfo> candidates = new List<VehicleInfo>();
                HashSet<VehicleInfo> trailerRefs = new HashSet<VehicleInfo>();
                for (uint i = 0; i < count; i++)
                {
                    VehicleInfo info = PrefabCollection<VehicleInfo>.GetLoaded(i);
                    if (info == null || !IsRoadCandidate(info)) continue;
                    candidates.Add(info);
                    try
                    {
                        VehicleInfo.VehicleTrailer[] trailers = info.m_trailers;
                        if (trailers == null) continue;
                        for (int t = 0; t < trailers.Length; t++)
                        {
                            VehicleInfo ti = trailers[t].m_info;
                            if (ti != null && ti != info && trailers[t].m_probability > 0)
                                trailerRefs.Add(ti);
                        }
                    }
                    catch { }
                }

                for (int ci = 0; ci < candidates.Count; ci++)
                {
                    VehicleInfo info = candidates[ci];
                    string err;
                    VehicleSpec spec = VehicleSpec.FromInfo(info, out err);
                    if (spec == null)
                    {
                        CHLog.Warn("Skipped vehicle '" + info.name + "': " + err);
                        continue;
                    }
                    if (spec.DisplayName.IndexOf("trailer", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;
                    // Rail passenger/cargo cars are attached automatically through the head car's
                    // m_trailers chain and must not appear as standalone garage entries.
                    if (spec.IsRail && trailerRefs.Contains(info))
                        continue;

                    VehicleEntry e = new VehicleEntry();
                    int prefabIndex = 0;
                    try { prefabIndex = (int)info.m_prefabDataIndex; } catch { }
                    e.Index = prefabIndex;
                    e.Info = info;
                    e.DisplayName = spec.DisplayName;
                    e.DisplayNameZh = spec.DisplayNameZh;
                    e.PrefabName = spec.DisplayName;
                    e.Class = spec.Class;
                    e.PaintPalette = VehiclePaint.BuildPalette(info);
                    VehicleSearch.Prepare(e);
                    list.Add(e);
                }
            }
            catch (Exception e)
            {
                CHLog.Error("Vehicle catalog scan failed", e);
            }

            list.Sort(delegate(VehicleEntry a, VehicleEntry b)
            {
                int c = ((int)a.Class).CompareTo((int)b.Class);
                if (c != 0) return c;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        public static bool IsRoadCandidate(VehicleInfo info)
        {
            try
            {
                if (info == null) return false;
                if (info.m_mesh == null || info.m_material == null) return false;
                VehicleInfo.VehicleType t = info.m_vehicleType;
                // Trolley poles are auxiliary prefabs, never drivable vehicles.
                if ((t & (VehicleInfo.VehicleType.TrolleybusLeftPole | VehicleInfo.VehicleType.TrolleybusRightPole)) != 0)
                    return false;
                VehicleInfo.VehicleType land =
                    VehicleInfo.VehicleType.Car
                    | VehicleInfo.VehicleType.Bicycle
                    | VehicleInfo.VehicleType.Trolleybus
                    | VehicleInfo.VehicleType.Tram
                    | VehicleInfo.VehicleType.Metro
                    | VehicleInfo.VehicleType.Train
                    | VehicleInfo.VehicleType.Monorail
                    | VehicleInfo.VehicleType.CableCar;
                if ((t & land) == 0) return false;
                bool rail = (t & (VehicleInfo.VehicleType.Tram | VehicleInfo.VehicleType.Metro
                    | VehicleInfo.VehicleType.Train | VehicleInfo.VehicleType.Monorail
                    | VehicleInfo.VehicleType.CableCar)) != 0;
                if (!rail && info.m_generatedInfo == null) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string ClassName(VehicleClass c)
        {
            switch (c)
            {
                case VehicleClass.Car: return I18n.T("轿车", "Car");
                case VehicleClass.Van: return I18n.T("厢式/轻型", "Van");
                case VehicleClass.Bus: return I18n.T("公交/大巴", "Bus");
                case VehicleClass.Truck: return I18n.T("货车/卡车", "Truck");
                case VehicleClass.TwoWheeler:
                case VehicleClass.Trike: return I18n.T("骑行", "2/3-Wheel");
                case VehicleClass.Rail: return I18n.T("轨道", "Rail");
                default: return I18n.T("其他", "Other");
            }
        }
    }
}