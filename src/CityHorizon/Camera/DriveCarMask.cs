using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Screen-space silhouette mask for the player's own vehicle while driving. The active
    /// vehicle mesh (all cars of a rail consist) is projected with the live camera and
    /// rasterised on the CPU into a small linear texture, which the motion-blur reconstruct
    /// shader samples to keep only the real body sharp. The texture is fitted to the car's
    /// screen bounding box, so edge quality stays sharp at any distance, and unlike the old
    /// projected AABB + depth slab it never protects road pixels around the car.
    /// </summary>
    internal sealed class DriveCarMask
    {
        public const int ModeRect = 0;     // plain screen rectangle (hood / roof / wheel close-ups)
        public const int ModeDepthBox = 1; // projected AABB + view-depth slab (unreadable-mesh fallback)
        public const int ModeTexture = 2;  // rasterised exact silhouette texture

        private const int W = 512;
        private const int H = 288;
        private const float PadTexels = 2f;
        private static readonly Color32 White = new Color32(255, 255, 255, 255);

        private sealed class MeshData
        {
            public Mesh Mesh;
            public Vector3[] Verts;
            public int[] Tris;
            public float[] VX, VY, VZ;
            public float[] SX, SY;
            public bool[] Front;
        }

        private readonly List<MeshData> m_meshes = new List<MeshData>();
        private readonly List<Mesh> m_drawMeshes = new List<Mesh>();
        private readonly List<Matrix4x4> m_drawMatrices = new List<Matrix4x4>();
        private Texture2D m_tex;
        private Color32[] m_pixels;
        private bool m_any;

        private Vector3 m_camPos;
        private Quaternion m_invCam = Quaternion.identity;
        private float m_tanHalf = 1f;
        private float m_aspect = 16f / 9f;
        private float m_nearZ = 0.5f;
        private float m_projMinU, m_projMaxU, m_projMinV, m_projMaxV;
        private float m_mapU0, m_mapV0, m_mapScaleU, m_mapScaleV;
        private Rect m_bounds;
        private readonly float[] m_clipX = new float[4];
        private readonly float[] m_clipY = new float[4];
        private readonly float[] m_clipZ = new float[4];
        private readonly float[] m_clipSX = new float[4];
        private readonly float[] m_clipSY = new float[4];
        private bool m_warnedRead;

        public Texture Texture { get { return m_tex; } }

        public void Dispose()
        {
            m_meshes.Clear();
            m_drawMeshes.Clear();
            m_drawMatrices.Clear();
            m_pixels = null;
            if (m_tex != null)
            {
                try { UnityEngine.Object.Destroy(m_tex); } catch { }
                m_tex = null;
            }
        }

        /// <summary>
        /// Projects and rasterises the active vehicle into the mask texture. Returns true when
        /// the vehicle covers at least one on-screen sample; bounds is the normalized screen
        /// rectangle the mask texture maps to (used by the shader for early-out and UV lookup).
        /// If the mesh cannot be read (or rasterisation throws), meshFailed is set so the
        /// caller can fall back to the old depth-gated box. If the vehicle is simply
        /// off-screen/behind the camera, both the return value and meshFailed are false.
        /// </summary>
        public bool Build(Camera cam, IDriveVehicle vehicle, Vector3 rootPos, Quaternion rootRot,
            float bodyOffsetY, VehicleSpec spec, out Rect bounds, out bool meshFailed)
        {
            bounds = new Rect();
            meshFailed = false;
            if (cam == null || spec == null || spec.Info == null) return false;
            try
            {
                if (!EnsureTexture()) { meshFailed = true; return false; }

                float fov = Mathf.Clamp(cam.fieldOfView, 1f, 170f);
                m_tanHalf = Mathf.Max(0.05f, Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad));
                m_aspect = (cam.aspect > 0.05f) ? cam.aspect : (W / (float)H);
                m_camPos = cam.transform.position;
                m_invCam = Quaternion.Inverse(cam.transform.rotation);
                m_nearZ = Mathf.Max(0.05f, cam.nearClipPlane);

                m_drawMeshes.Clear();
                m_drawMatrices.Clear();

                // Prefer the renderer's live draw list so the silhouette follows the actual body
                // and animated wheel parts (steering, spin, suspension) or every rail consist car.
                if (vehicle != null && vehicle.Root != null)
                {
                    VehicleMeshRenderer renderer = vehicle.Root.GetComponent<VehicleMeshRenderer>();
                    if (renderer != null) renderer.CollectMaskDraws(m_drawMeshes, m_drawMatrices);
                }

                bool anySupported = false;
                if (m_drawMeshes.Count == 0)
                {
                    // Fallback when the renderer is not available: use the prefab mesh(es).
                    RailVehicle rail = vehicle as RailVehicle;
                    if (rail != null && rail.CarCount > 0)
                    {
                        for (int i = 0; i < rail.CarCount; i++)
                        {
                            Vector3 pos;
                            Quaternion rot;
                            if (!rail.GetCarPose(i, out pos, out rot)) continue;
                            VehicleInfo ci = rail.CarInfo(i);
                            Mesh mesh = (ci != null && ci.m_mesh != null) ? ci.m_mesh : spec.Info.m_mesh;
                            if (mesh == null) continue;
                            Matrix4x4 m = Matrix4x4.TRS(pos, rot, Vector3.one);
                            if (ci != null) m = m * Matrix4x4.Translate(RailConsist.MeshOffset(ci));
                            m_drawMeshes.Add(mesh);
                            m_drawMatrices.Add(m);
                        }
                    }
                    else
                    {
                        Mesh mesh = spec.Info.m_mesh;
                        if (mesh != null)
                        {
                            Matrix4x4 m = Matrix4x4.TRS(rootPos, rootRot, Vector3.one)
                                * Matrix4x4.Translate(new Vector3(0f, bodyOffsetY, 0f));
                            m_drawMeshes.Add(mesh);
                            m_drawMatrices.Add(m);
                        }
                    }
                }
                for (int d = 0; d < m_drawMeshes.Count; d++)
                    if (GetMeshData(m_drawMeshes[d]) != null) anySupported = true;

                if (!anySupported)
                {
                    meshFailed = true;
                    return false;
                }

                // Pass 1: project all vehicle vertices and find the visible screen bounds.
                m_projMinU = float.MaxValue;
                m_projMaxU = float.MinValue;
                m_projMinV = float.MaxValue;
                m_projMaxV = float.MinValue;
                for (int d = 0; d < m_drawMeshes.Count; d++)
                {
                    MeshData md = GetMeshData(m_drawMeshes[d]);
                    if (md == null) continue;
                    ProjectMesh(md, m_drawMatrices[d], false);
                }
                if (m_projMaxU <= m_projMinU || m_projMaxV <= m_projMinV) return false;

                float minU = Mathf.Clamp01(m_projMinU);
                float maxU = Mathf.Clamp01(m_projMaxU);
                float minV = Mathf.Clamp01(m_projMinV);
                float maxV = Mathf.Clamp01(m_projMaxV);
                if (maxU <= minU || maxV <= minV) return false;

                // Fit the car's screen box into the texture with a small texel margin; the
                // shader maps uv through this same rectangle before sampling the texture.
                float innerW = W - PadTexels * 2f;
                float innerH = H - PadTexels * 2f;
                float scaleU = innerW / (maxU - minU);
                float scaleV = innerH / (maxV - minV);
                m_mapU0 = minU - PadTexels / scaleU;
                m_mapV0 = minV - PadTexels / scaleV;
                m_mapScaleU = scaleU;
                m_mapScaleV = scaleV;
                float boxU1 = m_mapU0 + W / scaleU;
                float boxV1 = m_mapV0 + H / scaleV;
                m_bounds = Rect.MinMaxRect(m_mapU0, m_mapV0, boxU1, boxV1);

                // Pass 2: rasterise with coordinates mapped into the fitted texture.
                Array.Clear(m_pixels, 0, m_pixels.Length);
                m_any = false;
                for (int d = 0; d < m_drawMeshes.Count; d++)
                {
                    MeshData md = GetMeshData(m_drawMeshes[d]);
                    if (md == null) continue;
                    ProjectMesh(md, m_drawMatrices[d], true);
                    RasterizeMesh(md);
                }
                if (!m_any) return false;

                m_tex.SetPixels32(m_pixels);
                m_tex.Apply(false, false);
                bounds = m_bounds;
                return true;
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("motionblur.carmask", "Driving motion blur car mask failed: " + e.Message);
                meshFailed = true;
                return false;
            }
        }

        private bool EnsureTexture()
        {
            if (m_tex != null && m_pixels != null) return true;
            try
            {
                m_pixels = new Color32[W * H];
                m_tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true);
                m_tex.name = "CityHorizonMotionBlurCarMask";
                m_tex.hideFlags = HideFlags.HideAndDontSave;
                m_tex.filterMode = FilterMode.Bilinear;
                m_tex.wrapMode = TextureWrapMode.Clamp;
                m_tex.anisoLevel = 0;
                m_tex.SetPixels32(m_pixels);
                m_tex.Apply(false, false);
                return true;
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("motionblur.carmask.tex", "Driving motion blur car mask texture failed: " + e.Message);
                m_tex = null;
                m_pixels = null;
                return false;
            }
        }

        private MeshData GetMeshData(Mesh mesh)
        {
            for (int i = 0; i < m_meshes.Count; i++)
                if (ReferenceEquals(m_meshes[i].Mesh, mesh)) return m_meshes[i];

            MeshData md = new MeshData();
            md.Mesh = mesh;
            try
            {
                md.Verts = mesh.vertices;
                md.Tris = mesh.triangles;
            }
            catch
            {
                md.Verts = null;
                md.Tris = null;
            }
            if (md.Verts == null || md.Tris == null || md.Verts.Length == 0 || md.Tris.Length < 3)
            {
                md.Verts = null;
                md.Tris = null;
                m_meshes.Add(md);
                if (!m_warnedRead)
                {
                    m_warnedRead = true;
                    CHLog.WarnOnce("motionblur.carmask.read", "Driving motion blur car mask: vehicle mesh is not readable; using rectangular fallback.");
                }
                return null;
            }
            int n = md.Verts.Length;
            md.VX = new float[n];
            md.VY = new float[n];
            md.VZ = new float[n];
            md.SX = new float[n];
            md.SY = new float[n];
            md.Front = new bool[n];
            m_meshes.Add(md);
            return md;
        }

        /// <summary>
        /// Projects the mesh into view space. With draw=false the screen arrays hold normalized
        /// viewport coordinates and feed the bounding-box pass; with draw=true they hold mask
        /// texture pixel coordinates for rasterisation.
        /// </summary>
        private void ProjectMesh(MeshData md, Matrix4x4 model, bool draw)
        {
            int n = md.Verts.Length;
            Vector3 camPos = m_camPos;
            Quaternion invCam = m_invCam;
            float tanHalf = m_tanHalf;
            float invTan = 1f / tanHalf;
            float invTanAsp = invTan / m_aspect;
            float nearZ = m_nearZ;
            for (int i = 0; i < n; i++)
            {
                Vector3 w = model.MultiplyPoint3x4(md.Verts[i]);
                Vector3 lc = invCam * (w - camPos);
                md.VX[i] = lc.x;
                md.VY[i] = lc.y;
                md.VZ[i] = lc.z;
                if (lc.z >= nearZ)
                {
                    md.Front[i] = true;
                    float invZ = 1f / lc.z;
                    float u = 0.5f + 0.5f * lc.x * invZ * invTanAsp;
                    float v = 0.5f + 0.5f * lc.y * invZ * invTan;
                    if (draw)
                    {
                        md.SX[i] = (u - m_mapU0) * m_mapScaleU;
                        md.SY[i] = (v - m_mapV0) * m_mapScaleV;
                    }
                    else
                    {
                        md.SX[i] = u;
                        md.SY[i] = v;
                        if (u < m_projMinU) m_projMinU = u;
                        if (u > m_projMaxU) m_projMaxU = u;
                        if (v < m_projMinV) m_projMinV = v;
                        if (v > m_projMaxV) m_projMaxV = v;
                    }
                }
                else
                {
                    md.Front[i] = false;
                }
            }
        }

        private void RasterizeMesh(MeshData md)
        {
            int n = md.Verts.Length;
            int[] tris = md.Tris;
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int ia = tris[t];
                int ib = tris[t + 1];
                int ic = tris[t + 2];
                if (ia < 0 || ib < 0 || ic < 0 || ia >= n || ib >= n || ic >= n) continue;
                bool fa = md.Front[ia], fb = md.Front[ib], fc = md.Front[ic];
                if (fa && fb && fc)
                {
                    RasterizeTri(md.SX[ia], md.SY[ia], md.SX[ib], md.SY[ib], md.SX[ic], md.SY[ic]);
                }
                else if (fa || fb || fc)
                {
                    ClipAndRasterize(md, ia, ib, ic);
                }
            }
        }

        private void AddClip(MeshData md, int idx, ref int count)
        {
            if (count >= 4) return;
            m_clipX[count] = md.VX[idx];
            m_clipY[count] = md.VY[idx];
            m_clipZ[count] = md.VZ[idx];
            count++;
        }

        private void ClipEdge(MeshData md, int ia, int ib, float nearZ, ref int count)
        {
            float az = md.VZ[ia];
            float bz = md.VZ[ib];
            bool ain = az >= nearZ;
            bool bin = bz >= nearZ;
            if (ain && bin)
            {
                AddClip(md, ib, ref count);
                return;
            }
            if (!ain && !bin) return;

            float t = (nearZ - az) / (bz - az);
            if (count < 4)
            {
                m_clipX[count] = md.VX[ia] + (md.VX[ib] - md.VX[ia]) * t;
                m_clipY[count] = md.VY[ia] + (md.VY[ib] - md.VY[ia]) * t;
                m_clipZ[count] = nearZ;
                count++;
            }
            if (bin) AddClip(md, ib, ref count);
        }

        private void ClipAndRasterize(MeshData md, int ia, int ib, int ic)
        {
            int count = 0;
            ClipEdge(md, ia, ib, m_nearZ, ref count);
            ClipEdge(md, ib, ic, m_nearZ, ref count);
            ClipEdge(md, ic, ia, m_nearZ, ref count);
            if (count < 3) return;

            float invTan = 1f / m_tanHalf;
            float invTanAsp = invTan / m_aspect;
            for (int i = 0; i < count; i++)
            {
                float invZ = 1f / m_clipZ[i];
                float u = 0.5f + 0.5f * m_clipX[i] * invZ * invTanAsp;
                float v = 0.5f + 0.5f * m_clipY[i] * invZ * invTan;
                m_clipSX[i] = (u - m_mapU0) * m_mapScaleU;
                m_clipSY[i] = (v - m_mapV0) * m_mapScaleV;
            }
            for (int i = 1; i + 1 < count; i++)
                RasterizeTri(m_clipSX[0], m_clipSY[0], m_clipSX[i], m_clipSY[i], m_clipSX[i + 1], m_clipSY[i + 1]);
        }

        private void RasterizeTri(float ax, float ay, float bx, float by, float cx, float cy)
        {
            float minX = Mathf.Min(ax, Mathf.Min(bx, cx));
            float maxX = Mathf.Max(ax, Mathf.Max(bx, cx));
            float minY = Mathf.Min(ay, Mathf.Min(by, cy));
            float maxY = Mathf.Max(ay, Mathf.Max(by, cy));
            if (maxX <= 0f || minX >= W || maxY <= 0f || minY >= H) return;

            float den = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
            if (Mathf.Abs(den) < 1e-7f) return;
            float sign = den > 0f ? 1f : -1f;

            int x0 = Mathf.Max(0, Mathf.FloorToInt(minX));
            int x1 = Mathf.Min(W - 1, Mathf.CeilToInt(maxX));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(minY));
            int y1 = Mathf.Min(H - 1, Mathf.CeilToInt(maxY));
            if (x0 > x1 || y0 > y1) return;

            float d0x = bx - ax, d0y = by - ay;
            float d1x = cx - bx, d1y = cy - by;
            float d2x = ax - cx, d2y = ay - cy;
            Color32[] px = m_pixels;
            for (int y = y0; y <= y1; y++)
            {
                float py = y + 0.5f - ay;
                float py1 = y + 0.5f - by;
                float py2 = y + 0.5f - cy;
                int row = y * W;
                for (int x = x0; x <= x1; x++)
                {
                    float px0 = x + 0.5f - ax;
                    if ((d0x * py - d0y * px0) * sign < 0f) continue;
                    float px1 = x + 0.5f - bx;
                    if ((d1x * py1 - d1y * px1) * sign < 0f) continue;
                    float px2 = x + 0.5f - cx;
                    if ((d2x * py2 - d2y * px2) * sign < 0f) continue;
                    int idx = row + x;
                    if (px[idx].r != 0) continue;
                    px[idx] = White;
                    m_any = true;
                }
            }
        }
    }
}
