using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Screen-space silhouette outline for the spawn placement ghost. The vehicle mesh is
    /// projected with the live camera, rasterised into a small CPU mask, and turned into a
    /// crisp rim plus a faint outer glow, which is drawn as a GUI overlay directly on top of
    /// the rendered ghost. Keeping it in screen space gives a constant, anti-aliased stroke
    /// at any zoom without needing custom shaders (CS1 only ships a stripped shader set).
    /// </summary>
    public class GhostOutline
    {
        private const int TexSize = 384;
        private const float PadPx = 12f;          // room for the outer glow, in screen pixels
        private const float CrispHalfPx = 1.05f;  // half of the ~2 px crisp rim, in screen pixels
        private const float GlowPx = 6.5f;        // outer glow radius, in screen pixels
        private const float GlowAlpha = 0.28f;

        private Vector3[] m_verts;
        private int[] m_tris;
        private float[] m_sx, m_sy, m_sw;

        private Texture2D m_tex;
        private Color32[] m_texPixels;
        private byte[] m_mask;
        private float[] m_dist;

        private bool m_hasOverlay;
        private Rect m_dest;
        private Rect m_uv;

        // Matches the UI's steel-blue / ice-blue accents; the invalid state is the same
        // treatment in a soft warm red so it stays unmistakably "blocked".
        private static readonly Color32 BlueOutline = new Color32(155, 230, 255, 255);
        private static readonly Color32 RedOutline = new Color32(255, 162, 152, 255);

        public void Prepare(Mesh mesh)
        {
            Dispose();
            if (mesh == null) return;
            try
            {
                m_verts = mesh.vertices;
                m_tris = mesh.triangles;
                if (m_verts == null || m_verts.Length == 0 || m_tris == null || m_tris.Length < 3) return;
                m_sx = new float[m_verts.Length];
                m_sy = new float[m_verts.Length];
                m_sw = new float[m_verts.Length];
                int cap = TexSize * TexSize;
                m_mask = new byte[cap];
                m_dist = new float[cap];
                m_texPixels = new Color32[cap];
                m_tex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32, false);
                m_tex.name = "CityHorizonGhostOutline";
                m_tex.hideFlags = HideFlags.HideAndDontSave;
                m_tex.filterMode = FilterMode.Bilinear;
                m_tex.wrapMode = TextureWrapMode.Clamp;
                m_tex.SetPixels32(m_texPixels);
                m_tex.Apply(false, false);
            }
            catch (Exception e)
            {
                CHLog.Warn("GhostOutline.Prepare: " + e.Message);
                Dispose();
            }
        }

        public void Dispose()
        {
            try { if (m_tex != null) UnityEngine.Object.Destroy(m_tex); } catch { }
            m_tex = null;
            m_texPixels = null;
            m_mask = null;
            m_dist = null;
            m_sx = m_sy = m_sw = null;
            m_verts = null;
            m_tris = null;
            m_hasOverlay = false;
        }

        public void Hide()
        {
            m_hasOverlay = false;
        }

        public void Update(Matrix4x4 model, Camera cam, bool valid)
        {
            m_hasOverlay = false;
            if (m_tex == null || cam == null || m_verts == null || m_tris == null) return;
            try
            {
                int sw = Screen.width, sh = Screen.height;
                if (sw <= 1 || sh <= 1) return;

                Matrix4x4 vp = cam.projectionMatrix * cam.worldToCameraMatrix * model;
                float m00 = vp.m00, m01 = vp.m01, m02 = vp.m02, m03 = vp.m03;
                float m10 = vp.m10, m11 = vp.m11, m12 = vp.m12, m13 = vp.m13;
                float m30 = vp.m30, m31 = vp.m31, m32 = vp.m32, m33 = vp.m33;

                float minX = float.MaxValue, minY = float.MaxValue;
                float maxX = float.MinValue, maxY = float.MinValue;
                Vector3[] verts = m_verts;
                float[] sxArr = m_sx, syArr = m_sy, swArr = m_sw;
                for (int i = 0; i < verts.Length; i++)
                {
                    Vector3 v = verts[i];
                    float cw = m30 * v.x + m31 * v.y + m32 * v.z + m33;
                    if (cw <= 0.001f) { swArr[i] = -1f; continue; }
                    float inv = 1f / cw;
                    float cx = m00 * v.x + m01 * v.y + m02 * v.z + m03;
                    float cy = m10 * v.x + m11 * v.y + m12 * v.z + m13;
                    float sx = (cx * inv * 0.5f + 0.5f) * sw;
                    float sy = (0.5f - cy * inv * 0.5f) * sh; // top-left origin, pixels
                    sxArr[i] = sx;
                    syArr[i] = sy;
                    swArr[i] = cw;
                    if (sx < minX) minX = sx;
                    if (sx > maxX) maxX = sx;
                    if (sy < minY) minY = sy;
                    if (sy > maxY) maxY = sy;
                }
                if (minX > maxX) return;
                if (maxX < -PadPx || minX > sw + PadPx || maxY < -PadPx || minY > sh + PadPx) return;

                float bw = (maxX - minX) + PadPx * 2f;
                float bh = (maxY - minY) + PadPx * 2f;
                float s = Mathf.Min(1f, (TexSize - 2f) / Mathf.Max(bw, bh));
                int w = TexSize, h = TexSize;
                w = Mathf.Min(w, Mathf.CeilToInt(bw * s) + 1);
                h = Mathf.Min(h, Mathf.CeilToInt(bh * s) + 1);
                if (w < 2 || h < 2) return;
                float ox = minX - PadPx;
                float oy = minY - PadPx;

                Array.Clear(m_mask, 0, w * h);

                // Rasterise every triangle (double-sided) into the silhouette mask.
                int[] tris = m_tris;
                byte[] mask = m_mask;
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int ia = tris[t], ib = tris[t + 1], ic = tris[t + 2];
                    if (swArr[ia] <= 0f || swArr[ib] <= 0f || swArr[ic] <= 0f) continue;
                    float ax = (sxArr[ia] - ox) * s, ay = (syArr[ia] - oy) * s;
                    float bx = (sxArr[ib] - ox) * s, by = (syArr[ib] - oy) * s;
                    float cx = (sxArr[ic] - ox) * s, cy = (syArr[ic] - oy) * s;
                    float den = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
                    if (Mathf.Abs(den) < 0.01f) continue;
                    float sign = den > 0f ? 1f : -1f;
                    int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(ax, Mathf.Min(bx, cx))));
                    int x1 = Mathf.Min(w - 1, Mathf.CeilToInt(Mathf.Max(ax, Mathf.Max(bx, cx))));
                    int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(ay, Mathf.Min(by, cy))));
                    int y1 = Mathf.Min(h - 1, Mathf.CeilToInt(Mathf.Max(ay, Mathf.Max(by, cy))));
                    if (x0 > x1 || y0 > y1) continue;

                    // Edge coefficients (relative to each edge's start vertex), scaled by sign.
                    float d0x = bx - ax, d0y = by - ay;
                    float d1x = cx - bx, d1y = cy - by;
                    float d2x = ax - cx, d2y = ay - cy;
                    for (int y = y0; y <= y1; y++)
                    {
                        float py = y + 0.5f - ay;
                        int row = y * w;
                        for (int x = x0; x <= x1; x++)
                        {
                            float px = x + 0.5f - ax;
                            if ((d0x * py - d0y * px) * sign < 0f) continue;
                            float px1 = x + 0.5f - bx, py1 = y + 0.5f - by;
                            if ((d1x * py1 - d1y * px1) * sign < 0f) continue;
                            float px2 = x + 0.5f - cx, py2 = y + 0.5f - cy;
                            if ((d2x * py2 - d2y * px2) * sign < 0f) continue;
                            mask[row + x] = 1;
                        }
                    }
                }

                // Distance to the nearest inner-boundary pixel (chamfer 2-pass).
                float[] dist = m_dist;
                const float INF = 1e6f;
                bool any = false;
                for (int y = 0; y < h; y++)
                {
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int idx = row + x;
                        if (mask[idx] == 0) { dist[idx] = INF; continue; }
                        any = true;
                        bool boundary = x == 0 || y == 0 || x == w - 1 || y == h - 1
                            || mask[idx - 1] == 0 || mask[idx + 1] == 0
                            || mask[idx - w] == 0 || mask[idx + w] == 0;
                        dist[idx] = boundary ? 0f : INF;
                    }
                }
                if (!any) return;

                const float Diag = 1.41421356f;
                for (int y = 0; y < h; y++)
                {
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int idx = row + x;
                        float d = dist[idx];
                        if (d == 0f) continue;
                        if (y > 0)
                        {
                            float v = dist[idx - w] + 1f; if (v < d) d = v;
                            if (x > 0) { v = dist[idx - w - 1] + Diag; if (v < d) d = v; }
                            if (x + 1 < w) { v = dist[idx - w + 1] + Diag; if (v < d) d = v; }
                        }
                        if (x > 0) { float v = dist[idx - 1] + 1f; if (v < d) d = v; }
                        dist[idx] = d;
                    }
                }
                for (int y = h - 1; y >= 0; y--)
                {
                    int row = y * w;
                    for (int x = w - 1; x >= 0; x--)
                    {
                        int idx = row + x;
                        float d = dist[idx];
                        if (d == 0f) continue;
                        if (y + 1 < h)
                        {
                            float v = dist[idx + w] + 1f; if (v < d) d = v;
                            if (x > 0) { v = dist[idx + w - 1] + Diag; if (v < d) d = v; }
                            if (x + 1 < w) { v = dist[idx + w + 1] + Diag; if (v < d) d = v; }
                        }
                        if (x + 1 < w) { float v = dist[idx + 1] + 1f; if (v < d) d = v; }
                        dist[idx] = d;
                    }
                }

                Color32 rgb = valid ? BlueOutline : RedOutline;
                float rCrisp = Mathf.Max(0.9f, CrispHalfPx * s);
                float rGlow = Mathf.Max(2.4f, GlowPx * s);
                Color32[] outPx = m_texPixels;
                byte alphaByte;
                for (int y = 0; y < h; y++)
                {
                    int row = y * w;
                    int trow = (h - 1 - y) * TexSize; // texture rows are bottom-up; region sits bottom-left
                    for (int x = 0; x < w; x++)
                    {
                        int idx = row + x;
                        float d = dist[idx];
                        if (d > rGlow + 0.6f)
                        {
                            outPx[trow + x] = new Color32(0, 0, 0, 0);
                            continue;
                        }
                        bool inside = mask[idx] != 0;
                        float aCrisp = inside
                            ? Mathf.Clamp01((rCrisp + 0.55f - d) / 0.75f)
                            : Mathf.Clamp01((rCrisp + 0.35f - d) / 0.75f);
                        float aGlow = 0f;
                        if (!inside && d < rGlow)
                        {
                            float tt = 1f - d / rGlow;
                            aGlow = GlowAlpha * tt * tt;
                        }
                        float a = Mathf.Max(aCrisp, aGlow);
                        alphaByte = (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255);
                        outPx[trow + x] = new Color32(rgb.r, rgb.g, rgb.b, alphaByte);
                    }
                }
                m_tex.SetPixels32(outPx);
                m_tex.Apply(false, false);
                m_dest = new Rect(ox, oy, w / s, h / s);
                m_uv = new Rect(0f, 0f, w / (float)TexSize, h / (float)TexSize);
                m_hasOverlay = true;
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("GhostOutline.Update", e);
                m_hasOverlay = false;
            }
        }

        public void DrawOverlay()
        {
            if (!m_hasOverlay || m_tex == null) return;
            try
            {
                if (Event.current == null || Event.current.type != EventType.Repaint) return;
                Matrix4x4 old = GUI.matrix;
                Color oldColor = GUI.color;
                GUI.matrix = Matrix4x4.identity;
                GUI.color = Color.white;
                GUI.DrawTextureWithTexCoords(m_dest, m_tex, m_uv, true);
                GUI.color = oldColor;
                GUI.matrix = old;
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("GhostOutline.DrawOverlay", e);
            }
        }
    }
}