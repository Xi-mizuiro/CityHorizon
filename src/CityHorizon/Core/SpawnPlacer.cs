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
        public bool TooFar { get; private set; }
        public int Reason { get; private set; }   // 0 ok, 1 water, 2 building, 3 no hit, 4 view too far, 5 no track
        public Vector3 Pos { get; private set; }
        public Quaternion Rot { get; private set; }
        public float YawOffsetDeg { get; private set; }
        public bool IsRail { get; private set; }
        public bool HasRailPose { get; private set; }
        public RailTrack.PoseState RailPose { get; private set; }

        private Mesh m_mesh;
        private Mesh m_ghostMesh;
        private Material m_mat;
        private Mesh m_arrow;
        private Material m_arrowMat;
        private Texture2D m_blueTex;
        private Texture2D m_redTex;
        private Vector3 m_lastPref = Vector3.forward;

        // Rail consist preview
        private System.Collections.Generic.List<VehicleInfo> m_railCars;
        private System.Collections.Generic.List<bool> m_railInverted;
        private Mesh[] m_railGhosts;
        private Vector3[] m_railOffsets;
        private Vector3[] m_railCarPos;
        private Quaternion[] m_railCarRot;
        private bool[] m_railCarValid;

        // Beyond this camera-to-target distance the ghost preview shrinks to a few pixels and
        // placement becomes a guessing game, so the placer refuses with a clear "zoom in" hint
        // instead of letting the finite pick ray silently miss the ground.
        public const float MaxPlaceDistance = 5000f;
        // The pick ray must reach the ground from any screen position while within MaxPlaceDistance.
        private const float RayLengthGroundFactor = 3f;
        private const float RayLengthPadding = 2500f;
        private const float RayLengthMin = 8000f;
        private const float RayLengthMax = 24000f;

        private readonly GhostOutline m_outline = new GhostOutline();
        private Camera m_cam;
        private bool m_outlineActive;
        private Matrix4x4 m_drawModel;
        private bool m_drawValid;

        // Blueprint hologram palette: deep navy shadows, steel-blue mids, ice-blue highlights.
        private static readonly Color BlueShadow = new Color(0.045f, 0.12f, 0.21f);
        private static readonly Color BlueMid = new Color(0.24f, 0.60f, 0.88f);
        private static readonly Color BlueHi = new Color(0.82f, 0.95f, 1.0f);
        private static readonly Color RedShadow = new Color(0.20f, 0.045f, 0.05f);
        private static readonly Color RedMid = new Color(0.76f, 0.20f, 0.18f);
        private static readonly Color RedHi = new Color(1.0f, 0.80f, 0.76f);
        private static readonly Color ArrowBlue = new Color(0.61f, 0.90f, 1.0f, 0.95f);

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
            IsRail = spec.IsRail;
            HasRailPose = false;
            m_mesh = entry.Info.m_mesh;

            try
            {
                m_ghostMesh = MakeGhostMesh(m_mesh);
                if (IsRail)
                {
                    m_railCars = new System.Collections.Generic.List<VehicleInfo>();
                    m_railInverted = new System.Collections.Generic.List<bool>();
                    RailConsist.Build(entry.Info, m_railCars, m_railInverted);
                    m_railGhosts = new Mesh[m_railCars.Count];
                    m_railOffsets = new Vector3[m_railCars.Count];
                    m_railCarPos = new Vector3[m_railCars.Count];
                    m_railCarRot = new Quaternion[m_railCars.Count];
                    m_railCarValid = new bool[m_railCars.Count];
                    for (int i = 0; i < m_railCars.Count; i++)
                    {
                        VehicleInfo ci = m_railCars[i];
                        m_railOffsets[i] = RailConsist.MeshOffset(ci);
                        if (i == 0) m_railGhosts[i] = m_ghostMesh;
                        else m_railGhosts[i] = ci != null && ci.m_mesh != null ? MakeGhostMesh(ci.m_mesh) : m_ghostMesh;
                    }
                }
                Texture tex = null;
                try { if (entry.Info.m_material != null) tex = entry.Info.m_material.mainTexture; } catch { }
                m_blueTex = MakeBlueprintTexture(tex, BlueShadow, BlueMid, BlueHi);
                m_redTex = MakeBlueprintTexture(tex, RedShadow, RedMid, RedHi);
                Texture initialTex = m_blueTex != null ? (Texture)m_blueTex : tex;
                m_mat = MakeGhostMaterial(Color.white, initialTex);
                m_arrow = MakeArrowMesh();
                m_arrowMat = MakeGhostMaterial(ArrowBlue, null);
                m_outline.Prepare(m_ghostMesh != null ? m_ghostMesh : m_mesh);
                CHLog.Info("Ghost preview material: " + (m_mat != null && m_mat.shader != null ? m_mat.shader.name : "null")
                    + ", srcTex=" + (tex != null ? tex.name + " " + tex.width + "x" + tex.height : "null")
                    + ", blueTex=" + (m_blueTex != null ? m_blueTex.width + "x" + m_blueTex.height : "null")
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
            TooFar = false;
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
            m_outline.Dispose();
            m_outlineActive = false;
            try { if (m_mat != null) UnityEngine.Object.Destroy(m_mat); } catch { }
            try { if (m_arrowMat != null) UnityEngine.Object.Destroy(m_arrowMat); } catch { }
            try { if (m_arrow != null) UnityEngine.Object.Destroy(m_arrow); } catch { }
            try { if (m_blueTex != null) UnityEngine.Object.Destroy(m_blueTex); } catch { }
            try { if (m_redTex != null) UnityEngine.Object.Destroy(m_redTex); } catch { }
            try
            {
                if (m_ghostMesh != null && m_ghostMesh != m_mesh) UnityEngine.Object.Destroy(m_ghostMesh);
            }
            catch { }
            if (m_railGhosts != null)
            {
                for (int i = 0; i < m_railGhosts.Length; i++)
                {
                    Mesh gm = m_railGhosts[i];
                    if (gm == null || gm == m_ghostMesh || gm == m_mesh) continue;
                    try { UnityEngine.Object.Destroy(gm); } catch { }
                }
                m_railGhosts = null;
            }
            m_railOffsets = null;
            m_railInverted = null;
            m_railCars = null;
            m_railCarPos = null;
            m_railCarRot = null;
            m_railCarValid = null;
            IsRail = false;
            HasRailPose = false;
            RailPose = new RailTrack.PoseState();
            m_mat = null;
            m_arrowMat = null;
            m_arrow = null;
            m_ghostMesh = null;
            m_mesh = null;
            m_blueTex = null;
            m_redTex = null;
            m_cam = null;
            Entry = null;
            Spec = null;
            HasSpot = false;
            Valid = false;
            OnRoad = false;
            TooFar = false;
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
                    if (IsRail)
                    {
                        // Rail consists only flip 180 degrees to change travel direction.
                        if (Input.GetKeyDown(KeyCode.Q) || Input.GetKeyDown(KeyCode.E))
                        {
                            YawOffsetDeg = Mathf.Abs(Mathf.DeltaAngle(YawOffsetDeg, 0f)) < 90f ? 180f : 0f;
                        }
                    }
                    else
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
                }

                Camera cam = null;
                CameraController cc = null;
                try { if (m_cc != null) cam = m_cc.m_camera; } catch { }
                if (cam == null) cam = GameBridge.MainCamera;
                if (cam == null) return;
                m_cam = cam;

                // Too far out: the ghost preview is sub-pixel and road picking turns into guesswork.
                // Refuse with an explicit "zoom in" state instead of letting the pick ray miss.
                bool tooFar = false;
                float camDist = 0f;
                try
                {
                    cc = m_cc != null ? m_cc : ToolsModifierControl.cameraController;
                    if (cc != null)
                    {
                        camDist = Vector3.Distance(cam.transform.position, cc.m_currentPosition);
                        tooFar = camDist > MaxPlaceDistance;
                    }
                }
                catch { }
                TooFar = tooFar;
                if (tooFar)
                {
                    HasSpot = false;
                    Valid = false;
                    OnRoad = false;
                    Reason = 4;
                    return;
                }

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
                float rayLen = Mathf.Clamp(camDist * RayLengthGroundFactor + RayLengthPadding, RayLengthMin, RayLengthMax);

                if (IsRail && Spec != null)
                {
                    HasRailPose = false;
                    GameBridge.SpawnSpot raw = GameBridge.QuerySpawnSpot(ray, pref, 0f, 0f, 0f, rayLen);
                    if (!raw.hasRaw)
                    {
                        HasSpot = false;
                        Valid = false;
                        OnRoad = false;
                        Reason = 3;
                        return;
                    }
                    RailTrack.PoseState st;
                    Vector3 wp, wd;
                    if (!RailTrack.TryFindBestLane(ray, raw.rawPos, pref, Spec.Rail, out st, out wp, out wd))
                    {
                        HasSpot = true;
                        Valid = false;
                        OnRoad = false;
                        Reason = 5;
                        Pos = raw.rawPos;
                        Rot = Quaternion.LookRotation(pref, Vector3.up);
                        return;
                    }
                    bool flip = Mathf.Abs(Mathf.DeltaAngle(YawOffsetDeg, 0f)) > 90f;
                    if (flip)
                    {
                        st.ForwardSign = -st.ForwardSign;
                        wd = -wd;
                    }
                    RailPose = st;
                    HasRailPose = true;
                    HasSpot = true;
                    Valid = true;
                    OnRoad = true;
                    Reason = 0;
                    Pos = wp;
                    wd.y = 0f;
                    if (wd.sqrMagnitude < 0.0001f) wd = pref;
                    wd.Normalize();
                    Rot = Quaternion.LookRotation(wd, Vector3.up);
                    if (m_railCars != null && m_railCarPos != null)
                        RailConsistLayout.Compute(RailPose, Spec.Rail, m_railCars, m_railInverted, m_railCarPos, m_railCarRot, m_railCarValid);
                    return;
                }
                HasRailPose = false;

                GameBridge.SpawnSpot spot = GameBridge.QuerySpawnSpot(ray, pref,
                    Spec != null ? Spec.HalfLength : 0f,
                    Spec != null ? Spec.HalfWidth : 0f,
                    YawOffsetDeg, rayLen);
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
            m_outlineActive = false;
            if (!Active || !HasSpot || m_mesh == null || m_mat == null) return;
            try
            {
                bool valid = Valid;
                Texture2D tintTex = valid ? m_blueTex : m_redTex;
                if (tintTex != null)
                {
                    if (m_mat.HasProperty("_MainTex")) m_mat.mainTexture = tintTex;
                    // Textures already carry the blueprint colour ramp; use white tint plus alpha.
                    SetMaterialColor(m_mat, new Color(1f, 1f, 1f, valid ? 0.55f : 0.46f));
                }
                else
                {
                    // Fallback when the vehicle texture could not be read: flat coloured ghost.
                    SetMaterialColor(m_mat, valid
                        ? new Color(0.30f, 0.69f, 0.96f, 0.55f)
                        : new Color(0.95f, 0.30f, 0.26f, 0.46f));
                }
                float lift = valid ? 0.12f : 0.25f;
                Matrix4x4 mat = Matrix4x4.TRS(Pos + Vector3.up * lift, Rot, Vector3.one);
                Mesh mesh = m_ghostMesh != null ? m_ghostMesh : m_mesh;
                if (IsRail && m_railGhosts != null && m_railCarPos != null)
                {
                    for (int i = 0; i < m_railGhosts.Length; i++)
                    {
                        Mesh cm = m_railGhosts[i];
                        if (cm == null) continue;
                        Vector3 cp = m_railCarPos[i] + Vector3.up * lift;
                        Quaternion cr = m_railCarRot[i];
                        Matrix4x4 cmM = Matrix4x4.TRS(cp, cr, Vector3.one);
                        if (m_railOffsets != null && i < m_railOffsets.Length)
                            cmM = cmM * Matrix4x4.Translate(m_railOffsets[i]);
                        if (i == 0) mat = cmM;
                        Graphics.DrawMesh(cm, cmM, m_mat, 0);
                    }
                }
                else
                {
                    Graphics.DrawMesh(mesh, mat, m_mat, 0);
                }

                m_drawModel = mat;
                m_drawValid = valid;
                m_outlineActive = true;

                if (valid && m_arrow != null && m_arrowMat != null)
                {
                    Vector3 heading = Rot * Vector3.forward;
                    float len = Spec != null ? Spec.Length : 4.5f;
                    float scale = Mathf.Clamp(len * 0.20f, 0.85f, 1.55f);
                    Vector3 ap = Pos + heading * (len * 0.5f + 1.0f * scale) + Vector3.up * 0.34f;
                    Matrix4x4 am = Matrix4x4.TRS(ap, Rot, new Vector3(scale, 1f, scale));
                    SetMaterialColor(m_arrowMat, ArrowBlue);
                    Graphics.DrawMesh(m_arrow, am, m_arrowMat, 0);
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("SpawnPlacer.Draw", e);
            }
        }

        /// <summary>
        /// Screen-space outline overlay for the preview. Called from OnGUI (Repaint) so the
        /// projection uses the same camera matrices that just rendered the ghost.
        /// </summary>
        public void DrawOverlay()
        {
            if (!Active || !m_outlineActive)
            {
                m_outline.Hide();
                return;
            }
            try
            {
                if (Event.current == null || Event.current.type != EventType.Repaint) return;
                Camera cam = m_cam != null ? m_cam : GameBridge.MainCamera;
                m_outline.Update(m_drawModel, cam, m_drawValid);
                m_outline.DrawOverlay();
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("SpawnPlacer.DrawOverlay", e);
            }
        }

        /// <summary>
        /// Copies a vehicle texture through a RenderTexture (works for non-readable assets) and
        /// remaps its luminance into a three-colour blueprint ramp while keeping UV alpha.
        /// </summary>
        private static Texture2D MakeBlueprintTexture(Texture src, Color shadow, Color mid, Color hi)
        {
            if (src == null) return null;
            RenderTexture rt = null;
            Texture2D readable = null;
            Texture2D result = null;
            RenderTexture prev = RenderTexture.active;
            try
            {
                int sw = src.width, sh = src.height;
                if (sw <= 0 || sh <= 0) return null;
                float sc = Mathf.Min(1f, 512f / Mathf.Max(sw, sh));
                int w = Mathf.Max(1, Mathf.RoundToInt(sw * sc));
                int h = Mathf.Max(1, Mathf.RoundToInt(sh * sc));
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                readable = new Texture2D(w, h, TextureFormat.RGBA32, false);
                readable.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                readable.Apply(false, false);
                Color32[] px = readable.GetPixels32();
                Color32[] outPx = new Color32[px.Length];
                for (int i = 0; i < px.Length; i++)
                {
                    Color32 c = px[i];
                    float lum = (0.299f * c.r + 0.587f * c.g + 0.114f * c.b) / 255f;
                    lum = Mathf.Pow(Mathf.Clamp01(lum), 0.72f);
                    Color col = lum < 0.5f
                        ? Color.Lerp(shadow, mid, lum * 2f)
                        : Color.Lerp(mid, hi, (lum - 0.5f) * 2f);
                    outPx[i] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt(col.r * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(col.g * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(col.b * 255f), 0, 255),
                        c.a);
                }
                result = new Texture2D(w, h, TextureFormat.RGBA32, false);
                result.name = "CityHorizonBlueprint";
                result.hideFlags = HideFlags.HideAndDontSave;
                result.wrapMode = src.wrapMode;
                result.filterMode = FilterMode.Bilinear;
                result.SetPixels32(outPx);
                result.Apply(false, false);
                return result;
            }
            catch (Exception e)
            {
                CHLog.Warn("Blueprint tint failed: " + e.Message);
                if (result != null) { try { UnityEngine.Object.Destroy(result); } catch { } }
                return null;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (readable != null) { try { UnityEngine.Object.Destroy(readable); } catch { } }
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