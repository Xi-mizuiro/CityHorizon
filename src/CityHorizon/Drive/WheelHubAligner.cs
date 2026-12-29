using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Recentres the painted hub cap of each wheel around the wheel's true geometric centre.
    /// The vanilla vehicle meshes map the outer wheel cap to a small texture patch whose painted
    /// hub/rim is often 1-2 texture pixels off the polygon centre. That is invisible while the
    /// mesh is static, but once the mod spins the wheel around its true pivot the bright hub
    /// visibly orbits the axle (looks like an eccentric/wobbling wheel), especially on big
    /// trucks whose wheel patches are only ~30-50 px across. This pass measures the painted
    /// hub centre inside the cap UV patch and shifts only the outer-cap UVs so it lands on the
    /// pivot UV. Everything is best-effort and falls back to the untouched mesh on any failure.
    /// </summary>
    public static class WheelHubAligner
    {
        private static readonly float[] Thresholds = { 0.30f, 0.40f, 0.50f, 0.60f, 0.70f };

        public static void Align(WheelMeshRig rig, int wheelCount, Texture texture, bool verbose)
        {
            if (rig == null || texture == null) return;
            try
            {
                int texW, texH;
                Color32[] pixels = ReadTexturePixels(texture, out texW, out texH);
                if (pixels == null || texW <= 0 || texH <= 0) return;

                int wc = Mathf.Min(wheelCount, rig.Wheels.Length);
                for (int w = 0; w < wc; w++)
                {
                    Mesh mesh = rig.Wheels[w];
                    if (mesh == null || !rig.HasWheel[w]) continue;
                    try
                    {
                        float du, dv, deltaU, deltaV;
                        int shifted = AlignWheel(mesh, rig.Pivot[w], pixels, texW, texH, out du, out dv, out deltaU, out deltaV);
                        if (verbose && shifted > 0)
                        {
                            CHLog.Info(string.Format(
                                "Hub align w{0}: capUV=({1:F3}x{2:F3}) shiftUV=({3:+0.00000;-0.00000},{4:+0.00000;-0.00000}) verts={5}",
                                w, du, dv, deltaU, deltaV, shifted));
                        }
                    }
                    catch (Exception e)
                    {
                        CHLog.Warn("Hub align w" + w + " skipped: " + e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                CHLog.Warn("Hub align skipped: " + e.Message);
            }
        }

        private static int AlignWheel(Mesh mesh, Vector3 pivot, Color32[] pixels, int texW, int texH,
            out float du, out float dv, out float deltaU, out float deltaV)
        {
            du = dv = deltaU = deltaV = 0f;
            Vector3[] verts = mesh.vertices;
            Vector2[] uvs = mesh.uv;
            int[] tris = mesh.triangles;
            if (verts == null || uvs == null || tris == null || verts.Length != uvs.Length || tris.Length < 3) return 0;

            // The outer side of the wheel is the side facing away from the vehicle centreline.
            float outerX = pivot.x >= 0f ? float.MinValue : float.MaxValue;
            for (int i = 0; i < verts.Length; i++)
            {
                if (pivot.x >= 0f) outerX = Mathf.Max(outerX, verts[i].x);
                else outerX = Mathf.Min(outerX, verts[i].x);
            }
            float radius = Mathf.Max(0.10f, mesh.bounds.extents.y);
            float xTol = Mathf.Max(0.012f, radius * 0.03f);
            float rMax = radius * 1.08f;

            HashSet<int> capVerts = new HashSet<int>();
            float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
            int triCount = tris.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                int a = tris[t * 3], b = tris[t * 3 + 1], c = tris[t * 3 + 2];
                if (a < 0 || b < 0 || c < 0 || a >= verts.Length || b >= verts.Length || c >= verts.Length) continue;
                if (Mathf.Abs(verts[a].x - outerX) > xTol ||
                    Mathf.Abs(verts[b].x - outerX) > xTol ||
                    Mathf.Abs(verts[c].x - outerX) > xTol) continue;
                if (!NearAxle(verts[a], pivot, rMax) || !NearAxle(verts[b], pivot, rMax) || !NearAxle(verts[c], pivot, rMax)) continue;
                capVerts.Add(a); capVerts.Add(b); capVerts.Add(c);
                IncludeUv(uvs[a], ref minU, ref maxU, ref minV, ref maxV);
                IncludeUv(uvs[b], ref minU, ref maxU, ref minV, ref maxV);
                IncludeUv(uvs[c], ref minU, ref maxU, ref minV, ref maxV);
            }
            if (capVerts.Count < 6 || minU > maxU || minV > maxV) return 0;

            du = maxU - minU;
            dv = maxV - minV;
            // A single cap patch is a small texture area; reject seams / bogus mappings.
            if (du < 0.002f || dv < 0.002f || du > 0.30f || dv > 0.30f) return 0;

            float u0 = (minU + maxU) * 0.5f;
            float v0 = (minV + maxV) * 0.5f;
            float halfU = du * 0.5f;
            float halfV = dv * 0.5f;

            // Search inside an ellipse that stays well clear of neighbouring atlas content.
            // GetPixels32 stores row 0 at the bottom (v = 0).
            int x0 = Mathf.FloorToInt(minU * texW) - 1;
            int x1 = Mathf.CeilToInt(maxU * texW) + 1;
            int y0 = Mathf.FloorToInt(minV * texH) - 1;
            int y1 = Mathf.CeilToInt(maxV * texH) + 1;
            x0 = Mathf.Clamp(x0, 0, texW - 1);
            x1 = Mathf.Clamp(x1, 0, texW - 1);
            y0 = Mathf.Clamp(y0, 0, texH - 1);
            y1 = Mathf.Clamp(y1, 0, texH - 1);

            const float MaskR = 0.78f;
            float maskR2 = MaskR * MaskR;
            float maxLum = 0f;
            int maskCount = 0;
            for (int iy = y0; iy <= y1; iy++)
            {
                float v = (iy + 0.5f) / texH;
                float ny = (v - v0) / halfV;
                for (int ix = x0; ix <= x1; ix++)
                {
                    float u = (ix + 0.5f) / texW;
                    float nx = (u - u0) / halfU;
                    if (nx * nx + ny * ny > maskR2) continue;
                    float lum = Lum(pixels[iy * texW + ix]);
                    if (lum > maxLum) maxLum = lum;
                    maskCount++;
                }
            }
            if (maskCount < 16 || maxLum < 45f) return 0;

            List<float> cxs = new List<float>(Thresholds.Length);
            List<float> cys = new List<float>(Thresholds.Length);
            for (int k = 0; k < Thresholds.Length; k++)
            {
                float th = Mathf.Max(50f, maxLum * Thresholds[k]);
                int bMinX = int.MaxValue, bMaxX = int.MinValue, bMinY = int.MaxValue, bMaxY = int.MinValue;
                int cnt = 0;
                for (int iy = y0; iy <= y1; iy++)
                {
                    float v = (iy + 0.5f) / texH;
                    float ny = (v - v0) / halfV;
                    for (int ix = x0; ix <= x1; ix++)
                    {
                        float u = (ix + 0.5f) / texW;
                        float nx = (u - u0) / halfU;
                        if (nx * nx + ny * ny > maskR2) continue;
                        if (Lum(pixels[iy * texW + ix]) < th) continue;
                        if (ix < bMinX) bMinX = ix;
                        if (ix > bMaxX) bMaxX = ix;
                        if (iy < bMinY) bMinY = iy;
                        if (iy > bMaxY) bMaxY = iy;
                        cnt++;
                    }
                }
                if (cnt < 4) continue;
                // Texture pixel index i covers [i, i+1]; cap UV centre maps to (u*W).
                cxs.Add((bMinX + bMaxX + 1) * 0.5f);
                cys.Add((bMinY + bMaxY + 1) * 0.5f);
            }
            if (cxs.Count < 2) return 0;

            float medX = Median(cxs);
            float medY = Median(cys);
            float hubU = medX / texW;
            float hubV = medY / texH;
            deltaU = hubU - u0;
            deltaV = hubV - v0;

            // Reject wild readings; real cap graphics are only a pixel or two off.
            if (Mathf.Abs(deltaU) > du * 0.15f || Mathf.Abs(deltaV) > dv * 0.15f) return 0;
            if (Mathf.Abs(deltaU) < 0.00001f && Mathf.Abs(deltaV) < 0.00001f) return 0;

            foreach (int i in capVerts)
            {
                Vector2 uv = uvs[i];
                uv.x += deltaU;
                uv.y += deltaV;
                uvs[i] = uv;
            }
            mesh.uv = uvs;
            return capVerts.Count;
        }

        private static bool NearAxle(Vector3 p, Vector3 pivot, float rMax)
        {
            float dy = p.y - pivot.y;
            float dz = p.z - pivot.z;
            return dy * dy + dz * dz <= rMax * rMax;
        }

        private static void IncludeUv(Vector2 uv, ref float minU, ref float maxU, ref float minV, ref float maxV)
        {
            if (uv.x < minU) minU = uv.x;
            if (uv.x > maxU) maxU = uv.x;
            if (uv.y < minV) minV = uv.y;
            if (uv.y > maxV) maxV = uv.y;
        }

        private static float Lum(Color32 c)
        {
            return (c.r + c.g + c.b) * (1f / 3f);
        }

        private static float Median(List<float> vals)
        {
            vals.Sort();
            int n = vals.Count;
            return (n & 1) == 1 ? vals[n / 2] : (vals[n / 2 - 1] + vals[n / 2]) * 0.5f;
        }

        private static Color32[] ReadTexturePixels(Texture texture, out int width, out int height)
        {
            width = height = 0;
            Texture2D t2 = texture as Texture2D;
            if (t2 == null) return null;
            width = t2.width;
            height = t2.height;
            if (width <= 0 || height <= 0) return null;

            RenderTexture rt = null;
            RenderTexture prev = RenderTexture.active;
            Texture2D copy = null;
            try
            {
                rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
                if (rt == null) return null;
                Graphics.Blit(t2, rt);
                RenderTexture.active = rt;
                copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0f, 0f, width, height), 0, 0, false);
                copy.Apply(false, false);
                Color32[] px = copy.GetPixels32();
                return px != null && px.Length == width * height ? px : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (copy != null)
                {
                    try { UnityEngine.Object.Destroy(copy); } catch { }
                }
            }
        }
    }
}