using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Draws the player's vehicle mesh with a self-contained material.
    /// Cities: Skylines' stock vehicle shader relies on heavy per-vehicle GPU state that is
    /// unavailable to a free-roaming (non-simulated) vehicle; a plain Standard/Diffuse material
    /// using the original prefab albedo texture + paint colour renders reliably in every camera.
    /// </summary>
    public class VehicleMeshRenderer : MonoBehaviour
    {
        private VehicleInfo m_info;
        private PlayerVehicle m_vehicle;
        private Material m_material;
        private Mesh m_mesh;
        private bool m_ready;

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
                if (tex != null && m_material.HasProperty("_MainTex")) m_material.mainTexture = tex;
                if (m_material.HasProperty("_Glossiness")) m_material.SetFloat("_Glossiness", 0.42f);
                if (m_material.HasProperty("_Metallic")) m_material.SetFloat("_Metallic", 0.05f);
                m_ready = true;
                CHLog.Info(string.Format("Vehicle renderer ready: shader={0}, verts={1}, tex={2}, color={3}",
                    sh != null ? sh.name : "null", m_mesh.vertexCount, tex != null ? tex.name : "null", c));
            }
            catch (Exception e)
            {
                CHLog.Error("VehicleMeshRenderer.Setup failed", e);
                m_ready = false;
            }
        }

        public void Draw(Camera cam)
        {
            if (!m_ready || m_mesh == null || m_material == null) return;
            try
            {
                Vector3 pos = transform.position;
                if (m_vehicle != null) pos += transform.up * m_vehicle.BodyOffsetY;
                Matrix4x4 matrix = Matrix4x4.TRS(pos, transform.rotation, Vector3.one);
                Graphics.DrawMesh(m_mesh, matrix, m_material, 0);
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
                if (m_material != null) Destroy(m_material);
            }
            catch { }
        }
    }
}