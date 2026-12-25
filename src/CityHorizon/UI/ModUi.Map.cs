using System;
using System.Globalization;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>Map panel, minimap and turn-by-turn guidance overlay (partial of ModUi).</summary>
    public partial class ModUi
    {
        public NavSystem Nav;
        public bool MapOpen;

        // Map panel state (world XZ, zoom in GUI px per metre)
        private Vector2 m_mapCenter;
        private float m_mapZoom = 0.34f;
        private bool m_mapDragging;
        private bool m_mapDragged;
        private Vector2 m_mapDragStart;
        private Vector2 m_mapDragCenter;
        private bool m_mapHoverValid;
        private Vector2 m_mapHoverWorld;
        private Vector2 m_mapCanvasSize = new Vector2(690f, 598f);

        // Minimap smoothing
        private float m_miniYaw;
        private float m_miniView = 470f;
        private bool m_miniInit;
        private int m_miniFrame = -1;

        // Palette shortcuts (initialised in EnsureMapInit)
        private Color m_cTextMain, m_cTextSoft, m_cTextMuted, m_cAccent, m_cAccentLight, m_cAmber;

        // Extra icons
        private Texture2D m_iconMap, m_iconPin, m_iconNavArrow, m_iconNorth, m_iconDisc, m_iconTurnStraight;
        private Texture2D m_iconTurnLeft, m_iconTurnRight, m_iconTurnSlightLeft, m_iconTurnSlightRight;
        private Texture2D m_iconTurnSharpLeft, m_iconTurnSharpRight, m_iconTurnUturn, m_iconTurnArrive;

        // Extra styles
        private GUIStyle m_boxFrameLine;
        private GUIStyle m_mapCornerStyle;
        private GUIStyle m_navDist, m_navTurn, m_navSub, m_mapStat, m_mapBig, m_mapBody, m_mapBodyDim, m_mapLegend;

        private static float SdArrowHead(float x, float y, float tipX, float tipY, float dirX, float dirY, float len, float halfW, float thick)
        {
            float bx = tipX - dirX * len, by = tipY - dirY * len;
            float px = -dirY * halfW, py = dirX * halfW;
            float a = SdSeg(x, y, tipX, tipY, bx + px, by + py, thick);
            float b = SdSeg(x, y, tipX, tipY, bx - px, by - py, thick);
            return Mathf.Min(a, b);
        }

        private void EnsureMapInit()
        {
            m_cTextMain = new Color(0.87f, 0.91f, 0.94f, 1f);
            m_cTextSoft = new Color(0.67f, 0.74f, 0.79f, 1f);
            m_cTextMuted = new Color(0.50f, 0.58f, 0.63f, 1f);
            m_cAccent = new Color(0.31f, 0.61f, 0.80f, 1f);
            m_cAccentLight = new Color(0.61f, 0.84f, 0.95f, 1f);
            m_cAmber = new Color(0.98f, 0.73f, 0.34f, 1f);

            // ---- folded map glyph ----
            m_iconMap = MakeIcon(18, delegate(float x, float y)
            {
                float outer = SdRoundBox(x, y, 0f, 0f, 7.4f, 6.2f, 1.4f);
                float inner = SdRoundBox(x, y, 0f, 0f, 5.8f, 4.6f, 0.6f);
                float ring = Mathf.Max(outer, -inner);
                float f1 = SdSeg(x, y, -2.6f, -5.6f, -2.6f, 5.6f, 1.3f);
                float f2 = SdSeg(x, y, 2.6f, -5.6f, 2.6f, 5.6f, 1.3f);
                return Mathf.Min(ring, Mathf.Min(f1, f2));
            });
            // ---- destination pin ----
            m_iconPin = MakeIcon(48, delegate(float x, float y)
            {
                float head = SdCircle(x, y, 0f, -7f, 9.6f);
                float tail = Mathf.Min(SdSeg(x, y, -4.2f, 1f, 0f, 17.5f, 4.6f), SdSeg(x, y, 4.2f, 1f, 0f, 17.5f, 4.6f));
                float body = Mathf.Min(head, tail);
                float hole = SdCircle(x, y, 0f, -7f, 3.7f);
                return Mathf.Max(body, -hole);
            });
            // ---- navigation arrow (chevron with solid core) ----
            m_iconNavArrow = MakeIcon(48, delegate(float x, float y)
            {
                float l = SdSeg(x, y, 0f, -15f, -9.5f, 12f, 6.2f);
                float r = SdSeg(x, y, 0f, -15f, 9.5f, 12f, 6.2f);
                float c = SdSeg(x, y, 0f, -11f, 0f, 7f, 6.4f);
                return Mathf.Min(Mathf.Min(l, r), c);
            });
            // ---- compass north ----
            m_iconNorth = MakeIcon(48, delegate(float x, float y)
            {
                float shaft = SdSeg(x, y, 0f, 14f, 0f, -6f, 4.2f);
                float head = SdArrowHead(x, y, 0f, -18f, 0f, -1f, 13f, 8.5f, 4.4f);
                return Mathf.Min(shaft, head);
            });
            m_iconDisc = MakeIcon(64, delegate(float x, float y) { return SdCircle(x, y, 0f, 0f, 31f); });

            // ---- turn arrows (48px, +y down) ----
            m_iconTurnStraight = MakeIcon(48, delegate(float x, float y)
            {
                float s = SdSeg(x, y, 0f, 16f, 0f, -2f, 7.2f);
                float h = SdArrowHead(x, y, 0f, -15f, 0f, -1f, 12.5f, 8.6f, 7.2f);
                return Mathf.Min(s, h);
            });
            m_iconTurnRight = MakeIcon(48, delegate(float x, float y)
            {
                float s = Mathf.Min(SdSeg(x, y, 0f, 16f, 0f, -2f, 7.2f), SdSeg(x, y, 0f, -2f, 9f, -2f, 7.2f));
                float h = SdArrowHead(x, y, 16f, -2f, 1f, 0f, 12f, 8.4f, 7.2f);
                return Mathf.Min(s, h);
            });
            m_iconTurnLeft = MakeIcon(48, delegate(float x, float y)
            {
                float s = Mathf.Min(SdSeg(x, y, 0f, 16f, 0f, -2f, 7.2f), SdSeg(x, y, 0f, -2f, -9f, -2f, 7.2f));
                float h = SdArrowHead(x, y, -16f, -2f, -1f, 0f, 12f, 8.4f, 7.2f);
                return Mathf.Min(s, h);
            });
            m_iconTurnSlightRight = MakeIcon(48, delegate(float x, float y)
            {
                float s = Mathf.Min(SdSeg(x, y, 0f, 16f, 0f, 4f, 7.2f), SdSeg(x, y, 0f, 4f, 7f, -4f, 7.2f));
                float h = SdArrowHead(x, y, 13.5f, -10.5f, 0.7071f, -0.7071f, 11.5f, 8.4f, 7.2f);
                return Mathf.Min(s, h);
            });
            m_iconTurnSlightLeft = MakeIcon(48, delegate(float x, float y)
            {
                float s = Mathf.Min(SdSeg(x, y, 0f, 16f, 0f, 4f, 7.2f), SdSeg(x, y, 0f, 4f, -7f, -4f, 7.2f));
                float h = SdArrowHead(x, y, -13.5f, -10.5f, -0.7071f, -0.7071f, 11.5f, 8.4f, 7.2f);
                return Mathf.Min(s, h);
            });
            m_iconTurnSharpRight = MakeIcon(48, delegate(float x, float y)
            {
                float s = Mathf.Min(SdSeg(x, y, 0f, 16f, 0f, -3f, 7.2f), SdSeg(x, y, 0f, -3f, 8f, 4f, 7.2f));
                float h = SdArrowHead(x, y, 14.5f, 10.5f, 0.7071f, 0.7071f, 11.5f, 8.4f, 7.2f);
                return Mathf.Min(s, h);
            });
            m_iconTurnSharpLeft = MakeIcon(48, delegate(float x, float y)
            {
                float s = Mathf.Min(SdSeg(x, y, 0f, 16f, 0f, -3f, 7.2f), SdSeg(x, y, 0f, -3f, -8f, 4f, 7.2f));
                float h = SdArrowHead(x, y, -14.5f, 10.5f, -0.7071f, 0.7071f, 11.5f, 8.4f, 7.2f);
                return Mathf.Min(s, h);
            });
            m_iconTurnUturn = MakeIcon(48, delegate(float x, float y)
            {
                float up = SdSeg(x, y, 6f, 16f, 6f, -3f, 7.2f);
                float top = Mathf.Min(SdSeg(x, y, 6f, -3f, 3f, -10f, 7.2f), SdSeg(x, y, 3f, -10f, -3f, -10f, 7.2f));
                float down = SdSeg(x, y, -3f, -10f, -6f, -3f, 7.2f);
                float stem2 = SdSeg(x, y, -6f, -3f, -6f, 5f, 7.2f);
                float h = SdArrowHead(x, y, -6f, 16f, 0f, 1f, 12f, 8.4f, 7.2f);
                return Mathf.Min(Mathf.Min(up, top), Mathf.Min(Mathf.Min(down, stem2), h));
            });
            m_iconTurnArrive = MakeIcon(48, delegate(float x, float y)
            {
                float outer = SdCircle(x, y, 0f, 0f, 15.5f);
                float inner = SdCircle(x, y, 0f, 0f, 12.2f);
                float ring = Mathf.Max(outer, -inner);
                float c1 = SdSeg(x, y, -6.5f, 0.5f, -1.8f, 5.2f, 3.8f);
                float c2 = SdSeg(x, y, -1.8f, 5.2f, 7f, -5f, 3.8f);
                return Mathf.Min(ring, Mathf.Min(c1, c2));
            });

            // ---- styles ----
            m_boxFrameLine = BoxStyle(RoundTex(new Color(1f, 1f, 1f, 0f), new Color(1f, 1f, 1f, 0f), new Color(1f, 1f, 1f, 0.16f), 1, 7), 8);
            m_mapCornerStyle = BoxStyle(MakeCornerMaskTex(5f, new Color(0.078f, 0.110f, 0.135f, 1f)), 8);

            m_navDist = BaseLabel(22, new Color(0.95f, 0.975f, 0.985f, 1f));
            m_navDist.fontStyle = FontStyle.Bold;
            m_navTurn = BaseLabel(13, new Color(0.88f, 0.93f, 0.96f, 1f));
            m_navTurn.fontStyle = FontStyle.Bold;
            m_navSub = BaseLabel(11, new Color(0.58f, 0.67f, 0.73f, 1f));
            m_mapStat = BaseLabel(28, new Color(0.95f, 0.975f, 0.985f, 1f));
            m_mapStat.fontStyle = FontStyle.Bold;
            m_mapBig = BaseLabel(16, new Color(0.93f, 0.96f, 0.98f, 1f));
            m_mapBig.fontStyle = FontStyle.Bold;
            m_mapBig.wordWrap = true;
            m_mapBody = BaseLabel(12, new Color(0.78f, 0.84f, 0.88f, 1f));
            m_mapBody.wordWrap = true;
            m_mapBodyDim = BaseLabel(11, new Color(0.55f, 0.63f, 0.69f, 1f));
            m_mapBodyDim.wordWrap = true;
            m_mapLegend = BaseLabel(12, new Color(0.72f, 0.79f, 0.84f, 1f));
        }

        // =================================================================== open / close
        private static Vector2 ClampMapCenter(Vector2 c)
        {
            c.x = Mathf.Clamp(c.x, -NavMap.WorldHalf, NavMap.WorldHalf);
            c.y = Mathf.Clamp(c.y, -NavMap.WorldHalf, NavMap.WorldHalf);
            return c;
        }

        public void OpenMap(Vector2 centerWorld)
        {
            // Switching from another panel: run its close hooks (settings save, cursor state).
            if (SettingsOpen) CloseSettings();
            if (GarageOpen) CloseGarage();
            MapOpen = true;
            m_mapCenter = ClampMapCenter(centerWorld);
            m_mapZoom = 0.34f;
            m_mapDragging = false;
            m_mapDragged = false;
            m_mapHoverValid = false;
            try { GUIUtility.keyboardControl = 0; } catch { }
        }

        public void CloseMap()
        {
            if (!MapOpen) return;
            MapOpen = false;
            m_mapDragging = false;
            m_mapHoverValid = false;
            try
            {
                ModSettings cur = ModSettings.Current;
                if (cur != null && cur.Dirty) cur.Save();
            }
            catch { }
        }

        // =================================================================== minimap + turn card (driving HUD)
        private static string TurnText(TurnKind k)
        {
            switch (k)
            {
                case TurnKind.SlightLeft: return I18n.T("稍向左转", "Slight left");
                case TurnKind.Left: return I18n.T("左转", "Turn left");
                case TurnKind.SharpLeft: return I18n.T("急左转", "Sharp left");
                case TurnKind.SlightRight: return I18n.T("稍向右转", "Slight right");
                case TurnKind.Right: return I18n.T("右转", "Turn right");
                case TurnKind.SharpRight: return I18n.T("急右转", "Sharp right");
                case TurnKind.Uturn: return I18n.T("掉头", "Make a U-turn");
                case TurnKind.Arrive: return I18n.T("到达目的地", "Arrive at destination");
                default: return I18n.T("直行", "Go straight");
            }
        }

        private Texture2D TurnTex(TurnKind k)
        {
            switch (k)
            {
                case TurnKind.SlightLeft: return m_iconTurnSlightLeft;
                case TurnKind.Left: return m_iconTurnLeft;
                case TurnKind.SharpLeft: return m_iconTurnSharpLeft;
                case TurnKind.SlightRight: return m_iconTurnSlightRight;
                case TurnKind.Right: return m_iconTurnRight;
                case TurnKind.SharpRight: return m_iconTurnSharpRight;
                case TurnKind.Uturn: return m_iconTurnUturn;
                case TurnKind.Arrive: return m_iconTurnArrive;
                default: return m_iconTurnStraight;
            }
        }

        private static string EtaText(float seconds)
        {
            if (seconds < 45f) return I18n.T("不到 1 分钟", "<1 min");
            int mins = Mathf.Max(1, Mathf.RoundToInt(seconds / 60f));
            if (mins >= 60)
            {
                int h = mins / 60, m = mins % 60;
                return h + I18n.T(" 小时 ", " h ") + m + I18n.T(" 分钟", " min");
            }
            return mins + I18n.T(" 分钟", " min");
        }

        private static string TurnDistText(float meters)
        {
            if (meters >= 1000f)
                return (meters / 1000f).ToString("0.0", CultureInfo.InvariantCulture) + " km";
            if (meters >= 100f) return (Mathf.RoundToInt(meters / 10f) * 10) + " m";
            return (Mathf.RoundToInt(meters / 5f) * 5) + " m";
        }

        /// <summary>9-slice corner mask: transparent centre, opaque rounded corners matching m_boxDeep.</summary>
        private static Texture2D MakeCornerMaskTex(float radius, Color c)
        {
            const int S = 32;
            Texture2D t = new Texture2D(S, S, TextureFormat.RGBA32, false);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            float half = S * 0.5f;
            for (int y = 0; y < S; y++)
            {
                float py = y + 0.5f - half;
                for (int x = 0; x < S; x++)
                {
                    float px = x + 0.5f - half;
                    float sd = SdRoundBox(px, py, 0f, 0f, half, half, radius);
                    float inside = Mathf.Clamp01(0.5f - sd);
                    t.SetPixel(x, y, new Color(c.r, c.g, c.b, 1f - inside));
                }
            }
            t.Apply();
            return t;
        }

        private static void DrawRotatedLine(Vector2 p0, Vector2 p1, float thickness, Color color, Texture2D tex)
        {
            float dx = p1.x - p0.x, dy = p1.y - p0.y;
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            if (len < 0.01f) return;
            float ang = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
            Matrix4x4 saved = GUI.matrix;
            Color old = GUI.color;
            GUIUtility.RotateAroundPivot(ang, p0);
            GUI.color = color;
            GUI.DrawTexture(new Rect(p0.x, p0.y - thickness * 0.5f, len + thickness * 0.35f, thickness), tex);
            GUI.color = old;
            GUI.matrix = saved;
        }

        private static void DrawDisc(Vector2 center, float size, Color color, Texture2D disc)
        {
            Color old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(center.x - size * 0.5f, center.y - size * 0.5f, size, size), disc, ScaleMode.StretchToFill, true);
            GUI.color = old;
        }

        /// <summary>Draws the driving minimap (bottom-left) and the turn-by-turn card above it.</summary>
        private void DrawNavigation(ModSettings s, HudData h)
        {
            if (Nav == null || !s.MinimapEnabled) return;
            float inner = Mathf.Round(196f * Mathf.Clamp(s.MinimapScale, 0.8f, 1.4f));
            const float pad = 7f;
            float outer = inner + pad * 2f;
            float ox = 22f;
            float oy = m_vh - 22f - outer;
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.001f, 0.05f);

            // ---------------- turn card above minimap ----------------
            if (Nav.HasDestination)
                DrawTurnCard(s, ox, oy - 12f, Mathf.Max(outer, 282f));

            // ---------------- minimap frame ----------------
            GUI.Box(new Rect(ox - 9f, oy - 7f, outer + 18f, outer + 20f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(ox, oy, outer, outer), GUIContent.none, m_boxWindow);
            Rect ir = new Rect(ox + pad, oy + pad, inner, inner);
            GUI.Box(ir, GUIContent.none, m_boxDeep);

            if (Nav.MapTexture != null)
            {
                Vector2 vpos = Nav.HasVehicle ? Nav.VehiclePos : Vector2.zero;
                float yaw = Nav.HasVehicle ? Nav.VehicleYaw : 0f;
                if (!m_miniInit)
                {
                    m_miniInit = true;
                    m_miniYaw = yaw;
                    m_miniView = 470f;
                }
                // OnGUI runs several events per frame (Layout, Repaint, input): advance the
                // smoothed heading / zoom at most once per frame so the motion speed is stable.
                if (m_miniFrame != Time.frameCount)
                {
                    m_miniFrame = Time.frameCount;
                    float dyaw = Mathf.DeltaAngle(m_miniYaw, yaw);
                    if (Mathf.Abs(dyaw) > 100f) m_miniYaw = yaw;
                    else m_miniYaw = Mathf.LerpAngle(m_miniYaw, yaw, 1f - Mathf.Exp(-dt * 7f));
                    float targetView = 470f;
                    if (s.MinimapAutoZoom)
                    {
                        float sf = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(Mathf.Abs(Nav.VehicleSpeedKmh) / 95f));
                        targetView = Mathf.Lerp(420f, 660f, sf);
                    }
                    m_miniView = Mathf.Lerp(m_miniView, targetView, 1f - Mathf.Exp(-dt * 2.6f));
                }

                float ppm = inner / m_miniView;
                float shownYaw = s.MinimapHeadingUp ? m_miniYaw : 0f;
                float rot = -shownYaw; // map rotates opposite to heading so heading points up

                Vector2 half = new Vector2(inner * 0.5f, inner * 0.5f);
                GUI.BeginClip(ir);
                try
                {
                    // ---- map texture (rotated) ----
                    float sidePx = inner * 1.46f;
                    float du = (sidePx / ppm) / NavMap.WorldSize;
                    float u = (vpos.x + NavMap.WorldHalf) / NavMap.WorldSize;
                    float v = (vpos.y + NavMap.WorldHalf) / NavMap.WorldSize;
                    Matrix4x4 saved = GUI.matrix;
                    if (s.MinimapHeadingUp) GUIUtility.RotateAroundPivot(rot, half);
                    Color oc = GUI.color;
                    GUI.color = Color.white;
                    GUI.DrawTextureWithTexCoords(
                        new Rect(half.x - sidePx * 0.5f, half.y - sidePx * 0.5f, sidePx, sidePx),
                        Nav.MapTexture, new Rect(u - du * 0.5f, v - du * 0.5f, du, du), true);
                    GUI.color = oc;
                    GUI.matrix = saved;

                    // world -> minimap local coordinates (heading-up aware)
                    float cosR = Mathf.Cos(rot * Mathf.Deg2Rad), sinR = Mathf.Sin(rot * Mathf.Deg2Rad);

                    // ---- route polyline ----
                    if (Nav.HasGuidance && Nav.Route != null && Nav.Route.Points != null && Nav.Route.Points.Length >= 2)
                    {
                        Vector2[] pts = Nav.Route.Points;
                        Vector2 prevL = Vector2.zero;
                        bool hasPrev = false;
                        for (int i = 0; i < pts.Length; i++)
                        {
                            float dx = (pts[i].x - vpos.x) * ppm;
                            float dy = -(pts[i].y - vpos.y) * ppm;
                            Vector2 cur = new Vector2(half.x + dx * cosR - dy * sinR, half.y + dx * sinR + dy * cosR);
                            if (hasPrev)
                            {
                                // The already-driven part of the route fades away so the minimap stays clean.
                                if (RouteSegPassed(Nav.Route, i, Nav.Progress))
                                {
                                    prevL = cur;
                                    continue;
                                }
                                if ((prevL.x < -24f || prevL.x > inner + 24f || prevL.y < -24f || prevL.y > inner + 24f)
                                    && (cur.x < -24f || cur.x > inner + 24f || cur.y < -24f || cur.y > inner + 24f))
                                {
                                    prevL = cur;
                                    continue;
                                }
                                DrawRotatedLine(prevL, cur, 8f, new Color(0.03f, 0.06f, 0.09f, 0.72f), m_texWhite);
                                DrawRotatedLine(prevL, cur, 4.4f, new Color(0.42f, 0.80f, 1.0f, 0.98f), m_texWhite);
                            }
                            prevL = cur;
                            hasPrev = true;
                        }
                    }

                    // ---- destination pin (clamped to edge if off-view) ----
                    if (Nav.HasDestination)
                    {
                        Vector2 dest = Nav.Route != null ? Nav.Route.DestPos : Nav.Destination;
                        float dx = (dest.x - vpos.x) * ppm;
                        float dy = -(dest.y - vpos.y) * ppm;
                        Vector2 rel = new Vector2(dx * cosR - dy * sinR, dx * sinR + dy * cosR);
                        float limit = inner * 0.5f - 15f;
                        float maxAbs = Mathf.Max(Mathf.Abs(rel.x), Mathf.Abs(rel.y));
                        bool clamped = false;
                        if (maxAbs > limit && maxAbs > 0.001f)
                        {
                            rel *= limit / maxAbs;
                            clamped = true;
                        }
                        Vector2 dp = half + rel;
                        DrawDisc(dp + new Vector2(0f, 2f), 30f, new Color(0f, 0f, 0f, 0.38f), m_iconDisc);
                        Color oldPin = GUI.color;
                        GUI.color = clamped ? new Color(0.98f, 0.73f, 0.34f, 0.72f) : m_cAmber;
                        float ps = clamped ? 20f : 27f;
                        GUI.DrawTexture(new Rect(dp.x - ps * 0.5f, dp.y - ps * 0.5f - 1f, ps, ps), m_iconPin, ScaleMode.StretchToFill, true);
                        GUI.color = oldPin;
                    }

                    // ---- vehicle arrow ----
                    Matrix4x4 savedArrow = GUI.matrix;
                    if (!s.MinimapHeadingUp) GUIUtility.RotateAroundPivot(yaw, half);
                    DrawDisc(half, 30f, new Color(0.03f, 0.05f, 0.075f, 0.72f), m_iconDisc);
                    Color oldArr = GUI.color;
                    GUI.color = new Color(0.80f, 0.93f, 1.0f, 1f);
                    GUI.DrawTexture(new Rect(half.x - 10f, half.y - 10f, 20f, 20f), m_iconNavArrow, ScaleMode.StretchToFill, true);
                    GUI.color = oldArr;
                    GUI.matrix = savedArrow;
                }
                finally
                {
                    GUI.EndClip();
                }

                // ---- compass chip (top-right of minimap) ----
                Rect nr = new Rect(ir.x + inner - 34f, ir.y + 9f, 26f, 26f);
                Vector2 nc = new Vector2(nr.center.x, nr.center.y);
                DrawDisc(nc, 28f, new Color(0.52f, 0.62f, 0.70f, 0.42f), m_iconDisc);
                DrawDisc(nc, 25f, new Color(0.045f, 0.070f, 0.092f, 0.86f), m_iconDisc);
                Matrix4x4 savedN = GUI.matrix;
                if (s.MinimapHeadingUp) GUIUtility.RotateAroundPivot(-m_miniYaw, nc);
                Color oldN = GUI.color;
                GUI.color = new Color(0.76f, 0.89f, 0.96f, 1f);
                GUI.DrawTexture(new Rect(nc.x - 7f, nc.y - 7f, 14f, 14f), m_iconNorth, ScaleMode.StretchToFill, true);
                GUI.color = oldN;
                GUI.matrix = savedN;
            }
            else
            {
                // texture still building
                string loadTxt = I18n.T("地图生成中 ", "Building map ") + Mathf.RoundToInt(Mathf.Clamp01(Nav.MapProgress) * 100f) + "%";
                GUI.Label(new Rect(ir.x, ir.y + inner * 0.5f - 10f, inner, 20f), loadTxt, m_centerTiny);
            }
            // ---- rounded corners mask (keeps the minimap a rounded square, not a square cut-out) ----
            GUI.Box(ir, GUIContent.none, m_mapCornerStyle);
            GUI.Box(new Rect(ir.x, ir.y, ir.width, ir.height), GUIContent.none, m_boxFrameLine);
        }

        private void DrawTurnCard(ModSettings s, float x, float bottom, float width)
        {
            float hcard = 78f;
            float y = bottom - hcard;
            GUI.Box(new Rect(x - 9f, y - 7f, width + 18f, hcard + 20f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(x, y, width, hcard), GUIContent.none, m_boxWindow);

            // icon tile
            Rect tile = new Rect(x + 12f, y + 12f, 54f, 54f);
            GUI.Box(tile, GUIContent.none, m_boxDeep);
            Texture2D icon;
            string line1, line2, line3;
            Color tileTint = m_cAccentLight;
            if (Nav.HasGuidance && Nav.Route != null)
            {
                TurnKind kind = Nav.NextTurn.Kind;
                bool straightToDest = kind == TurnKind.Arrive && Nav.RemainingDistance > 40f;
                icon = straightToDest ? m_iconTurnStraight : TurnTex(kind);
                if (kind == TurnKind.Arrive)
                {
                    line1 = NavSystem.FormatDist(Nav.RemainingDistance);
                    line2 = straightToDest ? TurnText(TurnKind.Continue) : TurnText(kind);
                }
                else
                {
                    line1 = TurnDistText(Nav.NextTurnDistance);
                    line2 = TurnText(kind);
                }
                line3 = I18n.T("剩余 ", "Rem ") + NavSystem.FormatDist(Nav.RemainingDistance) + " · " + EtaText(Nav.EtaSeconds);
                tileTint = (!straightToDest && kind == TurnKind.Arrive) ? m_cAmber : new Color(0.66f, 0.86f, 0.98f, 1f);
            }
            else if (Nav.RouteFailed)
            {
                icon = m_iconTurnArrive;
                line1 = I18n.T("路线中断", "Route lost");
                line2 = I18n.T("无法到达该目的地", "Destination unreachable");
                line3 = I18n.T("道路不连通 · 自动重试中", "Not connected · retrying");
                tileTint = new Color(0.96f, 0.62f, 0.48f, 1f);
            }
            else
            {
                icon = m_iconPin;
                line1 = I18n.T("正在规划路线…", "Planning route…");
                line2 = I18n.T("请稍候", "One moment");
                line3 = I18n.T("", "");
                tileTint = m_cAmber;
            }
            Color old = GUI.color;
            GUI.color = tileTint;
            float isz = icon == m_iconPin ? 26f : 36f;
            GUI.DrawTexture(new Rect(tile.x + (tile.width - isz) * 0.5f, tile.y + (tile.height - isz) * 0.5f, isz, isz), icon, ScaleMode.StretchToFill, true);
            GUI.color = old;

            float tx = x + 78f, tw = width - 90f;
            GUI.Label(new Rect(tx, y + 8f, tw, 26f), line1, m_navDist);
            GUI.Label(new Rect(tx, y + 35f, tw, 19f), line2, m_navTurn);
            if (!string.IsNullOrEmpty(line3))
                GUI.Label(new Rect(tx, y + 55f, tw, 16f), line3, m_navSub);
        }

        // =================================================================== full city map panel
        private void DrawMapPanel(ModSettings s)
        {
            GUI.DrawTexture(new Rect(0f, 0f, m_vw, m_vh), m_texDim, ScaleMode.StretchToFill, true);
            float pw = Mathf.Min(1020f, m_vw - 48f);
            float ph = Mathf.Min(760f, m_vh - 40f);
            float px = (m_vw - pw) * 0.5f, py = (m_vh - ph) * 0.5f;
            GUI.Box(new Rect(px - 10f, py - 8f, pw + 20f, ph + 22f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(px, py, pw, ph), GUIContent.none, m_boxWindow);

            string keyMap = GameKeys.Display(GameKeys.Get(s, GameAction.Map));
            GUI.Label(new Rect(px + 28f, py + 12f, 560f, 34f), I18n.T("城市地图 · 导航", "City Map · Navigation"), m_title);
            GUI.Label(new Rect(px + 30f, py + 46f, 660f, 20f),
                I18n.T("点击道路设置目的地 · 滚轮缩放 · 左键拖拽平移 · 右键清除目的地", "Click a road to set a destination · scroll to zoom · drag to pan · RMB clears"), m_subtitle);
            if (GUI.Button(new Rect(px + pw - 58f, py + 18f, 32f, 32f), "×", m_btnClose)) { CloseMap(); return; }
            GUI.DrawTexture(new Rect(px + 28f, py + 76f, pw - 56f, 1f), m_texHairline);

            float bodyY = py + 88f;
            float bodyH = ph - 88f - 58f;
            const float gap = 14f;
            float rightW = 252f;
            float mapX = px + 28f;
            float mapW = pw - 56f - rightW - gap;
            Rect mapCard = new Rect(mapX, bodyY, mapW, bodyH);
            Rect infoCard = new Rect(mapX + mapW + gap, bodyY, rightW, bodyH);
            GUI.Box(mapCard, GUIContent.none, m_boxDeep);
            GUI.Box(infoCard, GUIContent.none, m_boxDeep);
            Rect canvas = new Rect(mapCard.x + 8f, mapCard.y + 8f, mapCard.width - 16f, mapCard.height - 16f);
            m_mapCanvasSize = new Vector2(canvas.width, canvas.height);

            HandleMapInput(s, canvas);
            DrawMapCanvas(s, canvas);
            DrawMapInfo(s, infoCard, canvas);

            // ---- footer ----
            float fy = py + ph - 46f;
            GUI.DrawTexture(new Rect(px + 28f, fy - 6f, pw - 56f, 1f), m_texHairline);
            GUI.Label(new Rect(px + 30f, fy, pw - 360f, 32f),
                I18n.T("提示：右键点击地图可快速清除目的地 · " + keyMap + " / Esc 关闭地图", "Tip: right-click the map to clear · " + keyMap + " / Esc closes the map"), m_lblTiny);
            string closeLabel = I18n.T("关闭 (" + keyMap + ")", "Close (" + keyMap + ")");
            float closeW = Mathf.Max(140f, m_btnAccent.CalcSize(new GUIContent(closeLabel)).x + 26f);
            if (GUI.Button(new Rect(px + pw - 28f - closeW, fy - 1f, closeW, 32f), closeLabel, m_btnAccent))
            {
                CloseMap();
                return;
            }
        }

        /// <summary>True once the whole polyline segment ending at point i lies behind the car.</summary>
        private static bool RouteSegPassed(NavRoute route, int i, float progress)
        {
            if (route == null || route.Cum == null || progress <= 1.5f) return false;
            if (i <= 0 || i >= route.Cum.Length) return false;
            return route.Cum[i] <= progress - 3f;
        }

        private Vector2 MapScreenToWorld(Vector2 guiPos, Rect canvas)
        {
            float wx = m_mapCenter.x + (guiPos.x - canvas.center.x) / m_mapZoom;
            float wz = m_mapCenter.y - (guiPos.y - canvas.center.y) / m_mapZoom;
            return new Vector2(wx, wz);
        }

        private Vector2 MapWorldToScreen(Vector2 world, Rect canvas)
        {
            return new Vector2(canvas.center.x + (world.x - m_mapCenter.x) * m_mapZoom,
                               canvas.center.y - (world.y - m_mapCenter.y) * m_mapZoom);
        }

        private void UpdateMapHover(Vector2 mp, bool inside, Rect canvas)
        {
            m_mapHoverValid = false;
            if (!inside || Nav == null || m_mapDragging || Nav.Map == null) return;
            Vector2 w = MapScreenToWorld(mp, canvas);
            NavRoadHit hit;
            if (Nav.TryPickRoad(w, Mathf.Max(10f / m_mapZoom, 8f), out hit) && hit.Valid)
            {
                m_mapHoverValid = true;
                m_mapHoverWorld = hit.Point;
            }
        }

        private void HandleMapInput(ModSettings s, Rect canvas)
        {
            Event e = Event.current;
            if (e == null) return;
            Vector2 mp = e.mousePosition;
            bool inside = canvas.Contains(mp);
            // While the very first texture is still rasterising there is nothing on screen to aim at.
            if (Nav == null || Nav.MapTexture == null)
            {
                if (inside && e.type == EventType.ScrollWheel) e.Use();
                return;
            }
            switch (e.type)
            {
                case EventType.Repaint:
                    UpdateMapHover(mp, inside, canvas);
                    break;

                case EventType.ScrollWheel:
                    if (inside)
                    {
                        Vector2 before = MapScreenToWorld(mp, canvas);
                        float factor = e.delta.y > 0f ? 0.86f : 1.16f;
                        float nz = Mathf.Clamp(m_mapZoom * factor, 0.047f, 2.8f);
                        if (Mathf.Abs(nz - m_mapZoom) > 0.0001f)
                        {
                            m_mapZoom = nz;
                            Vector2 after = MapScreenToWorld(mp, canvas);
                            m_mapCenter = ClampMapCenter(m_mapCenter + (before - after));
                        }
                        e.Use();
                    }
                    break;

                case EventType.MouseDown:
                    if (inside)
                    {
                        if (e.button == 0)
                        {
                            m_mapDragging = true;
                            m_mapDragged = false;
                            m_mapDragStart = mp;
                            m_mapDragCenter = m_mapCenter;
                            e.Use();
                        }
                        else if (e.button == 1)
                        {
                            if (Nav != null && Nav.HasDestination) Nav.ClearDestination(true);
                            e.Use();
                        }
                    }
                    break;

                case EventType.MouseDrag:
                    if (m_mapDragging && e.button == 0)
                    {
                        Vector2 d = mp - m_mapDragStart;
                        if (!m_mapDragged && d.sqrMagnitude > 16f) m_mapDragged = true;
                        if (m_mapDragged)
                        {
                            m_mapCenter = ClampMapCenter(m_mapDragCenter - d / m_mapZoom);
                        }
                        e.Use();
                    }
                    break;

                case EventType.MouseUp:
                    if (m_mapDragging && e.button == 0)
                    {
                        bool click = !m_mapDragged && inside;
                        m_mapDragging = false;
                        e.Use();
                        if (click && Nav != null)
                        {
                            Vector2 w = MapScreenToWorld(mp, canvas);
                            NavRoadHit hit;
                            if (Nav.TryPickRoad(w, Mathf.Max(16f / m_mapZoom, 9f), out hit) && hit.Valid)
                            {
                                Nav.SetDestination(hit);
                            }
                            else
                            {
                                SetToast(I18n.T("请点击道路设置目的地", "Click on a road to set a destination"), 1.6f);
                            }
                            UpdateMapHover(mp, inside, canvas);
                        }
                    }
                    break;
            }
        }

        private void DrawMapCanvas(ModSettings s, Rect canvas)
        {
            Color old = GUI.color;
            if (Nav == null || Nav.MapTexture == null)
            {
                float prog = Nav != null ? Mathf.Clamp01(Nav.MapProgress) : 0f;
                GUI.Label(new Rect(canvas.x + 20f, canvas.y + canvas.height * 0.5f - 34f, canvas.width - 40f, 26f),
                    I18n.T("正在生成城市地图…", "Building city map…"), m_center);
                GUI.Label(new Rect(canvas.x + 20f, canvas.y + canvas.height * 0.5f - 2f, canvas.width - 40f, 20f),
                    Mathf.RoundToInt(prog * 100f) + "%", m_centerTiny);
                Rect bar = new Rect(canvas.center.x - 120f, canvas.y + canvas.height * 0.5f + 28f, 240f, 6f);
                GUI.Box(bar, GUIContent.none, m_boxTrack);
                GUI.color = new Color(0.56f, 0.83f, 0.95f, 1f);
                GUI.DrawTexture(new Rect(bar.x + 3f, bar.y + 2f, Mathf.Max(0f, (bar.width - 6f) * prog), 2f), m_texWhite);
                GUI.color = old;
                return;
            }

            const float HALF = NavMap.WorldHalf;
            const float WS = NavMap.WorldSize;

            // ---- base texture (only the visible part of the world) ----
            float halfW = canvas.width * 0.5f, halfH = canvas.height * 0.5f;
            float wx0 = m_mapCenter.x - halfW / m_mapZoom, wx1 = m_mapCenter.x + halfW / m_mapZoom;
            float wz0 = m_mapCenter.y - halfH / m_mapZoom, wz1 = m_mapCenter.y + halfH / m_mapZoom;
            float cx0 = Mathf.Max(wx0, -HALF), cx1 = Mathf.Min(wx1, HALF);
            float cz0 = Mathf.Max(wz0, -HALF), cz1 = Mathf.Min(wz1, HALF);
            if (cx1 > cx0 && cz1 > cz0)
            {
                Rect dst = new Rect(canvas.center.x + (cx0 - m_mapCenter.x) * m_mapZoom,
                                    canvas.center.y - (cz1 - m_mapCenter.y) * m_mapZoom,
                                    (cx1 - cx0) * m_mapZoom, (cz1 - cz0) * m_mapZoom);
                Rect uv = new Rect((cx0 + HALF) / WS, (cz0 + HALF) / WS, (cx1 - cx0) / WS, (cz1 - cz0) / WS);
                GUI.color = Color.white;
                GUI.DrawTextureWithTexCoords(dst, Nav.MapTexture, uv, true);
                GUI.color = old;
            }

            GUI.BeginClip(canvas);
            try
            {
                float halfWc = canvas.width * 0.5f, halfHc = canvas.height * 0.5f;

                // ---- route ----
                if (Nav.HasGuidance && Nav.Route != null && Nav.Route.Points != null && Nav.Route.Points.Length >= 2)
                {
                    Vector2[] pts = Nav.Route.Points;
                    Vector2 prevL = Vector2.zero;
                    bool hasPrev = false;
                    for (int i = 0; i < pts.Length; i++)
                    {
                        Vector2 cur = new Vector2(halfWc + (pts[i].x - m_mapCenter.x) * m_mapZoom,
                                                  halfHc - (pts[i].y - m_mapCenter.y) * m_mapZoom);
                        if (hasPrev)
                        {
                            if (RouteSegPassed(Nav.Route, i, Nav.Progress))
                            {
                                prevL = cur;
                                continue;
                            }
                            if ((prevL.x < -30f || prevL.x > canvas.width + 30f || prevL.y < -30f || prevL.y > canvas.height + 30f)
                                && (cur.x < -30f || cur.x > canvas.width + 30f || cur.y < -30f || cur.y > canvas.height + 30f))
                            {
                                prevL = cur;
                                continue;
                            }
                            DrawRotatedLine(prevL, cur, 7.5f, new Color(0.025f, 0.05f, 0.075f, 0.78f), m_texWhite);
                            DrawRotatedLine(prevL, cur, 4.6f, new Color(0.42f, 0.80f, 1.0f, 0.98f), m_texWhite);
                        }
                        prevL = cur;
                        hasPrev = true;
                    }
                }

                // ---- hovered road marker ----
                if (m_mapHoverValid && !m_mapDragged)
                {
                    Vector2 hp = new Vector2(halfWc + (m_mapHoverWorld.x - m_mapCenter.x) * m_mapZoom,
                                             halfHc - (m_mapHoverWorld.y - m_mapCenter.y) * m_mapZoom);
                    DrawDisc(hp, 22f, new Color(0f, 0f, 0f, 0.35f), m_iconDisc);
                    DrawDisc(hp, 13f, new Color(0.50f, 0.86f, 1.0f, 0.95f), m_iconDisc);
                    DrawDisc(hp, 6f, new Color(0.04f, 0.07f, 0.10f, 0.95f), m_iconDisc);
                }

                // ---- destination pin ----
                if (Nav.HasDestination)
                {
                    Vector2 dest = Nav.Route != null ? Nav.Route.DestPos : Nav.Destination;
                    Vector2 dp = new Vector2(halfWc + (dest.x - m_mapCenter.x) * m_mapZoom,
                                             halfHc - (dest.y - m_mapCenter.y) * m_mapZoom);
                    DrawDisc(dp + new Vector2(0f, 3f), 40f, new Color(0f, 0f, 0f, 0.42f), m_iconDisc);
                    DrawDisc(dp, 34f, new Color(0.055f, 0.085f, 0.110f, 0.94f), m_iconDisc);
                    Color op = GUI.color;
                    GUI.color = m_cAmber;
                    GUI.DrawTexture(new Rect(dp.x - 13f, dp.y - 15f, 26f, 26f), m_iconPin, ScaleMode.StretchToFill, true);
                    GUI.color = op;
                }

                // ---- vehicle marker ----
                if (Nav.HasVehicle)
                {
                    Vector2 vp = new Vector2(halfWc + (Nav.VehiclePos.x - m_mapCenter.x) * m_mapZoom,
                                             halfHc - (Nav.VehiclePos.y - m_mapCenter.y) * m_mapZoom);
                    Matrix4x4 savedA = GUI.matrix;
                    GUIUtility.RotateAroundPivot(Nav.VehicleYaw, vp);
                    DrawDisc(vp, 32f, new Color(0.035f, 0.065f, 0.095f, 0.88f), m_iconDisc);
                    Color oa = GUI.color;
                    GUI.color = new Color(0.82f, 0.94f, 1.0f, 1f);
                    GUI.DrawTexture(new Rect(vp.x - 10f, vp.y - 10f, 20f, 20f), m_iconNavArrow, ScaleMode.StretchToFill, true);
                    GUI.color = oa;
                    GUI.matrix = savedA;
                }
            }
            finally
            {
                GUI.EndClip();
            }
            GUI.Box(new Rect(canvas.x, canvas.y, canvas.width, canvas.height), GUIContent.none, m_boxFrameLine);
        }

        private void LegendRow(float x, ref float y, Color swatch, string label, int mode)
        {
            // mode 0 = road line, 1 = pin, 2 = vehicle arrow, 3 = route line
            if (mode == 0)
            {
                Color old = GUI.color;
                GUI.color = swatch;
                GUI.DrawTexture(new Rect(x, y + 7f, 24f, 4f), m_texWhite);
                GUI.color = old;
            }
            else if (mode == 3)
            {
                Color old = GUI.color;
                GUI.color = new Color(0.03f, 0.06f, 0.09f, 0.85f);
                GUI.DrawTexture(new Rect(x, y + 5f, 24f, 8f), m_texWhite);
                GUI.color = swatch;
                GUI.DrawTexture(new Rect(x, y + 6.5f, 24f, 5f), m_texWhite);
                GUI.color = old;
            }
            else if (mode == 1)
            {
                Color old = GUI.color;
                GUI.color = swatch;
                GUI.DrawTexture(new Rect(x + 4f, y - 1f, 16f, 16f), m_iconPin, ScaleMode.StretchToFill, true);
                GUI.color = old;
            }
            else
            {
                DrawDisc(new Vector2(x + 12f, y + 8.5f), 14f, new Color(0.04f, 0.07f, 0.10f, 0.9f), m_iconDisc);
                Color old = GUI.color;
                GUI.color = swatch;
                GUI.DrawTexture(new Rect(x + 5f, y + 1.5f, 14f, 14f), m_iconNavArrow, ScaleMode.StretchToFill, true);
                GUI.color = old;
            }
            GUI.Label(new Rect(x + 34f, y, 160f, 17f), label, m_mapLegend);
            y += 19f;
        }

        private void DrawMapInfo(ModSettings s, Rect card, Rect canvas)
        {
            float x = card.x + 16f;
            float w = card.width - 32f;
            float y = card.y + 12f;

            GUI.Label(new Rect(x, y, w, 16f), I18n.T("导航", "NAVIGATION"), m_section);
            y += 21f;

            if (Nav != null && Nav.HasDestination)
            {
                if (Nav.HasGuidance && Nav.Route != null)
                {
                    GUI.Label(new Rect(x, y, w, 36f), NavSystem.FormatDist(Nav.RemainingDistance), m_mapStat);
                    y += 37f;
                    GUI.Label(new Rect(x, y, w, 18f), I18n.T("预计 ", "ETA ") + EtaText(Nav.EtaSeconds) + I18n.T(" · 全程 ", " · total ") + NavSystem.FormatDist(Nav.Route.Length), m_lblSmall);
                    y += 23f;

                    Rect chip = new Rect(x, y, w, 42f);
                    GUI.Box(chip, GUIContent.none, m_boxChip);
                    bool straightToDest = Nav.NextTurn.Kind == TurnKind.Arrive && Nav.RemainingDistance > 40f;
                    TurnKind chipKind = straightToDest ? TurnKind.Continue : Nav.NextTurn.Kind;
                    Color oc = GUI.color;
                    GUI.color = chipKind == TurnKind.Arrive ? m_cAmber : new Color(0.66f, 0.86f, 0.98f, 1f);
                    GUI.DrawTexture(new Rect(chip.x + 9f, chip.y + 9f, 24f, 24f), TurnTex(chipKind), ScaleMode.StretchToFill, true);
                    GUI.color = oc;
                    string nextLbl;
                    if (chipKind == TurnKind.Arrive) nextLbl = TurnText(TurnKind.Arrive);
                    else if (straightToDest) nextLbl = I18n.T("直行至目的地", "Go straight to destination");
                    else nextLbl = TurnText(Nav.NextTurn.Kind) + " · " + TurnDistText(Nav.NextTurnDistance);
                    GUI.Label(new Rect(chip.x + 40f, chip.y, chip.width - 46f, chip.height), nextLbl, m_lblSmall);
                    y += 50f;
                }
                else if (Nav.RouteFailed)
                {
                    Color oc = GUI.color;
                    GUI.contentColor = new Color(0.97f, 0.68f, 0.52f, 1f);
                    GUI.Label(new Rect(x, y, w, 48f), I18n.T("无法到达该目的地", "Destination unreachable"), m_mapBig);
                    GUI.contentColor = oc;
                    y += 34f;
                    GUI.Label(new Rect(x, y, w, 32f), I18n.T("道路不连通或方向受限，已自动重试中。", "Roads are not connected or direction-restricted; retrying."), m_mapBodyDim);
                    y += 38f;
                }
                else
                {
                    string t1 = Nav.HasVehicle ? I18n.T("正在规划路线…", "Planning route…") : I18n.T("尚未开始驾驶", "Not driving yet");
                    string t2 = Nav.HasVehicle ? I18n.T("路网正在生成或更新，请稍候。", "Network is updating, one moment.") : I18n.T("进入驾驶后会自动规划路线并开始导航。", "Route is planned automatically when you start driving.");
                    GUI.Label(new Rect(x, y, w, 24f), t1, m_mapBig);
                    y += 26f;
                    GUI.Label(new Rect(x, y, w, 32f), t2, m_mapBodyDim);
                    y += 36f;
                }
                if (GUI.Button(new Rect(x, y, w, 30f), I18n.T("清除目的地", "Clear destination"), m_btnOutlineSmall))
                    Nav.ClearDestination(true);
                y += 40f;
            }
            else
            {
                GUI.Label(new Rect(x, y, w, 40f), I18n.T("点击地图上的道路，设为导航目的地。", "Click any road on the map to set a destination."), m_mapBody);
                y += 42f;
                GUI.Label(new Rect(x, y, w, 32f), I18n.T("点击道路中心线附近可精确选取；可随时在驾驶中打开此地图。", "Click near a road centreline to pick it. Open this map anytime while driving."), m_mapBodyDim);
                y += 40f;
            }

            GUI.DrawTexture(new Rect(x, y, w, 1f), m_texHairline);
            y += 10f;
            GUI.Label(new Rect(x, y, w, 16f), I18n.T("地图控制", "MAP CONTROLS"), m_section);
            y += 22f;

            float bw = Mathf.Floor((w - 6f) * 0.5f);
            if (GUI.Button(new Rect(x, y, bw, 30f), I18n.T("回到车辆", "Center car"), m_btnSmall))
            {
                if (Nav != null && Nav.HasVehicle)
                {
                    m_mapCenter = ClampMapCenter(Nav.VehiclePos);
                    m_mapZoom = Mathf.Max(m_mapZoom, 0.34f);
                }
            }
            if (GUI.Button(new Rect(x + bw + 6f, y, w - bw - 6f, 30f), I18n.T("全城", "Whole city"), m_btnSmall))
            {
                m_mapCenter = Vector2.zero;
                m_mapZoom = Mathf.Min(canvas.width, canvas.height) / (NavMap.WorldSize * 1.06f);
                m_mapZoom = Mathf.Clamp(m_mapZoom, 0.047f, 2.8f);
            }
            y += 38f;

            bool oldB = s.MapShowBuildings;
            bool newB = CheckBox(new Rect(x, y, w, 26f), s.MapShowBuildings, I18n.T("显示建筑轮廓", "Building footprints"));
            if (newB != oldB) { s.MapShowBuildings = newB; s.Dirty = true; }
            y += 27f;
            bool oldH = s.MinimapHeadingUp;
            bool newH = CheckBox(new Rect(x, y, w, 26f), s.MinimapHeadingUp, I18n.T("小地图车头朝上", "Minimap heading up"));
            if (newH != oldH) { s.MinimapHeadingUp = newH; s.Dirty = true; }
            y += 27f;
            bool oldM = s.MinimapEnabled;
            bool newM = CheckBox(new Rect(x, y, w, 26f), s.MinimapEnabled, I18n.T("显示小地图", "Show minimap"));
            if (newM != oldM) { s.MinimapEnabled = newM; s.Dirty = true; }
            y += 32f;

            GUI.DrawTexture(new Rect(x, y, w, 1f), m_texHairline);
            y += 10f;
            GUI.Label(new Rect(x, y, w, 16f), I18n.T("图例", "LEGEND"), m_section);
            y += 21f;

            LegendRow(x, ref y, new Color(0.86f, 0.91f, 0.95f, 1f), I18n.T("高速公路", "Highway"), 0);
            LegendRow(x, ref y, new Color(0.64f, 0.73f, 0.79f, 1f), I18n.T("主干道", "Arterial road"), 0);
            LegendRow(x, ref y, new Color(0.44f, 0.52f, 0.58f, 1f), I18n.T("次干道与支路", "Local street"), 0);
            LegendRow(x, ref y, new Color(0.27f, 0.34f, 0.40f, 1f), I18n.T("步行路径", "Pedestrian path"), 0);
            LegendRow(x, ref y, new Color(0.42f, 0.80f, 1.0f, 1f), I18n.T("导航路线", "Route"), 3);
            LegendRow(x, ref y, m_cAmber, I18n.T("目的地", "Destination"), 1);
            LegendRow(x, ref y, new Color(0.82f, 0.94f, 1.0f, 1f), I18n.T("你的车辆", "Your vehicle"), 2);
            y += 4f;

            // road network stats / build progress at the bottom of the card
            string stat;
            if (Nav != null && Nav.Map != null)
            {
                if (Nav.MapTexture == null)
                    stat = I18n.T("地图生成中 ", "Building map ") + Mathf.RoundToInt(Mathf.Clamp01(Nav.MapProgress) * 100f) + "%";
                else
                    stat = string.Format(I18n.T("路网 {0} 段 · 可驾驶 {1} 段", "{0} segments · {1} drivable"), Nav.Map.Edges.Length, Nav.Map.DrivableEdges);
            }
            else
            {
                stat = I18n.T("正在读取城市路网…", "Reading road network…");
            }
            GUI.Label(new Rect(x, card.y + card.height - 24f, w, 16f), stat, m_lblTiny);
        }
    }
}