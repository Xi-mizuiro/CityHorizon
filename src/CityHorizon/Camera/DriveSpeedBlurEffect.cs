using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Speed-driven screen-space motion blur for the driving camera.
    /// Uses only Unity's built-in Sprites/Default shader and GL quads, so no custom shader asset
    /// has to be shipped with the single-DLL mod. Accumulates at full resolution into a depth-less
    /// temporary texture (keeps the image crisp and avoids depth-test interaction with the destination),
    /// then blits through Graphics.Blit for correct colour space and target handling.
    /// Samples: a radial zoom around screen centre for forward speed and a linear screen shift for
    /// lateral/vertical speed (e.g. side tracking views or looking sideways from the cockpit).
    /// UI (IMGUI) and the cockpit overlay camera render after the main camera, so they stay sharp.
    /// </summary>
    public class DriveSpeedBlurEffect : MonoBehaviour
    {
        private const int SampleCount = 12;

        private Material m_material;
        private float m_radial;
        private Vector2 m_shift;

        /// <summary>Radial zoom amount (max scale delta around screen centre) and screen-space linear blur shift in normalized screen units.</summary>
        public void SetBlur(float radial, Vector2 shift)
        {
            if (radial < 0f) radial = 0f;
            m_radial = radial;
            m_shift = shift;
            bool active = m_radial > 0.00015f || m_shift.sqrMagnitude > 0.00000004f;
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
            float amount = m_radial + m_shift.magnitude;
            if (amount < 0.0002f)
            {
                Graphics.Blit(source, destination);
                return;
            }

            int w = Mathf.Max(2, source.width);
            int h = Mathf.Max(2, source.height);
            // Zero depth bits: the GL quad pass ignores depth, and no half-res upscale softens the view.
            RenderTexture temp = RenderTexture.GetTemporary(w, h, 0, source.format);
            temp.filterMode = FilterMode.Bilinear;
            temp.wrapMode = TextureWrapMode.Clamp;

            FilterMode oldFilter = source.filterMode;
            TextureWrapMode oldWrap = source.wrapMode;
            RenderTexture previousActive = RenderTexture.active;
            bool oldSrgb = GL.sRGBWrite;
            bool drawOk = false;
            source.filterMode = FilterMode.Bilinear;
            source.wrapMode = TextureWrapMode.Clamp;
            try
            {
                RenderTexture.active = temp;
                GL.Clear(true, true, Color.black);
                // Sprites/Default uses Blend One OneMinusSrcAlpha and premultiplies by vertex alpha,
                // so alpha 1 on sample 0 overwrites every pixel and 1/(i+1) blends a uniform average.
                // Match Graphics.Blit's colour-space handling: LDR render textures in linear
                // projects need the linear->sRGB write conversion, HDR float textures do not.
                RenderTextureFormat fmt = source.format;
                bool hdr = fmt == RenderTextureFormat.ARGBHalf || fmt == RenderTextureFormat.ARGBFloat
                    || fmt == RenderTextureFormat.DefaultHDR || fmt == RenderTextureFormat.RGHalf
                    || fmt == RenderTextureFormat.RGFloat;
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear && !hdr;
                m_material.mainTexture = source;
                if (m_material.SetPass(0))
                {
                    GL.PushMatrix();
                    GL.LoadOrtho();
                    GL.Begin(GL.QUADS);
                    for (int i = 0; i < SampleCount; i++)
                    {
                        float t = SampleCount > 1 ? i / (SampleCount - 1f) : 0f;
                        float ts = t * 2f - 1f;                 // -1 .. +1 for linear shift
                        float scale = 1f + m_radial * t;        // 1.0 .. 1.0 + radial
                        Vector2 shift = m_shift * ts;
                        float alpha = i == 0 ? 1f : 1f / (i + 1f);
                        GL.Color(new Color(1f, 1f, 1f, alpha));

                        // Output UV (0..1) maps to source UV: zoom about centre + shift.
                        // Clamp wrap handles samples outside the source at high strength.
                        float du0 = (0f - 0.5f) / scale + 0.5f + shift.x;
                        float du1 = (1f - 0.5f) / scale + 0.5f + shift.x;
                        float dv0 = (0f - 0.5f) / scale + 0.5f + shift.y;
                        float dv1 = (1f - 0.5f) / scale + 0.5f + shift.y;

                        GL.TexCoord2(du0, dv0); GL.Vertex3(0f, 0f, 0f);
                        GL.TexCoord2(du0, dv1); GL.Vertex3(0f, 1f, 0f);
                        GL.TexCoord2(du1, dv1); GL.Vertex3(1f, 1f, 0f);
                        GL.TexCoord2(du1, dv0); GL.Vertex3(1f, 0f, 0f);
                    }
                    GL.End();
                    GL.PopMatrix();
                    drawOk = true;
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
            }

            Graphics.Blit(drawOk ? temp : source, destination);
            RenderTexture.ReleaseTemporary(temp);
        }
    }
}