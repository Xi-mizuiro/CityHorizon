using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    public class HudData
    {
        public bool Driving;
        public bool CollisionEnabled;
        public bool Handbrake;
        public bool OnRoad;
        public bool UsingGamepad;
        public float SpeedKmh;
        public float Rpm;
        public float IdleRpm;
        public float RedlineRpm;
        public string GearText = "D1";
        public string ViewName = "";

        // Spawn placement mode
        public bool Placing;
        public bool PlaceHasSpot;
        public bool PlaceValid;
        public bool PlaceOnRoad;
        public int PlaceReason;
        public float PlaceYawOffset;
    }

    /// <summary>IMGUI front-end: garage panel (F9), settings panel (F10), driving HUD, toasts and idle hint.</summary>
    public class ModUi
    {
        public bool GarageOpen;
        public bool SettingsOpen;
        public bool SearchFocused;

        public Func<VehicleEntry, bool> OnSpawn;
        public Action OnGarageClosed;
        public Action OnSettingsClosed;
        public Action OnDefaultsReset;

        private string m_search = "";
        private int m_classFilter = -1;
        private Vector2 m_garageScroll;
        private Vector2 m_settingsScroll;
        private float m_settingsContentH;
        private int m_tabIndex;
        private List<VehicleEntry> m_entries;
        private bool m_catalogLoaded;
        private float m_resetConfirmUntil;

        // Key rebinding (F10 “键位” tab)
        private int m_captureAction = -1;          // GameAction index waiting for a key, -1 = none
        private string m_captureMsg = "";
        private Color m_captureMsgColor = Color.white;
        private float m_keyResetConfirmUntil;
        private int m_swallowUntilFrame = -1;

        /// <summary>True while the settings panel waits for a new key press.</summary>
        public bool CapturingKey { get { return m_captureAction >= 0; } }

        /// <summary>
        /// True on the frame right after a capture finished: Unity's Input.GetKeyDown for the key
        /// that was just consumed by the IMGUI capture can still fire one Update later, so all
        /// driving toggles must be ignored on that frame.
        /// </summary>
        public bool SwallowingKey { get { return Time.frameCount <= m_swallowUntilFrame; } }

        /// <summary>Stops waiting for a key without changing any binding.</summary>
        public void CancelCapture()
        {
            m_captureAction = -1;
            m_captureMsg = "";
        }

        private string m_toast = "";
        private float m_toastUntil;
        private float m_toastDuration = 2.2f;

        private Font m_font;
        private bool m_init;
        private float m_scale = 1f;
        private float m_vw, m_vh;

        // Textures
        private Texture2D m_texDim, m_texPanel, m_texRow, m_texRowAlt, m_texRowSel, m_texBtn, m_texBtnHover, m_texBtnActive;
        private Texture2D m_texAccent, m_texAccentDim, m_texDark, m_texBarBg, m_texWhite, m_texAmber, m_texRed, m_texChip, m_texThumb, m_texSliderTrack, m_texTabActive;

        // Styles
        private GUIStyle m_lbl, m_lblDim, m_lblSmall, m_lblTiny, m_title, m_h1, m_btn, m_btnAccent, m_btnSmall, m_btnAccentSmall;
        private GUIStyle m_btnDanger, m_tab, m_tabActive, m_box, m_row, m_rowAlt, m_rowSel, m_searchField, m_toggle, m_toggleLabel, m_slider, m_thumb, m_speed, m_gear, m_center;
        private GUIStyle m_lblRight, m_toastStyle;

        public void SetToast(string msg, float seconds = 2.2f)
        {
            m_toast = msg ?? "";
            m_toastDuration = Mathf.Max(0.5f, seconds);
            m_toastUntil = Time.unscaledTime + m_toastDuration;
        }

        public void CloseAll()
        {
            GarageOpen = false;
            SettingsOpen = false;
            SearchFocused = false;
            m_catalogLoaded = false;
            m_entries = null;
            m_captureAction = -1;
            m_captureMsg = "";
            try { GUIUtility.keyboardControl = 0; } catch { }
        }

        public void OpenGarage()
        {
            if (!m_catalogLoaded || m_entries == null)
            {
                m_entries = VehicleCatalog.Build();
                m_catalogLoaded = true;
            }
            GarageOpen = true;
            SettingsOpen = false;
            m_garageScroll = Vector2.zero;
            RefreshFiltered();
        }

        public void CloseGarage()
        {
            if (!GarageOpen) return;
            GarageOpen = false;
            SearchFocused = false;
            try { GUIUtility.keyboardControl = 0; } catch { }
            if (OnGarageClosed != null) OnGarageClosed();
        }

        public void OpenSettings()
        {
            GarageOpen = false;
            SettingsOpen = true;
            m_settingsScroll = Vector2.zero;
            m_settingsContentH = 0f;
            m_resetConfirmUntil = 0f;
            m_captureAction = -1;
            m_captureMsg = "";
            m_keyResetConfirmUntil = 0f;
        }

        public void CloseSettings()
        {
            if (!SettingsOpen) return;
            SettingsOpen = false;
            m_resetConfirmUntil = 0f;
            m_captureAction = -1;
            m_captureMsg = "";
            m_keyResetConfirmUntil = 0f;
            if (OnSettingsClosed != null) OnSettingsClosed();
        }

        private void RefreshCatalog()
        {
            m_entries = VehicleCatalog.Build();
            m_catalogLoaded = true;
            m_garageScroll = Vector2.zero;
        }

        // ------------------------------------------------------------ setup
        private void EnsureInit()
        {
            if (m_init) return;
            m_init = true;
            try
            {
                m_font = Font.CreateDynamicFontFromOSFont(
                    new string[] { "Microsoft YaHei UI", "Microsoft YaHei", "微软雅黑", "SimHei", "PingFang SC", "Arial" }, 16);
            }
            catch { m_font = null; }

            m_texDim = Tex(new Color(0.01f, 0.015f, 0.02f, 0.62f));
            m_texPanel = Tex(new Color(0.045f, 0.058f, 0.070f, 0.96f));
            m_texRow = Tex(new Color(0.085f, 0.102f, 0.120f, 0.92f));
            m_texRowAlt = Tex(new Color(0.070f, 0.086f, 0.102f, 0.88f));
            m_texRowSel = Tex(new Color(0.09f, 0.21f, 0.22f, 0.96f));
            m_texBtn = Tex(new Color(0.12f, 0.15f, 0.17f, 0.96f));
            m_texBtnHover = Tex(new Color(0.17f, 0.22f, 0.25f, 0.98f));
            m_texBtnActive = Tex(new Color(0.09f, 0.13f, 0.15f, 1f));
            m_texAccent = Tex(new Color(0.07f, 0.66f, 0.63f, 1f));
            m_texAccentDim = Tex(new Color(0.07f, 0.66f, 0.63f, 0.28f));
            m_texTabActive = Tex(new Color(0.07f, 0.45f, 0.44f, 1f));
            m_texDark = Tex(new Color(0.025f, 0.033f, 0.040f, 0.96f));
            m_texBarBg = Tex(new Color(0.12f, 0.15f, 0.17f, 0.95f));
            m_texWhite = Tex(new Color(0.92f, 0.96f, 0.96f, 1f));
            m_texAmber = Tex(new Color(0.95f, 0.62f, 0.16f, 1f));
            m_texRed = Tex(new Color(0.92f, 0.26f, 0.22f, 1f));
            m_texChip = Tex(new Color(0.16f, 0.20f, 0.23f, 1f));
            m_texThumb = Tex(new Color(0.25f, 0.82f, 0.78f, 1f));
            m_texSliderTrack = Tex(new Color(0.14f, 0.17f, 0.20f, 1f));

            m_lbl = BaseLabel(16, new Color(0.92f, 0.95f, 0.96f));
            m_lblDim = BaseLabel(14, new Color(0.58f, 0.67f, 0.70f));
            m_lblSmall = BaseLabel(13, new Color(0.68f, 0.76f, 0.78f));
            m_lblTiny = BaseLabel(12, new Color(0.52f, 0.60f, 0.63f));
            m_lblRight = BaseLabel(15, new Color(0.68f, 0.90f, 0.88f));
            m_lblRight.alignment = TextAnchor.MiddleRight;
            m_center = BaseLabel(15, Color.white);
            m_center.alignment = TextAnchor.MiddleCenter;
            m_title = BaseLabel(22, new Color(0.94f, 0.98f, 0.98f));
            m_title.fontStyle = FontStyle.Bold;
            m_h1 = BaseLabel(26, new Color(0.94f, 0.98f, 0.98f));
            m_h1.fontStyle = FontStyle.Bold;
            m_speed = BaseLabel(54, new Color(0.95f, 0.99f, 0.99f));
            m_speed.fontStyle = FontStyle.Bold;
            m_speed.alignment = TextAnchor.MiddleRight;
            m_gear = BaseLabel(26, new Color(0.14f, 0.88f, 0.83f));
            m_gear.fontStyle = FontStyle.Bold;
            m_gear.alignment = TextAnchor.MiddleCenter;
            m_toastStyle = BaseLabel(15, new Color(0.95f, 0.98f, 0.98f));
            m_toastStyle.alignment = TextAnchor.MiddleLeft;

            m_box = new GUIStyle();
            m_box.normal.background = m_texPanel;
            m_box.border = new RectOffset(0, 0, 0, 0);
            m_box.padding = new RectOffset(0, 0, 0, 0);

            m_row = new GUIStyle();
            m_row.normal.background = m_texRow;
            m_rowRowAlt();
            m_rowSel = new GUIStyle();
            m_rowSel.normal.background = m_texRowSel;

            m_btn = ButtonStyle(m_texBtn, 15, new Color(0.92f, 0.95f, 0.96f));
            m_btnSmall = ButtonStyle(m_texBtn, 13, new Color(0.88f, 0.93f, 0.94f));
            m_btnAccent = ButtonStyle(m_texAccent, 15, new Color(0.02f, 0.10f, 0.10f));
            m_btnAccent.fontStyle = FontStyle.Bold;
            m_btnAccentSmall = ButtonStyle(m_texAccent, 13, new Color(0.02f, 0.10f, 0.10f));
            m_btnAccentSmall.fontStyle = FontStyle.Bold;
            m_btnDanger = ButtonStyle(m_texRed, 14, new Color(0.98f, 0.96f, 0.95f));
            m_tab = ButtonStyle(m_texBtn, 15, new Color(0.74f, 0.82f, 0.84f));
            m_tabActive = ButtonStyle(m_texTabActive, 15, Color.white);
            m_tabActive.fontStyle = FontStyle.Bold;

            m_searchField = new GUIStyle();
            m_searchField.normal.background = m_texDark;
            m_searchField.focused.background = m_texDark;
            m_searchField.hover.background = m_texDark;
            m_searchField.normal.textColor = new Color(0.93f, 0.97f, 0.97f);
            m_searchField.focused.textColor = new Color(0.93f, 0.97f, 0.97f);
            m_searchField.font = m_font;
            m_searchField.fontSize = 15;
            m_searchField.alignment = TextAnchor.MiddleLeft;
            m_searchField.padding = new RectOffset(8, 8, 4, 4);

            m_toggle = new GUIStyle(GUI.skin != null ? GUI.skin.toggle : new GUIStyle());
            m_toggle.font = m_font;
            m_toggle.fontSize = 15;
            m_toggle.normal.textColor = new Color(0.92f, 0.95f, 0.96f);
            m_toggle.onNormal.textColor = new Color(0.92f, 0.95f, 0.96f);
            m_toggle.hover.textColor = Color.white;
            m_toggle.onHover.textColor = Color.white;

            m_toggleLabel = new GUIStyle(m_toggle);
            m_toggleLabel.normal.background = null;
            m_toggleLabel.onNormal.background = null;
            m_toggleLabel.hover.background = null;
            m_toggleLabel.onHover.background = null;
            m_toggleLabel.active.background = null;
            m_toggleLabel.onActive.background = null;
            m_toggleLabel.focused.background = null;
            m_toggleLabel.onFocused.background = null;
            m_toggleLabel.padding = new RectOffset(0, 0, 0, 0);

            m_slider = new GUIStyle();
            m_slider.normal.background = m_texSliderTrack;
            m_slider.hover.background = m_texSliderTrack;
            m_slider.active.background = m_texSliderTrack;
            m_slider.fixedHeight = 8f;
            m_slider.margin = new RectOffset(0, 0, 0, 0);

            m_thumb = new GUIStyle();
            m_thumb.normal.background = m_texThumb;
            m_thumb.hover.background = m_texThumb;
            m_thumb.active.background = m_texThumb;
            m_thumb.fixedWidth = 12f;
            m_thumb.fixedHeight = 18f;
        }

        private void m_rowRowAlt()
        {
            m_rowAlt = new GUIStyle();
            m_rowAlt.normal.background = m_texRowAlt;
        }

        private GUIStyle BaseLabel(int size, Color color)
        {
            GUIStyle s = new GUIStyle();
            s.font = m_font;
            s.fontSize = size;
            s.normal.textColor = color;
            s.alignment = TextAnchor.MiddleLeft;
            s.wordWrap = false;
            s.richText = false;
            s.padding = new RectOffset(0, 0, 0, 0);
            s.clipping = TextClipping.Clip;
            return s;
        }

        private GUIStyle ButtonStyle(Texture2D bg, int fontSize, Color textColor)
        {
            GUIStyle s = new GUIStyle();
            s.font = m_font;
            s.fontSize = fontSize;
            s.alignment = TextAnchor.MiddleCenter;
            s.border = new RectOffset(0, 0, 0, 0);
            s.padding = new RectOffset(6, 6, 4, 4);
            s.normal.background = bg;
            s.normal.textColor = textColor;
            s.hover.background = bg == m_texAccent ? m_texThumb : m_texBtnHover;
            s.hover.textColor = textColor;
            s.active.background = bg == m_texAccent ? m_texAccentDim : m_texBtnActive;
            s.active.textColor = textColor;
            s.focused.background = bg;
            s.focused.textColor = textColor;
            return s;
        }

        private static Texture2D Tex(Color c)
        {
            Texture2D t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        // ------------------------------------------------------------ main draw
        public void Draw(ModSettings s, HudData hud)
        {
            try
            {
                EnsureInit();
                float scale = Mathf.Clamp(Screen.height / 900f, 0.62f, 1.75f);
                m_scale = scale;
                m_vw = Screen.width / scale;
                m_vh = Screen.height / scale;
                Matrix4x4 old = GUI.matrix;
                GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
                try
                {
                    DrawToast();
                    if (GarageOpen) DrawGarage(s);
                    else if (SettingsOpen) DrawSettings(s);
                    else if (hud != null && hud.Driving) DrawHud(s, hud);
                    else if (hud != null && hud.Placing) DrawPlacementHint(s, hud);
                    else DrawIdleHint(s);
                }
                finally
                {
                    GUI.matrix = old;
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("ModUi.Draw", e);
            }
        }

        private void DrawToast()
        {
            if (string.IsNullOrEmpty(m_toast) || Time.unscaledTime > m_toastUntil) return;
            float w = Mathf.Min(m_vw - 40f, Mathf.Max(200f, m_toast.Length * 11f + 70f));
            Rect r = new Rect((m_vw - w) * 0.5f, 26f, w, 38f);
            GUI.DrawTexture(r, m_texPanel);
            GUI.DrawTexture(new Rect(r.x, r.y, 4f, r.height), m_texAccent);
            GUI.Label(new Rect(r.x + 18f, r.y, w - 30f, r.height), m_toast, m_toastStyle);
        }

        private void DrawIdleHint(ModSettings s)
        {
            string text = string.Format(
                I18n.T("{0} 召唤座驾  ·  {1} 驾驶设置", "{0} Vehicle Garage  ·  {1} Driving Settings"),
                GameKeys.Display(GameKeys.Get(s, GameAction.Garage)),
                GameKeys.Display(GameKeys.Get(s, GameAction.Settings)));
            float w = 380f;
            Rect r = new Rect((m_vw - w) * 0.5f, m_vh - 54f, w, 32f);
            GUI.DrawTexture(r, m_texPanel);
            GUI.DrawTexture(new Rect(r.x, r.y, 4f, r.height), m_texAccent);
            GUI.Label(new Rect(r.x + 16f, r.y, w - 20f, r.height), text, m_lblSmall);
        }

        // ------------------------------------------------------------ Spawn placement overlay
        private void DrawPlacementHint(ModSettings s, HudData h)
        {
            string title = I18n.T("选点召唤：左键确认 · Esc / 右键取消 · Q / E 旋转车头",
                                  "Place vehicle: LMB confirm · Esc / RMB cancel · Q / E rotate");
            string status;
            Color statusCol = new Color(0.55f, 0.95f, 0.90f);
            if (!h.PlaceHasSpot)
            {
                status = I18n.T("把鼠标移到道路或地面上选择位置", "Move the mouse onto a road or the ground");
                statusCol = new Color(0.82f, 0.87f, 0.88f);
            }
            else if (!h.PlaceValid)
            {
                if (h.PlaceReason == 1) status = I18n.T("此处无法召唤：水面", "Cannot spawn here: water");
                else if (h.PlaceReason == 2) status = I18n.T("此处无法召唤：建筑物", "Cannot spawn here: building");
                else status = I18n.T("此处无法召唤", "Cannot spawn here");
                statusCol = new Color(0.96f, 0.45f, 0.38f);
            }
            else if (h.PlaceOnRoad)
            {
                status = I18n.T("道路 · 自动吸附车道中心", "Road · snapping to lane centre");
            }
            else
            {
                status = I18n.T("地面", "Ground");
            }
            string yaw = string.Format(I18n.T("车头偏移 {0:+0;-0;0}°", "Heading {0:+0;-0;0}°"), h.PlaceYawOffset);

            float w = Mathf.Min(m_vw - 40f, 720f);
            float ph = 62f;
            Rect r = new Rect((m_vw - w) * 0.5f, m_vh - 132f, w, ph);
            GUI.DrawTexture(r, m_texPanel);
            GUI.DrawTexture(new Rect(r.x, r.y, 4f, ph), m_texAccent);
            GUI.Label(new Rect(r.x + 18f, r.y + 6f, w - 30f, 24f), title, m_lblSmall);
            Color old = GUI.contentColor;
            GUI.contentColor = statusCol;
            GUI.Label(new Rect(r.x + 18f, r.y + 30f, w - 180f, 24f), status, m_lbl);
            GUI.contentColor = new Color(0.72f, 0.80f, 0.82f);
            GUI.Label(new Rect(r.x + w - 154f, r.y + 30f, 140f, 24f), yaw, m_lblSmall);
            GUI.contentColor = old;
        }

        // ------------------------------------------------------------ HUD
        private void DrawHud(ModSettings s, HudData h)
        {
            float pw = 326f, ph = 132f;
            float px = m_vw - pw - 22f, py = m_vh - ph - 22f;
            GUI.DrawTexture(new Rect(px, py, pw, ph), m_texPanel);
            GUI.DrawTexture(new Rect(px, py, 5f, ph), m_texAccent);

            float speedVal = Mathf.Abs(h.SpeedKmh);
            GUI.Label(new Rect(px + 22f, py + 4f, 170f, 66f), Mathf.RoundToInt(speedVal).ToString(), m_speed);
            GUI.Label(new Rect(px + 192f, py + 38f, 70f, 24f), "km/h", m_lblDim);

            // Gear badge
            Rect gr = new Rect(px + pw - 86f, py + 14f, 66f, 54f);
            GUI.DrawTexture(gr, m_texDark);
            GUI.DrawTexture(new Rect(gr.x, gr.y, gr.width, 3f), m_texAccent);
            GUI.Label(new Rect(gr.x, gr.y + 5f, gr.width, gr.height - 8f), h.GearText ?? "D1", m_gear);
            GUI.Label(new Rect(gr.x, gr.y + gr.height - 3f, gr.width, 16f), I18n.T("当前挡位", "GEAR"), m_lblTiny);

            // RPM segmented bar
            float rx = px + 22f, ry = py + 82f, rw = pw - 44f, rh = 9f;
            GUI.DrawTexture(new Rect(rx, ry, rw, rh), m_texBarBg);
            float rpmMax = Mathf.Max(1f, h.RedlineRpm);
            float rt = Mathf.Clamp01((h.Rpm - h.IdleRpm * 0.5f) / Mathf.Max(1f, rpmMax - h.IdleRpm * 0.5f));
            int segs = 28;
            float gap = 2f;
            float sw = (rw - gap * (segs - 1)) / segs;
            for (int i = 0; i < segs; i++)
            {
                float segT = (i + 1f) / segs;
                if (segT <= rt + 0.0001f)
                {
                    Texture2D col = segT > 0.90f ? m_texRed : (segT > 0.74f ? m_texAmber : m_texAccent);
                    GUI.DrawTexture(new Rect(rx + i * (sw + gap), ry, sw, rh), col);
                }
            }
            GUI.Label(new Rect(rx, ry + rh + 1f, 120f, 14f), "RPM", m_lblTiny);
            GUI.Label(new Rect(rx + rw - 120f, ry + rh + 1f, 120f, 14f), Mathf.RoundToInt(h.Rpm) + " rpm", m_lblTiny);

            // status strip (inside bottom of panel)
            float sy = py + ph - 24f;
            GUI.Label(new Rect(px + 22f, sy, 120f, 18f), h.ViewName, m_lblSmall);
            string colText = h.CollisionEnabled ? I18n.T("碰撞 开", "Collision ON") : I18n.T("碰撞 关", "Collision OFF");
            GUIStyle colStyle = h.CollisionEnabled ? m_lblSmall : m_lblTiny;
            GUI.Label(new Rect(px + 120f, sy, 120f, 18f), colText, colStyle);
            if (h.Handbrake)
                GUI.Label(new Rect(px + 218f, sy, 90f, 18f), I18n.T("手刹", "HANDBRAKE"), m_lblSmall);
            else if (!h.OnRoad)
                GUI.Label(new Rect(px + 218f, sy, 90f, 18f), I18n.T("越野", "Off-road"), m_lblSmall);

            // bottom hint line (built from the current bindings so rebinding is reflected live)
            string kDrive = string.Format("{0}/{1}/{2}/{3}",
                GameKeys.Display(GameKeys.Get(s, GameAction.Throttle)),
                GameKeys.Display(GameKeys.Get(s, GameAction.SteerLeft)),
                GameKeys.Display(GameKeys.Get(s, GameAction.Brake)),
                GameKeys.Display(GameKeys.Get(s, GameAction.SteerRight)));
            string hints = h.UsingGamepad
                ? I18n.T("左摇杆 转向 · RT 油门 · LT 刹车 · A 手刹 · B 视角 · Y 下车",
                         "LS Steer · RT Throttle · LT Brake · A Handbrake · B View · Y Exit")
                : string.Format(I18n.T("{0} 驾驶 · {1} 手刹 · 右键环视 · {2} 视角 · {3} 复位 · {4} 碰撞 · {5} 退出 · {6} 车库 · {7} 设置",
                                       "{0} Drive · {1} Handbrake · RMB Look · {2} View · {3} Reset · {4} Collision · {5} Exit · {6} Garage · {7} Settings"),
                    kDrive,
                    GameKeys.Display(GameKeys.Get(s, GameAction.Handbrake)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.CycleCamera)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.ResetVehicle)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.ToggleCollision)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.ExitVehicle)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.Garage)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.Settings)));
            // Bottom hint bar: keep it inside the free area left of the HUD panel so the two never overlap.
            float rightLimit = px - 12f;
            float avail = Mathf.Max(260f, rightLimit - 15f);
            float hw = Mathf.Min(avail, 860f);
            Rect hr = new Rect(Mathf.Max(15f, rightLimit - hw - 10f), m_vh - 34f, hw, 24f);
            GUI.DrawTexture(hr, m_texPanel);
            GUI.Label(new Rect(hr.x + 12f, hr.y, hw - 24f, hr.height), hints, m_lblTiny);
        }

        // ------------------------------------------------------------ Garage
        private int m_filteredCount;
        private void RefreshFiltered()
        {
            m_filteredCount = 0;
            if (m_entries == null) return;
            for (int i = 0; i < m_entries.Count; i++)
            {
                if (PassesFilter(m_entries[i])) m_filteredCount++;
            }
        }

        private bool PassesFilter(VehicleEntry e)
        {
            if (e == null || e.Info == null) return false;
            if (m_classFilter >= 0 && (int)e.Class != m_classFilter) return false;
            if (!string.IsNullOrEmpty(m_search))
            {
                string q = m_search.Trim();
                if (q.Length > 0)
                {
                    bool hit = (e.DisplayName != null && e.DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (e.DisplayNameZh != null && e.DisplayNameZh.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!hit) return false;
                }
            }
            return true;
        }

        private void DrawGarage(ModSettings s)
        {
            GUI.DrawTexture(new Rect(0, 0, m_vw, m_vh), m_texDim);
            float pw = Mathf.Min(960f, m_vw - 50f);
            float ph = Mathf.Min(790f, m_vh - 40f);
            float px = (m_vw - pw) * 0.5f, py = (m_vh - ph) * 0.5f;
            GUI.DrawTexture(new Rect(px, py, pw, ph), m_texPanel);
            GUI.DrawTexture(new Rect(px, py, pw, 4f), m_texAccent);

            GUI.Label(new Rect(px + 26f, py + 16f, 400f, 34f), I18n.T("座驾车库", "Vehicle Garage"), m_title);
            string sub = I18n.T("City Horizon · 召唤专属座驾（不影响原版交通与模拟）", "City Horizon · Summon a personal vehicle (never touches vanilla traffic)");
            GUI.Label(new Rect(px + 26f, py + 48f, pw - 100f, 20f), sub, m_lblSmall);
            if (GUI.Button(new Rect(px + pw - 52f, py + 16f, 32f, 30f), "×", m_btn)) { CloseGarage(); return; }

            float ty = py + 78f;
            // Search
            GUI.SetNextControlName("CH_Search");
            m_searchField.normal.background = m_texDark;
            string newSearch = GUI.TextField(new Rect(px + 26f, ty, 240f, 30f), m_search, 40, m_searchField);
            if (newSearch != m_search)
            {
                m_search = newSearch;
                RefreshFiltered();
            }
            SearchFocused = GUI.GetNameOfFocusedControl() == "CH_Search";
            if (m_search.Length == 0 && !SearchFocused)
                GUI.Label(new Rect(px + 34f, ty, 200f, 30f), I18n.T("搜索车型…", "Search…"), m_lblTiny);

            // Class filter buttons
            string[] names = {
                I18n.T("全部", "All"), I18n.T("轿车", "Car"), I18n.T("厢式", "Van"),
                I18n.T("公交", "Bus"), I18n.T("货车", "Truck"), I18n.T("其他", "Other")
            };
            float fx = px + 280f;
            for (int i = 0; i < 6; i++)
            {
                int cls = i - 1;
                bool active = m_classFilter == cls;
                if (GUI.Button(new Rect(fx + i * 70f, ty, 66f, 30f), names[i], active ? m_btnAccentSmall : m_btnSmall))
                {
                    m_classFilter = cls;
                    RefreshFiltered();
                    m_garageScroll = Vector2.zero;
                }
            }
            if (GUI.Button(new Rect(px + pw - 112f, ty, 86f, 30f), I18n.T("重新扫描", "Rescan"), m_btnSmall))
            {
                RefreshCatalog();
                RefreshFiltered();
                SetToast(I18n.T("已重新扫描道路载具", "Vehicle catalog rescanned"), 1.6f);
            }

            string countText = m_entries == null
                ? I18n.T("正在扫描…", "Scanning…")
                : string.Format(I18n.T("共 {0} 辆可用道路载具 · 显示 {1} 辆", "{0} road vehicles available · {1} shown"), m_entries.Count, m_filteredCount);
            GUI.Label(new Rect(px + 26f, py + 114f, pw - 52f, 20f), countText, m_lblSmall);
            GUI.Label(new Rect(px + 26f, py + 132f, pw - 52f, 18f),
                I18n.T("点击「选择位置」后在地图上用鼠标指定召唤点：左键确认、Esc/右键取消、Q/E 转车头；道路会自动吸附车道。",
                       "Click \"Place\", then pick the spot on the map with the mouse: LMB confirm, Esc/RMB cancel, Q/E rotate. Roads snap to lanes."),
                m_lblTiny);

            // List
            float listX = px + 26f, listY = py + 158f, listW = pw - 52f;
            float listH = ph - 158f - 52f;
            if (m_entries == null || m_entries.Count == 0)
            {
                GUI.Label(new Rect(listX, listY + listH * 0.5f - 12f, listW, 24f),
                    I18n.T("没有找到可召唤的道路载具（需先载入一个城市）", "No road vehicles found (load a city first)"), m_center);
            }
            else
            {
                float rowH = 44f, rowGap = 4f;
                float contentH = Mathf.Max(listH, m_filteredCount * (rowH + rowGap) + 6f);
                Rect listRect = new Rect(listX, listY, listW, listH);
                m_garageScroll = GUI.BeginScrollView(listRect, m_garageScroll,
                    new Rect(0f, 0f, listW - 20f, contentH), false, true);

                float y = 2f;
                int shown = 0;
                for (int i = 0; i < m_entries.Count; i++)
                {
                    VehicleEntry e = m_entries[i];
                    if (!PassesFilter(e)) continue;
                    bool last = e.Index == s.LastVehicle;
                    Rect rr = new Rect(0f, y, listW - 22f, rowH);
                    if (Event.current.type == EventType.Repaint)
                    {
                        if (last) GUI.DrawTexture(rr, m_texRowSel);
                        else GUI.DrawTexture(rr, (shown % 2 == 0) ? m_texRow : m_texRowAlt);
                    }
                    // class chip
                    Color clsCol;
                    switch (e.Class)
                    {
                        case VehicleClass.Car: clsCol = new Color(0.10f, 0.66f, 0.63f); break;
                        case VehicleClass.Van: clsCol = new Color(0.23f, 0.53f, 0.78f); break;
                        case VehicleClass.Bus: clsCol = new Color(0.90f, 0.63f, 0.18f); break;
                        case VehicleClass.Truck: clsCol = new Color(0.78f, 0.33f, 0.27f); break;
                        default: clsCol = new Color(0.48f, 0.52f, 0.56f); break;
                    }
                    GUI.color = clsCol;
                    GUI.DrawTexture(new Rect(rr.x, rr.y + 8f, 4f, rowH - 16f), m_texWhite);
                    GUI.color = Color.white;
                    GUI.Label(new Rect(rr.x + 16f, rr.y, listW - 330f, rowH), e.LocalName ?? "?", m_lbl);
                    GUI.Label(new Rect(rr.x + listW - 330f, rr.y, 130f, rowH), VehicleCatalog.ClassName(e.Class), m_lblDim);
                    if (last)
                        GUI.Label(new Rect(rr.x + listW - 210f, rr.y, 96f, rowH), I18n.T("上次驾驶", "Last used"), m_lblSmall);
                    if (GUI.Button(new Rect(rr.x + rr.width - 112f, rr.y + 7f, 100f, 30f), I18n.T("选择位置", "Place"), m_btnAccentSmall))
                    {
                        VehicleEntry chosen = e;
                        GUI.EndScrollView();
                        bool ok = false;
                        try { ok = OnSpawn != null && OnSpawn(chosen); }
                        catch (Exception ex) { CHLog.Error("Spawn callback failed", ex); }
                        if (ok) return;
                        m_garageScroll = new Vector2(m_garageScroll.x, Mathf.Max(0f, y - 80f));
                        return;
                    }
                    y += rowH + rowGap;
                    shown++;
                }
                GUI.EndScrollView();
            }

            // Footer
            float fy = py + ph - 40f;
            string gKey = GameKeys.Display(GameKeys.Get(s, GameAction.Garage));
            GUI.Label(new Rect(px + 26f, fy, pw - 220f, 28f),
                I18n.T("提示：" + gKey + " / Esc 关闭车库", gKey + " or Esc closes the garage"), m_lblTiny);
            if (GUI.Button(new Rect(px + pw - 132f, fy, 106f, 30f), I18n.T("关闭 (" + gKey + ")", "Close (" + gKey + ")"), m_btn))
            {
                CloseGarage();
            }
        }

        // ------------------------------------------------------------ Settings
        private void DrawSettings(ModSettings s)
        {
            GUI.DrawTexture(new Rect(0, 0, m_vw, m_vh), m_texDim);
            float pw = Mathf.Min(980f, m_vw - 50f);
            float ph = Mathf.Min(800f, m_vh - 40f);
            float px = (m_vw - pw) * 0.5f, py = (m_vh - ph) * 0.5f;
            GUI.DrawTexture(new Rect(px, py, pw, ph), m_texPanel);
            GUI.DrawTexture(new Rect(px, py, pw, 4f), m_texAccent);

            GUI.Label(new Rect(px + 26f, py + 14f, 500f, 34f), I18n.T("城市地平线 · 驾驶设置", "City Horizon · Driving Settings"), m_title);
            if (GUI.Button(new Rect(px + pw - 52f, py + 14f, 32f, 30f), "×", m_btn)) { CloseSettings(); SaveAndNotify(s); return; }

            // Tabs
            string[] tabs = { I18n.T("驾驶手感", "Driving"), I18n.T("物理与抓地", "Physics"), I18n.T("视角相机", "Camera"), I18n.T("键位", "Keys"), I18n.T("通用与碰撞", "General") };
            float tabW = 150f, tabX = px + 26f, tabY = py + 58f;
            for (int i = 0; i < tabs.Length; i++)
            {
                if (GUI.Button(new Rect(tabX + i * (tabW + 6f), tabY, tabW, 34f), tabs[i], m_tabIndex == i ? m_tabActive : m_tab))
                {
                    if (m_tabIndex != i)
                    {
                        m_tabIndex = i;
                        m_settingsScroll = Vector2.zero;
                        m_settingsContentH = 0f;
                        m_captureAction = -1;
                        m_captureMsg = "";
                        m_resetConfirmUntil = 0f;
                        m_keyResetConfirmUntil = 0f;
                    }
                }
            }

            // While waiting for a new key, intercept the key press BEFORE any control can react to it.
            if (m_captureAction >= 0) HandleCaptureEvent(s);

            float areaX = px + 26f, areaY = py + 104f, areaW = pw - 52f;
            float areaH = ph - 104f - 54f;

            // Content height is measured at the end of the previous tab draw (see below) so the
            // scroll range ends exactly at the last control instead of a guessed constant.
            float contentH = Mathf.Max(areaH, m_settingsContentH);
            m_settingsScroll.y = Mathf.Clamp(m_settingsScroll.y, 0f, Mathf.Max(0f, contentH - areaH));

            Rect settingsRect = new Rect(areaX, areaY, areaW, areaH);
            m_settingsScroll = GUI.BeginScrollView(settingsRect, m_settingsScroll,
                new Rect(0f, 0f, areaW - 22f, contentH), false, true);
            float y = 8f;
            float rowW = areaW - 28f;

            if (m_tabIndex == 0)
            {
                y = Section(y, I18n.T("转向", "Steering"));
                Slider(rowW, ref y, I18n.T("转向灵敏度", "Steering sensitivity"), I18n.T("整体转向响应倍率", "Overall steering response multiplier"), ref s.SteeringSensitivity, 0.3f, 2.5f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("最大转向角", "Max steering angle"), I18n.T("低速时的前轮最大转角", "Front wheel angle at low speed"), ref s.SteeringMaxAngle, 20f, 50f, "0", "°", s);
                Slider(rowW, ref y, I18n.T("高速转向衰减", "High-speed steer falloff"), I18n.T("高速时限制打方向幅度，越大越稳", "Limits steering lock at speed"), ref s.SteeringSpeedFactor, 0f, 2.5f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("键盘打方向时间", "Keyboard steer-in time"), I18n.T("键盘/方向键打满方向所需秒数", "Seconds to full lock on keyboard"), ref s.KeyboardSteerTime, 0.03f, 0.6f, "0.00", "s", s);
                Slider(rowW, ref y, I18n.T("键盘回正时间", "Keyboard return time"), I18n.T("松开方向键后回正所需秒数", "Seconds to re-center on keyboard"), ref s.KeyboardReturnTime, 0.03f, 0.8f, "0.00", "s", s);
                y = Section(y, I18n.T("油门与挡位", "Throttle & Gears"));
                Slider(rowW, ref y, I18n.T("加速缩放", "Acceleration scale"), I18n.T("功率与推背感倍率", "Engine power multiplier"), ref s.AccelerationScale, 0.3f, 3f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("极速缩放", "Top speed scale"), I18n.T("各类车型最高时速倍率", "Top speed multiplier"), ref s.SpeedScale, 0.4f, 4f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("油门响应时间", "Throttle response"), I18n.T("0 = 零延迟，越大越柔和", "0 = instant, higher = softer"), ref s.ThrottleResponse, 0f, 0.4f, "0.00", "s", s);
                Slider(rowW, ref y, I18n.T("刹车响应时间", "Brake response"), I18n.T("0 = 零延迟，越大越柔和", "0 = instant, higher = softer"), ref s.BrakeResponse, 0f, 0.4f, "0.00", "s", s);
                y = Section(y, I18n.T("手柄", "Gamepad"));
                Slider(rowW, ref y, I18n.T("摇杆死区", "Stick deadzone"), I18n.T("低于该阈值视为回中", "Ignore stick input below this"), ref s.GamepadDeadzone, 0f, 0.4f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("摇杆曲线", "Stick curve"), I18n.T("越大越容易微操，1 为线性", "Higher = finer near center, 1 = linear"), ref s.GamepadCurve, 1f, 3f, "0.00", "", s);
            }
            else if (m_tabIndex == 1)
            {
                y = Section(y, I18n.T("抓地与稳定", "Grip & Stability"));
                Slider(rowW, ref y, I18n.T("轮胎抓地力", "Tire grip"), I18n.T("越高越抓地、越不飘，低则易滑", "Higher sticks more, lower slides"), ref s.Grip, 0.4f, 2.5f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("车轮防抱死 ABS", "ABS strength"), I18n.T("0 关闭，1 完全防抱死", "0 off, 1 full anti-lock"), ref s.AbsStrength, 0f, 1f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("牵引力控制 TC", "Traction control"), I18n.T("抑制起步/出弯打滑", "Prevents wheelspin"), ref s.TcStrength, 0f, 1f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("车身稳定 ESC", "Stability control"), I18n.T("修正过度甩尾；0 可自由漂移", "Corrects slides; 0 allows drifting"), ref s.EscStrength, 0f, 1f, "0.00", "", s);
                y = Section(y, I18n.T("悬挂与空气动力", "Suspension & Aero"));
                Slider(rowW, ref y, I18n.T("悬挂刚度", "Suspension stiffness"), I18n.T("越高越硬朗、侧倾越小", "Firmer = less body roll"), ref s.SuspensionStiffness, 0.4f, 2.5f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("悬挂阻尼", "Suspension damping"), I18n.T("抑制多余弹跳", "Controls bounce"), ref s.SuspensionDamping, 0.4f, 2.5f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("下压力", "Downforce"), I18n.T("高速时增加贴地力", "Extra grip at speed"), ref s.Downforce, 0f, 2.5f, "0.00", "", s);
            }
            else if (m_tabIndex == 2)
            {
                y = Section(y, I18n.T("视角", "Views"));
                GUI.Label(new Rect(0f, y, 300f, 32f),
                    string.Format(I18n.T("默认视角（{0} 切换，直选见键位页）", "Default view ({0} cycles; direct keys: Keys tab)"),
                        GameKeys.Display(GameKeys.Get(s, GameAction.CycleCamera))),
                    m_lbl);
                for (int i = 0; i < DriveCamera.ViewCount; i++)
                {
                    int col = i % 5;
                    int row = i / 5;
                    if (GUI.Button(new Rect(330f + col * 114f, y + row * 32f, 108f, 28f), DriveCamera.ViewNameFor(i), s.DefaultView == i ? m_btnAccentSmall : m_btnSmall))
                    {
                        s.DefaultView = i;
                        s.Dirty = true;
                    }
                }
                y += 74f;
                y = Section(y, I18n.T("退出驾驶后的视角", "Camera after exiting"));
                GUI.Label(new Rect(0f, y, 300f, 32f), I18n.T("下车镜头", "On exit"), m_lbl);
                string[] exitNames = {
                    I18n.T("恢复原位", "Restore original"),
                    I18n.T("原地 · 地图镜头", "Stay · Map camera"),
                    I18n.T("原地 · 贴近驾驶", "Stay · Driving-like")
                };
                for (int i = 0; i < 3; i++)
                {
                    if (GUI.Button(new Rect(330f + i * 178f, y, 172f, 28f), exitNames[i], s.ExitViewMode == i ? m_btnAccentSmall : m_btnSmall))
                    {
                        s.ExitViewMode = i;
                        s.Dirty = true;
                    }
                }
                y += 32f;
                GUI.Label(new Rect(0f, y, rowW, 20f),
                    I18n.T("下车时镜头约 0.45 秒平滑过渡到所选视角；座驾会淡出消失。",
                           "The camera blends for ~0.45 s to the chosen view; the car fades out."),
                    m_lblTiny);
                y += 26f;
                Slider(rowW, ref y, I18n.T("座舱视场角 FOV", "Cockpit FOV"), I18n.T("座舱第一人称的纵向视野角度", "Vertical field of view in cockpit"), ref s.CockpitFov, 45f, 105f, "0", "°", s);
                Slider(rowW, ref y, I18n.T("外部视角 FOV", "Exterior FOV"), I18n.T("引擎盖/保险杠/追尾/车顶等外部视角的基础纵向视野", "Base vertical FOV for hood, bumper, chase, roof and other exterior views"), ref s.ExternalFov, 45f, 100f, "0", "°", s);
                Slider(rowW, ref y, I18n.T("追尾距离", "Chase distance"), I18n.T("追尾、航拍、侧拍、环绕的距离倍率", "Distance multiplier for chase, drone, side and orbit views"), ref s.ChaseDistance, 0.7f, 1.5f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("追尾高度", "Chase height"), I18n.T("追尾类视角的机位高度倍率", "Height multiplier for chase-family views"), ref s.ChaseHeight, 0.7f, 1.5f, "0.00", "x", s);
                bool oldTurn = s.LookIntoTurn;
                bool newTurn = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.LookIntoTurn, I18n.T("入弯视线：转向时追尾镜头自动看向弯内", "Look into turn: chase cameras lean toward the corner"));
                if (newTurn != oldTurn) { s.LookIntoTurn = newTurn; s.Dirty = true; }
                y += 34f;
                Slider(rowW, ref y, I18n.T("速度感 FOV", "Speed FOV boost"), I18n.T("越快视野越广，增加速度感", "Wider FOV at high speed"), ref s.SpeedFov, 0f, 30f, "0.0", "°", s);
                Slider(rowW, ref y, I18n.T("镜头颠簸", "Camera shake"), I18n.T("路面与高速震动强度", "Road/speed vibration"), ref s.CameraShake, 0f, 2.5f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("加减速俯仰", "Accel pitch effect"), I18n.T("加速抬头/刹车点头幅度", "Nose lift/dive feel"), ref s.CameraPitchEffect, 0f, 2.5f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("过弯侧倾", "Cornering roll"), I18n.T("过弯时镜头额外倾斜", "Extra camera lean in turns"), ref s.CameraRollEffect, 0f, 2.5f, "0.00", "", s);
                y = Section(y, I18n.T("环视", "Look-around"));
                Slider(rowW, ref y, I18n.T("鼠标环视灵敏度", "Mouse look sensitivity"), I18n.T("按住右键环视时的灵敏度", "While holding RMB"), ref s.MouseSensitivity, 0.2f, 8f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("手柄环视灵敏度", "Gamepad look sensitivity"), I18n.T("右摇杆环视速度", "Right stick look speed"), ref s.GamepadLookSensitivity, 30f, 360f, "0", "°/s", s);
                Slider(rowW, ref y, I18n.T("方向键环视速度", "Arrow-key look speed"), I18n.T("按住方向键 ←→↑↓ 转视角的速度", "Look speed while holding the arrow keys"), ref s.ArrowLookSensitivity, 30f, 360f, "0", "°/s", s);
                Slider(rowW, ref y, I18n.T("回正时间", "Look recenter time"), I18n.T("松开环视后视线回正快慢", "Time to return to forward"), ref s.LookRecenterTime, 0.05f, 2f, "0.00", "s", s);
                y = Section(y, I18n.T("座舱位置与大小", "Seat & Cockpit"));
                Slider(rowW, ref y, I18n.T("座椅前后", "Seat fore/aft"), I18n.T("正值向后挪，看清仪表台", "Positive moves camera back"), ref s.SeatOffsetZ, -0.6f, 0.6f, "0.00", "m", s);
                Slider(rowW, ref y, I18n.T("座椅高度", "Seat height"), I18n.T("调整驾驶员视点高度", "Eye height offset"), ref s.SeatOffsetY, -0.35f, 0.35f, "0.00", "m", s);
                Slider(rowW, ref y, I18n.T("座椅左右", "Seat lateral"), I18n.T("左右微调视点", "Eye lateral offset"), ref s.SeatOffsetX, -0.5f, 0.5f, "0.00", "m", s);
                Slider(rowW, ref y, I18n.T("座舱缩放", "Cockpit scale"), I18n.T("整体放大/缩小程序化座舱", "Scale the procedural cockpit"), ref s.CockpitScale, 0.65f, 1.4f, "0.00", "x", s);
                bool oldHud = s.HideHud;
                bool newHud = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.HideHud, I18n.T("隐藏驾驶 HUD（只保留纯视角画面）", "Hide driving HUD (clean view)"));
                if (newHud != oldHud) { s.HideHud = newHud; s.Dirty = true; }
                y += 34f;
            }
            else if (m_tabIndex == 4)
            {
                y = Section(y, I18n.T("碰撞（只挡玩家车，不改变原版模拟）", "Collision (blocks only your car; vanilla sim untouched)"));
                bool col = CheckBox(new Rect(0f, y + 4f, rowW, 28f), s.CollisionEnabled, I18n.T("总开关：开启后建筑/车辆/行人会挡住座驾（默认开，游戏内 X 切换）", "Master switch: buildings/vehicles/pedestrians block your car (default ON, press X in game)"));
                if (col != s.CollisionEnabled) { s.CollisionEnabled = col; s.Dirty = true; }
                y += 36f;
                bool ped = CheckBox(new Rect(20f, y + 4f, rowW - 20f, 28f), s.CollidePedestrians, I18n.T("行人也会阻挡座驾（关闭后可从行人身上穿过）", "Pedestrians block the car too"));
                if (ped != s.CollidePedestrians) { s.CollidePedestrians = ped; s.Dirty = true; }
                y += 34f;
                GUI.Label(new Rect(0f, y, rowW, 40f),
                    I18n.T("说明：碰撞只是几何阻挡，不会推动/损坏对方，也不会触发投诉、死亡或物流变化。座驾不会注册进原版交通。",
                           "Note: collision is purely geometric. It never pushes or damages others and never triggers complaints, deaths or logistics changes."),
                    m_lblSmall);
                y += 44f;

                y = Section(y, I18n.T("语言", "Language"));
                GUI.Label(new Rect(0f, y + 2f, 300f, 30f), I18n.T("界面语言", "Interface language"), m_lbl);
                string[] langs = { I18n.T("自动", "Auto"), "中文", "English" };
                for (int i = 0; i < 3; i++)
                {
                    if (GUI.Button(new Rect(330f + i * 96f, y, 88f, 28f), langs[i], s.Language == i ? m_btnAccentSmall : m_btnSmall))
                    {
                        s.Language = i;
                        s.Dirty = true;
                    }
                }
                y += 42f;

                y = Section(y, I18n.T("重置", "Reset"));
                bool confirming = Time.unscaledTime < m_resetConfirmUntil;
                string resetLabel = confirming
                    ? I18n.T("再次点击确认重置", "Click again to confirm reset")
                    : I18n.T("重置为默认设置", "Reset to defaults");
                if (GUI.Button(new Rect(0f, y, 240f, 32f), resetLabel, confirming ? m_btnDanger : m_btn))
                {
                    if (confirming)
                    {
                        s.ResetToDefaults();
                        m_resetConfirmUntil = 0f;
                        if (OnDefaultsReset != null) OnDefaultsReset();
                        SetToast(I18n.T("已恢复默认设置", "Defaults restored"), 1.8f);
                    }
                    else
                    {
                        m_resetConfirmUntil = Time.unscaledTime + 3f;
                    }
                }
                if (confirming)
                    GUI.Label(new Rect(254f, y, rowW - 254f, 32f), string.Format(I18n.T("将在 {0:0.0}s 后取消", "Cancels in {0:0.0}s"), m_resetConfirmUntil - Time.unscaledTime), m_lblTiny);
                y += 42f;
            }
            else
            {
                y = DrawKeysTab(s, y, rowW);
            }
            m_settingsContentH = Mathf.Max(areaH, y + 10f);
            GUI.EndScrollView();

            // Footer
            float fy = py + ph - 42f;
            GUI.Label(new Rect(px + 26f, fy, pw - 320f, 32f),
                I18n.T("修改即时生效，关闭面板时自动保存到 CityHorizon.xml", "Changes apply live and save to CityHorizon.xml when closed"), m_lblTiny);
            if (GUI.Button(new Rect(px + pw - 262f, fy, 108f, 32f), I18n.T("保存", "Save"), m_btn))
            {
                s.Dirty = true;
                s.Save();
                SetToast(I18n.T("设置已保存", "Settings saved"), 1.6f);
            }
            if (GUI.Button(new Rect(px + pw - 146f, fy, 122f, 32f), I18n.T("保存并关闭 (" + GameKeys.Display(GameKeys.Get(s, GameAction.Settings)) + ")", "Save & Close (" + GameKeys.Display(GameKeys.Get(s, GameAction.Settings)) + ")"), m_btnAccent))
            {
                SaveAndNotify(s);
                CloseSettings();
                return;
            }
        }

        private void SaveAndNotify(ModSettings s)
        {
            s.Dirty = true;
            s.Save();
        }

        // ------------------------------------------------------------ Key rebinding
        private void HandleCaptureEvent(ModSettings s)
        {
            Event e = Event.current;
            if (e == null || s == null) return;
            if (e.type == EventType.KeyDown)
            {
                KeyCode k = e.keyCode;
                if (k == KeyCode.None) return;
                e.Use();
                if (k == KeyCode.Escape)
                {
                    // Esc-cancel is handled centrally in ModRuntime.Update (Input.GetKeyDown) so the
                    // same press can never both cancel the capture and close the panel / exit driving.
                    return;
                }
                if (!GameKeys.IsBindable((int)k))
                {
                    m_captureMsg = I18n.T("不支持绑定该按键，请换一个键（Esc 取消）", "That key cannot be bound — press another (Esc cancels)");
                    m_captureMsgColor = new Color(0.95f, 0.42f, 0.32f);
                    return;
                }
                int owner = GameKeys.FindOwner(s, k, m_captureAction);
                if (owner >= 0)
                {
                    m_captureMsg = string.Format(
                        I18n.T("冲突：「{0}」已被「{1}」占用，请换一个键（Esc 取消）", "Conflict: \"{0}\" is already used by \"{1}\" — press another (Esc cancels)"),
                        GameKeys.Display(k), GameKeys.ActionLabel((GameAction)owner));
                    m_captureMsgColor = new Color(0.95f, 0.42f, 0.32f);
                    return;
                }
                GameKeys.Set(s, (GameAction)m_captureAction, k);
                s.Dirty = true;
                m_captureAction = -1;
                m_captureMsg = "";
                m_swallowUntilFrame = Time.frameCount + 1;
                return;
            }
            if (e.type == EventType.MouseDown)
            {
                // Click anywhere cancels capture; swallow the click so no control fires.
                e.Use();
                m_captureAction = -1;
                m_captureMsg = "";
            }
        }

        private float DrawKeysTab(ModSettings s, float startY, float rowW)
        {
            float y = startY;
            y = Section(y, I18n.T("键盘键位（点击右侧按键后按下新键；Esc 或点击空白处取消）",
                                   "Keyboard bindings (click a key, then press the new one; Esc or a click cancels)"));

            if (m_captureAction >= 0)
            {
                GameAction ca = (GameAction)m_captureAction;
                string banner = m_captureAction == (int)GameAction.ExitVehicle
                    ? string.Format(I18n.T("正在为「{0}」设置新按键：请按下新键（Esc 取消；要恢复 Esc 退出请用下方「恢复默认键位」）",
                                           "Setting \"{0}\": press a key (Esc cancels; use \"Restore default keys\" below to get Esc back)"),
                                    GameKeys.ActionLabel(ca))
                    : string.Format(I18n.T("正在为「{0}」设置新按键：请按下新键（Esc 取消）", "Setting \"{0}\": press a key (Esc cancels)"),
                                    GameKeys.ActionLabel(ca));
                GUI.DrawTexture(new Rect(0f, y, rowW, 26f), m_texRowSel);
                Color oldB = GUI.contentColor;
                GUI.contentColor = new Color(0.55f, 0.95f, 0.90f);
                GUI.Label(new Rect(10f, y, rowW - 20f, 26f), banner, m_lblSmall);
                GUI.contentColor = oldB;
                y += 32f;
            }

            for (int i = 0; i < GameKeys.Count; i++)
            {
                GameAction act = (GameAction)i;
                KeyCode k = GameKeys.Get(s, act);
                bool cap = m_captureAction == i;
                bool hasMsg = cap && !string.IsNullOrEmpty(m_captureMsg);
                float rowH = hasMsg ? 58f : 38f;
                if (cap && Event.current != null && Event.current.type == EventType.Repaint)
                    GUI.DrawTexture(new Rect(0f, y - 2f, rowW, 36f), m_texRowSel);

                GUI.Label(new Rect(8f, y, 250f, 32f), GameKeys.ActionLabel(act), m_lbl);
                string btnLabel = cap ? I18n.T("按下新按键…", "Press a key…") : GameKeys.Display(k);
                if (GUI.Button(new Rect(268f, y + 1f, 168f, 30f), btnLabel, cap ? m_btnAccentSmall : m_btnSmall))
                {
                    if (!cap)
                    {
                        m_captureAction = i;
                        m_captureMsg = "";
                        m_captureMsgColor = new Color(0.95f, 0.42f, 0.32f);
                    }
                }

                Color oldC = GUI.contentColor;
                string note = GameKeys.VanillaNote(k);
                if (cap)
                {
                    GUI.contentColor = new Color(0.95f, 0.72f, 0.30f);
                    GUI.Label(new Rect(448f, y, rowW - 452f, 32f), I18n.T("等待按键…（Esc 取消）", "Waiting for a key… (Esc cancels)"), m_lblTiny);
                }
                else if (!string.IsNullOrEmpty(note))
                {
                    GUI.contentColor = new Color(0.95f, 0.62f, 0.16f);
                    GUI.Label(new Rect(448f, y, rowW - 452f, 32f), note, m_lblTiny);
                }
                if (hasMsg)
                {
                    GUI.contentColor = m_captureMsgColor;
                    GUI.Label(new Rect(8f, y + 32f, rowW - 16f, 20f), m_captureMsg, m_lblTiny);
                }
                GUI.contentColor = oldC;
                y += rowH;
            }

            y += 6f;
            y = Section(y, I18n.T("键位管理", "Key management"));
            bool confirming = Time.unscaledTime < m_keyResetConfirmUntil;
            string resetLabel = confirming
                ? I18n.T("再次点击确认恢复默认键位", "Click again to confirm")
                : I18n.T("恢复默认键位", "Restore default keys");
            if (GUI.Button(new Rect(0f, y, 240f, 32f), resetLabel, confirming ? m_btnDanger : m_btn))
            {
                if (confirming)
                {
                    s.Keys = GameKeys.Defaults();
                    s.Dirty = true;
                    m_captureAction = -1;
                    m_captureMsg = "";
                    m_keyResetConfirmUntil = 0f;
                    SetToast(I18n.T("已恢复默认键位", "Default keys restored"), 1.6f);
                }
                else
                {
                    m_keyResetConfirmUntil = Time.unscaledTime + 3f;
                }
            }
            if (confirming)
                GUI.Label(new Rect(254f, y, rowW - 254f, 32f), string.Format(I18n.T("将在 {0:0.0}s 后取消", "Cancels in {0:0.0}s"), m_keyResetConfirmUntil - Time.unscaledTime), m_lblTiny);
            y += 42f;

            GUI.Label(new Rect(0f, y, rowW, 56f),
                I18n.T("说明：改动立即生效并随设置一起保存；手柄按键和鼠标右键环视固定不可改。被原版占用的键（空格 / 1 2 3 / Esc）在驾驶时自动屏蔽原版功能，退出驾驶或打开面板后恢复原版行为。",
                       "Changes apply live and are saved with the settings. Gamepad buttons and RMB look are fixed. Keys shared with the base game (Space / 1 2 3 / Esc) suppress the vanilla action while driving; exiting the vehicle or opening a panel restores vanilla behaviour."),
                m_lblTiny);
            return y + 64f;
        }

        private float Section(float y, string title)
        {
            GUI.DrawTexture(new Rect(0f, y + 6f, 4f, 18f), m_texAccent);
            GUI.Label(new Rect(12f, y, 600f, 28f), title, m_lblSmall);
            GUI.DrawTexture(new Rect(0f, y + 30f, 900f, 1f), m_texAccentDim);
            return y + 38f;
        }

        private bool CheckBox(Rect r, bool value, string label)
        {
            Event e = Event.current;
            if (e != null && e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                value = !value;
                e.Use();
            }
            float bs = 18f;
            Rect box = new Rect(r.x + 2f, r.y + (r.height - bs) * 0.5f, bs, bs);
            Color old = GUI.color;
            GUI.color = value ? new Color(0.10f, 0.72f, 0.68f, 1f) : new Color(0.30f, 0.34f, 0.37f, 1f);
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = new Color(0.035f, 0.045f, 0.055f, 1f);
            GUI.DrawTexture(new Rect(box.x + 2f, box.y + 2f, bs - 4f, bs - 4f), Texture2D.whiteTexture);
            if (value)
            {
                GUI.color = new Color(0.16f, 0.92f, 0.86f, 1f);
                // Tick drawn as a stepped stroke: rotating via GUI.matrix is ignored by
                // GUI.DrawTexture in this IMGUI pipeline, so the old rotated bars never showed.
                for (int i = 0; i < 4; i++)
                    GUI.DrawTexture(new Rect(box.x + 4.1f + i * 1.05f, box.y + 9.3f + i * 1.05f, 2.2f, 2.2f), Texture2D.whiteTexture);
                for (int i = 0; i < 6; i++)
                    GUI.DrawTexture(new Rect(box.x + 8.4f + i * 1.15f, box.y + 13.8f - i * 1.15f, 2.2f, 2.2f), Texture2D.whiteTexture);
            }
            GUI.color = old;
            GUI.Label(new Rect(r.x + bs + 12f, r.y, r.width - bs - 12f, r.height), label, m_toggleLabel);
            return value;
        }

        private void Slider(float rowW, ref float y, string label, string hint, ref float value, float min, float max, string fmt, string unit, ModSettings s)
        {
            float h = string.IsNullOrEmpty(hint) ? 34f : 46f;
            float x0 = 4f;
            bool hasHint = !string.IsNullOrEmpty(hint);
            if (hasHint)
            {
                GUI.Label(new Rect(x0, y, 300f, 22f), label, m_lbl);
                GUI.Label(new Rect(x0, y + 21f, 300f, 16f), hint, m_lblTiny);
            }
            else
            {
                GUI.Label(new Rect(x0, y, 300f, h), label, m_lbl);
            }
            float sx = 310f;
            float sw = Mathf.Max(80f, rowW - sx - 92f);
            Rect sr = new Rect(sx, y + (h - 18f) * 0.5f + 3f, sw, 18f);
            float old = value;
            float nv = GUI.HorizontalSlider(sr, value, min, max, m_slider, m_thumb);
            if (Mathf.Abs(nv - old) > 0.00001f)
            {
                value = nv;
                s.Dirty = true;
            }
            string txt = value.ToString(fmt) + (unit ?? "");
            GUI.Label(new Rect(rowW - 84f, y, 82f, h), txt, m_lblRight);
            y += h;
        }
    }
}