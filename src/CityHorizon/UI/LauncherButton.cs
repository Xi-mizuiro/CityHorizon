using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using ColossalFramework.UI;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Mod entry button.
    /// Settings -> General -> Launcher Button lets the player choose:
    ///   ON  = fold into the Unified UI panel whenever UnifiedUILib is present.
    ///   OFF = standalone 40x40 round button anchored to the right-hand mod button column
    ///         below the vanilla Esc button (FPSCamera / IOperateIt style).
    /// The standalone button can be dragged and its position is persisted in CityHorizon.xml.
    /// </summary>
    public class LauncherButton
    {
        private const float ButtonSize = 40f;
        private const float ColumnGap = 5f;      // vertical gap between round mod buttons in the right column
        private const float ColumnMarginRight = 15f; // right margin of the vanilla Esc button at 1080p
        private const float ClickMoveToleranceSqr = 25f; // ≤5 px of pointer jitter still counts as a click
        private const string UuiAssemblyName = "UnifiedUILib";
        private const string UuiHelpersTypeName = "UnifiedUI.Helpers.UUIHelpers";

        private ModSettings m_settings;
        private ModUi m_ui;

        private bool m_initializedThisLevel;
        private bool m_uuiAttempted;
        private bool m_uuiActive;
        private bool m_appliedFoldUui;
        private bool m_modeToastPending;
        private object m_uuiButton;                 // UnifiedUI.Helpers.UUICustomButton
        private PropertyInfo m_uuiPressedProp;
        private PropertyInfo m_uuiButtonProp;
        private bool m_uuiPressedVisual;
        private bool m_uuiShown;
        private string m_lastTooltip = "";
        // UUI's shared MainAtlas permanently keeps every registered icon texture in its sprite
        // list (AddTexturesToAtlas re-packs all existing sprites on each new registration), so
        // these textures must stay alive for the whole mod lifetime and never be destroyed.
        private readonly List<Texture2D> m_uuiIcons = new List<Texture2D>();
        private static int s_uuiIconSerial;

        private UIButton m_button;
        private UIDragHandle m_drag;
        private UITextureAtlas m_atlas;
        private Material m_atlasMaterial;
        private Texture2D m_atlasTexture;
        private Texture2D[] m_spriteTextures;
        private Texture2D m_iconTexture;
        private Texture2D m_iconDarkTexture;
        private Vector3 m_dragStart;
        private int m_lastScreenW, m_lastScreenH;
        private string m_lastTooltipKey;
        private bool m_lastTooltipZh;

        public void Tick(ModSettings s, ModUi ui, bool ready, bool showStandalone)
        {
            m_settings = s;
            m_ui = ui;
            bool fold = s != null && s.LauncherFoldUui;

            if (!ready)
            {
                // Keep the UUI registration itself alive across level changes: only hide it.
                // UUI's MainPanel/MainAtlas survive level loads, and destroying the button
                // (or its icon texture) and registering again corrupts the shared atlas.
                if (m_uuiActive)
                {
                    if (IsUuiAlive())
                    {
                        SetUuiVisible(false);
                    }
                    else
                    {
                        ClearUuiRefs();
                        m_uuiAttempted = false;
                    }
                }
                else
                {
                    // No live UUI registration to preserve: allow a fresh attempt next level
                    // (e.g. UnifiedUILib loaded later or a previous registration failed).
                    m_uuiAttempted = false;
                }
                CleanupStandaloneResources();
                m_initializedThisLevel = false;
                m_appliedFoldUui = fold;
                m_modeToastPending = false;
                return;
            }

            // Live switch in Settings -> General -> Launcher Button. Keep any live UUI button
            // registered and just toggle its visibility; releasing it and registering again
            // used to throw NullReferenceException inside UUI's AddTextureToAtlas on the next
            // registration because the atlas still referenced the destroyed icon texture.
            bool switched = m_initializedThisLevel && fold != m_appliedFoldUui;
            if (switched)
            {
                CleanupStandaloneResources();
                m_initializedThisLevel = false;
                m_appliedFoldUui = fold;
                m_modeToastPending = true;
                if (!m_uuiActive) m_uuiAttempted = false;
            }
            m_appliedFoldUui = fold;

            bool uuiReady = false;
            if (fold)
            {
                if (m_uuiActive && !IsUuiAlive())
                {
                    ClearUuiRefs();
                    m_uuiAttempted = false;
                }
                if (!m_uuiActive && TryInitUui())
                    m_uuiActive = true;

                if (m_uuiActive)
                {
                    CleanupStandaloneResources();
                    SetUuiVisible(true);
                    m_initializedThisLevel = true;
                    uuiReady = true;
                    SyncUui();
                }
            }
            else if (m_uuiActive)
            {
                if (IsUuiAlive()) SetUuiVisible(false);
                else ClearUuiRefs();
            }

            if (!uuiReady)
            {
                if (!m_initializedThisLevel || m_button == null)
                {
                    if (!EnsureStandalone(s))
                    {
                        // UIView should exist once the game is ready; retry next frame if it did not.
                        if (!m_modeToastPending) m_initializedThisLevel = false;
                        return;
                    }
                }
                m_initializedThisLevel = true;
                UpdateStandalone(s, showStandalone);
            }

            if (m_modeToastPending)
            {
                m_modeToastPending = false;
                if (m_ui != null)
                {
                    if (fold)
                    {
                        if (m_uuiActive)
                            m_ui.SetToast(I18n.T("入口按钮已折叠进 Unified UI 面板", "Launcher button folded into the Unified UI panel"), 2.2f);
                        else
                            m_ui.SetToast(I18n.T("未检测到 Unified UI，继续使用右上角独立按钮", "Unified UI not found — using the standalone button"), 2.6f);
                    }
                    else
                    {
                        m_ui.SetToast(I18n.T("入口按钮已切换为右上角独立按钮", "Launcher button switched to the standalone button"), 2.2f);
                    }
                }
            }
        }

        public void ResetStandalonePosition()
        {
            // Settings reset restores LauncherX/Y to -1: drop the standalone button so the
            // next Tick rebuilds it at the default right-hand slot.
            if (m_uuiActive || m_button == null) return;
            CleanupStandaloneResources();
            m_initializedThisLevel = false;
        }

        public void Shutdown()
        {
            try
            {
                if (m_uuiButton != null)
                {
                    // ExternalButton.OnDestroy reads MainPanel.Instance, which throws once UUI
                    // has already torn down its panel during game quit. Only release the button
                    // while UUI's panel is still alive (e.g. a live mod disable); otherwise drop
                    // our references and let the UI tree be destroyed together with the game.
                    if (IsUuiMainPanelAlive())
                        ReleaseUuiButton();
                    else
                        ClearUuiRefs();
                }
            }
            catch
            {
                ClearUuiRefs();
            }
            CleanupStandaloneResources();
            m_uuiActive = false;
            m_uuiAttempted = false;
            m_initializedThisLevel = false;
            m_modeToastPending = false;
            m_uuiIcons.Clear(); // never destroy these: see field comment
        }

        private void ClearUuiRefs()
        {
            m_uuiButton = null;
            m_uuiActive = false;
            m_uuiButtonProp = null;
            m_uuiPressedProp = null;
            m_uuiPressedVisual = false;
            m_uuiShown = false;
            m_lastTooltip = "";
        }

        private void SetUuiVisible(bool visible)
        {
            try
            {
                if (m_uuiButton == null) { m_uuiShown = false; return; }
                if (m_uuiButtonProp == null)
                    m_uuiButtonProp = m_uuiButton.GetType().GetProperty("Button", BindingFlags.Public | BindingFlags.Instance);
                UIComponent inner = m_uuiButtonProp != null
                    ? m_uuiButtonProp.GetValue(m_uuiButton, null) as UIComponent
                    : null;
                if (inner == null) return;
                if (m_uuiShown != visible)
                {
                    inner.isVisible = visible;
                    m_uuiShown = visible;
                }
            }
            catch { }
        }

        private bool IsUuiMainPanelAlive()
        {
            try
            {
                if (m_uuiButton == null) return false;
                Type panelType = m_uuiButton.GetType().Assembly.GetType("UnifiedUI.GUI.MainPanel", false);
                if (panelType == null) return false;
                PropertyInfo exists = panelType.GetProperty("Exists", BindingFlags.Public | BindingFlags.Static);
                if (exists != null)
                    return (bool)exists.GetValue(null, null);
                PropertyInfo row = panelType.GetProperty("RowInstance_", BindingFlags.Public | BindingFlags.Static);
                if (row != null)
                    return row.GetValue(null, null) as UnityEngine.Object != null;
            }
            catch { }
            return false;
        }

        private void ReleaseUuiButton()
        {
            try
            {
                if (m_uuiButton != null)
                {
                    if (m_uuiButtonProp == null)
                        m_uuiButtonProp = m_uuiButton.GetType().GetProperty("Button", BindingFlags.Public | BindingFlags.Instance);
                    UIComponent inner = m_uuiButtonProp != null
                        ? m_uuiButtonProp.GetValue(m_uuiButton, null) as UIComponent
                        : null;
                    if (inner != null)
                    {
                        // Remove our button from UUI's layout table before destroying it so the
                        // panel closes the gap and a later re-registration does not leave a dead slot.
                        try
                        {
                            UIComponent parent = inner.parent;
                            if (parent != null)
                            {
                                MethodInfo remove = parent.GetType().GetMethod(
                                    "RemoveButton", BindingFlags.Public | BindingFlags.Instance,
                                    null, new[] { typeof(UIComponent) }, null);
                                if (remove != null) remove.Invoke(parent, new object[] { inner });
                            }
                        }
                        catch { }
                    }
                    MethodInfo release = m_uuiButton.GetType().GetMethod("Release", Type.EmptyTypes);
                    if (release != null) release.Invoke(m_uuiButton, null);
                }
            }
            catch { }
            ClearUuiRefs();
            // Intentionally do NOT destroy m_uuiIcons: UUI's MainAtlas still references them.
        }

        // ------------------------------------------------------------ Unified UI path
        private static Type FindUuiHelpersType()
        {
            Type best = null;
            Version bestVersion = null;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    AssemblyName an = asm.GetName();
                    if (!string.Equals(an.Name, UuiAssemblyName, StringComparison.OrdinalIgnoreCase)) continue;
                    Type t = asm.GetType(UuiHelpersTypeName, false);
                    if (t == null) continue;
                    if (best == null || (an.Version != null && (bestVersion == null || an.Version > bestVersion)))
                    {
                        best = t;
                        bestVersion = an.Version;
                    }
                }
                catch { }
            }
            return best;
        }

        private bool TryInitUui()
        {
            if (m_uuiButton != null)
            {
                if (IsUuiAlive()) return true;
                ClearUuiRefs();
            }
            if (m_uuiAttempted) return false;
            m_uuiAttempted = true;
            Texture2D icon = null;
            try
            {
                Type helpers = FindUuiHelpersType();
                if (helpers == null)
                {
                    CHLog.Info("Fold into UUI requested but UnifiedUILib was not found; using standalone launcher button.");
                    return false;
                }

                // The Settings -> General -> Launcher Button checkbox is the player's explicit choice:
                // when it is ON we register whenever any UnifiedUILib is loaded (other mods such as
                // Theme Mixer / ACME host a working UUI panel even without the standalone UUI mod).
                // When it is OFF TryInitUui is never called and the native Esc-column button is used.
                icon = LoadEmbeddedTexture("cityhorizon_drive_40");
                if (icon == null) return false;
                s_uuiIconSerial++;
                icon.name = "CityHorizonDrive_" + s_uuiIconSerial;

                MethodInfo register = null;
                foreach (MethodInfo m in helpers.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name != "RegisterCustomButton") continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 7
                        && ps[3].ParameterType == typeof(Texture2D)
                        && ps[4].ParameterType == typeof(Action<bool>))
                    {
                        register = m;
                        break;
                    }
                }
                if (register == null)
                {
                    UnityEngine.Object.Destroy(icon);
                    CHLog.WarnOnce("uui_api", "Unified UI library found but RegisterCustomButton(Texture2D) was not available; using standalone launcher button.");
                    return false;
                }

                string launchKey = CurrentGarageKey();
                string tip = BuildTooltip(launchKey);
                object result = null;
                m_uuiIcons.Add(icon);
                try
                {
                    result = register.Invoke(null, new object[]
                    {
                        "CityHorizon.Drive", null, tip, icon,
                        new Action<bool>(OnUuiToggle), null, null
                    });
                }
                catch
                {
                    // UUI may already have added the sprite to MainAtlas before throwing;
                    // destroying the texture here would poison every later registration.
                    throw;
                }
                if (result == null) return false;

                ClearUuiRefs();
                m_uuiButton = result;
                Type wrapperType = result.GetType();
                m_uuiPressedProp = wrapperType.GetProperty("IsPressed", BindingFlags.Public | BindingFlags.Instance);
                m_uuiButtonProp = wrapperType.GetProperty("Button", BindingFlags.Public | BindingFlags.Instance);
                m_lastTooltip = tip;
                m_lastTooltipKey = launchKey;
                m_lastTooltipZh = I18n.IsChinese;
                m_uuiPressedVisual = false;
                SetUuiPressed(false);
                CHLog.Info("Unified UI library detected — registered City Horizon launcher button in the UUI panel.");
                return true;
            }
            catch (Exception e)
            {
                // Never destroy icon after it has been handed to UUI (see m_uuiIcons comment).
                if (icon != null && !m_uuiIcons.Contains(icon))
                    m_uuiIcons.Add(icon);
                CHLog.WarnOnce("uui_register", "Unified UI registration failed; using standalone launcher button: " + e);
                ClearUuiRefs();
                return false;
            }
        }

        private bool IsUuiAlive()
        {
            if (m_uuiButton == null) return false;
            try
            {
                if (m_uuiButtonProp == null) m_uuiButtonProp = m_uuiButton.GetType().GetProperty("Button", BindingFlags.Public | BindingFlags.Instance);
                if (m_uuiButtonProp == null) return false;
                object inner = m_uuiButtonProp.GetValue(m_uuiButton, null);
                UnityEngine.Object uo = inner as UnityEngine.Object;
                return uo != null;
            }
            catch { return false; }
        }

        private void OnUuiToggle(bool pressed)
        {
            try
            {
                m_uuiPressedVisual = pressed;
                if (m_ui == null) return;
                if (pressed) m_ui.OpenGarage();
                else if (m_ui.GarageOpen) m_ui.CloseGarage();
            }
            catch (Exception e)
            {
                CHLog.Warn("UUI launcher toggle failed: " + e.Message);
            }
        }

        private void SyncUui()
        {
            bool want = m_ui != null && m_ui.GarageOpen;
            if (want != m_uuiPressedVisual)
            {
                SetUuiPressed(want);
                m_uuiPressedVisual = want;
            }
            string key = CurrentGarageKey();
            bool zh = I18n.IsChinese;
            if (key == m_lastTooltipKey && zh == m_lastTooltipZh) return;
            m_lastTooltipKey = key;
            m_lastTooltipZh = zh;
            string tip = BuildTooltip(key);
            if (tip != m_lastTooltip)
            {
                m_lastTooltip = tip;
                try
                {
                    if (m_uuiButtonProp != null && m_uuiButton != null)
                    {
                        UIComponent inner = m_uuiButtonProp.GetValue(m_uuiButton, null) as UIComponent;
                        if (inner != null) inner.tooltip = tip;
                    }
                }
                catch { }
            }
        }

        private void SetUuiPressed(bool pressed)
        {
            if (m_uuiButton == null || m_uuiPressedProp == null) return;
            try { m_uuiPressedProp.SetValue(m_uuiButton, pressed, null); }
            catch { }
        }

        // ------------------------------------------------------------ Standalone path
        private bool EnsureStandalone(ModSettings s)
        {
            if (m_button != null) return true;
            try
            {
                UIView view = UIView.GetAView();
                if (view == null) return false;

                CleanupStandaloneResources();

                if (m_iconTexture == null) m_iconTexture = LoadEmbeddedTexture("cityhorizon_drive_80");

                List<Texture2D> textures = new List<Texture2D>();
                List<string> names = new List<string>();

                // Match the native OptionBase round buttons used by FPSCamera / IOperateIt:
                // dark slate normal, near-white vertical gradient on hover (turning the glyph dark
                // for contrast), and a slightly brighter white gradient when pressed.
                Texture2D bgN = MakeCircleTexture(80,
                    new Color(52f / 255f, 64f / 255f, 73f / 255f, 1f),
                    new Color(52f / 255f, 64f / 255f, 73f / 255f, 1f),
                    new Color(52f / 255f, 64f / 255f, 73f / 255f, 1f),
                    new Color(90f / 255f, 110f / 255f, 122f / 255f, 1f), 0.35f, 2.0f);
                Texture2D bgH = MakeCircleTexture(80,
                    new Color(224f / 255f, 229f / 255f, 233f / 255f, 1f),
                    new Color(213f / 255f, 219f / 255f, 224f / 255f, 1f),
                    new Color(170f / 255f, 175f / 255f, 180f / 255f, 1f),
                    new Color(238f / 255f, 242f / 255f, 245f / 255f, 1f), 0.15f, 1.8f);
                Texture2D bgP = MakeCircleTexture(80,
                    new Color(230f / 255f, 234f / 255f, 237f / 255f, 1f),
                    new Color(220f / 255f, 225f / 255f, 229f / 255f, 1f),
                    new Color(178f / 255f, 182f / 255f, 186f / 255f, 1f),
                    new Color(244f / 255f, 247f / 255f, 249f / 255f, 1f), 0.15f, 1.8f);
                textures.Add(bgN); names.Add("ch_bg_normal");
                textures.Add(bgH); names.Add("ch_bg_hover");
                textures.Add(bgP); names.Add("ch_bg_pressed");
                if (m_iconTexture != null)
                {
                    m_iconDarkTexture = MakeTintedCopy(m_iconTexture, new Color32(30, 30, 44, 255), "CHUiIconDriveDark");
                    textures.Add(m_iconTexture);
                    names.Add("ch_icon_drive");
                    if (m_iconDarkTexture != null)
                    {
                        textures.Add(m_iconDarkTexture);
                        names.Add("ch_icon_drive_dark");
                    }
                }

                Texture2D[] texArray = textures.ToArray();
                m_spriteTextures = texArray;
                m_atlasTexture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                m_atlasTexture.hideFlags = HideFlags.HideAndDontSave;
                m_atlasTexture.name = "CHLauncherAtlas";
                Rect[] regions = m_atlasTexture.PackTextures(texArray, 2, 512);
                if (regions == null || regions.Length != texArray.Length)
                {
                    CHLog.Warn("Standalone launcher atlas packing failed.");
                    CleanupStandaloneResources();
                    return false;
                }
                m_atlasTexture.wrapMode = TextureWrapMode.Clamp;
                m_atlasTexture.filterMode = FilterMode.Bilinear;

                m_atlas = ScriptableObject.CreateInstance<UITextureAtlas>();
                m_atlas.name = "CityHorizonLauncherAtlas";
                m_atlasMaterial = UnityEngine.Object.Instantiate(view.defaultAtlas.material) as Material;
                if (m_atlasMaterial == null)
                {
                    CHLog.Warn("Standalone launcher material clone failed.");
                    CleanupStandaloneResources();
                    return false;
                }
                m_atlasMaterial.name = "CityHorizonLauncherMaterial";
                m_atlasMaterial.mainTexture = m_atlasTexture;
                m_atlas.material = m_atlasMaterial;
                for (int i = 0; i < texArray.Length; i++)
                {
                    m_atlas.AddSprite(new UITextureAtlas.SpriteInfo
                    {
                        name = names[i],
                        texture = texArray[i],
                        region = regions[i]
                    });
                }

                UIButton b = view.AddUIComponent(typeof(UIButton)) as UIButton;
                if (b == null)
                {
                    CHLog.Warn("Standalone launcher button could not be created.");
                    CleanupStandaloneResources();
                    return false;
                }

                string tipKey = CurrentGarageKey();
                string tip = BuildTooltip(tipKey);
                m_lastTooltipKey = tipKey;
                m_lastTooltipZh = I18n.IsChinese;
                b.name = "CH_LauncherButton";
                b.atlas = m_atlas;
                b.size = new Vector2(ButtonSize, ButtonSize);
                b.normalBgSprite = "ch_bg_normal";
                b.hoveredBgSprite = "ch_bg_hover";
                b.pressedBgSprite = "ch_bg_pressed";
                b.disabledBgSprite = "ch_bg_normal";
                b.focusedBgSprite = "ch_bg_normal";
                if (m_iconTexture != null)
                {
                    string darkFg = m_iconDarkTexture != null ? "ch_icon_drive_dark" : "ch_icon_drive";
                    b.normalFgSprite = "ch_icon_drive";
                    b.hoveredFgSprite = darkFg;
                    b.pressedFgSprite = darkFg;
                    b.disabledFgSprite = "ch_icon_drive";
                    b.focusedFgSprite = "ch_icon_drive";
                    b.foregroundSpriteMode = UIForegroundSpriteMode.Scale;
                    b.scaleFactor = 1f;
                }
                b.tooltip = tip;
                b.isVisible = false;
                b.state = UIButton.ButtonState.Normal;

                float sw = Screen.width;
                float sh = Screen.height;
                float x = s != null ? s.LauncherX : -1f;
                float y = s != null ? s.LauncherY : -1f;
                if (x < 0f || y < 0f || float.IsNaN(x) || float.IsNaN(y))
                {
                    ResolveDefaultPosition(view, out x, out y);
                }
                b.absolutePosition = new Vector3(x, y, 0f);
                b.ClampToScreen();
                m_dragStart = b.absolutePosition;

                // UIDragHandle consumes mouse-down (p.Use) before UIComponent raises its own
                // eventMouseDown, so eventMouseDown never fires; click is handled via the drag
                // handle's eventClick and a drag/click split against the last resting position.
                // Keep the native UIButton state machine for hover/pressed visuals: the drag
                // handle's mouse events bubble to its parent UIButton automatically.
                UIDragHandle drag = b.AddUIComponent<LauncherDragHandle>();
                if (drag != null)
                {
                    drag.name = "CH_LauncherButtonDrag";
                    drag.size = b.size;
                    drag.relativePosition = Vector3.zero;
                    drag.target = b;
                    drag.constrainToScreen = true;
                    drag.tooltip = tip;
                    drag.eventClick += OnStandaloneClick;
                    drag.eventMouseUp += OnStandaloneDragEnd;
                    m_drag = drag;
                }

                m_button = b;
                m_lastScreenW = Screen.width;
                m_lastScreenH = Screen.height;
                CHLog.Info("Standalone launcher button created at (" + Mathf.RoundToInt(b.absolutePosition.x)
                    + ", " + Mathf.RoundToInt(b.absolutePosition.y) + ") (drag to move; position is saved).");
                return true;
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("launcher_native", e);
                CleanupStandaloneResources();
                return false;
            }
        }

        /// <summary>
        /// Default standalone position: the right-hand vertical column of round mod buttons that
        /// sits below the vanilla Esc button (FPSCamera / IOperateIt follow the same convention:
        /// x = Esc.x, first slot = Esc.y + Esc.height * 1.5). We then pick the first free slot in
        /// that column (40px buttons with a small gap) so we do not overlap buttons already there.
        /// </summary>
        private void ResolveDefaultPosition(UIView view, out float x, out float y)
        {
            float scale = Mathf.Max(0.75f, Screen.height / 1080f);
            float fallbackX = Screen.width - ButtonSize - ColumnMarginRight * scale;
            float fallbackY = 19f * scale + ButtonSize * 1.5f * scale;

            UIComponent esc = null;
            try { esc = view != null ? view.FindUIComponent("Esc") : null; } catch { }

            x = fallbackX;
            float firstSlot = fallbackY;
            if (esc != null)
            {
                x = esc.absolutePosition.x;
                firstSlot = esc.absolutePosition.y + esc.height * 1.5f;
            }

            // Collect currently visible aligned 40px round buttons in this column.
            List<Vector2> occupied = new List<Vector2>(); // (top y, height)
            try
            {
                UIComponent[] comps = view.GetComponentsInChildren<UIComponent>(true);
                for (int i = 0; i < comps.Length; i++)
                {
                    UIComponent c = comps[i];
                    if (c == null || c.gameObject == null) continue;
                    if (c.name == "CH_LauncherButton") continue;
                    if (!c.isVisible || !c.gameObject.activeInHierarchy) continue;
                    Vector2 sz = c.size;
                    if (Mathf.Abs(sz.x - ButtonSize) > 6f || Mathf.Abs(sz.y - ButtonSize) > 6f) continue;
                    Vector3 pos = c.absolutePosition;
                    if (Mathf.Abs(pos.x - x) > 6f) continue;
                    occupied.Add(new Vector2(pos.y, sz.y));
                }
            }
            catch { }

            float pitch = ButtonSize + ColumnGap;
            float chosen = firstSlot;
            float screenBottom = Screen.height - ButtonSize - 6f;
            for (int slot = 0; slot < 16; slot++)
            {
                float cy = firstSlot + slot * pitch;
                if (cy > screenBottom) break;
                bool clash = false;
                for (int i = 0; i < occupied.Count; i++)
                {
                    float oy = occupied[i].x;
                    float oh = occupied[i].y;
                    if (oy < cy + ButtonSize + 2f && oy + oh + 2f > cy)
                    {
                        clash = true;
                        break;
                    }
                }
                if (!clash)
                {
                    chosen = cy;
                    break;
                }
                chosen = Mathf.Min(cy + pitch, screenBottom);
            }
            y = Mathf.Max(0f, chosen);
        }

        private void UpdateStandalone(ModSettings s, bool show)
        {
            if (m_button == null) return;

            int sw = Screen.width;
            int sh = Screen.height;
            if (sw != m_lastScreenW || sh != m_lastScreenH)
            {
                m_lastScreenW = sw;
                m_lastScreenH = sh;
                m_button.ClampToScreen();
            }

            if (m_button.isVisible != show)
                m_button.isVisible = show;
            // Track the resting position before a drag starts (UIDragHandle keeps the button in
            // Pressed state for the whole drag, so this anchor never follows the pointer mid-drag).
            if (m_button.state != UIButton.ButtonState.Pressed)
                m_dragStart = m_button.absolutePosition;
            KeepTooltipOnTop();

            string key = CurrentGarageKey();
            bool zh = I18n.IsChinese;
            if (key != m_lastTooltipKey || zh != m_lastTooltipZh)
            {
                m_lastTooltipKey = key;
                m_lastTooltipZh = zh;
                string tip = BuildTooltip(key);
                m_button.tooltip = tip;
                if (m_drag != null) m_drag.tooltip = tip;
            }
        }

        private void HideStandalone()
        {
            if (m_button != null)
            {
                try
                {
                    m_button.isVisible = false;
                    m_button.state = UIButton.ButtonState.Normal;
                }
                catch { }
            }
        }

        /// <summary>
    /// UIDragHandle calls target.BringToFront() on mouse-down, which would lift the launcher
    /// above the shared tooltip box while the button is held. Put the tooltip straight back on
    /// top after the base drag setup so the tooltip never gets covered by the pressed button.
    /// </summary>
    private sealed class LauncherDragHandle : UIDragHandle
    {
        protected override void OnMouseDown(UIMouseEventParameter p)
        {
            base.OnMouseDown(p);
            try
            {
                UIComponent tip = tooltipBox;
                if (tip != null && tip.isVisible) tip.BringToFront();
            }
            catch { }
        }
    }

    private void KeepTooltipOnTop()
        {
            try
            {
                if (m_button == null) return;
                UIComponent tip = null;
                try
                {
                    UIView v = m_button.GetUIView();
                    if (v != null) tip = v.defaultTooltipBox;
                }
                catch { }
                if (tip == null && m_drag != null)
                {
                    try { tip = m_drag.tooltipBox; } catch { }
                }
                if (tip == null || !tip.isVisible) return;
                if (m_button.zOrder >= tip.zOrder) tip.BringToFront();
            }
            catch { }
        }

        private void OnStandaloneClick(UIComponent c, UIMouseEventParameter p)
        {
            if (m_button == null || !m_button.isVisible) return;
            Vector3 pos = m_button.absolutePosition;
            if ((pos - m_dragStart).sqrMagnitude > ClickMoveToleranceSqr) return; // drag, not click

            // Undo sub-threshold pointer jitter so click releases never creep the button.
            m_button.absolutePosition = m_dragStart;
            m_button.state = UIButton.ButtonState.Hovered;
            if (m_ui != null)
            {
                // Toggle like the UUI button: clicking while the garage is already open closes it
                // instead of rebuilding the same panel behind the pointer.
                if (m_ui.GarageOpen)
                {
                    CHLog.Info("Launcher button clicked; closing garage.");
                    m_ui.CloseGarage();
                }
                else
                {
                    CHLog.Info("Launcher button clicked; opening garage.");
                    m_ui.OpenGarage();
                }
            }
        }

        private void OnStandaloneDragEnd(UIComponent c, UIMouseEventParameter p)
        {
            if (m_button == null) return;
            m_button.ClampToScreen();
            Vector3 pos = m_button.absolutePosition;
            bool moved = (pos - m_dragStart).sqrMagnitude > ClickMoveToleranceSqr;
            if (moved && m_settings != null)
            {
                m_settings.LauncherX = pos.x;
                m_settings.LauncherY = pos.y;
                m_settings.Dirty = true;
                m_settings.Save();
            }
            m_dragStart = pos;
        }

        private void CleanupStandaloneResources()
        {
            if (m_button != null)
            {
                try
                {
                    if (m_drag != null)
                    {
                        m_drag.eventClick -= OnStandaloneClick;
                        m_drag.eventMouseUp -= OnStandaloneDragEnd;
                    }
                    UnityEngine.Object.Destroy(m_button.gameObject);
                }
                catch { }
                m_button = null;
            }
            m_drag = null;
            if (m_atlasMaterial != null)
            {
                UnityEngine.Object.Destroy(m_atlasMaterial);
                m_atlasMaterial = null;
            }
            if (m_atlas != null)
            {
                UnityEngine.Object.Destroy(m_atlas);
                m_atlas = null;
            }
            if (m_atlasTexture != null)
            {
                UnityEngine.Object.Destroy(m_atlasTexture);
                m_atlasTexture = null;
            }
            if (m_spriteTextures != null)
            {
                for (int i = 0; i < m_spriteTextures.Length; i++)
                {
                    if (m_spriteTextures[i] != null)
                        UnityEngine.Object.Destroy(m_spriteTextures[i]);
                }
                m_spriteTextures = null;
                m_iconTexture = null;
                m_iconDarkTexture = null;
            }
            else
            {
                if (m_iconTexture != null)
                {
                    UnityEngine.Object.Destroy(m_iconTexture);
                    m_iconTexture = null;
                }
                if (m_iconDarkTexture != null)
                {
                    UnityEngine.Object.Destroy(m_iconDarkTexture);
                    m_iconDarkTexture = null;
                }
            }
            m_lastTooltipKey = null;
        }

        // ------------------------------------------------------------ Shared helpers
        private string CurrentGarageKey()
        {
            if (m_settings == null) return GameKeys.Display(GameKeys.Get(ModSettings.Current, GameAction.Garage));
            return GameKeys.Display(GameKeys.Get(m_settings, GameAction.Garage));
        }

        private static string BuildTooltip(string key)
        {
            return I18n.T("城市地平线 · 驾驶", "City Horizon · Drive") + " (" + key + ")";
        }

        /// <summary>
        /// Smooth antialiased 80px circle matching the native OptionBase sprite family:
        /// vertical gradient (top -> mid -> bottom) with an optional subtle rim highlight.
        /// </summary>
        private static Texture2D MakeCircleTexture(int size, Color top, Color mid, Color bottom, Color rim, float rimStrength, float rimWidth)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.name = "CHLauncherCircle";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color[] px = new Color[size * size];
            float half = size * 0.5f;
            float radius = half - size * 0.025f;
            for (int y = 0; y < size; y++)
            {
                // Texture row 0 is the visual bottom; t = 0 at the visual top, 1 at the bottom.
                float t = 1f - (y + 0.5f) / size;
                Color body;
                if (t <= 0.55f)
                {
                    body = Color.Lerp(top, mid, t / 0.55f);
                }
                else
                {
                    float u = Mathf.Clamp01((t - 0.55f) / 0.45f);
                    u = u * u * (3f - 2f * u);
                    body = Color.Lerp(mid, bottom, u);
                }
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - half;
                    float dy = y + 0.5f - half;
                    float sd = Mathf.Sqrt(dx * dx + dy * dy) - radius;
                    float cov = Mathf.Clamp01(0.5f - sd);
                    if (cov <= 0f)
                    {
                        px[y * size + x] = new Color(0f, 0f, 0f, 0f);
                        continue;
                    }
                    float innerCov = Mathf.Clamp01(0.5f - (sd + rimWidth));
                    float ring = Mathf.Clamp01((cov - innerCov) / Mathf.Max(0.0001f, cov));
                    Color rgb = Color.Lerp(body, rim, rimStrength * ring);
                    px[y * size + x] = new Color(rgb.r, rgb.g, rgb.b, body.a * cov);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        private static Texture2D MakeTintedCopy(Texture2D src, Color32 tint, string name)
        {
            try
            {
                Texture2D tex = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false);
                tex.hideFlags = HideFlags.HideAndDontSave;
                tex.name = name;
                Color32[] px = src.GetPixels32();
                for (int i = 0; i < px.Length; i++)
                {
                    byte a = px[i].a;
                    px[i] = new Color32(tint.r, tint.g, tint.b, a);
                }
                tex.SetPixels32(px);
                tex.Apply(false, false);
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                return tex;
            }
            catch (Exception e)
            {
                CHLog.Warn("Launcher icon tint failed: " + e.Message);
                return null;
            }
        }

        private static Texture2D LoadEmbeddedTexture(string name)
        {
            try
            {
                using (Stream stream = typeof(LauncherButton).Assembly.GetManifestResourceStream("CityHorizon.UiIcons." + name + ".png"))
                {
                    if (stream == null)
                    {
                        CHLog.Warn("Launcher icon missing: " + name);
                        return null;
                    }
                    byte[] data = new byte[stream.Length];
                    int read = 0;
                    while (read < data.Length)
                    {
                        int n = stream.Read(data, read, data.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    tex.hideFlags = HideFlags.HideAndDontSave;
                    tex.name = "CHUiIcon_" + name;
                    if (!tex.LoadImage(data))
                    {
                        CHLog.Warn("Launcher icon decode failed: " + name);
                        UnityEngine.Object.Destroy(tex);
                        return null;
                    }
                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.filterMode = FilterMode.Bilinear;
                    return tex;
                }
            }
            catch (Exception e)
            {
                CHLog.Warn("Launcher icon load failed: " + name + " — " + e.Message);
                return null;
            }
        }
    }
}