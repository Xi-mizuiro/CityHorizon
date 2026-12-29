using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityHorizon
{
    /// <summary>
    /// Draws the player's vehicle with a self-contained material.
    /// Cities: Skylines' stock vehicle shader relies on heavy per-vehicle GPU state that is
    /// unavailable to a free-roaming (non-simulated) vehicle; a plain Standard/Diffuse material
    /// using the original prefab albedo texture + paint colour renders reliably in every camera.
    /// Road vehicles split the prefab mesh once (WheelRigBuilder) into a chassis mesh and up to
    /// four wheel meshes. Rail vehicles draw the whole consist: the driven head plus every
    /// passenger/cargo car positioned along the track, each with its own prefab mesh and paint.
    /// </summary>
    public class VehicleMeshRenderer : MonoBehaviour
    {
        private VehicleInfo m_info;
        private IDriveVehicle m_vehicle;
        private RailVehicle m_railVehicle;
        private Material m_material;
        private Mesh m_mesh;
        private bool m_ready;
        private Color m_baseColor = Color.white;

        // Rail consist rendering
        private VehicleInfo[] m_carInfos;
        private Mesh[] m_carMeshes;
        private Material[] m_carMats;
        private Color[] m_carColors;
        private Vector3[] m_carOffsets;
        private Mesh[] m_fadeCarMeshes;
        private Material[] m_fadeCarMats;
        private static Shader s_fadeShader;
        private Shader m_fadeShader;

        // Exit fade-out
        private bool m_fading;
        private float m_fadeT;
        private float m_fadeDuration = 0.55f;
        private Material m_fadeMaterial;
        private Mesh m_fadeWhole;
        private Mesh m_fadeBody;
        private readonly Mesh[] m_fadeWheels = new Mesh[4];

        private WheelMeshRig m_rig;
        private readonly float[] m_wheelRestDy = new float[4];

        public void Setup(VehicleInfo info, IDriveVehicle vehicle)
        {
            m_info = info;
            m_vehicle = vehicle;
            m_railVehicle = vehicle as RailVehicle;
            try
            {
                if (info == null || info.m_mesh == null) return;
                m_mesh = info.m_mesh;
                m_material = CreatePaintMaterial(info, "CityHorizonVehiclePaint", out m_baseColor);
                if (m_material == null)
                {
                    Shader fallback = Shader.Find("Sprites/Default");
                    if (fallback == null) fallback = Shader.Find("Diffuse");
                    m_material = new Material(fallback);
                    m_material.name = "CityHorizonVehiclePaint";
                    m_baseColor = Color.white;
                }
                m_ready = true;

                if (m_railVehicle != null)
                {
                    SetupRailConsist(info);
                    CHLog.Info(string.Format("Rail renderer ready: cars={0}, sub={1}, readable={2}",
                        m_carMeshes != null ? m_carMeshes.Length : 0, m_mesh.subMeshCount, m_mesh.isReadable));
                    return;
                }

                // Wheel rig: chassis + wheels split from the single prefab mesh.
                m_rig = null;
                try
                {
                    if (vehicle != null && vehicle.Spec != null)
                    {
                        m_rig = WheelRigBuilder.Split(m_mesh, vehicle.Spec, true);
                        if (m_rig != null)
                        {
                            int wc = vehicle.WheelCount;
                            float restY = float.MinValue;
                            for (int i = 0; i < wc; i++)
                                restY = Mathf.Max(restY, vehicle.Spec.WheelLocal[i].y);
                            if (restY == float.MinValue) restY = 0f;
                            for (int i = 0; i < wc; i++)
                                m_wheelRestDy[i] = restY - vehicle.Spec.WheelLocal[i].y;
                            Texture hubTex = null;
                            try { if (m_material != null) hubTex = m_material.mainTexture; } catch { }
                            WheelHubAligner.Align(m_rig, wc, hubTex, true);
                        }
                    }
                }
                catch (Exception re)
                {
                    m_rig = null;
                    CHLog.Warn("Wheel rig setup failed: " + re.Message);
                }

                string tyres = "";
                try
                {
                    if (info.m_generatedInfo != null && info.m_generatedInfo.m_tyres != null)
                    {
                        for (int i = 0; i < info.m_generatedInfo.m_tyres.Length; i++)
                        {
                            Vector4 t = info.m_generatedInfo.m_tyres[i];
                            tyres += string.Format("({0:F2},{1:F2},{2:F2},r{3:F2})", t.x, t.y, t.z, t.w);
                        }
                    }
                }
                catch { }
                CHLog.Info(string.Format("Vehicle renderer ready: verts={0}, tris={1}, sub={2}, readable={3}, color={4}, tyres={5}, rig={6}",
                    m_mesh.vertexCount, m_mesh.triangles.Length / 3, m_mesh.subMeshCount, m_mesh.isReadable,
                    m_baseColor, tyres, m_rig != null ? "yes" : "no"));
            }
            catch (Exception e)
            {
                CHLog.Error("VehicleMeshRenderer.Setup failed", e);
                m_ready = false;
            }
        }

        private static Material CreatePaintMaterial(VehicleInfo info, string name, out Color paintColor)
        {
            Shader sh = Shader.Find("Standard");
            if (sh == null) sh = Shader.Find("Diffuse");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            Material mat = new Material(sh);
            mat.name = name;
            Color c = Color.white;
            try
            {
                if (info != null) c = info.m_color0;
                c.a = 1f;
            }
            catch { }
            Texture tex = null;
            try { if (info != null && info.m_material != null) tex = info.m_material.mainTexture; } catch { }
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
            try { mat.color = c; } catch { }
            if (tex != null && mat.HasProperty("_MainTex")) mat.mainTexture = tex;
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.42f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.05f);
            paintColor = c;
            return mat;
        }

        private void SetupRailConsist(VehicleInfo head)
        {
            List<VehicleInfo> infos = new List<VehicleInfo>();
            int n = m_railVehicle != null ? m_railVehicle.CarCount : 0;
            for (int i = 0; i < n; i++)
            {
                VehicleInfo ci = m_railVehicle.CarInfo(i);
                if (ci != null) infos.Add(ci);
            }
            if (infos.Count == 0) infos.Add(head);
            m_carInfos = infos.ToArray();
            m_carMeshes = new Mesh[m_carInfos.Length];
            m_carMats = new Material[m_carInfos.Length];
            m_carColors = new Color[m_carInfos.Length];
            m_carOffsets = new Vector3[m_carInfos.Length];
            for (int i = 0; i < m_carInfos.Length; i++)
            {
                VehicleInfo ci = m_carInfos[i];
                m_carMeshes[i] = (ci != null && ci.m_mesh != null) ? ci.m_mesh : m_mesh;
                m_carOffsets[i] = RailConsist.MeshOffset(ci);
                if (i == 0)
                {
                    m_carMats[i] = m_material;
                    m_carColors[i] = m_baseColor;
                }
                else
                {
                    Color cc;
                    m_carMats[i] = CreatePaintMaterial(ci, "CityHorizonRailCar" + i, out cc);
                    m_carColors[i] = cc;
                }
            }
        }

        /// <summary>
        /// Switches the vehicle to a dedicated alpha-blended material and starts a smooth fade-out.
        /// </summary>
        public void BeginFadeOut(float duration)
        {
            if (!m_ready || m_material == null) return;
            try
            {
                if (m_fadeMaterial == null)
                {
                    if (m_fadeShader == null) m_fadeShader = s_fadeShader;
                    if (m_fadeShader == null)
                    {
                        string[] candidates = new string[]
                        {
                            "Legacy Shaders/Transparent/Diffuse",
                            "Transparent/Diffuse",
                            "Legacy Shaders/Transparent/Specular",
                            "Legacy Shaders/Particles/Alpha Blended",
                            "Sprites/Default",
                            "UI/Default"
                        };
                        for (int i = 0; i < candidates.Length && m_fadeShader == null; i++)
                            m_fadeShader = Shader.Find(candidates[i]);
                        if (m_fadeShader != null) s_fadeShader = m_fadeShader;
                    }
                    if (m_fadeShader == null)
                    {
                        CHLog.Warn("Vehicle fade skipped: no transparent shader available.");
                        return;
                    }
                    m_fadeMaterial = new Material(m_fadeShader);
                    m_fadeMaterial.name = "CityHorizonVehicleFade";
                    Texture tex = null;
                    try { if (m_material.HasProperty("_MainTex")) tex = m_material.mainTexture; } catch { }
                    if (tex != null && m_fadeMaterial.HasProperty("_MainTex")) m_fadeMaterial.mainTexture = tex;
                    Color c = m_baseColor; c.a = 1f;
                    if (m_fadeMaterial.HasProperty("_Color")) m_fadeMaterial.SetColor("_Color", c);
                    try { m_fadeMaterial.color = c; } catch { }
                    m_fadeMaterial.renderQueue = 3000;
                    CHLog.Info("Vehicle fade material: " + m_fadeShader.name);
                    if (m_railVehicle != null && m_carMats != null)
                    {
                        m_fadeCarMats = new Material[m_carMats.Length];
                        for (int i = 0; i < m_carMats.Length; i++)
                        {
                            if (i == 0 || m_carMats[i] == m_material)
                            {
                                m_fadeCarMats[i] = m_fadeMaterial;
                                continue;
                            }
                            Material fm = new Material(m_fadeShader);
                            fm.name = "CityHorizonRailFade" + i;
                            Texture ct = null;
                            try { if (m_carMats[i] != null && m_carMats[i].HasProperty("_MainTex")) ct = m_carMats[i].mainTexture; } catch { }
                            if (ct != null && fm.HasProperty("_MainTex")) fm.mainTexture = ct;
                            Color cc = m_carColors != null && i < m_carColors.Length ? m_carColors[i] : Color.white;
                            cc.a = 1f;
                            if (fm.HasProperty("_Color")) fm.SetColor("_Color", cc);
                            try { fm.color = cc; } catch { }
                            fm.renderQueue = 3000;
                            m_fadeCarMats[i] = fm;
                        }
                    }
                }
                EnsureFadeMeshes();
                m_fading = true;
                m_fadeT = 0f;
                m_fadeDuration = Mathf.Max(0.05f, duration);
            }
            catch (Exception e) { CHLog.Warn("Vehicle fade setup failed: " + e.Message); }
        }

        /// <summary>
        /// The fallback transparent shader (Sprites/Default) multiplies vertex colours, which on
        /// CS vehicle meshes carry paint/tint data and turn the car dark blue. Build fade copies
        /// with neutral white vertex colours so the fade matches the normal paint colour.
        /// </summary>
        private void EnsureFadeMeshes()
        {
            if (m_railVehicle != null)
            {
                if (m_fadeCarMeshes == null) m_fadeCarMeshes = new Mesh[m_carMeshes.Length];
                for (int i = 0; i < m_carMeshes.Length; i++)
                    if (m_fadeCarMeshes[i] == null) m_fadeCarMeshes[i] = MakeFadeMesh(m_carMeshes[i]);
                return;
            }
            if (m_rig != null)
            {
                if (m_fadeBody == null && m_rig.Body != null) m_fadeBody = MakeFadeMesh(m_rig.Body);
                int wc = m_vehicle != null ? m_vehicle.WheelCount : 4;
                for (int i = 0; i < wc; i++)
                    if (m_fadeWheels[i] == null && m_rig.Wheels[i] != null) m_fadeWheels[i] = MakeFadeMesh(m_rig.Wheels[i]);
            }
            else if (m_fadeWhole == null && m_mesh != null)
            {
                m_fadeWhole = MakeFadeMesh(m_mesh);
            }
        }

        private static Mesh MakeFadeMesh(Mesh src)
        {
            try
            {
                Mesh copy = Instantiate(src);
                copy.name = src.name + "_fade";
                Color[] cols = src.colors;
                if (cols != null && cols.Length > 0)
                {
                    for (int i = 0; i < cols.Length; i++) cols[i] = Color.white;
                    copy.colors = cols;
                }
                return copy;
            }
            catch
            {
                return src;
            }
        }

        /// <summary>Advances the fade. Returns false once it has finished.</summary>
        public bool AdvanceFade(float dt)
        {
            if (!m_fading) return false;
            m_fadeT += Mathf.Clamp(dt, 0f, 0.1f) / m_fadeDuration;
            float t = Mathf.Clamp01(m_fadeT);
            float alpha = 1f - (t * t * (3f - 2f * t));
            try
            {
                if (m_fadeCarMats != null)
                {
                    for (int i = 0; i < m_fadeCarMats.Length; i++)
                    {
                        Material fm = m_fadeCarMats[i];
                        if (fm == null) continue;
                        Color cc = m_carColors != null && i < m_carColors.Length ? m_carColors[i] : m_baseColor;
                        cc.a = alpha;
                        if (fm.HasProperty("_Color")) fm.SetColor("_Color", cc);
                        try { fm.color = cc; } catch { }
                    }
                }
                else
                {
                    Material mat = m_fadeMaterial != null ? m_fadeMaterial : m_material;
                    if (mat != null)
                    {
                        Color c = m_baseColor; c.a = alpha;
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
                        try { mat.color = c; } catch { }
                    }
                }
            }
            catch { }
            return m_fadeT < 1f;
        }

        public void Draw(Camera cam)
        {
            if (!m_ready || m_mesh == null || m_material == null) return;
            try
            {
                if (m_railVehicle != null)
                {
                    DrawRail();
                    return;
                }
                Vector3 pos = transform.position;
                Quaternion rot = transform.rotation;
                float bodyY = m_vehicle != null ? m_vehicle.BodyOffsetY : 0f;
                Matrix4x4 rootM = Matrix4x4.TRS(pos, rot, Vector3.one);
                Material mat = (m_fading && m_fadeMaterial != null) ? m_fadeMaterial : m_material;

                if (m_rig == null)
                {
                    Matrix4x4 whole = rootM * Matrix4x4.Translate(new Vector3(0f, bodyY, 0f));
                    Mesh mesh = (m_fading && m_fadeWhole != null) ? m_fadeWhole : m_mesh;
                    Graphics.DrawMesh(mesh, whole, mat, 0);
                    return;
                }

                // Chassis rides on the averaged suspension sag.
                Matrix4x4 bodyM = rootM * Matrix4x4.Translate(new Vector3(0f, bodyY, 0f));
                Mesh bodyMesh = (m_fading && m_fadeBody != null) ? m_fadeBody : m_rig.Body;
                Graphics.DrawMesh(bodyMesh, bodyM, mat, 0);

                // Wheels: each wheel follows its own spring travel, rolls with road speed and the
                // front axle follows the steering angle.
                int wc = m_vehicle != null ? m_vehicle.WheelCount : 4;
                for (int i = 0; i < wc; i++)
                {
                    if (!m_rig.HasWheel[i] || m_rig.Wheels[i] == null) continue;
                    float comp = m_vehicle != null ? m_vehicle.WheelCompression(i) : bodyY;
                    float dy = comp + m_wheelRestDy[i];
                    float spinDeg = m_vehicle != null ? m_vehicle.WheelSpinAngle(i) * Mathf.Rad2Deg : 0f;
                    float steerDeg = 0f;
                    if (m_vehicle != null && m_vehicle.Spec != null && m_vehicle.Spec.IsFront[i])
                        steerDeg = m_vehicle.SteerAngle * Mathf.Rad2Deg;
                    Quaternion localRot = Quaternion.Euler(0f, steerDeg, 0f) * Quaternion.Euler(spinDeg, 0f, 0f);
                    Vector3 pivot = m_rig.Pivot[i];
                    Matrix4x4 localM = Matrix4x4.Translate(new Vector3(0f, dy, 0f))
                        * Matrix4x4.TRS(pivot, localRot, Vector3.one)
                        * Matrix4x4.Translate(-pivot);
                    Mesh wheelMesh = (m_fading && m_fadeWheels[i] != null) ? m_fadeWheels[i] : m_rig.Wheels[i];
                    Graphics.DrawMesh(wheelMesh, rootM * localM, mat, 0);
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("VehicleMeshRenderer.Draw", e);
                m_ready = false;
            }
        }

        private void DrawRail()
        {
            if (m_carMeshes == null) return;
            int n = m_carMeshes.Length;
            bool fade = m_fading && m_fadeMaterial != null;
            for (int i = 0; i < n; i++)
            {
                Mesh mesh = fade && m_fadeCarMeshes != null && i < m_fadeCarMeshes.Length && m_fadeCarMeshes[i] != null
                    ? m_fadeCarMeshes[i] : m_carMeshes[i];
                if (mesh == null) continue;
                Vector3 pos;
                Quaternion rot;
                if (!m_railVehicle.GetCarPose(i, out pos, out rot)) continue;
                Material mat = fade
                    ? ((m_fadeCarMats != null && i < m_fadeCarMats.Length && m_fadeCarMats[i] != null)
                        ? m_fadeCarMats[i] : m_fadeMaterial)
                    : (m_carMats != null && i < m_carMats.Length ? m_carMats[i] : m_material);
                if (mat == null) mat = m_material;
                Matrix4x4 m = Matrix4x4.TRS(pos, rot, Vector3.one);
                if (m_carOffsets != null && i < m_carOffsets.Length)
                    m = m * Matrix4x4.Translate(m_carOffsets[i]);
                Graphics.DrawMesh(mesh, m, mat, 0);
            }
        }

        private void OnDestroy()
        {
            try
            {
                if (m_rig != null)
                {
                    if (m_rig.Body != null) Destroy(m_rig.Body);
                    for (int i = 0; i < 4; i++)
                        if (m_rig.Wheels[i] != null) Destroy(m_rig.Wheels[i]);
                    m_rig = null;
                }
                if (m_fadeWhole != null && m_fadeWhole != m_mesh) Destroy(m_fadeWhole);
                if (m_fadeBody != null && (m_rig == null || m_fadeBody != m_mesh)) Destroy(m_fadeBody);
                for (int i = 0; i < 4; i++)
                    if (m_fadeWheels[i] != null) Destroy(m_fadeWheels[i]);
                if (m_carMats != null)
                {
                    for (int i = 0; i < m_carMats.Length; i++)
                        if (m_carMats[i] != null && m_carMats[i] != m_material) Destroy(m_carMats[i]);
                }
                if (m_fadeCarMeshes != null)
                {
                    for (int i = 0; i < m_fadeCarMeshes.Length; i++)
                        if (m_fadeCarMeshes[i] != null && (m_carMeshes == null || i >= m_carMeshes.Length || m_fadeCarMeshes[i] != m_carMeshes[i]))
                            Destroy(m_fadeCarMeshes[i]);
                }
                if (m_material != null) Destroy(m_material);
                if (m_fadeCarMats != null)
                {
                    for (int i = 0; i < m_fadeCarMats.Length; i++)
                        if (m_fadeCarMats[i] != null && m_fadeCarMats[i] != m_fadeMaterial)
                            Destroy(m_fadeCarMats[i]);
                    m_fadeCarMats = null;
                }
                if (m_fadeMaterial != null) Destroy(m_fadeMaterial);
            }
            catch { }
        }
    }
}