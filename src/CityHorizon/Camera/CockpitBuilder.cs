using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Generic procedural cockpit. Built in "eye-local" space: origin is the driver's eye,
    /// +Z is forward, +Y is up. The whole rig is parented to the vehicle root and scaled by
    /// the CockpitScale setting, while the camera eye is positioned independently so the
    /// seat-offset sliders change the view relative to the dashboard.
    /// </summary>
    public class CockpitVisual
    {
        /// <summary>
        /// Smallest allowed distance between the camera eye and any cockpit vertex. The driving
        /// camera runs with a 0.5 near clip plane (see DriveCamera.DriveNearClip), so every part
        /// of the rig has to stay comfortably outside of it.
        /// </summary>
        public const float EyeClearance = 0.56f;

        public GameObject Root;
        public Transform WheelSpin;
        public Transform SpeedNeedle;
        public Transform RpmNeedle;
        public float SpeedNeedleMaxDeg = 120f;
        public float RpmNeedleMaxDeg = 120f;
        public float MaxSpeedKmh = 160f;
        public float IdleRpm = 800f;
        public float RedlineRpm = 6800f;
        public float BodyOffsetY;

        public void SetVisible(bool visible)
        {
            if (Root != null && Root.activeSelf != visible)
                Root.SetActive(visible);
        }

        public void UpdatePose(Vector3 eyeLocal, float bodyOffsetY, float cockpitScale, float seatOffsetZ)
        {
            BodyOffsetY = bodyOffsetY;
            if (Root == null) return;
            float sc = Mathf.Max(0.3f, cockpitScale);
            // Scaling shrinks the rig toward the eye and sliding the seat forward moves the eye
            // toward the rig; either can pull nearby parts (mirror, roof header, sun visors)
            // inside the near plane. Push the whole rig forward just enough to keep the clearance.
            float push = Mathf.Max(0f, EyeClearance * (1f - sc) + seatOffsetZ);
            Root.transform.localPosition = new Vector3(eyeLocal.x, eyeLocal.y + bodyOffsetY, eyeLocal.z + push);
            Root.transform.localRotation = Quaternion.identity;
            Root.transform.localScale = Vector3.one * sc;
        }

        public void UpdateGauges(float steerAngleRad, float speedKmh, float rpm)
        {
            if (WheelSpin != null)
            {
                float steerDeg = -steerAngleRad * Mathf.Rad2Deg * 10f;
                WheelSpin.localEulerAngles = new Vector3(0f, 0f, steerDeg);
            }
            if (SpeedNeedle != null)
            {
                float t = Mathf.Clamp01(Mathf.Abs(speedKmh) / Mathf.Max(1f, MaxSpeedKmh));
                float ang = Mathf.Lerp(-SpeedNeedleMaxDeg, SpeedNeedleMaxDeg, t);
                SpeedNeedle.localEulerAngles = new Vector3(0f, 0f, -ang);
            }
            if (RpmNeedle != null)
            {
                float t = Mathf.Clamp01((rpm - IdleRpm) / Mathf.Max(1f, RedlineRpm - IdleRpm));
                float ang = Mathf.Lerp(-RpmNeedleMaxDeg, RpmNeedleMaxDeg, t);
                RpmNeedle.localEulerAngles = new Vector3(0f, 0f, -ang);
            }
        }
    }

    public static class CockpitBuilder
    {
        private static Mesh s_cube;
        private static readonly Dictionary<string, Mesh> s_meshCache = new Dictionary<string, Mesh>();

        private static Material s_matDark;
        private static Material s_matMid;
        private static Material s_matSoftBlack;
        private static Material s_matLeather;
        private static Material s_matTrimTeal;
        private static Material s_matGaugeFace;
        private static Material s_matGaugeRing;
        private static Material s_matNeedle;
        private static Material s_matScreen;
        private static Material s_matMirror;

        public static CockpitVisual Build(Transform vehicleRoot, VehicleSpec spec)
        {
            CockpitVisual vis = new CockpitVisual();
            GameObject root = new GameObject("CockpitOverlay");
            root.transform.SetParent(vehicleRoot, false);
            root.transform.localPosition = spec.EyeLocal;
            root.transform.localRotation = Quaternion.identity;
            vis.Root = root;
            vis.MaxSpeedKmh = spec.BaseMaxSpeed * 3.6f;
            vis.IdleRpm = spec.IdleRpm;
            vis.RedlineRpm = spec.RedlineRpm;

            EnsureMaterials();

            // ---- Dashboard body ----
            Box(root.transform, "DashLower", new Vector3(0f, -0.365f, 0.80f), new Vector3(0f, 0f, 0f), new Vector3(1.50f, 0.14f, 0.52f), s_matDark);
            Box(root.transform, "DashTopPad", new Vector3(0f, -0.288f, 0.86f), new Vector3(4f, 0f, 0f), new Vector3(1.45f, 0.035f, 0.30f), s_matMid);
            Box(root.transform, "DashTrimTeal", new Vector3(0f, -0.268f, 0.708f), Vector3.zero, new Vector3(1.05f, 0.006f, 0.008f), s_matTrimTeal);
            Box(root.transform, "DashLowerKnee", new Vector3(0f, -0.52f, 0.68f), new Vector3(0f, 0f, 0f), new Vector3(1.46f, 0.22f, 0.34f), s_matDark);

            // ---- Instrument binnacle ----
            Box(root.transform, "BinnacleHood", new Vector3(0f, -0.166f, 0.735f), new Vector3(10f, 0f, 0f), new Vector3(0.38f, 0.030f, 0.19f), s_matSoftBlack);
            Box(root.transform, "ClusterPanel", new Vector3(0f, -0.236f, 0.776f), Vector3.zero, new Vector3(0.33f, 0.112f, 0.035f), s_matSoftBlack);
            Box(root.transform, "ClusterFace", new Vector3(0f, -0.236f, 0.756f), Vector3.zero, new Vector3(0.295f, 0.090f, 0.004f), s_matGaugeFace);

            vis.SpeedNeedle = BuildGauge(root.transform, "SpeedGauge", new Vector3(-0.073f, -0.236f, 0.750f));
            vis.RpmNeedle = BuildGauge(root.transform, "RpmGauge", new Vector3(0.073f, -0.236f, 0.750f));

            // ---- Center stack (passenger side of the driver) ----
            Box(root.transform, "CenterStack", new Vector3(0.405f, -0.335f, 0.805f), Vector3.zero, new Vector3(0.34f, 0.17f, 0.36f), s_matDark);
            Box(root.transform, "CenterScreen", new Vector3(0.405f, -0.288f, 0.618f), new Vector3(-12f, 0f, 0f), new Vector3(0.205f, 0.105f, 0.012f), s_matScreen);
            Box(root.transform, "CenterScreenTrim", new Vector3(0.405f, -0.288f, 0.626f), new Vector3(-12f, 0f, 0f), new Vector3(0.222f, 0.121f, 0.010f), s_matSoftBlack);
            Box(root.transform, "CenterVent", new Vector3(0.405f, -0.355f, 0.612f), Vector3.zero, new Vector3(0.19f, 0.035f, 0.012f), s_matSoftBlack);

            // ---- Steering column + wheel ----
            Box(root.transform, "SteeringColumn", new Vector3(0f, -0.355f, 0.695f), new Vector3(22f, 0f, 0f), new Vector3(0.085f, 0.085f, 0.24f), s_matSoftBlack);
            GameObject wheelPivot = new GameObject("WheelPivot");
            wheelPivot.transform.SetParent(root.transform, false);
            wheelPivot.transform.localPosition = new Vector3(0f, -0.262f, 0.605f);
            wheelPivot.transform.localRotation = Quaternion.Euler(22f, 0f, 0f);

            GameObject spin = new GameObject("WheelSpin");
            spin.transform.SetParent(wheelPivot.transform, false);
            spin.transform.localPosition = Vector3.zero;
            spin.transform.localRotation = Quaternion.identity;
            vis.WheelSpin = spin.transform;

            Torus(spin.transform, "WheelRim", Vector3.zero, Quaternion.identity, 0.185f, 0.022f, s_matLeather, 32, 10);
            Torus(spin.transform, "WheelStitch", Vector3.zero, Quaternion.identity, 0.168f, 0.004f, s_matMid, 28, 6);
            // Three spokes (left, right, bottom)
            Box(spin.transform, "SpokeL", new Vector3(-0.088f, 0.004f, 0f), new Vector3(0f, 0f, 3f), new Vector3(0.155f, 0.030f, 0.020f), s_matSoftBlack);
            Box(spin.transform, "SpokeR", new Vector3(0.088f, 0.004f, 0f), new Vector3(0f, 0f, -3f), new Vector3(0.155f, 0.030f, 0.020f), s_matSoftBlack);
            Box(spin.transform, "SpokeB", new Vector3(0f, -0.085f, 0f), new Vector3(0f, 0f, 0f), new Vector3(0.030f, 0.135f, 0.020f), s_matSoftBlack);
            Box(spin.transform, "Hub", new Vector3(0f, 0f, 0.006f), Vector3.zero, new Vector3(0.082f, 0.076f, 0.038f), s_matSoftBlack);
            Torus(spin.transform, "HubBadge", new Vector3(0f, 0.002f, -0.018f), Quaternion.identity, 0.026f, 0.005f, s_matTrimTeal, 18, 6);
            // Top marker so steering rotation is readable at a glance
            Box(spin.transform, "TopMarker", new Vector3(0f, 0.185f, -0.018f), Vector3.zero, new Vector3(0.048f, 0.013f, 0.024f), s_matTrimTeal);

            // ---- A-pillars, roof, mirror ----
            // Roof header, sun visors and mirror sit far enough ahead that even their nearest
            // corner stays outside CockpitVisual.EyeClearance (>= 0.56 m from the eye).
            Box(root.transform, "PillarL", new Vector3(-0.545f, -0.02f, 0.555f), new Vector3(-20f, 0f, -14f), new Vector3(0.075f, 0.86f, 0.085f), s_matMid);
            Box(root.transform, "PillarR", new Vector3(0.545f, -0.02f, 0.555f), new Vector3(-20f, 0f, 14f), new Vector3(0.075f, 0.86f, 0.085f), s_matMid);
            Box(root.transform, "RoofHeader", new Vector3(0f, 0.238f, 0.62f), new Vector3(8f, 0f, 0f), new Vector3(1.32f, 0.065f, 0.12f), s_matMid);
            Box(root.transform, "SunVisorL", new Vector3(-0.335f, 0.205f, 0.60f), new Vector3(8f, 0f, 0f), new Vector3(0.43f, 0.018f, 0.14f), s_matSoftBlack);
            Box(root.transform, "SunVisorR", new Vector3(0.335f, 0.205f, 0.60f), new Vector3(8f, 0f, 0f), new Vector3(0.43f, 0.018f, 0.14f), s_matSoftBlack);
            Box(root.transform, "MirrorStem", new Vector3(0f, 0.213f, 0.575f), Vector3.zero, new Vector3(0.022f, 0.055f, 0.022f), s_matSoftBlack);
            Box(root.transform, "MirrorBody", new Vector3(0f, 0.178f, 0.565f), new Vector3(6f, 0f, 0f), new Vector3(0.21f, 0.058f, 0.030f), s_matSoftBlack);
            Box(root.transform, "MirrorGlass", new Vector3(0f, 0.178f, 0.549f), new Vector3(6f, 0f, 0f), new Vector3(0.185f, 0.042f, 0.004f), s_matMirror);

            // ---- Door cards ----
            Box(root.transform, "DoorL", new Vector3(-0.69f, -0.49f, 0.22f), Vector3.zero, new Vector3(0.06f, 0.50f, 1.05f), s_matDark);
            Box(root.transform, "DoorR", new Vector3(0.69f, -0.49f, 0.22f), Vector3.zero, new Vector3(0.06f, 0.50f, 1.05f), s_matDark);
            Box(root.transform, "ArmRestL", new Vector3(-0.65f, -0.385f, 0.30f), Vector3.zero, new Vector3(0.06f, 0.045f, 0.50f), s_matSoftBlack);
            Box(root.transform, "ArmRestR", new Vector3(0.65f, -0.385f, 0.30f), Vector3.zero, new Vector3(0.06f, 0.045f, 0.50f), s_matSoftBlack);

            return vis;
        }

        private static Transform BuildGauge(Transform parent, string name, Vector3 pos)
        {
            GameObject gauge = new GameObject(name);
            gauge.transform.SetParent(parent, false);
            gauge.transform.localPosition = pos;
            gauge.transform.localRotation = Quaternion.identity;

            Torus(gauge.transform, "Ring", Vector3.zero, Quaternion.identity, 0.049f, 0.0042f, s_matGaugeRing, 24, 6);
            // Tick marks around the upper arc
            for (int i = 0; i < 5; i++)
            {
                float ang = Mathf.Lerp(-120f, 120f, i / 4f);
                float rad = ang * Mathf.Deg2Rad;
                Vector3 p = new Vector3(Mathf.Sin(rad) * 0.039f, Mathf.Cos(rad) * 0.039f, 0f);
                GameObject tick = Box(gauge.transform, "Tick" + i, p, new Vector3(0f, 0f, -ang), new Vector3(0.004f, 0.010f, 0.002f), s_matGaugeRing);
            }
            GameObject needle = Box(gauge.transform, "Needle", new Vector3(0f, 0.018f, 0.003f), Vector3.zero, new Vector3(0.0055f, 0.044f, 0.003f), s_matNeedle);
            Box(gauge.transform, "NeedleCap", new Vector3(0f, 0f, 0.004f), Vector3.zero, new Vector3(0.016f, 0.016f, 0.006f), s_matSoftBlack);
            return needle.transform;
        }

        private static GameObject Box(Transform parent, string name, Vector3 pos, Vector3 euler, Vector3 scale, Material mat)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(euler);
            go.transform.localScale = scale;
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = GetCubeMesh();
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return go;
        }

        private static GameObject Torus(Transform parent, string name, Vector3 pos, Quaternion rot, float radius, float tube, Material mat, int segRadial, int segTube)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = GetTorusMesh(radius, tube, segRadial, segTube);
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return go;
        }

        private static Mesh GetCubeMesh()
        {
            if (s_cube != null) return s_cube;
            Mesh m = new Mesh();
            m.name = "CityHorizonCube";
            Vector3[] v = new Vector3[24];
            Vector3[] n = new Vector3[24];
            int[] tri = new int[36];
            Vector3[] normals = {
                Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back
            };
            Vector3[] axesU = {
                Vector3.forward, Vector3.back, Vector3.right, Vector3.right, Vector3.left, Vector3.right
            };
            Vector3[] axesV = {
                Vector3.up, Vector3.up, Vector3.forward, Vector3.back, Vector3.up, Vector3.up
            };
            for (int f = 0; f < 6; f++)
            {
                Vector3 nrm = normals[f];
                Vector3 u = axesU[f];
                Vector3 vv = axesV[f];
                int b = f * 4;
                v[b + 0] = (-u - vv + nrm) * 0.5f;
                v[b + 1] = (u - vv + nrm) * 0.5f;
                v[b + 2] = (u + vv + nrm) * 0.5f;
                v[b + 3] = (-u + vv + nrm) * 0.5f;
                for (int k = 0; k < 4; k++) n[b + k] = nrm;
                int t = f * 6;
                tri[t + 0] = b; tri[t + 1] = b + 2; tri[t + 2] = b + 1;
                tri[t + 3] = b; tri[t + 4] = b + 3; tri[t + 5] = b + 2;
            }
            m.vertices = v;
            m.normals = n;
            m.triangles = tri;
            m.RecalculateBounds();
            s_cube = m;
            return m;
        }

        private static Mesh GetTorusMesh(float radius, float tube, int segRadial, int segTube)
        {
            string key = radius.ToString("F3") + "_" + tube.ToString("F3") + "_" + segRadial + "_" + segTube;
            Mesh cached;
            if (s_meshCache.TryGetValue(key, out cached) && cached != null) return cached;

            Mesh m = new Mesh();
            m.name = "CityHorizonTorus_" + key;
            int count = (segRadial + 1) * (segTube + 1);
            Vector3[] verts = new Vector3[count];
            Vector3[] normals = new Vector3[count];
            int[] tris = new int[segRadial * segTube * 6];
            int idx = 0;
            for (int i = 0; i <= segRadial; i++)
            {
                float u = (float)i / segRadial * Mathf.PI * 2f;
                float cu = Mathf.Cos(u), su = Mathf.Sin(u);
                for (int j = 0; j <= segTube; j++)
                {
                    float vv = (float)j / segTube * Mathf.PI * 2f;
                    float cv = Mathf.Cos(vv), sv = Mathf.Sin(vv);
                    float rr = radius + tube * cv;
                    verts[idx] = new Vector3(rr * cu, rr * su, tube * sv);
                    normals[idx] = new Vector3(cv * cu, cv * su, sv);
                    idx++;
                }
            }
            int ti = 0;
            for (int i = 0; i < segRadial; i++)
            {
                for (int j = 0; j < segTube; j++)
                {
                    int a = i * (segTube + 1) + j;
                    int b = a + (segTube + 1);
                    tris[ti++] = a; tris[ti++] = b; tris[ti++] = a + 1;
                    tris[ti++] = a + 1; tris[ti++] = b; tris[ti++] = b + 1;
                }
            }
            m.vertices = verts;
            m.normals = normals;
            m.triangles = tris;
            m.RecalculateBounds();
            s_meshCache[key] = m;
            return m;
        }

        private static Material MakeMaterial(string name, Color color, float smoothness, float metallic, Color emission)
        {
            Shader sh = null;
            try { sh = Shader.Find("Standard"); } catch { }
            if (sh == null) { try { sh = Shader.Find("Diffuse"); } catch { } }
            if (sh == null) { try { sh = Shader.Find("Sprites/Default"); } catch { } }
            Material mat = sh != null ? new Material(sh) : new Material(Shader.Find("Diffuse"));
            mat.name = name;
            try { mat.color = color; } catch { }
            try
            {
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", smoothness);
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
                if (emission.maxColorComponent > 0.01f)
                {
                    mat.EnableKeyword("_EMISSION");
                    mat.SetColor("_EmissionColor", emission);
                    mat.SetFloat("_GlossMapScale", 0f);
                }
            }
            catch { }
            return mat;
        }

        private static Material MakeUnlit(string name, Color color)
        {
            Shader sh = null;
            try { sh = Shader.Find("Unlit/Color"); } catch { }
            if (sh == null) { try { sh = Shader.Find("Sprites/Default"); } catch { } }
            Material mat = sh != null ? new Material(sh) : new Material(Shader.Find("Diffuse"));
            mat.name = name;
            try
            {
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
                mat.color = color;
            }
            catch { }
            return mat;
        }

        private static void EnsureMaterials()
        {
            if (s_matDark != null) return;
            s_matDark = MakeMaterial("CH_CockpitDark", new Color(0.075f, 0.082f, 0.092f), 0.18f, 0.05f, Color.black);
            s_matMid = MakeMaterial("CH_CockpitMid", new Color(0.115f, 0.125f, 0.140f), 0.22f, 0.05f, Color.black);
            s_matSoftBlack = MakeMaterial("CH_CockpitBlack", new Color(0.030f, 0.033f, 0.038f), 0.38f, 0.02f, Color.black);
            s_matLeather = MakeMaterial("CH_CockpitLeather", new Color(0.055f, 0.058f, 0.065f), 0.32f, 0.0f, Color.black);
            s_matTrimTeal = MakeUnlit("CH_CockpitTeal", new Color(0.10f, 0.72f, 0.68f));
            s_matGaugeFace = MakeUnlit("CH_CockpitGaugeFace", new Color(0.018f, 0.024f, 0.028f));
            s_matGaugeRing = MakeUnlit("CH_CockpitGaugeRing", new Color(0.52f, 0.86f, 0.84f));
            s_matNeedle = MakeUnlit("CH_CockpitNeedle", new Color(1.0f, 0.42f, 0.18f));
            s_matScreen = MakeUnlit("CH_CockpitScreen", new Color(0.045f, 0.24f, 0.27f));
            s_matMirror = MakeMaterial("CH_CockpitMirror", new Color(0.16f, 0.21f, 0.24f), 0.85f, 0.8f, Color.black);
        }
    }
}