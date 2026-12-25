using System;
using ColossalFramework;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityHorizon
{
    /// <summary>
    /// Mouse-picked spawn placement. Shows a translucent preview of the chosen vehicle
    /// (plus a heading arrow) under the mouse cursor, snaps to driving lanes when pointing at
    /// a road, spawns at the exact terrain point otherwise, rejects buildings/water, and lets
    /// the player rotate the heading with Q / E.
    /// </summary>
    public class SpawnPlacer
    {
        public bool Active { get; private set; }
        public VehicleEntry Entry { get; private set; }
        public VehicleSpec Spec { get; private set; }
        public bool HasSpot { get; private set; }
        public bool Valid { get; private set; }
        public bool OnRoad { get; private set; }
        public int Reason { get; private set; }
        public Vector3 Pos { get; private set; }
        public Quaternion Rot { get; private set; }
        public float YawOffsetDeg { get; private set; }

        private Mesh m_mesh;
        private Mesh m_ghostMesh;
        private Material m_mat;
        private Mesh m_arrow;
        private Material m_arrowMat;
        private Color m_ghostColor = Color.white;
        private Vector3 m_lastPref = Vector3.forward;

        // Q/E are vanilla camera-rotate keys; while placing they rotate the vehicle heading
        // instead, so the two vanilla bindings are temporarily swapped for dummy keys.
        private CameraController m_cc;
        private SavedInputKey m_savedLeft, m_savedRight;
        private bool m_bindingsSwapped;

        public bool Begin(VehicleEntry entry, out string error)
        {
            error = null;
            if (entry == null || entry.Info == null) { error = "null"; return false; }
            VehicleSpec spec = VehicleSpec.FromInfo(entry.Info, out error);
            if (spec == null) return false;
            if (entry.Info.m_mesh == null) { error = "mesh"; return false; }

            Dispose();
            Entry = entry;
            Spec = spec;
            m_mesh = entry.Info.m_mesh;

            Color c = Color.white;
            try
            {
                c = entry.Info.m_color0;
                c.a = 1f;
            }
            catch { }
            // Keep a hint of the real paint colour but brighten it so the ghost reads clearly
            // on dark asphalt and at night.
            m_ghostColor = new Color(
                Mathf.Lerp(c.r, 1f, 0.45f),
                Mathf.Lerp(c.g, 1f, 0.45f),
                Mathf.Lerp(c.b, 1f, 0.45f), 1f);

            try
            {
                m_ghostMesh = MakeGhostMesh(m_mesh);
                Texture tex = null;
                try { if (entry.Info.m_material != null) tex = entry.Info.m_material.mainTexture; } catch { }
                m_mat = MakeGhostMaterial(m_ghostColor, tex);
                m_arrow = MakeArrowMesh();
                m_arrowMat = MakeGhostMaterial(new Color(0.10f, 0.95f, 0.85f, 0.95f), null);
                CHLog.Info("Ghost preview material: " + (m_mat != null && m_mat.shader != null ? m_mat.shader.name : "null")
                    + ", tex=" + (tex != null ? tex.name : "null")
                    + ", whiteVC=" + (m_ghostMesh != null && m_ghostMesh != m_mesh));
            }
            catch (Exception e)
            {
                CHLog.Error("SpawnPlacer material setup failed", e);
                Dispose();
                error = e.Message;
                return false;
            }

            Active = true;
            HasSpot = false;
            Valid = false;
            OnRoad = false;
            Reason = 3;
            Pos = Vector3.zero;
            Rot = Quaternion.identity;
            YawOffsetDeg = 0f;
            m_lastPref = Vector3.forward;
            SwapCameraBindings();
            Tick(0f);
            CHLog.Info("Placement started: " + (spec.DisplayName ?? "?"));
            return true;
        }

        public void Dispose()
        {
            bool wasActive = Active;
            Active = false;
            RestoreCameraBindings();
            try { if (m_mat != null) UnityEngine.Object.Destroy(m_mat); } catch { }
            try { if (m_arrowMat != null) UnityEngine.Object.Destroy(m_arrowMat); } catch { }
            try { if (m_arrow != null) UnityEngine.Object.Destroy(m_arrow); } catch { }
            try
            {
                if (m_ghostMesh != null && m_ghostMesh != m_mesh) UnityEngine.Object.Destroy(m_ghostMesh);
            }
            catch { }
            m_mat = null;
            m_arrowMat = null;
            m_arrow = null;
            m_ghostMesh = null;
            m_mesh = null;
            Entry = null;
            Spec = null;
            HasSpot = false;
            Valid = false;
            OnRoad = false;
            Reason = 3;
            Pos = Vector3.zero;
            Rot = Quaternion.identity;
            YawOffsetDeg = 0f;
            if (wasActive) CHLog.Info("Placement ended.");
        }

        private void SwapCameraBindings()
        {
            try
            {
                m_cc = ToolsModifierControl.cameraController;
                if (m_cc == null) return;
                m_savedLeft = m_cc.m_cameraRotateLeft;
                m_savedRight = m_cc.m_cameraRotateRight;
                m_cc.m_cameraRotateLeft = new SavedInputKey("CityHorizon_PlacementNoKeyL", Settings.gameSettingsFile, SavedInputKey.Empty);
                m_cc.m_cameraRotateRight = new SavedInputKey("CityHorizon_PlacementNoKeyR", Settings.gameSettingsFile, SavedInputKey.Empty);
                m_bindingsSwapped = true;
            }
            catch (Exception e)
            {
                CHLog.Warn("SpawnPlacer swap bindings: " + e.Message);
            }
        }

        private void RestoreCameraBindings()
        {
            if (!m_bindingsSwapped) return;
            m_bindingsSwapped = false;
            try
            {
                if (m_cc != null)
                {
                    m_cc.m_cameraRotateLeft = m_savedLeft;
                    m_cc.m_cameraRotateRight = m_savedRight;
                }
            }
            catch { }
            m_cc = null;
            m_savedLeft = null;
            m_savedRight = null;
        }

        /// <summary>Called every Update while active. dt advances Q/E rotation; pass 0 to only refresh the ray.</summary>
        public void Tick(float dt)
        {
            if (!Active) return;
            try
            {
                if (dt > 0f)
                {
                    float turn = 0f;
                    if (Input.GetKey(KeyCode.E)) turn += 1f;
                    if (Input.GetKey(KeyCode.Q)) turn -= 1f;
                    if (Mathf.Abs(turn) > 0.01f)
                    {
                        YawOffsetDeg += turn * 95f * dt;
                        YawOffsetDeg = Mathf.Repeat(YawOffsetDeg + 180f, 360f) - 180f;
                    }
                }

                Camera cam = null;
                try { if (m_cc != null) cam = m_cc.m_camera; } catch { }
                if (cam == null) cam = Camera.main;
                if (cam == null) return;

                Vector3 pref = cam.transform.forward;
                pref.y = 0f;
                if (pref.sqrMagnitude < 0.0004f)
                {
                    pref = cam.transform.up;
                    pref.y = 0f;
                }
                if (pref.sqrMagnitude < 0.0004f) pref = m_lastPref;
                pref.Normalize();
                m_lastPref = pref;

                Vector3 mp = Input.mousePosition;
                Ray ray = cam.ScreenPointToRay(new Vector3(mp.x, mp.y, 0f));
                GameBridge.SpawnSpot spot = GameBridge.QuerySpawnSpot(ray, pref,
                    Spec != null ? Spec.HalfLength : 0f,
                    Spec != null ? Spec.HalfWidth : 0f,
                    YawOffsetDeg);
                HasSpot = spot.hasRaw;
                Valid = spot.valid;
                OnRoad = spot.onRoad;
                Reason = spot.reason;

                if (spot.valid)
                {
                    Vector3 baseDir = spot.dir;
                    baseDir.y = 0f;
                    if (baseDir.sqrMagnitude < 0.0001f) baseDir = pref;
                    baseDir.Normalize();
                    Vector3 dir = Quaternion.AngleAxis(YawOffsetDeg, Vector3.up) * baseDir;
                    Pos = spot.pos;
                    Rot = Quaternion.LookRotation(dir, Vector3.up);
                }
                else if (spot.hasRaw)
                {
                    Pos = spot.rawPos;
                    Vector3 dir = Quaternion.AngleAxis(YawOffsetDeg, Vector3.up) * pref;
                    Rot = Quaternion.LookRotation(dir, Vector3.up);
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("SpawnPlacer.Tick", e);
            }
        }

        /// <summary>Draws the translucent preview and heading arrow for the current frame.</summary>
        public void Draw()
        {
            if (!Active || !HasSpot || m_mesh == null || m_mat == null) return;
            try
            {
                Color col = Valid ? m_ghostColor : new Color(0.96f, 0.22f, 0.18f, 1f);
                col.a = Valid ? 0.48f : 0.36f;
                SetMaterialColor(m_mat, col);
                float lift = Valid ? 0.12f : 0.25f;
                Matrix4x4 mat = Matrix4x4.TRS(Pos + Vector3.up * lift, Rot, Vector3.one);
                Mesh mesh = m_ghostMesh != null ? m_ghostMesh : m_mesh;
                Graphics.DrawMesh(mesh, mat, m_mat, 0);

                if (Valid && m_arrow != null && m_arrowMat != null)
                {
                    Vector3 heading = Rot * Vector3.forward;
                    float len = Spec != null ? Spec.Length : 4.5f;
                    float scale = Mathf.Clamp(len * 0.20f, 0.85f, 1.55f);
                    Vector3 ap = Pos + heading * (len * 0.5f + 1.0f * scale) + Vector3.up * 0.34f;
                    Matrix4x4 am = Matrix4x4.TRS(ap, Rot, new Vector3(scale, 1f, scale));
                    SetMaterialColor(m_arrowMat, new Color(0.10f, 0.95f, 0.85f, 0.95f));
                    Graphics.DrawMesh(m_arrow, am, m_arrowMat, 0);
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("SpawnPlacer.Draw", e);
            }
        }

        private static void SetMaterialColor(Material m, Color c)
        {
            if (m == null) return;
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            try { m.color = c; } catch { }
        }

        /// <summary>
        /// The game only ships legacy shaders: Unity's built-in "Standard" is stripped from the
        /// player, so asking for it silently fell back to the opaque Legacy Diffuse shader and
        /// the "ghost" preview rendered as a solid car. Use the same transparent shader family
        /// as the exit fade-out (Legacy Transparent/Diffuse, or Sprites/Default as a last
        /// resort) so the preview really is alpha-blended.
        /// </summary>
        private static Shader FindGhostShader()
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
            for (int i = 0; i < candidates.Length; i++)
            {
                Shader sh = Shader.Find(candidates[i]);
                if (sh != null) return sh;
            }
            return Shader.Find("Diffuse");
        }

        /// <summary>
        /// Vertex-colour neutralised copy of the prefab mesh. CS vehicle meshes carry paint/tint
        /// data in vertex colours; Sprites/Default multiplies them in and would turn the ghost
        /// dark, so whiten them once for the preview (the original mesh stays untouched).
        /// </summary>
        private static Mesh MakeGhostMesh(Mesh src)
        {
            try
            {
                Mesh copy = UnityEngine.Object.Instantiate(src);
                copy.name = src.name + "_ghost";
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

        private static Material MakeGhostMaterial(Color tint, Texture tex)
        {
            Shader sh = FindGhostShader();
            if (sh == null) sh = Shader.Find("Sprites/Default");
            Material m = new Material(sh);
            m.name = "CityHorizonSpawnGhost";
            try
            {
                if (tex != null && m.HasProperty("_MainTex")) m.mainTexture = tex;
                // Only the built-in Standard shader needs its blend state configured by hand;
                // the legacy transparent shaders are already alpha-blended.
                if (sh != null && sh.name == "Standard")
                {
                    m.SetFloat("_Mode", 2f);
                    m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                    m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                    m.SetInt("_ZWrite", 0);
                    m.DisableKeyword("_ALPHATEST_ON");
                    m.EnableKeyword("_ALPHABLEND_ON");
                    m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                    if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.2f);
                    if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
                }
                m.renderQueue = 3000;
            }
            catch { }
            SetMaterialColor(m, tint);
            return m;
        }

        private static Mesh MakeArrowMesh()
        {
            // Double-sided flat arrow pointing +Z; drawn just above the ground.
            Mesh m = new Mesh();
            m.name = "CityHorizonPlaceArrow";
            m.hideFlags = HideFlags.HideAndDontSave;
            Vector3[] v = new Vector3[]
            {
                new Vector3(-0.16f, 0f, -0.55f), // 0
                new Vector3( 0.16f, 0f, -0.55f), // 1
                new Vector3( 0.16f, 0f,  0.28f), // 2
                new Vector3(-0.16f, 0f,  0.28f), // 3
                new Vector3(-0.46f, 0f,  0.28f), // 4
                new Vector3( 0.46f, 0f,  0.28f), // 5
                new Vector3( 0f,    0f,  1.25f)  // 6
            };
            int[] tris = new int[]
            {
                0, 1, 2, 0, 2, 3,
                0, 2, 1, 0, 3, 2,
                4, 5, 6, 4, 6, 5
            };
            Vector3[] n = new Vector3[v.Length];
            Vector2[] uv = new Vector2[v.Length];
            for (int i = 0; i < v.Length; i++) { n[i] = Vector3.up; uv[i] = Vector2.zero; }
            m.vertices = v;
            m.triangles = tris;
            m.normals = n;
            m.uv = uv;
            m.RecalculateBounds();
            return m;
        }
    }
}