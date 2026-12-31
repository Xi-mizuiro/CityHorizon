using System;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Camera motion blur for the driving camera, built as a small GPU pipeline:
    ///   1. Velocity buffer (full res, RG half float): every pixel is reconstructed from scene depth
    ///      in view space, displaced by the smoothed camera translation and rotated by the camera's
    ///      per-frame rotation (both already scaled by shutter time, strength, speed gate and the
    ///      per-view multiplier). The result is the pixel's full shutter travel in main-UV units.
    ///   2. TileMax (1/8 res): maximum-velocity vector per 8x8 tile, compared by aspect-corrected
    ///      magnitude so fast foreground motion propagates outwards into surrounding background tiles.
    ///   3. NeighbourMax: 3x3 maximum over the tile grid, giving a smooth max-velocity field that
    ///      lets silhouettes smear instead of only blurring object interiors.
    ///   4. Reconstruct (full res): symmetric 32-tap gather along the neighbour-max velocity with a
    ///      static per-pixel stratified jitter, and a soft asymmetric depth weight which rejects
    ///      far background samples leaking into foreground but allows nearer foreground to cover
    ///      background. The player's own vehicle is protected in exterior views by an exact
    ///      rasterised silhouette texture (the mesh silhouette, not a box), and gather samples
    ///      landing on the protected car are skipped so the body never smears into the
    ///      surrounding background.
    ///
    /// All four shaders ship as tiny Unity AssetBundles embedded in the mod DLL, so the mod still
    /// installs as a single DLL with no loose shader files.
    /// </summary>
    public class DriveSpeedBlurEffect : MonoBehaviour
    {
        private const int TileSize = 8;
        private const float MaxBlurUV = 0.13f;       // max streak length as a fraction of screen height
        private const float DepthTolNear = 1.35f;    // samples up to 1.35x farther than centre: full weight
        private const float DepthTolFar = 2.2f;      // samples >= 2.2x farther: rejected
        private const float RotationCutDegrees = 20f; // per-frame camera rotation above this is treated as a cut
        private const float ActiveEpsilon = 0.00000001f;

        private static readonly string[] ShaderResources =
        {
            "CityHorizon.Shaders.cityhorizon_mb_velocity.unity3d",
            "CityHorizon.Shaders.cityhorizon_mb_tilemax.unity3d",
            "CityHorizon.Shaders.cityhorizon_mb_neighbourmax.unity3d",
            "CityHorizon.Shaders.cityhorizon_mb_reconstruct.unity3d"
        };

        private static readonly string[] ShaderAssets =
        {
            "cityhorizon_mb_velocity",
            "cityhorizon_mb_tilemax",
            "cityhorizon_mb_neighbourmax",
            "cityhorizon_mb_reconstruct"
        };

        private static Shader[] s_shaders;
        private static AssetBundle[] s_shaderBundles;
        private static bool s_shaderLoadTried;

        private Material m_velocityMaterial;
        private Material m_tileMaterial;
        private Material m_neighbourMaterial;
        private Material m_reconstructMaterial;

        private Camera m_camera;
        private bool m_addedDepthMode;
        private Vector3 m_flow;
        private float m_motionScale;
        private bool m_hasCarMask;
        private Vector4 m_carRect; // minX, minY, maxX, maxY in normalized viewport coordinates
        private float m_carFeather;
        private int m_carMaskMode; // 0 plain rect, 1 depth-gated box, 2 silhouette texture
        private Texture m_carMaskTexture;
        private Vector4 m_carDepthWindow; // protectNear, protectFar, fadeNear, fadeFar (linear eye depth)
        private Quaternion m_prevRotation = Quaternion.identity;
        private bool m_hasPrevRotation;
        private bool m_loggedActive;

        /// <summary>
        /// flow is the camera-space shutter displacement in metres (camera local x right, y up,
        /// z forward, already scaled by shutter time, strength, speed gate and view multiplier).
        /// motionScale is the smoothed 0..1 strength scalar used to scale the camera's per-frame
        /// rotation into shutter rotation. carMask is a normalized-viewport region around the
        /// player's own vehicle that should stay sharp; pass hasCarMask=false to skip. carMaskMode
        /// selects plain rect (0), depth-gated AABB (1) or silhouette texture (2, with carMaskTexture).
        /// </summary>
        public void SetMotion(Vector3 flow, float motionScale, bool hasCarMask, Rect carMask, float carFeather,
            int carMaskMode, Texture carMaskTexture, Vector4 carDepthWindow)
        {
            m_flow = flow;
            m_motionScale = Mathf.Clamp01(motionScale);
            m_hasCarMask = hasCarMask;
            m_carRect = new Vector4(carMask.xMin, carMask.yMin, carMask.xMax, carMask.yMax);
            m_carFeather = Mathf.Max(0.005f, carFeather);
            m_carMaskMode = hasCarMask ? Mathf.Clamp(carMaskMode, 0, 2) : 0;
            m_carMaskTexture = (hasCarMask && m_carMaskMode == 2) ? carMaskTexture : null;
            m_carDepthWindow = carDepthWindow;
            bool active = m_flow.sqrMagnitude > ActiveEpsilon || m_motionScale > 0.0005f;
            if (enabled != active) enabled = active;
        }

        private void OnEnable()
        {
            m_camera = GetComponent<Camera>();
            if (m_camera != null && (m_camera.depthTextureMode & DepthTextureMode.Depth) == 0)
            {
                m_camera.depthTextureMode |= DepthTextureMode.Depth;
                m_addedDepthMode = true;
            }
            EnsureMaterials();
        }

        private void OnDisable()
        {
            if (m_camera != null && m_addedDepthMode)
            {
                m_camera.depthTextureMode &= ~DepthTextureMode.Depth;
            }
            m_addedDepthMode = false;
            m_hasPrevRotation = false;
            m_prevRotation = Quaternion.identity;
            ReleaseMaterials();
        }

        private static bool LoadEmbeddedShaders()
        {
            if (s_shaders != null) return true;
            if (s_shaderLoadTried) return false;
            s_shaderLoadTried = true;

            Shader[] loaded = new Shader[ShaderResources.Length];
            AssetBundle[] bundles = new AssetBundle[ShaderResources.Length];
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                for (int i = 0; i < ShaderResources.Length; i++)
                {
                    byte[] bundleBytes = null;
                    using (Stream stream = asm.GetManifestResourceStream(ShaderResources[i]))
                    {
                        if (stream != null)
                        {
                            using (MemoryStream ms = new MemoryStream())
                            {
                                byte[] buffer = new byte[8192];
                                int read;
                                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    ms.Write(buffer, 0, read);
                                }
                                bundleBytes = ms.ToArray();
                            }
                        }
                    }
                    if (bundleBytes == null || bundleBytes.Length == 0)
                    {
                        CHLog.WarnOnce("speedblur.shader.res", "Driving motion blur disabled: embedded shader bundle missing (" + ShaderResources[i] + ")");
                        UnloadBundles(bundles);
                        return false;
                    }

                    AssetBundle bundle = AssetBundle.LoadFromMemory(bundleBytes);
                    if (bundle == null)
                    {
                        CHLog.WarnOnce("speedblur.shader.bundle", "Driving motion blur disabled: embedded shader bundle failed to load (" + ShaderResources[i] + ")");
                        UnloadBundles(bundles);
                        return false;
                    }
                    bundles[i] = bundle;

                    Shader shader = null;
                    try { shader = bundle.LoadAsset<Shader>(ShaderAssets[i]); }
                    catch { }
                    if (shader == null)
                    {
                        UnityEngine.Object[] all = bundle.LoadAllAssets();
                        if (all != null)
                        {
                            for (int k = 0; k < all.Length; k++)
                            {
                                Shader s = all[k] as Shader;
                                if (s != null) { shader = s; break; }
                            }
                        }
                    }
                    if (shader == null)
                    {
                        CHLog.WarnOnce("speedblur.shader.asset", "Driving motion blur disabled: shader asset not found in bundle (" + ShaderAssets[i] + ")");
                        UnloadBundles(bundles);
                        return false;
                    }
                    if (!shader.isSupported)
                    {
                        CHLog.WarnOnce("speedblur.shader.unsupported", "Driving motion blur disabled: shader not supported on this GPU (" + shader.name + ")");
                        UnloadBundles(bundles);
                        return false;
                    }
                    loaded[i] = shader;
                }
            }
            catch (Exception e)
            {
                UnloadBundles(bundles);
                CHLog.WarnOnce("speedblur.shader.load", "Driving motion blur shader load failed: " + e.Message);
                return false;
            }

            // Keep the bundles alive for the lifetime of the session; their shaders are referenced
            // by every material created from them.
            s_shaderBundles = bundles;
            s_shaders = loaded;
            CHLog.Info("Driving motion blur shaders loaded: " + loaded[0].name + ", " + loaded[1].name + ", "
                + loaded[2].name + ", " + loaded[3].name + " supported=True");
            return true;
        }

        private static void UnloadBundles(AssetBundle[] bundles)
        {
            if (bundles == null) return;
            for (int i = 0; i < bundles.Length; i++)
            {
                if (bundles[i] != null)
                {
                    try { bundles[i].Unload(false); } catch { }
                    bundles[i] = null;
                }
            }
        }

        private void ReleaseMaterials()
        {
            if (m_velocityMaterial != null)
            {
                DestroyImmediate(m_velocityMaterial);
                m_velocityMaterial = null;
            }
            if (m_tileMaterial != null)
            {
                DestroyImmediate(m_tileMaterial);
                m_tileMaterial = null;
            }
            if (m_neighbourMaterial != null)
            {
                DestroyImmediate(m_neighbourMaterial);
                m_neighbourMaterial = null;
            }
            if (m_reconstructMaterial != null)
            {
                DestroyImmediate(m_reconstructMaterial);
                m_reconstructMaterial = null;
            }
        }

        private bool EnsureMaterials()
        {
            if (m_velocityMaterial != null && m_tileMaterial != null && m_neighbourMaterial != null && m_reconstructMaterial != null)
            {
                return true;
            }
            ReleaseMaterials();
            if (!LoadEmbeddedShaders())
            {
                enabled = false;
                return false;
            }
            try
            {
                m_velocityMaterial = new Material(s_shaders[0]);
                m_velocityMaterial.hideFlags = HideFlags.HideAndDontSave;
                m_tileMaterial = new Material(s_shaders[1]);
                m_tileMaterial.hideFlags = HideFlags.HideAndDontSave;
                m_neighbourMaterial = new Material(s_shaders[2]);
                m_neighbourMaterial.hideFlags = HideFlags.HideAndDontSave;
                m_reconstructMaterial = new Material(s_shaders[3]);
                m_reconstructMaterial.hideFlags = HideFlags.HideAndDontSave;
                return true;
            }
            catch (Exception e)
            {
                ReleaseMaterials();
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
            if (!EnsureMaterials())
            {
                Graphics.Blit(source, destination);
                return;
            }
            if (m_flow.sqrMagnitude < ActiveEpsilon && m_motionScale < 0.0005f)
            {
                Graphics.Blit(source, destination);
                return;
            }

            RenderTexture velRT = null;
            RenderTexture tileRT = null;
            RenderTexture neighRT = null;
            try
            {
                int w = Mathf.Max(2, source.width);
                int h = Mathf.Max(2, source.height);
                Camera cam = m_camera != null ? m_camera : (m_camera = GetComponent<Camera>());
                float fov = cam != null ? Mathf.Clamp(cam.fieldOfView, 1f, 170f) : 60f;
                float tanHalf = Mathf.Max(0.05f, Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad));
                float aspect = Mathf.Max(0.1f, w / (float)h);

                // Camera rotation during the shutter interval (scaled by the same smoothed strength
                // as the translation flow). View switches / cuts reset it for that frame.
                Quaternion rotationDelta = Quaternion.identity;
                if (cam != null)
                {
                    Quaternion currentRotation = cam.transform.rotation;
                    if (m_hasPrevRotation)
                    {
                        float angle = Quaternion.Angle(m_prevRotation, currentRotation);
                        if (angle > 0.0001f && angle < RotationCutDegrees)
                        {
                            float dt = Time.deltaTime;
                            if (dt <= 0.0001f) dt = 0.016f;
                            if (dt > 0.25f) dt = 0.25f;
                            Quaternion frameDelta = Quaternion.Inverse(m_prevRotation) * currentRotation;
                            float shutterFraction = Mathf.Clamp01(m_motionScale * DriveMotionBlur.ShutterSeconds / dt);
                            rotationDelta = Quaternion.Slerp(Quaternion.identity, frameDelta, shutterFraction);
                        }
                    }
                    m_prevRotation = currentRotation;
                    m_hasPrevRotation = true;
                }

                int tileW = (w + TileSize - 1) / TileSize;
                int tileH = (h + TileSize - 1) / TileSize;

                velRT = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                tileRT = RenderTexture.GetTemporary(tileW, tileH, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                neighRT = RenderTexture.GetTemporary(tileW, tileH, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                velRT.filterMode = FilterMode.Point;
                velRT.wrapMode = TextureWrapMode.Clamp;
                tileRT.filterMode = FilterMode.Point;
                tileRT.wrapMode = TextureWrapMode.Clamp;
                neighRT.filterMode = FilterMode.Bilinear;
                neighRT.wrapMode = TextureWrapMode.Clamp;

                // Pass 1: per-pixel shutter velocity. On D3D intermediate RTs are stored
                // vertically flipped relative to the camera colour/depth textures; pass the
                // flip explicitly instead of relying on Unity's auto _MainTex_TexelSize
                // (which collided with the vertex stage's old _MainTex_ST constant slot).
                float flipY = SystemInfo.graphicsUVStartsAtTop ? 1f : 0f;
                m_velocityMaterial.SetVector("_CHFlow", new Vector4(m_flow.x, m_flow.y, m_flow.z, 0f));
                m_velocityMaterial.SetVector("_CHRot", new Vector4(rotationDelta.x, rotationDelta.y, rotationDelta.z, rotationDelta.w));
                m_velocityMaterial.SetVector("_CHParams", new Vector4(tanHalf, aspect, MaxBlurUV, flipY));
                Graphics.Blit(source, velRT, m_velocityMaterial);

                // Pass 2: 8x8 tile max velocity.
                m_tileMaterial.SetVector("_CHVelocitySize", new Vector4(1f / w, 1f / h, w, h));
                m_tileMaterial.SetVector("_CHTileParams", new Vector4(tileW, tileH, TileSize, aspect));
                Graphics.Blit(velRT, tileRT, m_tileMaterial);

                // Pass 3: 3x3 neighbour max over tile grid.
                m_neighbourMaterial.SetVector("_CHTileTexel", new Vector4(1f / tileW, 1f / tileH, tileW, tileH));
                m_neighbourMaterial.SetVector("_CHTileParams", new Vector4(tileW, tileH, TileSize, aspect));
                Graphics.Blit(tileRT, neighRT, m_neighbourMaterial);

                // Pass 4: full-res jittered reconstruct with soft depth occlusion weighting.
                m_reconstructMaterial.SetVector("_CHParams", new Vector4(aspect, DepthTolNear, DepthTolFar, 0f));
                m_reconstructMaterial.SetVector("_CHScreenInfo", new Vector4(w, h, aspect, 1f / h));
                m_reconstructMaterial.SetVector("_CHCarMask", m_carRect);
                m_reconstructMaterial.SetVector("_CHMaskParams", new Vector4(m_carFeather, m_hasCarMask ? 1f : 0f, flipY, (float)m_carMaskMode));
                m_reconstructMaterial.SetVector("_CHCarDepth", m_carDepthWindow);
                m_reconstructMaterial.SetTexture("_CHCarMaskTex", m_carMaskTexture);
                m_reconstructMaterial.SetTexture("_NeighbourMaxTex", neighRT);
                Graphics.Blit(source, destination, m_reconstructMaterial);

                if (!m_loggedActive)
                {
                    m_loggedActive = true;
                    CHLog.Info("Driving motion blur active: flow=(" + m_flow.x.ToString("F3") + "," + m_flow.y.ToString("F3") + "," + m_flow.z.ToString("F3")
                        + ") scale=" + m_motionScale.ToString("F3")
                        + " rot=" + Quaternion.Angle(Quaternion.identity, rotationDelta).ToString("F2")
                        + " res=" + w + "x" + h
                        + " flipY=" + flipY.ToString("F0"));
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("speedblur.render", e);
                Graphics.Blit(source, destination);
            }
            finally
            {
                if (m_reconstructMaterial != null)
                {
                    try { m_reconstructMaterial.SetTexture("_NeighbourMaxTex", null); } catch { }
                    try { m_reconstructMaterial.SetTexture("_CHCarMaskTex", null); } catch { }
                }
                if (neighRT != null) RenderTexture.ReleaseTemporary(neighRT);
                if (tileRT != null) RenderTexture.ReleaseTemporary(tileRT);
                if (velRT != null) RenderTexture.ReleaseTemporary(velRT);
            }
        }
    }
}
