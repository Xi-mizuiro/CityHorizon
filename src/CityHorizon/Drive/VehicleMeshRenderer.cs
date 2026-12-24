using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityHorizon
{
    /// <summary>
    /// Draws the player's vehicle with a self-contained material.
    /// Cities: Skylines' stock vehicle shader relies on heavy per-vehicle GPU state that is
    /// unavailable to a free-roaming (non-simulated) vehicle; a plain Standard/Diffuse material
    /// using the original prefab albedo texture + paint colour renders reliably in every camera.
    /// The prefab mesh is split once (WheelRigBuilder) into a chassis mesh and up to four wheel
    /// meshes so the wheels can spin, steer and move with the suspension while the body rides on
    /// the averaged spring compression.
    /// </summary>
    public class VehicleMeshRenderer : MonoBehaviour
    {
        private VehicleInfo m_info;
        private PlayerVehicle m_vehicle;
        private Material m_material;
        private Mesh m_mesh;
        private bool m_ready;
        private Color m_baseColor = Color.white;

        // Exit fade-out
        private bool m_fading;
        private float m_fadeT;
        private float m_fadeDuration = 0.55f;

        private WheelMeshRig m_rig;
        private readonly float[] m_wheelRestDy = new float[4];

        public void Setup(VehicleInfo info, PlayerVehicle vehicle)
        {
            m_info = info;
            m_vehicle = vehicle;
            try
            {
                if (info == null || info.m_mesh == null) return;
                m_mesh = info.m_mesh;
                Shader sh = Shader.Find("Standard");
                if (sh == null) sh = Shader.Find("Diffuse");
                if (sh == null) sh = Shader.Find("Sprites/Default");
                m_material = new Material(sh);
                m_material.name = "CityHorizonVehiclePaint";
                Color c = Color.white;
                try
                {
                    c = info.m_color0;
                    c.a = 1f;
                }
                catch { }
                Texture tex = null;
                try { if (info.m_material != null) tex = info.m_material.mainTexture; } catch { }
                if (m_material.HasProperty("_Color")) m_material.SetColor("_Color", c);
                try { m_material.color = c; } catch { }
                m_baseColor = c;
                if (tex != null && m_material.HasProperty("_MainTex")) m_material.mainTexture = tex;
                if (m_material.HasProperty("_Glossiness")) m_material.SetFloat("_Glossiness", 0.42f);
                if (m_material.HasProperty("_Metallic")) m_material.SetFloat("_Metallic", 0.05f);
                m_ready = true;

                // Wheel rig: chassis + wheels split from the single prefab mesh.
                m_rig = null;
                try
                {
                    if (vehicle != null && vehicle.Spec != null)
                    {
                        m_rig = WheelRigBuilder.Split(m_mesh, vehicle.Spec, true);
                        if (m_rig != null)
                        {
                            float restY = 0f;
                            for (int i = 0; i < 4; i++)
                                restY = Mathf.Max(restY, vehicle.Spec.WheelLocal[i].y);
                            for (int i = 0; i < 4; i++)
                                m_wheelRestDy[i] = restY - vehicle.Spec.WheelLocal[i].y;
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
                CHLog.Info(string.Format("Vehicle renderer ready: shader={0}, verts={1}, tris={2}, sub={3}, readable={4}, tex={5}, color={6}, tyres={7}, rig={8}",
                    sh != null ? sh.name : "null", m_mesh.vertexCount, m_mesh.triangles.Length / 3, m_mesh.subMeshCount, m_mesh.isReadable,
                    tex != null ? tex.name : "null", c, tyres, m_rig != null ? "yes" : "no"));
            }
            catch (Exception e)
            {
                CHLog.Error("VehicleMeshRenderer.Setup failed", e);
                m_ready = false;
            }
        }

        /// <summary>
        /// Switches the paint material to alpha-blended mode and starts a smooth fade-out.
        /// While fading the owner must keep calling AdvanceFade + Draw every frame.
        /// </summary>
        public void BeginFadeOut(float duration)
        {
            if (!m_ready || m_material == null) return;
            m_fading = true;
            m_fadeT = 0f;
            m_fadeDuration = Mathf.Max(0.05f, duration);
            try
            {
                m_material.SetFloat("_Mode", 2f);
                m_material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                m_material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                m_material.SetInt("_ZWrite", 0);
                m_material.DisableKeyword("_ALPHATEST_ON");
                m_material.EnableKeyword("_ALPHABLEND_ON");
                m_material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                m_material.renderQueue = 3000;
                Color c = m_baseColor; c.a = 1f;
                if (m_material.HasProperty("_Color")) m_material.SetColor("_Color", c);
                try { m_material.color = c; } catch { }
            }
            catch (Exception e) { CHLog.Warn("Vehicle fade setup failed: " + e.Message); }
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
                if (m_material != null)
                {
                    Color c = m_baseColor; c.a = alpha;
                    if (m_material.HasProperty("_Color")) m_material.SetColor("_Color", c);
                    try { m_material.color = c; } catch { }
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
                Vector3 pos = transform.position;
                Quaternion rot = transform.rotation;
                float bodyY = m_vehicle != null ? m_vehicle.BodyOffsetY : 0f;
                Matrix4x4 rootM = Matrix4x4.TRS(pos, rot, Vector3.one);

                if (m_rig == null)
                {
                    Matrix4x4 whole = rootM * Matrix4x4.Translate(new Vector3(0f, bodyY, 0f));
                    Graphics.DrawMesh(m_mesh, whole, m_material, 0);
                    return;
                }

                // Chassis rides on the averaged suspension sag.
                Matrix4x4 bodyM = rootM * Matrix4x4.Translate(new Vector3(0f, bodyY, 0f));
                Graphics.DrawMesh(m_rig.Body, bodyM, m_material, 0);

                // Wheels: each wheel follows its own spring travel, rolls with road speed and the
                // front axle follows the steering angle.
                for (int i = 0; i < 4; i++)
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
                    Graphics.DrawMesh(m_rig.Wheels[i], rootM * localM, m_material, 0);
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("VehicleMeshRenderer.Draw", e);
                m_ready = false;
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
                if (m_material != null) Destroy(m_material);
            }
            catch { }
        }
    }
}