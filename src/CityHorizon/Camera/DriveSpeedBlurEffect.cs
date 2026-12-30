using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Speed-driven screen-space motion blur for the driving camera.
    ///
    /// The world velocity is treated as a camera-space translation field: the furthest sample of
    /// the shutter is obtained by the affine projection of the past camera position, which yields
    /// a radial streak around the true focus of expansion while looking forward, and naturally
    /// turns into a one-directional lateral streak when looking sideways. There is no symmetric
    /// double-sided smear and no screen-centred zoom when the camera is not pointing along travel.
    ///
    /// A single full-resolution blurred buffer is accumulated with weighted shutter samples, then
    /// composited over the exact sharp source through a screen-space grid mask: the centre of the
    /// view and the player's own vehicle stay perfectly sharp, while the periphery receives the
    /// directional streak. Uses only Unity's built-in Sprites/Default shader and GL geometry, so
    /// no custom shader asset has to be shipped with the single-DLL mod. UI (IMGUI) and the cockpit
    /// overlay camera render after the main camera, so they remain sharp automatically.
    /// </summary>
    public class DriveSpeedBlurEffect : MonoBehaviour
    {
        private const int SampleCount = 24;
        private const int GridX = 40;
        private const int GridY = 24;
        // Peripheral mask radii in aspect-normalised screen-diagonal units:
        // 0 = centre, ~0.49 = top/bottom mid-edge, ~0.87 = left/right mid-edge, 1 = corners.
        private const float MaskStart = 0.44f;
        private const float MaskFull = 0.84f;
        // Towards the top of the frame the scene is mostly sky/far horizon, which has very
        // little real optical flow; fade the streak down there so speed reads from the near
        // road/side scenery instead of a uniformly smeared sky.
        private const float TopFadeStart = 0.58f;
        private const float TopFadeAmount = 0.35f;
        // Far end of the shutter is weighted slightly less than the current frame so the streak
        // stays crisp and does not collapse into a low-contrast haze.
        private const float TailWeightDrop = 0.35f;

        private Material m_material;
        private Camera m_camera;
        private Vector3 m_flow;
        private bool m_hasCarMask;
        private Vector4 m_carRect; // minX, minY, maxX, maxY in normalized viewport coordinates
        private float m_carFeather;
        private readonly float[] m_maskGrid = new float[(GridX + 1) * (GridY + 1)];

        /// <summary>
        /// Flow is the camera-space velocity direction multiplied by the shutter trail length
        /// (dimensionless, normalized-device units). carMask is a normalized-viewport rectangle
        /// around the player's own vehicle that should stay sharp; pass hasCarMask=false to skip.
        /// </summary>
        public void SetFlow(Vector3 flow, bool hasCarMask, Rect carMask, float carFeather)
        {
            m_flow = flow;
            m_hasCarMask = hasCarMask;
            m_carRect = new Vector4(carMask.xMin, carMask.yMin, carMask.xMax, carMask.yMax);
            m_carFeather = Mathf.Max(0.005f, carFeather);
            bool active = m_flow.sqrMagnitude > 0.00000004f;
            if (enabled != active) enabled = active;
        }

        private void OnEnable()
        {
            EnsureMaterial();
        }

        private void OnDisable()
        {
            if (m_material != null)
            {
                DestroyImmediate(m_material);
                m_material = null;
            }
        }

        private bool EnsureMaterial()
        {
            if (m_material != null) return true;
            try
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) shader = Shader.Find("UI/Default");
                if (shader == null)
                {
                    CHLog.WarnOnce("speedblur.shader", "Driving motion blur disabled: built-in sprite shader not found");
                    enabled = false;
                    return false;
                }
                m_material = new Material(shader);
                m_material.hideFlags = HideFlags.HideAndDontSave;
                return true;
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("speedblur.material", "Driving motion blur material setup failed: " + e.Message);
                enabled = false;
                return false;
            }
        }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (!enabled || source == null)
            {
                if (source != null) Graphics.Blit(source, destination);
                return;
            }
            if (m_material == null && !EnsureMaterial())
            {
                Graphics.Blit(source, destination);
                return;
            }
            if (m_flow.magnitude < 0.0002f)
            {
                Graphics.Blit(source, destination);
                return;
            }

            int w = Mathf.Max(2, source.width);
            int h = Mathf.Max(2, source.height);
            Camera cam = m_camera != null ? m_camera : (m_camera = GetComponent<Camera>());
            float fov = cam != null ? Mathf.Clamp(cam.fieldOfView, 1f, 170f) : 60f;
            float tanHalf = Mathf.Max(0.05f, Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad));
            float aspect = Mathf.Max(0.1f, w / (float)h);

            RenderTexture tempBlur = null;
            RenderTexture tempFinal = null;
            FilterMode oldFilter = source.filterMode;
            TextureWrapMode oldWrap = source.wrapMode;
            RenderTexture previousActive = RenderTexture.active;
            bool oldSrgb = GL.sRGBWrite;
            bool drawOk = false;
            try
            {
                tempBlur = RenderTexture.GetTemporary(w, h, 0, source.format);
                tempFinal = RenderTexture.GetTemporary(w, h, 0, source.format);
                tempBlur.filterMode = FilterMode.Bilinear;
                tempBlur.wrapMode = TextureWrapMode.Clamp;
                tempFinal.filterMode = FilterMode.Bilinear;
                tempFinal.wrapMode = TextureWrapMode.Clamp;

                source.filterMode = FilterMode.Bilinear;
                source.wrapMode = TextureWrapMode.Clamp;

                // Match Graphics.Blit's colour-space handling: LDR render textures in linear
                // projects need the linear->sRGB write conversion, HDR float textures do not.
                RenderTextureFormat fmt = source.format;
                bool hdr = fmt == RenderTextureFormat.ARGBHalf || fmt == RenderTextureFormat.ARGBFloat
                    || fmt == RenderTextureFormat.DefaultHDR || fmt == RenderTextureFormat.RGHalf
                    || fmt == RenderTextureFormat.RGFloat;
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear && !hdr;

                // ---- Pass 1: weighted shutter accumulation into tempBlur -------------------
                RenderTexture.active = tempBlur;
                GL.Clear(true, true, Color.black);
                m_material.mainTexture = source;
                if (m_material.SetPass(0))
                {
                    GL.PushMatrix();
                    GL.LoadOrtho();
                    GL.Begin(GL.QUADS);
                    float cumulativeWeight = 0f;
                    for (int i = 0; i < SampleCount; i++)
                    {
                        float t = SampleCount > 1 ? i / (SampleCount - 1f) : 0f;
                        float weight = 1f - TailWeightDrop * t;
                        float alpha;
                        if (i == 0)
                        {
                            cumulativeWeight = weight;
                            alpha = 1f;
                        }
                        else
                        {
                            cumulativeWeight += weight;
                            alpha = weight / cumulativeWeight;
                        }
                        GL.Color(new Color(1f, 1f, 1f, alpha));

                        // Camera-space translation flow: past sample = current * (1 - t*Vz) + t*Vxy
                        float scale = 1f - m_flow.z * t;
                        float shiftU = 0.5f * m_flow.x * t / (tanHalf * aspect);
                        float shiftV = 0.5f * m_flow.y * t / tanHalf;
                        float du0 = 0.5f + (0f - 0.5f) * scale + shiftU;
                        float du1 = 0.5f + (1f - 0.5f) * scale + shiftU;
                        float dv0 = 0.5f + (0f - 0.5f) * scale + shiftV;
                        float dv1 = 0.5f + (1f - 0.5f) * scale + shiftV;

                        GL.TexCoord2(du0, dv0); GL.Vertex3(0f, 0f, 0f);
                        GL.TexCoord2(du0, dv1); GL.Vertex3(0f, 1f, 0f);
                        GL.TexCoord2(du1, dv1); GL.Vertex3(1f, 1f, 0f);
                        GL.TexCoord2(du1, dv0); GL.Vertex3(1f, 0f, 0f);
                    }
                    GL.End();
                    GL.PopMatrix();

                    // ---- Pass 2: sharp source + masked directional streak -----------------
                    RenderTexture.active = tempFinal;
                    GL.Clear(true, true, Color.black);

                    // First write the exact sharp frame everywhere.
                    m_material.mainTexture = source;
                    if (m_material.SetPass(0))
                    {
                        GL.PushMatrix();
                        GL.LoadOrtho();
                        GL.Begin(GL.QUADS);
                        GL.Color(Color.white);
                        GL.TexCoord2(0f, 0f); GL.Vertex3(0f, 0f, 0f);
                        GL.TexCoord2(0f, 1f); GL.Vertex3(0f, 1f, 0f);
                        GL.TexCoord2(1f, 1f); GL.Vertex3(1f, 1f, 0f);
                        GL.TexCoord2(1f, 0f); GL.Vertex3(1f, 0f, 0f);
                        GL.End();
                        GL.PopMatrix();

                        // Then blend the blurred buffer in only where the peripheral/vehicle
                        // masks allow it. Vertex alpha carries the per-pixel coverage mask.
                        BuildMaskGrid(aspect);
                        m_material.mainTexture = tempBlur;
                        if (m_material.SetPass(0))
                        {
                            GL.PushMatrix();
                            GL.LoadOrtho();
                            GL.Begin(GL.TRIANGLES);
                            int row = GridX + 1;
                            for (int yi = 0; yi < GridY; yi++)
                            {
                                float v0 = yi / (float)GridY;
                                float v1 = (yi + 1) / (float)GridY;
                                for (int xi = 0; xi < GridX; xi++)
                                {
                                    float u0 = xi / (float)GridX;
                                    float u1 = (xi + 1) / (float)GridX;
                                    int i00 = yi * row + xi;
                                    int i10 = i00 + 1;
                                    int i01 = i00 + row;
                                    int i11 = i01 + 1;
                                    EmitGridVertex(u0, v0, m_maskGrid[i00]);
                                    EmitGridVertex(u1, v0, m_maskGrid[i10]);
                                    EmitGridVertex(u1, v1, m_maskGrid[i11]);
                                    EmitGridVertex(u0, v0, m_maskGrid[i00]);
                                    EmitGridVertex(u1, v1, m_maskGrid[i11]);
                                    EmitGridVertex(u0, v1, m_maskGrid[i01]);
                                }
                            }
                            GL.End();
                            GL.PopMatrix();
                            drawOk = true;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("speedblur.render", e);
            }
            finally
            {
                RenderTexture.active = previousActive;
                GL.sRGBWrite = oldSrgb;
                source.filterMode = oldFilter;
                source.wrapMode = oldWrap;
                Graphics.Blit(drawOk ? tempFinal : source, destination);
                if (tempBlur != null) RenderTexture.ReleaseTemporary(tempBlur);
                if (tempFinal != null) RenderTexture.ReleaseTemporary(tempFinal);
            }
        }

        private static void EmitGridVertex(float u, float v, float alpha)
        {
            GL.Color(new Color(1f, 1f, 1f, alpha));
            GL.TexCoord2(u, v);
            GL.Vertex3(u, v, 0f);
        }

        private void BuildMaskGrid(float aspect)
        {
            int row = GridX + 1;
            float invDiag = 1f / Mathf.Sqrt(aspect * aspect + 1f);
            float invSpan = 1f / (MaskFull - MaskStart);
            for (int yi = 0; yi <= GridY; yi++)
            {
                float v = yi / (float)GridY;
                float y = v * 2f - 1f;
                for (int xi = 0; xi <= GridX; xi++)
                {
                    float u = xi / (float)GridX;
                    float x = u * 2f - 1f;
                    float r = Mathf.Sqrt(x * x * aspect * aspect + y * y) * invDiag;
                    float m = Mathf.Clamp01((r - MaskStart) * invSpan);
                    m = m * m * (3f - 2f * m);

                    // Fade the far/sky top band down; the near road and lower corners keep the
                    // full directional streak.
                    float topT = Mathf.Clamp01((v - TopFadeStart) / (1f - TopFadeStart));
                    topT = topT * topT * (3f - 2f * topT);
                    m *= 1f - TopFadeAmount * topT;

                    if (m_hasCarMask && m > 0.0001f)
                    {
                        float dx = 0f;
                        if (u < m_carRect.x) dx = m_carRect.x - u;
                        else if (u > m_carRect.z) dx = u - m_carRect.z;
                        float dy = 0f;
                        if (v < m_carRect.y) dy = m_carRect.y - v;
                        else if (v > m_carRect.w) dy = v - m_carRect.w;
                        dx *= aspect;
                        float d = Mathf.Sqrt(dx * dx + dy * dy);
                        float keep = Mathf.Clamp01(d / m_carFeather);
                        keep = keep * keep * (3f - 2f * keep);
                        m *= keep;
                    }
                    m_maskGrid[yi * row + xi] = m;
                }
            }
        }
    }
}