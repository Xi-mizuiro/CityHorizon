using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Live texture for the passenger car's centre infotainment display.
    /// Shows a large HH:MM clock plus whether it is following real time or the city's game clock.
    /// Static content redraws only when the displayed minute/source changes. Switching the time
    /// source plays a short eased crossfade + slide (capped at ~33 fps) and then returns to
    /// zero-per-frame idle cost.
    /// </summary>
    internal class CenterScreenClockController
    {
        public Texture2D Texture { get; private set; }

        private const float SwitchDuration = 0.30f;
        private const float SwitchFrameInterval = 0.03f;
        private const float MinuteFrameInterval = 0.10f;

        private const int BrandY = 34;
        private const int TimeY = 74;
        private const int TimeScale = 12;
        private const int ModeY = 206;
        private const int ModeScale = 2;
        private const float OutSlidePx = 8f;
        private const float InSlidePx = 10f;
        private const float OutPortion = 0.42f;
        private const float InStart = 0.30f;

        private static readonly Color32 BrandCol = new Color32(100, 132, 146, 255);
        private static readonly Color32 TimeCol = new Color32(214, 226, 234, 255);
        private static readonly Color32 Cyan = new Color32(126, 222, 250, 255);
        private static readonly Color32 Soft = new Color32(146, 196, 216, 255);

        private readonly int m_w;
        private readonly int m_h;
        private readonly Color32[] m_bg;
        private readonly Color32[] m_pixels;

        private int m_lastMinute = -1;
        private bool m_lastGame = false;
        private bool m_hasDrawn = false;
        private float m_lastDrawTime = -10f;

        // Transition state (only active for ~0.3 s after the time source is switched).
        private bool m_animating;
        private float m_animStart;
        private bool m_animFromGame;
        private bool m_animToGame;
        private string m_animFromClock = "";
        private string m_animToClock = "";

        public CenterScreenClockController(int w, int h)
        {
            m_w = w;
            m_h = h;
            m_pixels = new Color32[w * h];
            m_bg = new Color32[w * h];
            BuildBackground();
            Texture = new Texture2D(w, h, TextureFormat.RGBA32, false);
            Texture.name = "CityHorizonCenterScreen";
            Texture.wrapMode = TextureWrapMode.Clamp;
            Texture.filterMode = FilterMode.Bilinear;
            Texture.anisoLevel = 4;
            Update(true);
        }

        public void Update(bool force)
        {
            bool game;
            int minute = CockpitClock.SampleMinuteOfDay(out game);
            float now = Time.realtimeSinceStartup;

            if (m_animating)
            {
                // With only two sources, a toggle during the transition always returns to the
                // origin. Settle directly on it instead of flashing the half-seen target first.
                if (game != m_animToGame)
                {
                    m_animating = false;
                    RedrawStatic(minute, game);
                    return;
                }
                float p = (now - m_animStart) / SwitchDuration;
                if (p >= 1f)
                {
                    m_animating = false;
                    RedrawStatic(minute, game);
                    return;
                }
                if (!force && now - m_lastDrawTime < SwitchFrameInterval)
                    return;
                RedrawFrame(Mathf.Clamp01(p));
                return;
            }

            if (!force && m_hasDrawn && minute == m_lastMinute && game == m_lastGame)
                return;

            if (m_hasDrawn && game != m_lastGame)
            {
                StartSwitch(m_lastMinute, m_lastGame, minute, game, now);
                return;
            }

            if (!force && now - m_lastDrawTime < MinuteFrameInterval)
                return;
            RedrawStatic(minute, game);
        }

        private void BuildBackground()
        {
            // Deep blue-charcoal gradient with a soft centre glow behind the clock, matching the
            // minimal self-lit display language of the instrument cluster.
            for (int y = 0; y < m_h; y++)
            {
                float t = y / (float)(m_h - 1);
                float baseR = Mathf.Lerp(8f, 4f, t);
                float baseG = Mathf.Lerp(14f, 7f, t);
                float baseB = Mathf.Lerp(19f, 10f, t);
                int row = (m_h - 1 - y) * m_w;
                float dy = (y - m_h * 0.46f) / (m_h * 0.55f);
                for (int x = 0; x < m_w; x++)
                {
                    float dx = (x - m_w * 0.5f) / (m_w * 0.5f);
                    float d2 = dx * dx + dy * dy;
                    float glow = d2 < 1f ? (1f - d2) : 0f;
                    glow *= glow;
                    m_bg[row + x] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt(baseR + 5f * glow), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(baseG + 9f * glow), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(baseB + 11f * glow), 0, 255),
                        255);
                }
            }
        }

        private void StartSwitch(int fromMinute, bool fromGame, int toMinute, bool toGame, float now)
        {
            m_animFromClock = FormatClock(fromMinute);
            m_animToClock = FormatClock(toMinute);
            m_animFromGame = fromGame;
            m_animToGame = toGame;
            m_animStart = now;
            m_animating = true;
            m_lastMinute = toMinute;
            m_lastGame = toGame;
            m_hasDrawn = true;
            RedrawFrame(0f);
        }

        private void RedrawStatic(int minute, bool game)
        {
            m_lastMinute = minute;
            m_lastGame = game;
            m_hasDrawn = true;
            m_lastDrawTime = Time.realtimeSinceStartup;

            Array.Copy(m_bg, m_pixels, m_bg.Length);
            DrawBrand();
            DrawTextCentered(FormatClock(minute), TimeY, TimeScale, 1, TimeCol, 1f);
            DrawAccentLine();
            DrawMode(game, 1f, 0);
            Present();
        }

        private void RedrawFrame(float p)
        {
            m_lastDrawTime = Time.realtimeSinceStartup;
            Array.Copy(m_bg, m_pixels, m_bg.Length);
            DrawBrand();
            DrawAccentLine();

            // Quick, clean hand-off: the old readout lifts slightly and fades out during the first
            // 42% of the window; the new one slides into place and fades in over the last 70%.
            // Their alpha only overlaps briefly while both are nearly invisible, so the blocky
            // digits never turn into an unreadable ghost double-exposure.
            float outP = Mathf.Clamp01(p / OutPortion);
            float inP = Mathf.Clamp01((p - InStart) / (1f - InStart));
            float outAlpha = 1f - SmoothStep01(outP);
            float inAlpha = SmoothStep01(inP);
            float outSlide = 1f - (1f - outP) * (1f - outP) * (1f - outP);
            float inSlide = 1f - (1f - inP) * (1f - inP) * (1f - inP);
            int outDy = -Mathf.RoundToInt(OutSlidePx * outSlide);
            int inDy = Mathf.RoundToInt(InSlidePx * (1f - inSlide));
            int outModeDy = -Mathf.RoundToInt(3f * outSlide);
            int inModeDy = Mathf.RoundToInt(4f * (1f - inSlide));

            if (outAlpha > 0.004f)
            {
                DrawTextCentered(m_animFromClock, TimeY + outDy, TimeScale, 1, TimeCol, outAlpha);
                DrawMode(m_animFromGame, outAlpha, outModeDy);
            }
            if (inAlpha > 0.004f)
            {
                DrawTextCentered(m_animToClock, TimeY + inDy, TimeScale, 1, TimeCol, inAlpha);
                DrawMode(m_animToGame, inAlpha, inModeDy);
            }
            Present();
        }

        private static float SmoothStep01(float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            return t * t * (3f - 2f * t);
        }

        private static string FormatClock(int minute)
        {
            return (minute / 60).ToString("00") + ":" + (minute % 60).ToString("00");
        }

        private void DrawBrand()
        {
            DrawTextCentered("CITY HORIZON", BrandY, 2, 1, BrandCol, 1f);
        }

        private void DrawAccentLine()
        {
            FillRect((m_w - 140) / 2, 186, 140, 3, Cyan);
        }

        private void DrawMode(bool game, float alpha, int dy)
        {
            // Muted cyan for real time, brighter cyan for city time so the source reads at a glance.
            DrawTextCentered(game ? "CITY TIME" : "REAL TIME", ModeY + dy, ModeScale, 1,
                game ? Cyan : Soft, alpha);
        }

        private void Present()
        {
            Texture.SetPixels32(m_pixels);
            Texture.Apply(false);
        }

        private void FillRect(int x, int y, int w, int h, Color32 c)
        {
            int x0 = Mathf.Max(0, x);
            int y0 = Mathf.Max(0, y);
            int x1 = Mathf.Min(m_w, x + w);
            int y1 = Mathf.Min(m_h, y + h);
            for (int yy = y0; yy < y1; yy++)
            {
                int row = (m_h - 1 - yy) * m_w;
                for (int xx = x0; xx < x1; xx++)
                    m_pixels[row + xx] = c;
            }
        }

        private void FillRectAlpha(int x, int y, int w, int h, Color32 c, float alpha)
        {
            if (alpha <= 0.004f) return;
            if (alpha >= 0.996f)
            {
                FillRect(x, y, w, h, c);
                return;
            }
            int x0 = Mathf.Max(0, x);
            int y0 = Mathf.Max(0, y);
            int x1 = Mathf.Min(m_w, x + w);
            int y1 = Mathf.Min(m_h, y + h);
            float inv = 1f - alpha;
            float cr = c.r * alpha;
            float cg = c.g * alpha;
            float cb = c.b * alpha;
            for (int yy = y0; yy < y1; yy++)
            {
                int row = (m_h - 1 - yy) * m_w;
                for (int xx = x0; xx < x1; xx++)
                {
                    int idx = row + xx;
                    Color32 d = m_pixels[idx];
                    float rr = d.r * inv + cr;
                    float rg = d.g * inv + cg;
                    float rb = d.b * inv + cb;
                    m_pixels[idx] = new Color32(
                        (byte)(rr > 255f ? 255f : rr),
                        (byte)(rg > 255f ? 255f : rg),
                        (byte)(rb > 255f ? 255f : rb),
                        255);
                }
            }
        }

        private void DrawGlyph(char ch, int x, int y, int scale, Color32 c, float alpha)
        {
            string[] rows;
            if (!ClusterLcdController.TryGetGlyph(ch, out rows))
                return;
            for (int gy = 0; gy < 7; gy++)
            {
                string row = rows[gy];
                for (int gx = 0; gx < 5; gx++)
                {
                    if (row[gx] == '1' || row[gx] == '#')
                        FillRectAlpha(x + gx * scale, y + gy * scale, scale, scale, c, alpha);
                }
            }
        }

        private void DrawTextCentered(string text, int y, int scale, int spacing, Color32 c, float alpha)
        {
            int totalW = text.Length * (5 + spacing) * scale - spacing * scale;
            int x = (m_w - totalW) / 2;
            int adv = (5 + spacing) * scale;
            for (int i = 0; i < text.Length; i++)
                DrawGlyph(text[i], x + i * adv, y, scale, c, alpha);
        }
    }
}