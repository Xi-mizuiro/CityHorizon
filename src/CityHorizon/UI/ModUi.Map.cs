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
        private const int MiniTexSize = 256;
        private Texture2D m_miniTex;
        private Color32[] m_miniPx;
        private Vector2 m_miniTexCenter;
        private float m_miniTexYaw, m_miniTexView;
        private int m_miniTexMapVer = -1;
        private int m_miniTexFrame = -1;

        // Palette shortcuts (initialised in EnsureMapInit)
        private Color m_cTextMain, m_cTextSoft, m_cTextMuted, m_cAccent, m_cAccentLight, m_cAmber;

        // Extra icons
        private Texture2D m_iconMap, m_iconPin, m_iconNavArrow, m_iconNorth, m_iconDisc, m_iconTurnStraight;
        private Texture2D m_iconTurnLeft, m_iconTurnRight, m_iconTurnSlightLeft, m_iconTurnSlightRight;
        private Texture2D m_iconTurnSharpLeft, m_iconTurnSharpRight, m_iconTurnUturn, m_iconTurnArrive;

        // Extra styles
        private GUIStyle m_boxFrameLine, m_boxCompass;
        private GUIStyle m_mapCornerStyle;
        private GUIStyle m_navDist, m_navTurn, m_navSub, m_mapStat, m_mapBig, m_mapBody, m_mapBodyDim, m_mapLegend;
        private GUIStyle m_scaleTxt, m_northLabel;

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
            // v3 modern charcoal palette
            m_cTextMain = new Color(0.929f, 0.953f, 0.965f, 1f);
            m_cTextSoft = new Color(0.659f, 0.722f, 0.761f, 1f);
            m_cTextMuted = new Color(0.431f, 0.506f, 0.553f, 1f);
            m_cAccent = new Color(0.286f, 0.776f, 0.933f, 1f);
            m_cAccentLight = new Color(0.510f, 0.878f, 0.988f, 1f);
            m_cAmber = new Color(0.898f, 0.647f, 0.294f, 1f);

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
            m_boxFrameLine = BoxStyle(RoundTex(new Color(1f, 1f, 1f, 0f), new Color(1f, 1f, 1f, 0f), new Color(1f, 1f, 1f, 0.10f), 1, 4), 8);
            m_mapCornerStyle = BoxStyle(MakeCornerMaskTex(4f, new Color(31f / 255f, 39f / 255f, 44f / 255f, 1f)), 8);
            m_boxCompass = BoxStyle(RoundTex(new Color(16f / 255f, 23f / 255f, 28f / 255f, 0.72f), new Color(16f / 255f, 23f / 255f, 28f / 255f, 0.72f),
                new Color(1f, 1f, 1f, 0.14f), 1, 6), 8);

            m_navDist = NumLabel(18, new Color(0.965f, 0.980f, 0.988f, 1f));
            m_navDist.fontStyle = FontStyle.Bold;
            m_navTurn = BaseLabel(12, new Color(0.769f, 0.827f, 0.867f, 1f));
            m_navSub = BaseLabel(11, m_cTextMuted);
            m_mapStat = NumLabel(28, new Color(0.965f, 0.980f, 0.988f, 1f));
            m_mapStat.fontStyle = FontStyle.Bold;
            m_mapBig = BaseLabel(15, m_cTextMain);
            m_mapBig.fontStyle = FontStyle.Bold;
            m_mapBig.wordWrap = true;
            m_mapBig.alignment = TextAnchor.UpperLeft;
            m_mapBody = BaseLabel(12, m_cTextSoft);
            m_mapBody.wordWrap = true;
            m_mapBody.alignment = TextAnchor.UpperLeft;
            m_mapBodyDim = BaseLabel(12, new Color(0.553f, 0.624f, 0.663f, 1f));
            m_mapBodyDim.wordWrap = true;
            m_mapBodyDim.alignment = TextAnchor.UpperLeft;
            m_mapLegend = BaseLabel(12, m_cTextSoft);
            m_scaleTxt = NumLabel(9, new Color(0.816f, 0.878f, 0.918f, 0.92f));
            m_northLabel = NumLabel(8, new Color(0.824f, 0.882f, 0.918f, 1f));
            m_northLabel.fontStyle = FontStyle.Bold;
            m_northLabel.alignment = TextAnchor.MiddleCenter;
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

        /// <summary>
        /// Rotates subsequent drawing around a pivot given in the current GUI coordinate space
        /// (local to the active GUI.BeginClip when one is open).
        /// <para>
        /// Do not use <see cref="GUIUtility.RotateAroundPivot"/> here: the mod scales GUI.matrix for the
        /// city's UI scale, and RotateAroundPivot converts the pivot with GUI.matrix temporarily reset to
        /// identity. That mixes unscaled pivot units with the scaled matrix, so rotated content (the
        /// heading-up minimap, route lines, vehicle arrow, compass) orbits far outside its panel and the
        /// clip rectangle no longer holds it. Building the matrix in the same space as the pivot keeps
        /// the pivot fixed and leaves the clip rect exactly where it was.
        /// </para>
        /// </summary>
        private static void RotateGui(float angleDeg, Vector2 pivot, Matrix4x4 baseMatrix, Vector2 clipOrigin)
        {
            // Coordinates inside GUI.BeginClip are translated by the clip's top-left *before* the
            // matrix is applied. The rotation pivot therefore has to live in that shifted space.
            Vector2 p = new Vector2(pivot.x + clipOrigin.x, pivot.y + clipOrigin.y);
            Matrix4x4 toPivot = Matrix4x4.TRS(new Vector3(p.x, p.y, 0f), Quaternion.identity, Vector3.one);
            Matrix4x4 fromPivot = Matrix4x4.TRS(new Vector3(-p.x, -p.y, 0f), Quaternion.identity, Vector3.one);
            Matrix4x4 rot = Matrix4x4.TRS(Vector3.zero, Quaternion.Euler(0f, 0f, angleDeg), Vector3.one);
            GUI.matrix = baseMatrix * toPivot * rot * fromPivot;
        }

        private static void DrawRotatedLine(Vector2 p0, Vector2 p1, float thickness, Color color, Texture2D tex, Vector2 clipOrigin)
        {
            float dx = p1.x - p0.x, dy = p1.y - p0.y;
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            if (len < 0.01f) return;
            float ang = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
            Matrix4x4 saved = GUI.matrix;
            Color old = GUI.color;
            RotateGui(ang, p0, saved, clipOrigin);
            GUI.color = color;
            GUI.DrawTexture(new Rect(p0.x, p0.y - thickness * 0.5f, len + thickness * 0.35f, thickness), tex);
            GUI.color = old;
            GUI.matrix = saved;
        }

        /// <summary>
        /// Matrix-free thick line for content inside a GUI clip. Rotating GUI.matrix inside a clip
        /// also rotates the clip rectangle in Unity 5.6, so 2D overlays inside clips use overlapping
        /// discs instead of rotated quads.
        /// </summary>
        private static bool ClipSegmentRect(Vector2 a, Vector2 b, Rect r, out Vector2 ca, out Vector2 cb)
        {
            ca = a; cb = b;
            float t0 = 0f, t1 = 1f;
            float dx = b.x - a.x, dy = b.y - a.y;
            float[] p = { -dx, dx, -dy, dy };
            float[] q = { a.x - r.xMin, r.xMax - a.x, a.y - r.yMin, r.yMax - a.y };
            for (int i = 0; i < 4; i++)
            {
                if (Mathf.Abs(p[i]) < 0.00001f)
                {
                    if (q[i] < 0f) return false;
                }
                else
                {
                    float t = q[i] / p[i];
                    if (p[i] < 0f) { if (t > t1) return false; if (t > t0) t0 = t; }
                    else { if (t < t0) return false; if (t < t1) t1 = t; }
                }
            }
            ca = new Vector2(a.x + dx * t0, a.y + dy * t0);
            cb = new Vector2(a.x + dx * t1, a.y + dy * t1);
            return true;
        }

        private static void DrawDotLine(Vector2 p0, Vector2 p1, float thickness, Color color, Texture2D disc)
        {
            float dx = p1.x - p0.x, dy = p1.y - p0.y;
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            if (len < 0.05f) return;
            float step = Mathf.Max(0.8f, thickness * 0.42f);
            int n = Mathf.Max(1, Mathf.CeilToInt(len / step));
            Color old = GUI.color;
            GUI.color = color;
            float r = thickness * 0.5f;
            for (int i = 0; i <= n; i++)
            {
                float t = i / (float)n;
                float x = p0.x + dx * t, y = p0.y + dy * t;
                GUI.DrawTexture(new Rect(x - r, y - r, thickness, thickness), disc, ScaleMode.StretchToFill, true);
            }
            GUI.color = old;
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
            const float inset = 6f;
            float inner = Mathf.Round(196f * Mathf.Clamp(s.MinimapScale, 0.8f, 1.4f));
            float outer = inner + inset * 2f;
            float ox = 16f;
            float oy = m_vh - 26f - 12f - outer;
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.001f, 0.05f);

            // ---------------- turn card above minimap ----------------
            if (Nav.HasDestination)
                DrawTurnCard(s, ox, oy - 10f, Mathf.Max(outer, 286f));

            // ---------------- minimap panel ----------------
            Color oldCol = GUI.color;
            GUI.color = Color.white;
            GUI.Box(new Rect(ox - 8f, oy - 5f, outer + 16f, outer + 16f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(ox, oy, outer, outer), GUIContent.none, m_boxHud);
            Rect ir = new Rect(ox + inset, oy + inset, inner, inner);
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

                // Small upright/rotated minimap texture sampled on the CPU. Using GUI.matrix to
                // rotate the big map inside a clip also rotates the clip rect in Unity 5.6, which
                // made the minimap spill outside its panel and orbit around the wrong point.
                if (m_miniTex == null)
                {
                    m_miniTex = new Texture2D(MiniTexSize, MiniTexSize, TextureFormat.RGBA32, false);
                    m_miniTex.hideFlags = HideFlags.HideAndDontSave;
                    m_miniTex.name = "CityHorizonMiniMap";
                    m_miniTex.wrapMode = TextureWrapMode.Clamp;
                    m_miniTex.filterMode = FilterMode.Bilinear;
                    m_miniPx = new Color32[MiniTexSize * MiniTexSize];
                }
                bool miniDirty = m_miniTexMapVer != Nav.MapVersion
                                 || (vpos - m_miniTexCenter).sqrMagnitude > 0.02f
                                 || Mathf.Abs(Mathf.DeltaAngle(m_miniTexYaw, shownYaw)) > 0.25f
                                 || Mathf.Abs(m_miniTexView - m_miniView) > 0.8f;
                if (miniDirty && m_miniTexFrame != Time.frameCount)
                {
                    m_miniTexFrame = Time.frameCount;
                    if (Nav.SampleMinimap(m_miniPx, MiniTexSize, vpos, m_miniView, shownYaw))
                    {
                        m_miniTex.SetPixels32(m_miniPx);
                        m_miniTex.Apply(false, false);
                        m_miniTexCenter = vpos;
                        m_miniTexYaw = shownYaw;
                        m_miniTexView = m_miniView;
                        m_miniTexMapVer = Nav.MapVersion;
                    }
                }

                Vector2 half = new Vector2(inner * 0.5f, inner * 0.5f);
                Vector2 mapClip = new Vector2(ir.x, ir.y);
                GUI.BeginClip(ir);
                try
                {
                    // ---- map texture (already rotated on the CPU, drawn unrotated) ----
                    Color oc = GUI.color;
                    GUI.color = Color.white;
                    GUI.DrawTexture(new Rect(0f, 0f, inner, inner), m_miniTex, ScaleMode.StretchToFill, false);
                    GUI.color = oc;

                    // world -> minimap local coordinates (heading-up aware)
                    float cosR = Mathf.Cos(rot * Mathf.Deg2Rad), sinR = Mathf.Sin(rot * Mathf.Deg2Rad);

                    // ---- route polyline (two passes so casings never notch the previous segment) ----
                    if (Nav.HasGuidance && Nav.Route != null && Nav.Route.Points != null && Nav.Route.Points.Length >= 2)
                    {
                        Vector2[] pts = Nav.Route.Points;
                        for (int pass = 0; pass < 2; pass++)
                        {
                            float th = pass == 0 ? 7.4f : 4.2f;
                            Color col = pass == 0 ? new Color(0.03f, 0.06f, 0.09f, 0.86f) : new Color(0.286f, 0.776f, 0.933f, 1f);
                            Vector2 prevL = Vector2.zero;
                            bool hasPrev = false;
                            for (int i = 0; i < pts.Length; i++)
                            {
                                float dx = (pts[i].x - vpos.x) * ppm;
                                float dy = -(pts[i].y - vpos.y) * ppm;
                                Vector2 cur = new Vector2(half.x + dx * cosR - dy * sinR, half.y + dx * sinR + dy * cosR);
                                if (hasPrev)
                                {
                                    if (!RouteSegPassed(Nav.Route, i, Nav.Progress)
                                        && !((prevL.x < -10f || prevL.x > inner + 10f || prevL.y < -10f || prevL.y > inner + 10f)
                                             && (cur.x < -10f || cur.x > inner + 10f || cur.y < -10f || cur.y > inner + 10f)))
                                    {
                                        DrawDotLine(prevL, cur, th, col, m_iconDisc);
                                    }
                                }
                                prevL = cur;
                                hasPrev = true;
                            }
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
                        GUI.color = clamped ? new Color(0.898f, 0.647f, 0.294f, 0.72f) : m_cAmber;
                        float ps = clamped ? 20f : 27f;
                        GUI.DrawTexture(new Rect(dp.x - ps * 0.5f, dp.y - ps * 0.5f - 1f, ps, ps), m_iconPin, ScaleMode.StretchToFill, true);
                        GUI.color = oldPin;
                    }

                    // ---- vehicle arrow ----
                    Matrix4x4 savedArrow = GUI.matrix;
                    if (!s.MinimapHeadingUp) RotateGui(yaw, half, savedArrow, mapClip);
                    DrawDisc(half, 30f, new Color(0.03f, 0.05f, 0.075f, 0.72f), m_iconDisc);
                    Color oldArr = GUI.color;
                    GUI.color = new Color(0.964f, 0.988f, 1.0f, 1f);
                    GUI.DrawTexture(new Rect(half.x - 10f, half.y - 10f, 20f, 20f), m_iconNavArrow, ScaleMode.StretchToFill, true);
                    GUI.color = oldArr;
                    GUI.matrix = savedArrow;

                    // ---- scale text (bottom-left, follows live zoom) ----
                    float scaleDist = 80f / Mathf.Max(0.0001f, ppm);
                    string scaleTxt;
                    if (scaleDist >= 950f)
                        scaleTxt = (Mathf.Round(scaleDist / 100f) / 10f).ToString("0.0", CultureInfo.InvariantCulture) + " km";
                    else
                        scaleTxt = Mathf.Max(50, Mathf.RoundToInt(scaleDist / 50f) * 50) + " m";
                    Rect sr = new Rect(9f, inner - 22f, 92f, 14f);
                    Color oldContent = GUI.contentColor;
                    GUI.contentColor = new Color(0f, 0f, 0f, 0.55f);
                    GUI.Label(new Rect(sr.x + 1f, sr.y + 1f, sr.width, sr.height), scaleTxt, m_scaleTxt);
                    GUI.contentColor = Color.white;
                    GUI.Label(sr, scaleTxt, m_scaleTxt);
                    GUI.contentColor = oldContent;
                }
                finally
                {
                    GUI.EndClip();
                }

                // ---- compass block (top-right of minimap) ----
                Rect nr = new Rect(ir.x + inner - 6f - 26f, ir.y + 6f, 26f, 26f);
                GUI.Box(nr, GUIContent.none, m_boxCompass);
                Vector2 nc = new Vector2(nr.center.x, nr.center.y - 3f);
                Matrix4x4 savedN = GUI.matrix;
                if (s.MinimapHeadingUp) RotateGui(-m_miniYaw, nc, savedN, Vector2.zero);
                Color oldN = GUI.color;
                GUI.color = new Color(0.949f, 0.973f, 0.984f, 1f);
                GUI.DrawTexture(new Rect(nc.x - 7f, nc.y - 7f, 14f, 14f), m_iconNorth, ScaleMode.ScaleToFit, true);
                GUI.color = oldN;
                GUI.matrix = savedN;
                GUI.Label(new Rect(nr.x, nr.y + 14f, nr.width, 10f), "N", m_northLabel);
            }
            else
            {
                // texture still building
                string loadTxt = I18n.T("地图生成中 ", "Building map ") + Mathf.RoundToInt(Mathf.Clamp01(Nav.MapProgress) * 100f) + "%";
                GUI.Label(new Rect(ir.x, ir.y + inner * 0.5f - 10f, inner, 20f), loadTxt, m_centerTiny);
            }
            // ---- rounded corners mask + hairline frame ----
            GUI.Box(ir, GUIContent.none, m_mapCornerStyle);
            GUI.Box(new Rect(ir.x, ir.y, ir.width, ir.height), GUIContent.none, m_boxFrameLine);
            GUI.color = oldCol;
        }

        private void DrawTurnCard(ModSettings s, float x, float bottom, float width)
        {
            const float hcard = 62f;
            float y = bottom - hcard;
            Color oldCol = GUI.color;
            GUI.color = Color.white;
            GUI.Box(new Rect(x - 8f, y - 5f, width + 16f, hcard + 14f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(x, y, width, hcard), GUIContent.none, m_boxHud);

            Texture2D icon;
            string line1, line2;
            Color iconCol = m_cAmber;
            if (Nav.HasGuidance && Nav.Route != null)
            {
                TurnKind kind = Nav.NextTurn.Kind;
                bool straightToDest = kind == TurnKind.Arrive && Nav.RemainingDistance > 40f;
                icon = straightToDest ? m_iconTurnStraight : TurnTex(kind);
                if (kind == TurnKind.Arrive)
                {
                    line1 = NavSystem.FormatDist(Nav.RemainingDistance);
                    line2 = straightToDest
                        ? TurnText(TurnKind.Continue) + " · " + EtaText(Nav.EtaSeconds)
                        : TurnText(kind);
                }
                else
                {
                    line1 = TurnDistText(Nav.NextTurnDistance);
                    line2 = TurnText(kind) + " · " + EtaText(Nav.EtaSeconds);
                }
                iconCol = m_cAmber;
            }
            else if (Nav.RouteFailed)
            {
                icon = m_iconTurnArrive;
                line1 = I18n.T("路线中断", "Route lost");
                line2 = I18n.T("无法到达该目的地", "Destination unreachable");
                iconCol = new Color(0.816f, 0.396f, 0.345f, 1f);
            }
            else
            {
                icon = m_iconPin;
                line1 = I18n.T("正在规划路线…", "Planning route…");
                line2 = I18n.T("请稍候", "One moment");
                iconCol = m_cAmber;
            }
            Color oc = GUI.color;
            GUI.color = iconCol;
            GUI.DrawTexture(new Rect(x + 14f, y + 17f, 28f, 28f), icon, ScaleMode.ScaleToFit, true);
            GUI.color = oc;

            GUI.Label(new Rect(x + 56f, y + 6f, width - 66f, 25f), line1, m_navDist);
            GUI.Label(new Rect(x + 56f, y + 30f, width - 66f, 18f), line2, m_navTurn);

            // subtle route progress line
            float pw = width - 28f;
            if (pw > 4f)
            {
                Color pc = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, 0.12f);
                GUI.DrawTexture(new Rect(x + 14f, y + hcard - 6f, pw, 2f), m_texWhite);
                float frac = (Nav.HasGuidance && Nav.Route != null && Nav.Route.Length > 0.1f)
                    ? Mathf.Clamp01(1f - Nav.RemainingDistance / Nav.Route.Length) : 0f;
                if (frac > 0.003f)
                {
                    GUI.color = m_cAccent;
                    GUI.DrawTexture(new Rect(x + 14f, y + hcard - 6f, Mathf.Max(2f, pw * frac), 2f), m_texWhite);
                }
                GUI.color = pc;
            }
            GUI.color = oldCol;
        }

        // =================================================================== full city map panel
        private void DrawMapPanel(ModSettings s)
        {
            GUI.DrawTexture(new Rect(0f, 0f, m_vw, m_vh), m_texDim, ScaleMode.StretchToFill, true);
            float pw = Mathf.Min(1020f, m_vw - 48f);
            float ph = Mathf.Min(760f, m_vh - 40f);
            float px = (m_vw - pw) * 0.5f, py = (m_vh - ph) * 0.5f;
            if (WindowChrome(px, py, pw, ph, I18n.T("城市地图 · 导航", "City Map · Navigation")))
            {
                CloseMap();
                return;
            }

            string keyMap = GameKeys.Display(GameKeys.Get(s, GameAction.Map));
            float ix0 = px + 30f, ix1 = px + pw - 30f, iw = ix1 - ix0;
            float bodyY = py + 88f;
            float fy = py + ph - 58f;
            float bodyH = Mathf.Max(120f, fy - 14f - bodyY);

            const float gap = 20f;
            float rightW = 252f;
            float mapW = iw - rightW - gap;
            Rect mapRect = new Rect(ix0, bodyY, mapW, bodyH);
            Rect infoRect = new Rect(ix0 + mapW + gap, bodyY, rightW, bodyH);
            GUI.Box(mapRect, GUIContent.none, m_boxDeep);
            Rect canvas = new Rect(mapRect.x + 6f, mapRect.y + 6f, mapRect.width - 12f, mapRect.height - 12f);
            m_mapCanvasSize = new Vector2(canvas.width, canvas.height);

            HandleMapInput(s, canvas);
            DrawMapCanvas(s, canvas);
            DrawMapInfo(s, infoRect, canvas);

            // ---- footer ----
            Color oc = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(ix0, fy, iw, 1f), m_texHairline);
            GUI.color = oc;
            GUI.Label(new Rect(ix0, fy, iw - 150f, 54f),
                I18n.T("提示：右键点击地图可快速清除目的地 · " + keyMap + " / Esc 关闭地图", "Tip: right-click the map to clear · " + keyMap + " / Esc closes the map"), m_lblTiny);
            string closeLabel = I18n.T("关闭 (" + keyMap + ")", "Close (" + keyMap + ")");
            float closeW = Mathf.Max(120f, m_btn.CalcSize(new GUIContent(closeLabel)).x + 28f);
            if (GUI.Button(new Rect(ix1 - closeW, fy + 11f, closeW, 32f), closeLabel, m_btn))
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
                            // Screen Y grows downward while map world Z grows upward: dragging the mouse up
                            // must decrease the world centre so the map pans with the pointer.
                            m_mapCenter = ClampMapCenter(m_mapDragCenter - new Vector2(d.x, -d.y) / m_mapZoom);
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
                Rect bar = new Rect(canvas.center.x - 120f, canvas.y + canvas.height * 0.5f + 28f, 240f, 3f);
                GUI.color = new Color(1f, 1f, 1f, 0.12f);
                GUI.DrawTexture(bar, m_texWhite);
                GUI.color = m_cAccent;
                GUI.DrawTexture(new Rect(bar.x, bar.y, Mathf.Max(1f, bar.width * prog), bar.height), m_texWhite);
                GUI.color = old;
                return;
            }

            const float HALF = NavMap.WorldHalf;
            const float WS = NavMap.WorldSize;
            float halfWc = canvas.width * 0.5f, halfHc = canvas.height * 0.5f;

            // ---- base texture (only the visible part of the world) ----
            GUI.BeginClip(canvas);
            try
            {
                float halfW = canvas.width * 0.5f, halfH = canvas.height * 0.5f;
                float wx0 = m_mapCenter.x - halfW / m_mapZoom, wx1 = m_mapCenter.x + halfW / m_mapZoom;
                float wz0 = m_mapCenter.y - halfH / m_mapZoom, wz1 = m_mapCenter.y + halfH / m_mapZoom;
                float cx0 = Mathf.Max(wx0, -HALF), cx1 = Mathf.Min(wx1, HALF);
                float cz0 = Mathf.Max(wz0, -HALF), cz1 = Mathf.Min(wz1, HALF);
                if (cx1 > cx0 && cz1 > cz0)
                {
                    Rect dst = new Rect(halfW + (cx0 - m_mapCenter.x) * m_mapZoom,
                                        halfH - (cz1 - m_mapCenter.y) * m_mapZoom,
                                        (cx1 - cx0) * m_mapZoom, (cz1 - cz0) * m_mapZoom);
                    Rect uv = new Rect((cx0 + HALF) / WS, (cz0 + HALF) / WS, (cx1 - cx0) / WS, (cz1 - cz0) / WS);
                    GUI.color = Color.white;
                    GUI.DrawTextureWithTexCoords(dst, Nav.MapTexture, uv, true);
                    GUI.color = old;
                }
            }
            finally
            {
                GUI.EndClip();
            }

            // ---- route (drawn outside the clip with pre-clipped segments: rotating GUI.matrix
            // inside a clip rotates the clip rect in Unity 5.6 and breaks the line into pieces) ----
            if (Nav.HasGuidance && Nav.Route != null && Nav.Route.Points != null && Nav.Route.Points.Length >= 2)
            {
                Vector2[] pts = Nav.Route.Points;
                Rect cr = new Rect(canvas.x, canvas.y, canvas.width, canvas.height);
                Vector2 prevG = Vector2.zero;
                bool hasPrev = false;
                for (int i = 0; i < pts.Length; i++)
                {
                    Vector2 curG = new Vector2(canvas.x + halfWc + (pts[i].x - m_mapCenter.x) * m_mapZoom,
                                               canvas.y + halfHc - (pts[i].y - m_mapCenter.y) * m_mapZoom);
                    if (hasPrev)
                    {
                        if (!RouteSegPassed(Nav.Route, i, Nav.Progress))
                        {
                            Vector2 ca, cb;
                            if (ClipSegmentRect(prevG, curG, cr, out ca, out cb))
                            {
                                DrawRotatedLine(ca, cb, 7.5f, new Color(0.025f, 0.05f, 0.075f, 0.82f), m_texWhite, Vector2.zero);
                                DrawRotatedLine(ca, cb, 4.4f, new Color(0.286f, 0.776f, 0.933f, 1f), m_texWhite, Vector2.zero);
                            }
                        }
                    }
                    prevG = curG;
                    hasPrev = true;
                }
            }

            Vector2 mapClip = new Vector2(canvas.x, canvas.y);
            GUI.BeginClip(canvas);
            try
            {
                // ---- hovered road marker ----
                if (m_mapHoverValid && !m_mapDragged)
                {
                    Vector2 hp = new Vector2(halfWc + (m_mapHoverWorld.x - m_mapCenter.x) * m_mapZoom,
                                             halfHc - (m_mapHoverWorld.y - m_mapCenter.y) * m_mapZoom);
                    DrawDisc(hp, 22f, new Color(0f, 0f, 0f, 0.35f), m_iconDisc);
                    DrawDisc(hp, 13f, new Color(0.286f, 0.776f, 0.933f, 0.95f), m_iconDisc);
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
                    RotateGui(Nav.VehicleYaw, vp, savedA, mapClip);
                    DrawDisc(vp, 32f, new Color(0.035f, 0.065f, 0.095f, 0.88f), m_iconDisc);
                    Color oa = GUI.color;
                    GUI.color = new Color(0.964f, 0.988f, 1.0f, 1f);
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

        private float MapSideSection(float x, float y, float w, string title)
        {
            Color old = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(x, y + 4f, 3f, 12f), m_texAccent);
            GUI.color = old;
            GUI.Label(new Rect(x + 12f, y, w - 12f, 20f), title, m_section);
            return y + 28f;
        }

        private void DrawMapInfo(ModSettings s, Rect area, Rect canvas)
        {
            float x = area.x;
            float w = area.width;
            float y = area.y;

            y = MapSideSection(x, y, w, I18n.T("导航", "NAVIGATION"));

            if (Nav != null && Nav.HasDestination)
            {
                if (Nav.HasGuidance && Nav.Route != null)
                {
                    GUI.Label(new Rect(x, y, w, 34f), NavSystem.FormatDist(Nav.RemainingDistance), m_mapStat);
                    y += 35f;
                    GUI.Label(new Rect(x, y, w, 18f), I18n.T("预计 ", "ETA ") + EtaText(Nav.EtaSeconds) + I18n.T(" · 全程 ", " · total ") + NavSystem.FormatDist(Nav.Route.Length), m_lblSmall);
                    y += 24f;

                    Rect chip = new Rect(x, y, w, 42f);
                    GUI.Box(chip, GUIContent.none, m_boxChip);
                    bool straightToDest = Nav.NextTurn.Kind == TurnKind.Arrive && Nav.RemainingDistance > 40f;
                    TurnKind chipKind = straightToDest ? TurnKind.Continue : Nav.NextTurn.Kind;
                    Color oc = GUI.color;
                    GUI.color = m_cAmber;
                    GUI.DrawTexture(new Rect(chip.x + 10f, chip.y + 9f, 24f, 24f), TurnTex(chipKind), ScaleMode.ScaleToFit, true);
                    GUI.color = oc;
                    string nextLbl;
                    if (chipKind == TurnKind.Arrive) nextLbl = TurnText(TurnKind.Arrive);
                    else if (straightToDest) nextLbl = I18n.T("直行至目的地", "Go straight to destination") + " · " + TurnDistText(Nav.NextTurnDistance);
                    else nextLbl = TurnText(Nav.NextTurn.Kind) + " · " + TurnDistText(Nav.NextTurnDistance);
                    GUI.Label(new Rect(chip.x + 42f, chip.y, chip.width - 50f, chip.height), nextLbl, m_lblSmall);
                    y += 52f;
                }
                else if (Nav.RouteFailed)
                {
                    Color oc = GUI.contentColor;
                    GUI.contentColor = new Color(0.816f, 0.396f, 0.345f, 1f);
                    GUI.Label(new Rect(x, y, w, 24f), I18n.T("无法到达该目的地", "Destination unreachable"), m_mapBig);
                    GUI.contentColor = oc;
                    y += 30f;
                    GUI.Label(new Rect(x, y, w, 48f), I18n.T("道路不连通或方向受限，已自动重试中。", "Roads are not connected or direction-restricted; retrying."), m_mapBodyDim);
                    y += 54f;
                }
                else
                {
                    string t1 = Nav.HasVehicle ? I18n.T("正在规划路线…", "Planning route…") : I18n.T("尚未开始驾驶", "Not driving yet");
                    string t2 = Nav.HasVehicle ? I18n.T("路网正在生成或更新，请稍候。", "Network is updating, one moment.") : I18n.T("进入驾驶后会自动规划路线并开始导航。", "Route is planned automatically when you start driving.");
                    GUI.Label(new Rect(x, y, w, 24f), t1, m_mapBig);
                    y += 30f;
                    GUI.Label(new Rect(x, y, w, 42f), t2, m_mapBodyDim);
                    y += 48f;
                }
                if (GUI.Button(new Rect(x, y, w, 32f), I18n.T("清除目的地", "Clear destination"), m_btnOutlineSmall))
                    Nav.ClearDestination(true);
                y += 44f;
            }
            else
            {
                GUI.Label(new Rect(x, y, w, 44f), I18n.T("点击地图上的道路，设为导航目的地。", "Click any road on the map to set a destination."), m_mapBody);
                y += 48f;
                GUI.Label(new Rect(x, y, w, 40f), I18n.T("点击道路中心线附近可精确选取；可随时在驾驶中打开此地图。", "Click near a road centreline to pick it. Open this map anytime while driving."), m_mapBodyDim);
                y += 46f;
            }

            Color lc = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(x, y, w, 1f), m_texHairline);
            GUI.color = lc;
            y += 14f;
            y = MapSideSection(x, y, w, I18n.T("地图控制", "MAP CONTROLS"));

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

            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(x, y, w, 1f), m_texHairline);
            GUI.color = lc;
            y += 14f;
            y = MapSideSection(x, y, w, I18n.T("图例", "LEGEND"));

            LegendRow(x, ref y, new Color(0.86f, 0.91f, 0.95f, 1f), I18n.T("高速公路", "Highway"), 0);
            LegendRow(x, ref y, new Color(0.64f, 0.73f, 0.79f, 1f), I18n.T("主干道", "Arterial road"), 0);
            LegendRow(x, ref y, new Color(0.44f, 0.52f, 0.58f, 1f), I18n.T("次干道与支路", "Local street"), 0);
            LegendRow(x, ref y, new Color(0.27f, 0.34f, 0.40f, 1f), I18n.T("步行路径", "Pedestrian path"), 0);
            LegendRow(x, ref y, new Color(0.286f, 0.776f, 0.933f, 1f), I18n.T("导航路线", "Route"), 3);
            LegendRow(x, ref y, m_cAmber, I18n.T("目的地", "Destination"), 1);
            LegendRow(x, ref y, new Color(0.964f, 0.988f, 1.0f, 1f), I18n.T("你的车辆", "Your vehicle"), 2);
            y += 4f;

            // road network stats / build progress at the bottom of the sidebar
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
            GUI.Label(new Rect(x, area.y + area.height - 20f, w, 16f), stat, m_lblTiny);
        }
    }
}