using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>Persisted garage paint selection for one prefab (original colour channel 0..3).</summary>
    [Serializable]
    public class VehiclePaintChoice
    {
        public string Prefab;
        public int Channel;
    }

    /// <summary>
    /// Vanilla vehicle paint colours. A prefab exposes up to four factory colours
    /// (VehicleInfo.m_color0..3 when m_useColorVariations is on); vanilla traffic picks one
    /// of them with new Randomizer(vehicleID).Int32(4). The player's car always used m_color0,
    /// so this helper exposes the factory palette and resolves a selected channel back to the
    /// exact original colour. Rail consists apply the same channel index to every car.
    /// </summary>
    public static class VehiclePaint
    {
        public struct Swatch
        {
            public Color Color;
            public int Channel;
        }

        private const float DuplicateEpsilon = 0.0004f; // squared RGB distance (about 0.02 per channel)

        public static bool UsesColorVariations(VehicleInfo info)
        {
            try { return info != null && info.m_useColorVariations; }
            catch { return false; }
        }

        public static int ClampChannel(VehicleInfo info, int channel)
        {
            if (channel < 0 || channel > 3) channel = 0;
            return UsesColorVariations(info) ? channel : 0;
        }

        public static Color ColorForChannel(VehicleInfo info, int channel)
        {
            if (info == null) return Color.white;
            try
            {
                if (!info.m_useColorVariations) channel = 0;
                Color c;
                switch (channel)
                {
                    case 1: c = info.m_color1; break;
                    case 2: c = info.m_color2; break;
                    case 3: c = info.m_color3; break;
                    default: c = info.m_color0; break;
                }
                if (float.IsNaN(c.r) || float.IsNaN(c.g) || float.IsNaN(c.b)
                    || float.IsInfinity(c.r) || float.IsInfinity(c.g) || float.IsInfinity(c.b))
                    c = info.m_color0;
                c.r = Mathf.Clamp01(c.r);
                c.g = Mathf.Clamp01(c.g);
                c.b = Mathf.Clamp01(c.b);
                c.a = 1f;
                return c;
            }
            catch
            {
                try
                {
                    Color c0 = info.m_color0;
                    c0.r = Mathf.Clamp01(c0.r);
                    c0.g = Mathf.Clamp01(c0.g);
                    c0.b = Mathf.Clamp01(c0.b);
                    c0.a = 1f;
                    return c0;
                }
                catch { return Color.white; }
            }
        }

        private static bool SameColor(Color a, Color b)
        {
            float dr = a.r - b.r, dg = a.g - b.g, db = a.b - b.b;
            return dr * dr + dg * dg + db * db <= DuplicateEpsilon;
        }

        /// <summary>
        /// Some stock vehicles opt out of colour variations and bake their livery straight into
        /// the body texture, leaving m_color0 at pure white. Sample the mesh-weighted surface
        /// colours from that texture so the garage chip still shows the vehicle's main colour.
        /// </summary>
        private static bool TryExtractPrimaryTextureColor(VehicleInfo info, out Color color)
        {
            color = Color.white;
            RenderTexture rt = null;
            Texture2D readable = null;
            RenderTexture prev = null;
            try
            {
                prev = RenderTexture.active;
                if (info == null || info.m_mesh == null || info.m_material == null) return false;
                Texture tex = info.m_material.mainTexture;
                if (tex == null || tex.width <= 0 || tex.height <= 0) return false;
                Mesh mesh = info.m_mesh;
                if (mesh == null || !mesh.isReadable) return false;
                Vector3[] verts = mesh.vertices;
                Vector2[] uvs = mesh.uv;
                if (verts == null || uvs == null || verts.Length == 0 || uvs.Length != verts.Length) return false;

                // Downsample the livery once; nearest lookups on this copy are plenty for a palette dot.
                float scale = Mathf.Min(1f, 96f / Mathf.Max(tex.width, tex.height));
                int tw = Mathf.Max(1, Mathf.RoundToInt(tex.width * scale));
                int th = Mathf.Max(1, Mathf.RoundToInt(tex.height * scale));
                rt = RenderTexture.GetTemporary(tw, th, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                readable = new Texture2D(tw, th, TextureFormat.RGBA32, false);
                readable.ReadPixels(new Rect(0, 0, tw, th), 0, 0, false);
                readable.Apply(false, false);
                Color32[] px = readable.GetPixels32();
                if (px == null || px.Length < tw * th) return false;

                // 8x8x8 colour bins weighted by each triangle's real surface area.
                const int Bins = 512;
                float[] wF = new float[Bins], rF = new float[Bins], gF = new float[Bins], bF = new float[Bins];
                float[] wA = new float[Bins], rA = new float[Bins], gA = new float[Bins], bA = new float[Bins];
                float totalW = 0f, keptW = 0f;
                int subCount = Mathf.Max(1, mesh.subMeshCount);
                for (int sub = 0; sub < subCount; sub++)
                {
                    int[] tris = mesh.GetTriangles(sub);
                    if (tris == null) continue;
                    for (int t = 0; t + 2 < tris.Length; t += 3)
                    {
                        int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                        if (i0 < 0 || i1 < 0 || i2 < 0 || i0 >= verts.Length || i1 >= verts.Length || i2 >= verts.Length) continue;
                        Vector3 v0 = verts[i0], v1 = verts[i1], v2 = verts[i2];
                        float area = 0.5f * Vector3.Cross(v1 - v0, v2 - v0).magnitude;
                        if (area <= 1e-7f) continue;
                        Vector2 u0 = uvs[i0], u1 = uvs[i1], u2 = uvs[i2];
                        // Centroid plus three samples inset from each corner, avoiding edge bleeding.
                        AccumulateTextureSample(px, tw, th, u0 * (1f / 3f) + u1 * (1f / 3f) + u2 * (1f / 3f), area,
                            wF, rF, gF, bF, wA, rA, gA, bA, ref keptW, ref totalW);
                        AccumulateTextureSample(px, tw, th, u0 * 0.6f + u1 * 0.2f + u2 * 0.2f, area,
                            wF, rF, gF, bF, wA, rA, gA, bA, ref keptW, ref totalW);
                        AccumulateTextureSample(px, tw, th, u0 * 0.2f + u1 * 0.6f + u2 * 0.2f, area,
                            wF, rF, gF, bF, wA, rA, gA, bA, ref keptW, ref totalW);
                        AccumulateTextureSample(px, tw, th, u0 * 0.2f + u1 * 0.2f + u2 * 0.6f, area,
                            wF, rF, gF, bF, wA, rA, gA, bA, ref keptW, ref totalW);
                    }
                }
                if (totalW <= 0f) return false;

                bool useFiltered = keptW >= totalW * 0.15f;
                float[] hw = useFiltered ? wF : wA;
                float[] hr = useFiltered ? rF : rA;
                float[] hg = useFiltered ? gF : gA;
                float[] hb = useFiltered ? bF : bA;

                // Light 3x3x3 smoothing merges neighbouring shades split by bin borders
                // (e.g. a two-tone red livery straddling two bins) before picking the winner.
                int[] kern = { 1, 2, 1 };
                float bestScore = -1f;
                int bx = 0, by = 0, bz = 0;
                for (int x = 0; x < 8; x++)
                for (int y = 0; y < 8; y++)
                for (int z = 0; z < 8; z++)
                {
                    float score = 0f;
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        int nx = Mathf.Clamp(x + dx, 0, 7);
                        int ny = Mathf.Clamp(y + dy, 0, 7);
                        int nz = Mathf.Clamp(z + dz, 0, 7);
                        score += kern[dx + 1] * kern[dy + 1] * kern[dz + 1] * hw[(nx * 8 + ny) * 8 + nz];
                    }
                    if (score > bestScore) { bestScore = score; bx = x; by = y; bz = z; }
                }

                float sumW = 0f, sumR = 0f, sumG = 0f, sumB = 0f;
                for (int x = Mathf.Max(0, bx - 1); x <= Mathf.Min(7, bx + 1); x++)
                for (int y = Mathf.Max(0, by - 1); y <= Mathf.Min(7, by + 1); y++)
                for (int z = Mathf.Max(0, bz - 1); z <= Mathf.Min(7, bz + 1); z++)
                {
                    int k = (x * 8 + y) * 8 + z;
                    sumW += hw[k]; sumR += hr[k]; sumG += hg[k]; sumB += hb[k];
                }
                if (sumW <= 0f) return false;
                color = new Color(Mathf.Clamp01(sumR / sumW), Mathf.Clamp01(sumG / sumW), Mathf.Clamp01(sumB / sumW), 1f);
                return true;
            }
            catch
            {
                color = Color.white;
                return false;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (readable != null) { try { UnityEngine.Object.Destroy(readable); } catch { } }
            }
        }

        private static void AccumulateTextureSample(Color32[] px, int tw, int th, Vector2 uv, float area,
            float[] wF, float[] rF, float[] gF, float[] bF,
            float[] wA, float[] rA, float[] gA, float[] bA,
            ref float keptW, ref float totalW)
        {
            float u = uv.x - Mathf.Floor(uv.x);
            float v = uv.y - Mathf.Floor(uv.y);
            int x = Mathf.Clamp((int)(u * tw), 0, tw - 1);
            int y = Mathf.Clamp((int)(v * th), 0, th - 1);
            Color32 c = px[y * tw + x];
            float r = c.r / 255f, g = c.g / 255f, b = c.b / 255f;
            int qr = Mathf.Clamp(Mathf.RoundToInt(r * 7f), 0, 7);
            int qg = Mathf.Clamp(Mathf.RoundToInt(g * 7f), 0, 7);
            int qb = Mathf.Clamp(Mathf.RoundToInt(b * 7f), 0, 7);
            int k = (qr * 8 + qg) * 8 + qb;
            wA[k] += area; rA[k] += r * area; gA[k] += g * area; bA[k] += b * area;
            totalW += area;
            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            if (lum < 0.12f) return;
            wF[k] += area; rF[k] += r * area; gF[k] += g * area; bF[k] += b * area;
            keptW += area;
        }

        /// <summary>Deduplicated factory palette in original channel order (first channel is always 0).</summary>
        public static Swatch[] BuildPalette(VehicleInfo info)
        {
            List<Swatch> list = new List<Swatch>(4);
            if (info != null)
            {
                int count = UsesColorVariations(info) ? 4 : 1;
                for (int ch = 0; ch < count; ch++)
                {
                    Color c = ColorForChannel(info, ch);
                    bool dup = false;
                    for (int j = 0; j < list.Count; j++)
                    {
                        if (SameColor(c, list[j].Color)) { dup = true; break; }
                    }
                    if (!dup) list.Add(new Swatch { Color = c, Channel = ch });
                }
            }
            if (list.Count == 0) list.Add(new Swatch { Color = Color.white, Channel = 0 });
            // Fixed-livery vehicles (no selectable colour) keep white in m_color0 because their
            // paint lives in the body texture. Show that baked main colour on the single chip.
            if (list.Count == 1)
            {
                Color baseC = list[0].Color;
                if (baseC.r >= 0.97f && baseC.g >= 0.97f && baseC.b >= 0.97f)
                {
                    Color bodyC;
                    if (TryExtractPrimaryTextureColor(info, out bodyC))
                        list[0] = new Swatch { Color = bodyC, Channel = list[0].Channel };
                }
            }
            return list.ToArray();
        }

        /// <summary>Maps a stored channel to a swatch present in the deduplicated palette (falls back to the first).</summary>
        public static int ResolvePaletteChannel(Swatch[] palette, int channel)
        {
            if (palette == null || palette.Length == 0) return 0;
            for (int i = 0; i < palette.Length; i++)
                if (palette[i].Channel == channel) return channel;
            return palette[0].Channel;
        }

        public static Swatch SelectedSwatch(Swatch[] palette, int channel)
        {
            if (palette != null)
            {
                for (int i = 0; i < palette.Length; i++)
                    if (palette[i].Channel == channel) return palette[i];
                if (palette.Length > 0) return palette[0];
            }
            return new Swatch { Color = Color.white, Channel = 0 };
        }
    }
}
