using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// World-space tire skid marks and a light tire-smoke haze for the player vehicle.
    ///
    /// Marks are emitted only while a tire is actually sliding sideways (drifting) or a rear
    /// wheel is locked by the handbrake, on any surface (road, grass, terrain). Each wheel keeps
    /// a fixed-size ring buffer of ground-contact samples; segments are drawn as soft-edged
    /// ribbons a few centimetres above the sampled ground plane, depth-tested against the world
    /// so cars, buildings and bridges occlude them naturally. Samples live in real time for
    /// ~42 s (fading out over the last 6 s); when a wheel's buffer is full the oldest segment is
    /// overwritten. Smoke is a small pool of soft camera-facing billboards emitted at a low rate
    /// from the same sliding tires.
    /// </summary>
    public class TireEffects
    {
        private const float MarkLifetime = 42f;
        private const float MarkFadeTime = 6f;
        private const int MaxSamplesPerWheel = 1200;
        private const float SampleSpacing = 0.30f;
        private const float MaxLinkDistance = 2.6f;
        private const float MarkLift = 0.028f;
        private const float SlipSmoothTau = 0.06f;
        private const float MarkStartSlip = 0.22f;   // start a new mark only on a proper slide
        private const float MarkKeepSlip = 0.08f;    // hysteresis: keep an existing mark through small dips
        private const float GrassMarkAlpha = 0.72f;  // off-road marks are a little fainter than asphalt
        private const int MaxSmokeParticles = 96;

        private struct MarkSample
        {
            public Vector3 Pos;
            public Vector3 Normal;
            public float Time;
            public float Alpha;
            public bool Link;
        }

        private sealed class WheelTrail
        {
            public readonly MarkSample[] Samples = new MarkSample[MaxSamplesPerWheel];
            public int Head;
            public int Count;
            public bool Emitting;
            public Vector3 LastSamplePos;
            public float SmoothSlip;
        }

        private struct SmokeParticle
        {
            public Vector3 Pos;
            public Vector3 Vel;
            public float Age;
            public float Life;
            public float Size0;
            public float Size1;
            public float Alpha;
            public float Rot;
            public float RotVel;
            public float ExpandPow;
            public float Drag;
            public float RiseDrag;
            public float TurbAmp;
            public float TurbPhase;
            public float TurbSpeed;
            public float FadeIn;
            public float FadeOut;
            public float Tint;
            public int Variant;
            public bool FlipX;
            public bool FlipY;
            public bool Alive;
        }

        private readonly WheelTrail[] m_trails = new WheelTrail[4];
        private readonly float[] m_wheelHalfWidth = new float[4];
        private readonly SmokeParticle[] m_smoke = new SmokeParticle[MaxSmokeParticles];
        private int m_smokeCursor;
        private uint m_rng = 0x9E3779B9u;

        private readonly List<Vector3> m_markVerts = new List<Vector3>(1024);
        private readonly List<Color> m_markCols = new List<Color>(1024);
        private readonly List<Vector2> m_markUvs = new List<Vector2>(1024);
        private readonly List<int> m_markTris = new List<int>(2048);

        private readonly List<Vector3> m_smokeVerts = new List<Vector3>(64);
        private readonly List<Color> m_smokeCols = new List<Color>(64);
        private readonly List<Vector2> m_smokeUvs = new List<Vector2>(64);
        private readonly List<int> m_smokeTris = new List<int>(128);

        private bool m_initTried;
        private bool m_ready;
        private Mesh m_markMesh;
        private Mesh m_smokeMesh;
        private Material m_markMat;
        private Material m_smokeMat;
        private Texture2D m_texEdge;
        private Texture2D m_texSmoke;
        private bool m_hasMarkMesh;
        private bool m_hasSmokeMesh;
        private bool m_marksDirty;
        private float m_nextMarkUpload;
        private float m_lastStrength = -1f;

        public TireEffects()
        {
            for (int i = 0; i < 4; i++) m_trails[i] = new WheelTrail();
        }

        /// <summary>True while any mark sample or smoke particle still exists (used for cheap cleanup).</summary>
        public bool HasEffects
        {
            get
            {
                if (HasMarkData()) return true;
                return HasSmokeData();
            }
        }

        /// <summary>Updates emission/fading and draws both effects. Safe to call when not driving:
        /// existing marks and smoke keep fading and stay visible in the world after leaving the car.</summary>
        public void UpdateAndDraw(ModSettings s, PlayerVehicle vehicle, Camera cam, float dt, bool emitAllowed)
        {
            if (s == null) return;
            if (dt < 0f) dt = 0f;
            else if (dt > 0.1f) dt = 0.1f;
            if (!EnsureInit()) return;

            float now = Time.unscaledTime;
            bool marksOn = s.SkidMarksEnabled;
            bool smokeOn = s.TireSmokeEnabled;

            if (!marksOn && HasMarkData()) ClearMarks();
            if (!smokeOn && HasSmokeData()) ClearSmoke();

            for (int i = 0; i < 4; i++)
            {
                if (marksOn)
                {
                    if (ExpireTrail(m_trails[i], now)) m_marksDirty = true;
                }
            }

            for (int i = 0; i < 4; i++)
            {
                WheelTrail t = m_trails[i];
                bool grounded = false;
                bool onRoad = true;
                Vector3 pos = Vector3.zero;
                Vector3 normal = Vector3.up;
                float target = 0f;
                if (emitAllowed && vehicle != null && vehicle.Spec != null)
                {
                    if (vehicle.GetWheelEffectState(i, out pos, out normal, out target, out onRoad))
                    {
                        grounded = true;
                        target = Mathf.Clamp01(target);
                    }
                }

                float k = dt > 0f ? 1f - Mathf.Exp(-dt / SlipSmoothTau) : 1f;
                t.SmoothSlip = Mathf.Lerp(t.SmoothSlip, target, k);
                if (t.SmoothSlip < 0f) t.SmoothSlip = 0f;

                float slip = grounded ? t.SmoothSlip : 0f;
                UpdateWheelHalfWidth(vehicle, i);

                float worldScale = vehicle != null ? Mathf.Max(1f, vehicle.WorldSpeedScale) : 1f;
                if (marksOn) UpdateWheelTrail(i, t, grounded, pos, normal, slip, now, onRoad ? 1f : GrassMarkAlpha, worldScale);
                else t.Emitting = false;

                if (smokeOn) UpdateWheelSmoke(t, grounded, pos, normal, slip, dt, vehicle);
            }

            UpdateSmokeParticles(dt);

            if (marksOn)
            {
                float strength = s.SkidMarkStrength;
                if (Mathf.Abs(strength - m_lastStrength) > 0.01f)
                {
                    m_lastStrength = strength;
                    m_marksDirty = true;
                }

                if (!HasMarkData())
                {
                    if (m_hasMarkMesh || m_marksDirty) ClearMarkMesh();
                }
                else if (m_marksDirty || now >= m_nextMarkUpload)
                {
                    RebuildMarkMesh(s, now);
                }
            }

            if (marksOn && m_hasMarkMesh && m_markMesh != null && m_markMat != null)
                Graphics.DrawMesh(m_markMesh, Matrix4x4.identity, m_markMat, 0);

            if (smokeOn)
            {
                if (HasSmokeData())
                {
                    RebuildSmokeMesh(cam);
                    if (m_hasSmokeMesh && m_smokeMesh != null && m_smokeMat != null)
                        Graphics.DrawMesh(m_smokeMesh, Matrix4x4.identity, m_smokeMat, 0);
                }
                else if (m_hasSmokeMesh)
                {
                    if (m_smokeMesh != null) m_smokeMesh.Clear();
                    m_hasSmokeMesh = false;
                }
            }
        }

        public void Clear()
        {
            ClearMarks();
            ClearSmoke();
        }

        public void Dispose()
        {
            try { ClearMarks(); ClearSmoke(); } catch { }
            try
            {
                if (m_markMesh != null) UnityEngine.Object.Destroy(m_markMesh);
                if (m_smokeMesh != null) UnityEngine.Object.Destroy(m_smokeMesh);
                if (m_markMat != null) UnityEngine.Object.Destroy(m_markMat);
                if (m_smokeMat != null) UnityEngine.Object.Destroy(m_smokeMat);
                if (m_texEdge != null) UnityEngine.Object.Destroy(m_texEdge);
                if (m_texSmoke != null) UnityEngine.Object.Destroy(m_texSmoke);
            }
            catch { }
            m_markMesh = null;
            m_smokeMesh = null;
            m_markMat = null;
            m_smokeMat = null;
            m_texEdge = null;
            m_texSmoke = null;
            m_ready = false;
            m_hasMarkMesh = false;
            m_hasSmokeMesh = false;
        }

        // ------------------------------------------------------------ Initialisation

        private bool EnsureInit()
        {
            if (m_initTried) return m_ready;
            m_initTried = true;
            try
            {
                Shader sh = null;
                string[] candidates = { "Sprites/Default", "Legacy Shaders/Particles/Alpha Blended", "Unlit/Transparent", "UI/Default" };
                for (int i = 0; i < candidates.Length && sh == null; i++) sh = Shader.Find(candidates[i]);
                if (sh == null)
                {
                    CHLog.Warn("Tire effects skipped: no unlit transparent shader available.");
                    return false;
                }

                m_texEdge = MakeEdgeTexture();
                m_texSmoke = MakeSmokeAtlas();

                m_markMat = new Material(sh);
                m_markMat.name = "CityHorizonTireMarks";
                m_markMat.mainTexture = m_texEdge;
                if (m_markMat.HasProperty("_Color")) m_markMat.SetColor("_Color", Color.white);
                m_markMat.renderQueue = 3110;

                m_smokeMat = new Material(sh);
                m_smokeMat.name = "CityHorizonTireSmoke";
                m_smokeMat.mainTexture = m_texSmoke;
                if (m_smokeMat.HasProperty("_Color")) m_smokeMat.SetColor("_Color", Color.white);
                m_smokeMat.renderQueue = 3114;

                m_markMesh = new Mesh();
                m_markMesh.name = "CityHorizonTireMarksMesh";
                m_markMesh.MarkDynamic();

                m_smokeMesh = new Mesh();
                m_smokeMesh.name = "CityHorizonTireSmokeMesh";
                m_smokeMesh.MarkDynamic();

                m_ready = true;
                CHLog.Info("Tire effects ready: shader=" + sh.name);
            }
            catch (Exception e)
            {
                m_ready = false;
                CHLog.Warn("Tire effects setup failed: " + e.Message);
            }
            return m_ready;
        }

        private static Texture2D MakeEdgeTexture()
        {
            const int W = 64, H = 4;
            Color[] px = new Color[W * H];
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    float u = ((x + 0.5f) / W) * 2f - 1f;
                    float e = Mathf.Clamp01((1f - Mathf.Abs(u)) / 0.42f);
                    e = e * e * (3f - 2f * e);
                    px[y * W + x] = new Color(1f, 1f, 1f, e);
                }
            }
            Texture2D tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
            tex.name = "CityHorizonTireMarkEdge";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.SetPixels(px);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D MakeSmokeAtlas()
        {
            const int CELL = 64, ATLAS = 128;
            Color[] px = new Color[ATLAS * ATLAS];
            for (int cell = 0; cell < 4; cell++)
            {
                int cx = (cell & 1) * CELL;
                int cy = (cell >> 1) * CELL;
                float ph1 = 1.3f + cell * 1.7f;
                float ph2 = 0.7f + cell * 2.3f;
                float ph3 = 2.1f + cell * 0.9f;
                for (int y = 0; y < CELL; y++)
                {
                    for (int x = 0; x < CELL; x++)
                    {
                        float dx = ((x + 0.5f) / CELL) * 2f - 1f;
                        float dy = ((y + 0.5f) / CELL) * 2f - 1f;
                        float r = Mathf.Sqrt(dx * dx + dy * dy);
                        float ang = Mathf.Atan2(dy, dx);
                        // Four irregular puffs: a harmonic edge distortion breaks the perfect circle
                        // so overlapping smoke never reads as repeated round blobs.
                        float edge = 0.82f
                            + 0.10f * Mathf.Sin(ang * 2f + ph1)
                            + 0.075f * Mathf.Sin(ang * 3f + ph2)
                            + 0.05f * Mathf.Sin(ang * 5f + ph3);
                        edge = Mathf.Clamp(edge, 0.55f, 0.98f);
                        float rn = r / edge;
                        float a = Mathf.Clamp01(1f - rn);
                        a = a * a * (3f - 2f * a);
                        float inner = 0.86f + 0.14f * Mathf.Sin(dx * 2.5f + ph2) * Mathf.Cos(dy * 2.3f + ph3);
                        if (inner < 0.72f) inner = 0.72f;
                        a *= inner;
                        px[(cy + y) * ATLAS + (cx + x)] = new Color(1f, 1f, 1f, a);
                    }
                }
            }
            Texture2D tex = new Texture2D(ATLAS, ATLAS, TextureFormat.RGBA32, false);
            tex.name = "CityHorizonTireSmokeAtlas";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.SetPixels(px);
            tex.Apply(false, true);
            return tex;
        }

        // ------------------------------------------------------------ Mark emission

        private static MarkSample GetSample(WheelTrail t, int k)
        {
            return t.Samples[(t.Head + k) % MaxSamplesPerWheel];
        }

        private static void ClearTrail(WheelTrail t)
        {
            t.Head = 0;
            t.Count = 0;
            t.Emitting = false;
            t.LastSamplePos = Vector3.zero;
            t.SmoothSlip = 0f;
        }

        private static bool ExpireTrail(WheelTrail t, float now)
        {
            bool removed = false;
            while (t.Count > 0)
            {
                MarkSample s = t.Samples[t.Head];
                if (now - s.Time < MarkLifetime) break;
                t.Head = (t.Head + 1) % MaxSamplesPerWheel;
                t.Count--;
                removed = true;
            }
            return removed;
        }

        private static void AppendSample(WheelTrail t, Vector3 pos, Vector3 normal, float time, float alpha, bool link)
        {
            int idx;
            if (t.Count < MaxSamplesPerWheel)
            {
                idx = (t.Head + t.Count) % MaxSamplesPerWheel;
                t.Count++;
            }
            else
            {
                // Ring is full: overwrite the oldest sample (head) and advance head.
                idx = t.Head;
                t.Head = (t.Head + 1) % MaxSamplesPerWheel;
            }
            MarkSample s = new MarkSample();
            s.Pos = pos;
            s.Normal = normal;
            s.Time = time;
            s.Alpha = alpha;
            s.Link = link;
            t.Samples[idx] = s;
        }

        private void UpdateWheelHalfWidth(PlayerVehicle vehicle, int i)
        {
            float hw = 0.105f;
            if (vehicle != null && vehicle.Spec != null)
            {
                float width = Mathf.Min(vehicle.Spec.Width * 0.115f, vehicle.Spec.WheelRadius[i] * 0.85f);
                hw = Mathf.Clamp(width, 0.06f, 0.44f) * 0.5f;
            }
            m_wheelHalfWidth[i] = hw;
        }

        private void UpdateWheelTrail(int wheel, WheelTrail t, bool grounded, Vector3 pos, Vector3 normal, float slip, float now, float surfaceScale, float worldScale = 1f)
        {
            // Start only once the smoothed slide is strong enough, then keep the strip alive through
            // small dips (hysteresis) so light/ordinary cornering does not draw stop-and-go dashes.
            bool active = grounded && (t.Emitting ? slip > MarkKeepSlip : slip >= MarkStartSlip);
            if (!active)
            {
                t.Emitting = false;
                return;
            }

            // Soft threshold response: a just-triggered slide is barely visible, a deep drift is bold.
            float sampleAlpha = Mathf.Pow(Mathf.Clamp01(slip), 1.25f) * surfaceScale;
            Vector3 lifted = pos + normal * MarkLift;
            if (!t.Emitting)
            {
                t.Emitting = true;
                AppendSample(t, lifted, normal, now, sampleAlpha, false);
                t.LastSamplePos = pos;
                m_marksDirty = true;
                return;
            }

            float dist = Vector3.Distance(pos, t.LastSamplePos);
            if (dist > MaxLinkDistance * Mathf.Max(1f, worldScale))
            {
                // Teleport / respawn / long frame jump: start a fresh strip instead of drawing a streak.
                AppendSample(t, lifted, normal, now, sampleAlpha, false);
                t.LastSamplePos = pos;
                m_marksDirty = true;
                return;
            }
            if (dist < SampleSpacing) return;

            int maxSteps = worldScale > 1.001f ? 8 : 5;
            int steps = Mathf.Clamp(Mathf.RoundToInt(dist / SampleSpacing), 1, maxSteps);
            Vector3 start = t.LastSamplePos;
            for (int k = 1; k <= steps; k++)
            {
                float u = (float)k / steps;
                Vector3 raw = Vector3.Lerp(start, pos, u);
                AppendSample(t, raw + normal * MarkLift, normal, now, sampleAlpha, true);
            }
            t.LastSamplePos = pos;
            m_marksDirty = true;
        }

        private bool HasMarkData()
        {
            for (int i = 0; i < 4; i++)
                if (m_trails[i].Count > 0) return true;
            return false;
        }

        private void ClearMarks()
        {
            for (int i = 0; i < 4; i++) ClearTrail(m_trails[i]);
            ClearMarkMesh();
            m_nextMarkUpload = 0f;
            m_lastStrength = -1f;
        }

        private void ClearMarkMesh()
        {
            m_markVerts.Clear();
            m_markCols.Clear();
            m_markUvs.Clear();
            m_markTris.Clear();
            if (m_markMesh != null) m_markMesh.Clear();
            m_hasMarkMesh = false;
            m_marksDirty = false;
        }

        private void RebuildMarkMesh(ModSettings s, float now)
        {
            m_markVerts.Clear();
            m_markCols.Clear();
            m_markUvs.Clear();
            m_markTris.Clear();

            float strength = Mathf.Clamp01(s.SkidMarkStrength / 100f);
            float maxAlpha = 0.18f + 0.60f * strength;
            Color baseCol = new Color(0.045f, 0.045f, 0.050f, 1f);

            for (int w = 0; w < 4; w++)
            {
                WheelTrail t = m_trails[w];
                int n = t.Count;
                if (n < 2) continue;
                float halfW = m_wheelHalfWidth[w];

                int k = 0;
                while (k < n)
                {
                    int startK = k;
                    int endK = k;
                    while (endK + 1 < n && GetSample(t, endK + 1).Link) endK++;
                    if (endK > startK) EmitStrip(t, startK, endK, halfW, baseCol, maxAlpha, now);
                    k = endK + 1;
                }
            }

            m_marksDirty = false;
            m_nextMarkUpload = now + 0.10f;
            if (m_markVerts.Count == 0)
            {
                if (m_markMesh != null) m_markMesh.Clear();
                m_hasMarkMesh = false;
                return;
            }
            if (m_markMesh == null) return;
            UploadMesh(m_markMesh, m_markVerts, m_markCols, m_markUvs, m_markTris);
            m_hasMarkMesh = true;
        }

        private void EmitStrip(WheelTrail t, int k0, int k1, float halfW, Color baseCol, float maxAlpha, float now)
        {
            int baseIndex = m_markVerts.Count;
            int count = k1 - k0 + 1;
            for (int k = k0; k <= k1; k++)
            {
                MarkSample s = GetSample(t, k);
                Vector3 p = s.Pos;
                Vector3 n = s.Normal;
                if (n.sqrMagnitude < 0.01f) n = Vector3.up;
                else n.Normalize();

                Vector3 prev, next;
                if (k == k0)
                {
                    prev = p;
                    next = GetSample(t, k + 1).Pos;
                }
                else if (k == k1)
                {
                    prev = GetSample(t, k - 1).Pos;
                    next = p;
                }
                else
                {
                    prev = GetSample(t, k - 1).Pos;
                    next = GetSample(t, k + 1).Pos;
                }

                Vector3 tan = next - prev;
                tan -= n * Vector3.Dot(tan, n);
                if (tan.sqrMagnitude < 1e-6f)
                {
                    tan = (k < k1 ? GetSample(t, k + 1).Pos : p) - (k > k0 ? GetSample(t, k - 1).Pos : p);
                    tan -= n * Vector3.Dot(tan, n);
                }
                if (tan.sqrMagnitude < 1e-6f) tan = Vector3.forward;
                tan.Normalize();
                Vector3 right = Vector3.Cross(n, tan);
                if (right.sqrMagnitude < 1e-6f) right = Vector3.right;
                else right.Normalize();

                float age = now - s.Time;
                float fade = 1f;
                if (age > MarkLifetime - MarkFadeTime)
                {
                    float f = Mathf.Clamp01((MarkLifetime - age) / MarkFadeTime);
                    fade = f * f * (3f - 2f * f);
                }
                float a = s.Alpha * fade * maxAlpha;
                if (a < 0f) a = 0f;

                Color col = baseCol;
                col.a = a;
                m_markVerts.Add(p - right * halfW);
                m_markVerts.Add(p + right * halfW);
                m_markCols.Add(col);
                m_markCols.Add(col);
                m_markUvs.Add(new Vector2(0f, 0.5f));
                m_markUvs.Add(new Vector2(1f, 0.5f));
            }

            for (int i = 0; i < count - 1; i++)
            {
                int a0 = baseIndex + i * 2;
                int b0 = a0 + 2;
                m_markTris.Add(a0);
                m_markTris.Add(b0);
                m_markTris.Add(a0 + 1);
                m_markTris.Add(a0 + 1);
                m_markTris.Add(b0);
                m_markTris.Add(b0 + 1);
            }
        }

        // ------------------------------------------------------------ Smoke

        private float Rand01()
        {
            m_rng ^= m_rng << 13;
            m_rng ^= m_rng >> 17;
            m_rng ^= m_rng << 5;
            return (m_rng & 0x00FFFFFFu) / 16777216f;
        }

        private void UpdateWheelSmoke(WheelTrail t, bool grounded, Vector3 pos, Vector3 normal, float slip, float dt, PlayerVehicle vehicle)
        {
            if (!grounded || slip < 0.22f || dt <= 0f) return;

            // Randomised emission instead of a fixed accumulator: each frame only has a probability
            // of emitting (Poisson-like), with occasional short puffs/clumps and natural gaps.
            float k = Mathf.Clamp01((slip - 0.22f) / 0.78f);
            float rate = Mathf.Lerp(2.5f, 7.5f, k);
            float expected = rate * dt;
            int count = (int)expected;
            if (Rand01() < expected - count) count++;
            if (count == 0 && Rand01() < 0.03f * (0.4f + slip)) count = 1;
            else if (count > 0 && Rand01() < 0.12f) count++;
            if (count > 3) count = 3;
            for (int j = 0; j < count; j++) SpawnSmoke(pos, normal, slip, vehicle);
        }

        private void SpawnSmoke(Vector3 pos, Vector3 normal, float strength, PlayerVehicle vehicle)
        {
            int idx = m_smokeCursor;
            m_smokeCursor = (m_smokeCursor + 1) % MaxSmokeParticles;
            SmokeParticle p = new SmokeParticle();

            // Every puff gets its own drift speed, lifetime, growth curve, opacity, spin and texture
            // variant/flip so the plume never looks like a regular stream of identical circles.
            Vector3 vel = Vector3.zero;
            if (vehicle != null) vel = vehicle.WorldVelocity * (0.06f + 0.10f * Rand01());
            vel.x += (Rand01() - 0.5f) * 0.85f;
            vel.z += (Rand01() - 0.5f) * 0.85f;
            vel.y += 0.16f + 0.42f * Rand01();

            p.Pos = pos + normal * (0.07f + 0.10f * Rand01()) + Vector3.up * (0.04f + 0.12f * Rand01());
            p.Pos.x += (Rand01() - 0.5f) * 0.24f;
            p.Pos.z += (Rand01() - 0.5f) * 0.24f;
            p.Vel = vel;
            p.Age = 0f;
            p.Life = 0.42f + 1.02f * Rand01();
            p.Size0 = 0.16f + 0.20f * Rand01();
            p.Size1 = 0.55f + 0.85f * Rand01();
            p.Alpha = (0.05f + 0.075f * strength) * (0.55f + 0.85f * Rand01());
            p.Rot = Rand01() * 6.2831853f;
            p.RotVel = (Rand01() - 0.5f) * 1.8f;
            p.ExpandPow = 0.45f + 0.75f * Rand01();
            p.Drag = 0.9f + 1.3f * Rand01();
            p.RiseDrag = 0.15f + 0.50f * Rand01();
            p.TurbAmp = 0.05f + 0.12f * Rand01();
            p.TurbPhase = Rand01() * 6.2831853f;
            p.TurbSpeed = 3.5f + 4.5f * Rand01();
            p.FadeIn = 0.05f + 0.13f * Rand01();
            p.FadeOut = 0.35f + 0.35f * Rand01();
            p.Tint = Rand01();
            p.Variant = (int)(Rand01() * 4f) & 3;
            p.FlipX = Rand01() < 0.5f;
            p.FlipY = Rand01() < 0.5f;
            p.Alive = true;
            m_smoke[idx] = p;
        }

        private void UpdateSmokeParticles(float dt)
        {
            if (dt <= 0f) return;
            for (int i = 0; i < MaxSmokeParticles; i++)
            {
                SmokeParticle p = m_smoke[i];
                if (!p.Alive) continue;
                p.Age += dt;
                if (p.Age >= p.Life)
                {
                    p.Alive = false;
                    m_smoke[i] = p;
                    continue;
                }
                // A touch of wandering turbulence keeps neighbouring puffs from moving in lockstep.
                float phase = p.TurbPhase + p.Age * p.TurbSpeed;
                p.Vel.x += Mathf.Sin(phase) * p.TurbAmp * dt;
                p.Vel.z += Mathf.Cos(phase * 0.83f + 1.7f) * p.TurbAmp * dt;
                p.Pos += p.Vel * dt;
                float damp = Mathf.Clamp01(1f - p.Drag * dt);
                p.Vel.x *= damp;
                p.Vel.z *= damp;
                p.Vel.y *= Mathf.Clamp01(1f - p.RiseDrag * dt);
                m_smoke[i] = p;
            }
        }

        private bool HasSmokeData()
        {
            for (int i = 0; i < MaxSmokeParticles; i++)
                if (m_smoke[i].Alive) return true;
            return false;
        }

        private void ClearSmoke()
        {
            for (int i = 0; i < MaxSmokeParticles; i++)
            {
                SmokeParticle p = new SmokeParticle();
                m_smoke[i] = p;
            }
            m_smokeCursor = 0;
            if (m_smokeMesh != null) m_smokeMesh.Clear();
            m_hasSmokeMesh = false;
        }

        private void RebuildSmokeMesh(Camera cam)
        {
            m_smokeVerts.Clear();
            m_smokeCols.Clear();
            m_smokeUvs.Clear();
            m_smokeTris.Clear();

            Vector3 camR = Vector3.right;
            Vector3 camU = Vector3.up;
            if (cam != null && cam.transform != null)
            {
                camR = cam.transform.right;
                camU = cam.transform.up;
            }

            int alive = 0;
            for (int i = 0; i < MaxSmokeParticles; i++)
            {
                SmokeParticle p = m_smoke[i];
                if (!p.Alive) continue;
                float u = Mathf.Clamp01(p.Age / Mathf.Max(0.01f, p.Life));
                float fadeIn = Mathf.Clamp01(u / Mathf.Max(0.01f, p.FadeIn));
                float fadeOut = Mathf.Clamp01((1f - u) / Mathf.Max(0.05f, p.FadeOut));
                float fade = fadeIn * fadeOut;
                fade = fade * fade * (3f - 2f * fade);
                float size = Mathf.Lerp(p.Size0, p.Size1, Mathf.Pow(u, p.ExpandPow));
                float half = size * 0.5f;
                float rot = p.Rot + p.RotVel * p.Age;
                float cr = Mathf.Cos(rot), sr = Mathf.Sin(rot);
                Vector3 r = camR * cr + camU * sr;
                Vector3 up = camU * cr - camR * sr;
                Vector3 c = p.Pos;

                int b = m_smokeVerts.Count;
                m_smokeVerts.Add(c - r * half - up * half);
                m_smokeVerts.Add(c + r * half - up * half);
                m_smokeVerts.Add(c + r * half + up * half);
                m_smokeVerts.Add(c - r * half + up * half);
                Color tintA = new Color(0.87f, 0.89f, 0.91f, 1f);
                Color tintB = new Color(0.95f, 0.95f, 0.93f, 1f);
                Color col = Color.Lerp(tintA, tintB, p.Tint);
                col.a = p.Alpha * fade;
                m_smokeCols.Add(col);
                m_smokeCols.Add(col);
                m_smokeCols.Add(col);
                m_smokeCols.Add(col);

                int variant = p.Variant & 3;
                float cellX = (variant & 1) * 0.5f;
                float cellY = (variant >> 1) * 0.5f;
                const float padUv = 0.015f;
                float u0 = cellX + padUv;
                float u1 = cellX + 0.5f - padUv;
                float v0 = cellY + padUv;
                float v1 = cellY + 0.5f - padUv;
                if (p.FlipX) { float tmpU = u0; u0 = u1; u1 = tmpU; }
                if (p.FlipY) { float tmpV = v0; v0 = v1; v1 = tmpV; }
                m_smokeUvs.Add(new Vector2(u0, v0));
                m_smokeUvs.Add(new Vector2(u1, v0));
                m_smokeUvs.Add(new Vector2(u1, v1));
                m_smokeUvs.Add(new Vector2(u0, v1));

                m_smokeTris.Add(b);
                m_smokeTris.Add(b + 2);
                m_smokeTris.Add(b + 1);
                m_smokeTris.Add(b);
                m_smokeTris.Add(b + 3);
                m_smokeTris.Add(b + 2);
                alive++;
            }

            if (alive == 0)
            {
                if (m_smokeMesh != null) m_smokeMesh.Clear();
                m_hasSmokeMesh = false;
                return;
            }
            if (m_smokeMesh == null) return;
            UploadMesh(m_smokeMesh, m_smokeVerts, m_smokeCols, m_smokeUvs, m_smokeTris);
            m_hasSmokeMesh = true;
        }

        // ------------------------------------------------------------ Mesh upload

        private static void UploadMesh(Mesh mesh, List<Vector3> verts, List<Color> cols, List<Vector2> uvs, List<int> tris)
        {
            mesh.Clear();
            mesh.SetVertices(verts);
            mesh.SetColors(cols);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);

            Vector3 mn = verts[0];
            Vector3 mx = verts[0];
            for (int i = 1; i < verts.Count; i++)
            {
                Vector3 v = verts[i];
                if (v.x < mn.x) mn.x = v.x; else if (v.x > mx.x) mx.x = v.x;
                if (v.y < mn.y) mn.y = v.y; else if (v.y > mx.y) mx.y = v.y;
                if (v.z < mn.z) mn.z = v.z; else if (v.z > mx.z) mx.z = v.z;
            }
            Bounds b = new Bounds();
            Vector3 pad = new Vector3(4f, 4f, 4f);
            b.SetMinMax(mn - pad, mx + pad);
            mesh.bounds = b;
        }
    }
}