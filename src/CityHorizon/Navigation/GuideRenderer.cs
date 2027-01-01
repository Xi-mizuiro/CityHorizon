using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// World-space 3D navigation guide. Draws:
    ///  - a soft sky-blue light ribbon on the active driving lane, fading in ahead of the car and
    ///    out at the far end;
    ///  - flowing light shuttles (default) or classic chevrons on the ribbon;
    ///  - an amber shift for the last ~30 m before the next turn;
    ///  - a pulsing amber halo (steady ring + expanding ripples) at the destination.
    /// Everything is unlit, depth-tested (hidden by terrain, bridges and the car), writes no depth
    /// and casts no shadows, so it neither flickers at night nor fights the road surface. Geometry
    /// is built from road-network 3D lane centre lines, so elevated roads, ramps and bridges are
    /// followed at their real deck height. Uses two pooled meshes and reused lists: no per-frame GC.
    /// </summary>
    public class GuideRenderer
    {
        // ---- look ----
        private const float Lift = 0.07f;              // metres above the rendered road surface
        private const float RibbonHalfWidth = 0.52f;   // 1.04 m wide soft band with a crisper core
        private const float ChevronSpacing = 6.6f;     // metres between classic flowing chevrons
        private const float ChevronFlowSpeed = 8.0f;   // relative metres / second ahead of the car (car speed is added)
        private const float ChevronHalfWidth = 0.86f;
        private const float ChevronHalfLength = 0.88f;
        // Flowing light shuttles: long, slim, airy; always fully inside the ribbon so they read as
        // flowing light instead of a fishbone row of arrows.
        private const float CometSpacing = 22f;        // metres between shuttle heads
        private const float CometFlowSpeed = 9.0f;     // relative metres / second ahead of the car (car speed is added)
        private const float CometTailLen = 13.0f;      // tail length at low speed
        private const float CometTailLenFast = 18.0f;  // elongated tail at high speed
        private const float CometFrontLen = 1.05f;     // soft nose ahead of the head
        private const float CometHalfWidth = 0.42f;    // inside RibbonHalfWidth (0.52 m)
        private const float CometPeakAlphaSlow = 0.62f;
        private const float CometPeakAlphaFast = 0.78f;
        private const float StartOffset = 2.6f;        // ribbon starts this far ahead of the car
        private const float FadeInLen = 4.5f;
        private const float FadeOutLen = 17f;
        private const float TurnZoneBefore = 30f;      // amber ramps in over the last 30 m before a turn
        private const float TurnZoneAfter = 6f;
        private const float SampleStep = 1.35f;
        private const int CurveIterations = 2;

        // Destination halo
        private const float HaloVisibleDist = 98f;
        private const float HaloFadeSpan = 35f;
        private const float HaloBaseHalf = 2.30f;
        private const float HaloBaseRadius = 0.58f;    // ring radius in the texture
        private const float HaloRipplePeriod = 2.2f;
        private const float HaloRippleMinHalf = 1.55f;
        private const float HaloRippleMaxHalf = 4.35f;

        // Atlas layout: left 128x128 = chevron, right 128x128 = halo ring.
        private const float ChevU0 = 0.0f, ChevU1 = 0.5f, HaloU0 = 0.5f, HaloU1 = 1.0f;

        private static readonly Color RouteBlue = new Color(0.42f, 0.80f, 1.0f, 1f);
        private static readonly Color TurnAmber = new Color(0.98f, 0.73f, 0.34f, 1f);

        // Symmetric ribbon cross-section: a soft outer halo and a slightly crisper centre core so
        // the band melts into transparent edges without ending in hard borders.
        private static readonly float[] Across = { -1.0f, -0.72f, -0.46f, -0.26f, 0.0f, 0.26f, 0.46f, 0.72f, 1.0f };
        private static readonly float[] AlphaProfile = { 0.0f, 0.075f, 0.16f, 0.46f, 0.92f, 0.46f, 0.16f, 0.075f, 0.0f };
        private const float PeakAlpha = 0.92f;

        // Light-shuttle cross-section: a bright slim core with a soft feather inside the ribbon.
        private static readonly float[] CometAcross = { -1.0f, -0.72f, -0.38f, 0.0f, 0.38f, 0.72f, 1.0f };
        private static readonly float[] CometAcrossProfile = { 0.0f, 0.10f, 0.42f, 1.0f, 0.42f, 0.10f, 0.0f };

        private bool m_initTried;
        private bool m_ready;
        private Material m_matRibbon;
        private Material m_matDecal;
        private Texture2D m_texWhite;
        private Texture2D m_texAtlas;
        private Mesh m_meshRibbon;
        private Mesh m_meshDecal;

        private float m_flow;      // [0, ChevronSpacing)
        private float m_haloTime;

        // Reused working buffers.
        private readonly List<Vector3> m_ctrl = new List<Vector3>(64);
        private readonly List<Vector3> m_smooth = new List<Vector3>(192);
        private readonly List<Vector3> m_tmp = new List<Vector3>(192);
        private readonly List<Vector3> m_samples = new List<Vector3>(128);
        private readonly List<float> m_sampleDist = new List<float>(128);

        private readonly List<Vector3> m_rv = new List<Vector3>(1536);
        private readonly List<Color> m_rc = new List<Color>(1536);
        private readonly List<int> m_rt = new List<int>(3072);
        private readonly List<Vector3> m_dv = new List<Vector3>(160);
        private readonly List<Color> m_dc = new List<Color>(160);
        private readonly List<Vector2> m_duv = new List<Vector2>(160);
        private readonly List<int> m_dt = new List<int>(320);

        private NavTurnEvent m_turn;
        private float m_curveLen;

        // =================================================================== public draw
        public void Draw(bool visible, ModSettings s, NavSystem nav, Vector3 vehiclePos, float dt, float speedKmh = 0f)
        {
            if (dt < 0f) dt = 0f;
            if (dt > 0.1f) dt = 0.1f;
            m_haloTime += dt;

            if (!visible || s == null || !s.GuidelineEnabled || nav == null || !nav.HasGuidance) return;
            NavRoute route = nav.Route;
            if (route == null || route.Path3 == null || route.Cum3 == null) return;
            if (route.Path3.Length < 2 || route.Cum3.Length != route.Path3.Length) return;

            try
            {
                EnsureInit();
                if (!m_ready) return;

                bool useComets = s.GuidelineComets;
                float flowSpacing = useComets ? CometSpacing : ChevronSpacing;
                // Both flow styles ride at a steady relative pace ahead of the car at every
                // speed; a fixed world speed looks slow in town and nearly frozen at highway pace.
                float speedMs = Mathf.Abs(speedKmh) / 3.6f;
                float flowSpeed = (useComets ? CometFlowSpeed : ChevronFlowSpeed) + speedMs;
                m_flow = Mathf.Repeat(m_flow + dt * flowSpeed, flowSpacing);

                float length = route.Length;
                float progress = Mathf.Clamp(nav.Progress, 0f, length);
                float remaining = length - progress;
                float range = Mathf.Clamp(s.GuidelineRange, 45f, 120f);
                float opacity = Mathf.Clamp(s.GuidelineBrightness, 35f, 100f) * 0.01f;
                // Fade the guide out when drifting off route (rerouting happens at ~32 m).
                float offFade = Smooth01(Mathf.Clamp01(1f - (nav.OffRoute - 10f) / 18f));
                if (offFade <= 0.01f) return;

                m_turn = nav.NextTurn;

                m_rv.Clear(); m_rc.Clear(); m_rt.Clear();
                m_dv.Clear(); m_dc.Clear(); m_duv.Clear(); m_dt.Clear();

                // ---- ribbon + chevrons ----
                if (remaining > 5.5f)
                {
                    float startD = progress + Mathf.Min(StartOffset, remaining * 0.3f);
                    float endD = Mathf.Min(length, startD + range);
                    if (endD - startD > 3f && CollectCurve(route, startD, endD))
                    {
                        SmoothCurve();
                        m_curveLen = ResampleCurve();
                        if (m_curveLen > 2f)
                        {
                            ConformCurveToSurface(route, startD);
                            float vis = opacity * offFade;
                            BuildRibbon(startD, vis);
                            if (s.GuidelineChevrons)
                            {
                                if (useComets) BuildComets(startD, vis, speedKmh);
                                else BuildChevrons(startD, vis);
                            }
                        }
                    }
                }

                // ---- destination halo ----
                if (s.GuidelineDestHalo) BuildHalo(route, vehiclePos, opacity);

                // ---- upload & draw ----
                if (m_rv.Count > 0 && m_rt.Count > 0)
                {
                    Upload(m_meshRibbon, m_rv, m_rc, null, m_rt);
                    Graphics.DrawMesh(m_meshRibbon, Matrix4x4.identity, m_matRibbon, 0);
                }
                if (m_dv.Count > 0 && m_dt.Count > 0)
                {
                    Upload(m_meshDecal, m_dv, m_dc, m_duv, m_dt);
                    Graphics.DrawMesh(m_meshDecal, Matrix4x4.identity, m_matDecal, 0);
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("GuideRenderer.Draw", e);
            }
        }

        // =================================================================== route curve
        private static Vector3 SamplePath(NavRoute r, float dist)
        {
            int n = r.Path3.Length;
            if (n == 1 || dist <= r.Cum3[0]) return r.Path3[0];
            if (dist >= r.Cum3[n - 1]) return r.Path3[n - 1];
            int lo = 1, hi = n - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (r.Cum3[mid] < dist) lo = mid + 1; else hi = mid;
            }
            float seg = r.Cum3[lo] - r.Cum3[lo - 1];
            float t = seg > 0.00001f ? Mathf.Clamp01((dist - r.Cum3[lo - 1]) / seg) : 0f;
            return Vector3.Lerp(r.Path3[lo - 1], r.Path3[lo], t);
        }

        private bool CollectCurve(NavRoute r, float startD, float endD)
        {
            m_ctrl.Clear();
            m_ctrl.Add(SamplePath(r, startD));
            int n = r.Path3.Length;
            for (int i = 1; i < n - 1; i++)
            {
                float c = r.Cum3[i];
                if (c > startD + 0.12f && c < endD - 0.12f) m_ctrl.Add(r.Path3[i]);
            }
            m_ctrl.Add(SamplePath(r, endD));
            for (int i = m_ctrl.Count - 1; i >= 1; i--)
            {
                Vector3 d = m_ctrl[i] - m_ctrl[i - 1];
                if (d.x * d.x + d.y * d.y + d.z * d.z < 0.008f) m_ctrl.RemoveAt(i);
            }
            return m_ctrl.Count >= 2;
        }

        /// <summary>Two rounds of Chaikin corner cutting: rounds sharp junction corners into a graceful curve without overshoot.</summary>
        private void SmoothCurve()
        {
            m_smooth.Clear();
            m_smooth.AddRange(m_ctrl);
            for (int it = 0; it < CurveIterations && m_smooth.Count >= 3; it++)
            {
                m_tmp.Clear();
                m_tmp.Add(m_smooth[0]);
                for (int i = 0; i < m_smooth.Count - 1; i++)
                {
                    Vector3 a = m_smooth[i], b = m_smooth[i + 1];
                    m_tmp.Add(a * 0.75f + b * 0.25f);
                    m_tmp.Add(a * 0.25f + b * 0.75f);
                }
                m_tmp.Add(m_smooth[m_smooth.Count - 1]);
                m_smooth.Clear();
                m_smooth.AddRange(m_tmp);
            }
        }

        /// <summary>Resamples the smoothed curve at equal arc-length steps. Returns the curve length.</summary>
        private float ResampleCurve()
        {
            m_samples.Clear();
            m_sampleDist.Clear();
            int cnt = m_smooth.Count;
            if (cnt < 2) return 0f;
            float total = 0f;
            for (int i = 1; i < cnt; i++)
                total += Vector3.Distance(m_smooth[i], m_smooth[i - 1]);
            if (total < 0.5f) return 0f;

            int seg = 0;
            float segStart = 0f;
            float segLen = Vector3.Distance(m_smooth[1], m_smooth[0]);
            float nextS = 0f;
            while (m_samples.Count < 400)
            {
                float target = Mathf.Min(nextS, total);
                while (seg < cnt - 2 && segStart + segLen < target)
                {
                    segStart += segLen;
                    seg++;
                    segLen = Vector3.Distance(m_smooth[seg + 1], m_smooth[seg]);
                }
                float t = segLen > 0.00001f ? Mathf.Clamp01((target - segStart) / segLen) : 0f;
                m_samples.Add(Vector3.Lerp(m_smooth[seg], m_smooth[seg + 1], t));
                m_sampleDist.Add(target);
                if (target >= total - 0.0001f) break;
                nextS += SampleStep;
                if (nextS > total) nextS = total;
            }
            return m_sampleDist[m_sampleDist.Count - 1];
        }

        /// <summary>
        /// Samples the real rendered road surface height under every resampled point. The route's
        /// 3D samples are ~16 m apart, so on crests/dips linear interpolation dips below the road
        /// and the ribbon gets depth-occluded midway. Per-sample conforming keeps the whole strip
        /// just above the asphalt.
        /// </summary>
        private void ConformCurveToSurface(NavRoute r, float curveStart)
        {
            if (r == null || r.SegIds == null) return;
            int pn = r.Path3.Length;
            if (pn == 0 || r.SegIds.Length != pn) return;
            int n = m_samples.Count;
            for (int i = 0; i < n; i++)
            {
                Vector3 s = m_samples[i];
                // Locate the path point that owns this station on the route, then look for the
                // closest lane point only in a local window around it. Starting the search from
                // index 0 used to grab the wrong road segment once the car was far down a route.
                int center;
                if (pn == 1) center = 0;
                else
                {
                    float dExpected = curveStart + m_sampleDist[i];
                    int lo = 1, hi = pn - 1;
                    while (lo < hi)
                    {
                        int mid = (lo + hi) >> 1;
                        if (r.Cum3[mid] < dExpected) lo = mid + 1; else hi = mid;
                    }
                    center = lo;
                }
                int from = Mathf.Max(0, center - 8);
                int to = Mathf.Min(pn - 1, center + 8);

                // Try up to three distinct road segments in the window, nearest first. Right at a
                // node the geometrically nearest path point can belong to the previous segment
                // while the sample already lies on the next segment's mesh, so a single lookup
                // missed the surface for the first few metres past every junction.
                ushort tried0 = 0, tried1 = 0, tried2 = 0; // 0 is the junction sentinel, never a real segment id
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    float best = float.MaxValue;
                    ushort sid = 0;
                    for (int j = from; j <= to; j++)
                    {
                        ushort jid = r.SegIds[j];
                        if (jid == 0 || jid == tried0 || jid == tried1 || jid == tried2) continue;
                        Vector3 q = r.Path3[j];
                        float dx = q.x - s.x, dz = q.z - s.z;
                        float d2 = dx * dx + dz * dz;
                        if (d2 < best) { best = d2; sid = jid; }
                    }
                    if (sid == 0) break;
                    float sy;
                    if (RoadSurface.TrySampleY(sid, s.x, s.z, s.y, s.y + 1.6f, s.y - 1.6f, out sy))
                    {
                        m_samples[i] = new Vector3(s.x, sy, s.z);
                        break;
                    }
                    if (attempt == 0) tried0 = sid;
                    else if (attempt == 1) tried1 = sid;
                    else tried2 = sid;
                }
            }
        }

        private Vector3 TangentAt(int i)
        {
            int n = m_samples.Count;
            Vector3 d;
            if (i <= 0) d = m_samples[1] - m_samples[0];
            else if (i >= n - 1) d = m_samples[n - 1] - m_samples[n - 2];
            else d = m_samples[i + 1] - m_samples[i - 1];
            float m = d.magnitude;
            return m > 0.0001f ? d / m : Vector3.forward;
        }

        /// <summary>Horizontal right-hand vector for a 3D tangent (Unity left-handed: right = (tz, 0, -tx)).</summary>
        private static Vector3 RightOf(Vector3 fwd)
        {
            float l = Mathf.Sqrt(fwd.x * fwd.x + fwd.z * fwd.z);
            if (l < 0.0001f) return Vector3.right;
            return new Vector3(fwd.z / l, 0f, -fwd.x / l);
        }

        /// <summary>Interpolates the resampled curve at an arc-length offset (metres from its start).</summary>
        private bool SampleAt(float s, out Vector3 pos, out Vector3 fwd)
        {
            int n = m_samples.Count;
            pos = Vector3.zero; fwd = Vector3.forward;
            if (n < 2) return false;
            s = Mathf.Clamp(s, 0f, m_curveLen);
            int lo = 1, hi = n - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (m_sampleDist[mid] < s) lo = mid + 1; else hi = mid;
            }
            float d0 = m_sampleDist[lo - 1], d1 = m_sampleDist[lo];
            float t = d1 - d0 > 0.00001f ? Mathf.Clamp01((s - d0) / (d1 - d0)) : 0f;
            pos = Vector3.Lerp(m_samples[lo - 1], m_samples[lo], t);
            Vector3 a = TangentAt(lo - 1), b = TangentAt(lo);
            fwd = Vector3.Lerp(a, b, t);
            float m = fwd.magnitude;
            fwd = m > 0.0001f ? fwd / m : Vector3.forward;
            return true;
        }

        // =================================================================== colours & fades
        private static float Smooth01(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private static float EdgeFade(float s, float total, float fadeIn, float fadeOut)
        {
            float a = 1f;
            if (fadeIn > 0.01f && s < fadeIn) a *= Smooth01(s / fadeIn);
            float rem = total - s;
            if (fadeOut > 0.01f && rem < fadeOut) a *= Smooth01(rem / fadeOut);
            return a;
        }

        /// <summary>0 = route blue, 1 = amber. Ramps in over the 30 m before the next turn, fades back over 6 m after it.</summary>
        private static float TurnFactor(float routeDist, NavTurnEvent turn)
        {
            if (turn.Kind == TurnKind.Continue || turn.Kind == TurnKind.Arrive) return 0f;
            float delta = routeDist - turn.Cum;
            if (delta <= -TurnZoneBefore || delta >= TurnZoneAfter) return 0f;
            if (delta < 0f) return Smooth01(1f + delta / TurnZoneBefore);
            return 1f - Smooth01(delta / TurnZoneAfter);
        }

        // =================================================================== ribbon mesh
        private void BuildRibbon(float startD, float vis)
        {
            int n = m_samples.Count;
            int across = Across.Length;
            for (int i = 0; i < n; i++)
            {
                Vector3 p = m_samples[i];
                Vector3 fwd = TangentAt(i);
                Vector3 right = RightOf(fwd);
                float s = m_sampleDist[i];
                float edge = EdgeFade(s, m_curveLen, FadeInLen, FadeOutLen);
                Color baseCol = Color.Lerp(RouteBlue, TurnAmber, TurnFactor(startD + s, m_turn));
                Vector3 ctr = p + Vector3.up * Lift;
                for (int j = 0; j < across; j++)
                {
                    float prof = AlphaProfile[j];
                    float a = prof * edge * vis;
                    Color c = Color.Lerp(baseCol, Color.white, 0.24f * (prof / PeakAlpha));
                    c.a = a;
                    m_rv.Add(ctr + right * (Across[j] * RibbonHalfWidth));
                    m_rc.Add(c);
                }
                if (i > 0)
                {
                    int a0 = (i - 1) * across, b0 = i * across;
                    for (int j = 0; j < across - 1; j++)
                    {
                        m_rt.Add(a0 + j); m_rt.Add(b0 + j); m_rt.Add(a0 + j + 1);
                        m_rt.Add(a0 + j + 1); m_rt.Add(b0 + j); m_rt.Add(b0 + j + 1);
                    }
                }
            }
        }

        // =================================================================== chevrons
        private void BuildChevrons(float startD, float vis)
        {
            float lo = 1.4f;
            float hi = m_curveLen - 4.8f;
            if (hi <= lo) return;
            // Chevrons live at route distances (m_flow + k * spacing): as m_flow advances they
            // flow toward the destination. Convert route distance -> curve arc position.
            float routeLo = startD + lo;
            float routeHi = startD + hi;
            int k0 = Mathf.FloorToInt((routeLo - m_flow) / ChevronSpacing);
            for (int k = k0; k < k0 + 64; k++)
            {
                float dRoute = m_flow + k * ChevronSpacing;
                if (dRoute > routeHi) break;
                if (dRoute < routeLo) continue;
                float s = dRoute - startD;
                Vector3 p, fwd;
                if (!SampleAt(s, out p, out fwd)) continue;
                float edge = EdgeFade(s, m_curveLen, FadeInLen + 1.2f, FadeOutLen - 2.2f);
                if (edge <= 0.01f) continue;
                Color col = Color.Lerp(RouteBlue, TurnAmber, TurnFactor(dRoute, m_turn));
                col = Color.Lerp(col, Color.white, 0.55f);
                col.a = 0.96f * edge * vis;
                Vector3 right = RightOf(fwd);
                Vector3 ctr = p + Vector3.up * (Lift + 0.018f);
                AddDecalQuad(ctr, right, fwd, ChevronHalfWidth, ChevronHalfLength, ChevU0, ChevU1, col);
            }
        }

        // =================================================================== flowing light shuttles
        private void BuildComets(float startD, float vis, float speedKmh)
        {
            if (m_curveLen < 3f) return;
            float lo = 0.4f;
            float hi = m_curveLen - 1.2f;
            if (hi <= lo) return;

            float speedK = Mathf.Clamp01(Mathf.Abs(speedKmh) / 140f);
            float tailLen = Mathf.Lerp(CometTailLen, CometTailLenFast, speedK);
            float peakAlpha = Mathf.Lerp(CometPeakAlphaSlow, CometPeakAlphaFast, speedK) * vis;
            float routeLo = startD + lo;
            float routeHi = startD + hi;
            int across = CometAcross.Length;

            // Shuttle heads sit at (m_flow + k * CometSpacing); each one trails its tail behind.
            int k0 = Mathf.FloorToInt((routeLo - CometFrontLen - m_flow) / CometSpacing);
            for (int k = k0; k < k0 + 32; k++)
            {
                float dHead = m_flow + k * CometSpacing;
                if (dHead - tailLen > routeHi) break;
                if (dHead + CometFrontLen < routeLo) continue;

                float sHead = dHead - startD;
                float s0 = Mathf.Max(sHead - tailLen, 0.15f);
                float s1 = Mathf.Min(sHead + CometFrontLen, m_curveLen - 0.15f);
                if (s1 - s0 < 0.35f) continue;

                int segs = Mathf.Max(4, Mathf.CeilToInt((s1 - s0) / 0.55f));
                int startVert = m_rv.Count;
                for (int j = 0; j <= segs; j++)
                {
                    float s = Mathf.Lerp(s0, s1, j / (float)segs);
                    float t = s - sHead;
                    float longA;
                    float heat;
                    if (t >= 0f)
                    {
                        // Soft nose ahead of the bright head.
                        longA = 1f - Smooth01(t / CometFrontLen);
                        heat = 1f;
                    }
                    else
                    {
                        // Long, airy tail trailing behind the head: stays visible along most of
                        // its length instead of collapsing into a bright dot at the nose.
                        float u = Mathf.Clamp01(-t / tailLen);
                        float fade = 1f - u;
                        longA = fade * Mathf.Sqrt(fade);
                        heat = Mathf.Clamp01(1f - u / 0.55f); // white-hot near the head, route-tinted behind
                    }
                    longA = Mathf.Clamp01(longA);
                    float edge = EdgeFade(s, m_curveLen, FadeInLen + 0.8f, FadeOutLen - 1.2f);

                    // Taper the shuttle to a slender tip toward the tail end.
                    float widthK = 0.10f + 0.90f * Mathf.Pow(Mathf.Max(0f, longA), 0.62f);
                    float halfW = CometHalfWidth * widthK;
                    Vector3 p, fwd;
                    if (!SampleAt(s, out p, out fwd)) break;
                    Vector3 right = RightOf(fwd);
                    Color baseCol = Color.Lerp(RouteBlue, TurnAmber, TurnFactor(startD + s, m_turn));
                    Color hotCol = Color.Lerp(baseCol, Color.white, 0.84f);
                    Vector3 ctr = p + Vector3.up * (Lift + 0.012f);
                    float a = longA * edge * peakAlpha;

                    for (int jj = 0; jj < across; jj++)
                    {
                        float prof = CometAcrossProfile[jj];
                        float glow = prof * Mathf.Lerp(0.32f, 1f, heat);
                        Color c = Color.Lerp(baseCol, hotCol, glow);
                        c.a = a * prof;
                        m_rv.Add(ctr + right * (CometAcross[jj] * halfW));
                        m_rc.Add(c);
                    }
                    if (j > 0)
                    {
                        int a0 = startVert + (j - 1) * across;
                        int b0 = startVert + j * across;
                        for (int jj = 0; jj < across - 1; jj++)
                        {
                            m_rt.Add(a0 + jj); m_rt.Add(b0 + jj); m_rt.Add(a0 + jj + 1);
                            m_rt.Add(a0 + jj + 1); m_rt.Add(b0 + jj); m_rt.Add(b0 + jj + 1);
                        }
                    }
                }
            }
        }

        // =================================================================== destination halo
        private void BuildHalo(NavRoute route, Vector3 vehiclePos, float opacity)
        {
            Vector3 dpos = route.DestPos3;
            if (float.IsNaN(dpos.x) || float.IsNaN(dpos.y) || float.IsNaN(dpos.z)) return;
            float dx = vehiclePos.x - dpos.x, dz = vehiclePos.z - dpos.z;
            float dist = Mathf.Sqrt(dx * dx + dz * dz);
            if (dist > HaloVisibleDist) return;
            float fade = Smooth01(Mathf.Clamp01((HaloVisibleDist - dist) / HaloFadeSpan));
            if (fade <= 0.01f) return;

            // Align the halo plane with the destination's road direction (handles ramps/slopes).
            Vector3 near = SamplePath(route, Mathf.Max(0f, route.Length - 3f));
            Vector3 fwd = dpos - near;
            float fm = Mathf.Sqrt(fwd.x * fwd.x + fwd.y * fwd.y + fwd.z * fwd.z);
            fwd = fm > 0.001f ? fwd / fm : Vector3.forward;
            Vector3 right = RightOf(fwd);
            Vector3 ctr = dpos + Vector3.up * (Lift + 0.022f);

            Color amber = Color.Lerp(TurnAmber, Color.white, 0.10f);

            // steady pulsing ring + soft centre dot
            float pulse = 0.5f + 0.5f * Mathf.Sin(m_haloTime * 2.3f);
            float baseHalf = HaloBaseHalf * (0.93f + 0.09f * pulse);
            Color c0 = amber;
            c0.a = (0.78f + 0.16f * pulse) * fade * opacity;
            AddDecalQuad(ctr, right, fwd, baseHalf, baseHalf, HaloU0, HaloU1, c0);

            // two staggered expanding ripples
            for (int i = 0; i < 2; i++)
            {
                float t = Mathf.Repeat(m_haloTime / HaloRipplePeriod + i * 0.5f, 1f);
                float half = Mathf.Lerp(HaloRippleMinHalf, HaloRippleMaxHalf, t);
                Color cr = amber;
                float f = 1f - t;
                cr.a = f * f * 0.50f * fade * opacity;
                if (cr.a > 0.01f)
                    AddDecalQuad(ctr, right, fwd, half, half, HaloU0, HaloU1, cr);
            }
        }

        private void AddDecalQuad(Vector3 center, Vector3 right, Vector3 fwd, float halfW, float halfL, float u0, float u1, Color col)
        {
            int b = m_dv.Count;
            Vector3 r = right * halfW;
            Vector3 f = fwd * halfL;
            m_dv.Add(center - r - f);
            m_dv.Add(center + r - f);
            m_dv.Add(center + r + f);
            m_dv.Add(center - r + f);
            m_dc.Add(col); m_dc.Add(col); m_dc.Add(col); m_dc.Add(col);
            m_duv.Add(new Vector2(u0, 0f));
            m_duv.Add(new Vector2(u1, 0f));
            m_duv.Add(new Vector2(u1, 1f));
            m_duv.Add(new Vector2(u0, 1f));
            m_dt.Add(b); m_dt.Add(b + 2); m_dt.Add(b + 1);
            m_dt.Add(b); m_dt.Add(b + 3); m_dt.Add(b + 2);
        }

        // =================================================================== mesh + material setup
        private void Upload(Mesh mesh, List<Vector3> verts, List<Color> cols, List<Vector2> uvs, List<int> tris)
        {
            mesh.Clear();
            mesh.SetVertices(verts);
            mesh.SetColors(cols);
            if (uvs != null) mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            Vector3 mn = verts[0], mx = verts[0];
            for (int i = 1; i < verts.Count; i++)
            {
                Vector3 p = verts[i];
                if (p.x < mn.x) mn.x = p.x; if (p.x > mx.x) mx.x = p.x;
                if (p.y < mn.y) mn.y = p.y; if (p.y > mx.y) mx.y = p.y;
                if (p.z < mn.z) mn.z = p.z; if (p.z > mx.z) mx.z = p.z;
            }
            Bounds b = new Bounds();
            b.SetMinMax(mn - new Vector3(1.5f, 1.5f, 1.5f), mx + new Vector3(1.5f, 1.5f, 1.5f));
            mesh.bounds = b;
        }

        private void EnsureInit()
        {
            if (m_initTried) return;
            m_initTried = true;
            try
            {
                Shader sh = null;
                string[] candidates = new string[]
                {
                    "Sprites/Default",
                    "Legacy Shaders/Particles/Alpha Blended",
                    "Unlit/Transparent",
                    "UI/Default"
                };
                for (int i = 0; i < candidates.Length && sh == null; i++)
                    sh = Shader.Find(candidates[i]);
                if (sh == null)
                {
                    CHLog.Warn("3D guide skipped: no unlit transparent shader available.");
                    return;
                }

                m_texWhite = MakeWhiteTexture();
                m_texAtlas = MakeAtlasTexture();

                m_matRibbon = new Material(sh);
                m_matRibbon.name = "CityHorizonGuideRibbon";
                if (m_matRibbon.HasProperty("_MainTex")) m_matRibbon.mainTexture = m_texWhite;
                if (m_matRibbon.HasProperty("_Color")) m_matRibbon.SetColor("_Color", Color.white);
                m_matRibbon.renderQueue = 3120;

                m_matDecal = new Material(sh);
                m_matDecal.name = "CityHorizonGuideDecal";
                if (m_matDecal.HasProperty("_MainTex")) m_matDecal.mainTexture = m_texAtlas;
                if (m_matDecal.HasProperty("_Color")) m_matDecal.SetColor("_Color", Color.white);
                m_matDecal.renderQueue = 3125;

                m_meshRibbon = new Mesh();
                m_meshRibbon.name = "CityHorizonGuideRibbon";
                m_meshRibbon.MarkDynamic();
                m_meshDecal = new Mesh();
                m_meshDecal.name = "CityHorizonGuideDecal";
                m_meshDecal.MarkDynamic();

                m_ready = true;
                CHLog.Info("3D guide renderer ready: shader=" + sh.name + " atlas=" + m_texAtlas.width + "x" + m_texAtlas.height);
            }
            catch (Exception e)
            {
                m_ready = false;
                CHLog.Warn("3D guide setup failed: " + e.Message);
            }
        }

        private static Texture2D MakeWhiteTexture()
        {
            Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            t.name = "CityHorizonGuideWhite";
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color[] px = new Color[4];
            for (int i = 0; i < 4; i++) px[i] = Color.white;
            t.SetPixels(px);
            t.Apply(false, false);
            return t;
        }

        private static Texture2D MakeAtlasTexture()
        {
            const int W = 256, H = 128;
            Color[] px = new Color[W * H];
            for (int y = 0; y < H; y++)
            {
                float v = (y + 0.5f) / 64f - 1f;
                for (int x = 0; x < W; x++)
                {
                    float a;
                    if (x < 128)
                    {
                        float u = (x + 0.5f) / 64f - 1f;
                        a = ChevronAlpha(u, v);
                    }
                    else
                    {
                        float u = (x + 0.5f - 128f) / 64f - 1f;
                        a = HaloAlpha(u, v);
                    }
                    px[y * W + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
                }
            }
            Texture2D t = new Texture2D(W, H, TextureFormat.RGBA32, false);
            t.name = "CityHorizonGuideAtlas";
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            t.SetPixels(px);
            t.Apply(false, false);
            return t;
        }

        private static float BorderFade(float u, float v)
        {
            float m = Mathf.Min(Mathf.Min(u + 1f, 1f - u), Mathf.Min(v + 1f, 1f - v));
            return Smooth01(m / 0.14f);
        }

        private static float DistSeg2(float px, float py, float ax, float ay, float bx, float by)
        {
            float vx = bx - ax, vy = by - ay;
            float wx = px - ax, wy = py - ay;
            float len2 = vx * vx + vy * vy;
            float t = len2 > 0.00001f ? Mathf.Clamp01((wx * vx + wy * vy) / len2) : 0f;
            float dx = px - (ax + vx * t), dy = py - (ay + vy * t);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>Chevron "∧" pointing toward +v (forward), crisp core + soft glow.</summary>
        private static float ChevronAlpha(float u, float v)
        {
            float d1 = DistSeg2(u, v, -0.60f, -0.42f, 0f, 0.50f);
            float d2 = DistSeg2(u, v, 0f, 0.50f, 0.60f, -0.42f);
            float d = Mathf.Min(d1, d2);
            float core = 1f - Smooth01((d - 0.084f) / 0.082f);
            float glow = Mathf.Exp(-(d / 0.21f) * (d / 0.21f)) * 0.38f;
            float edge = BorderFade(u, v);
            return Mathf.Clamp01((core + glow) * edge);
        }

        /// <summary>Destination halo: soft ring + glow + gentle centre dot (no hard pixel edges).</summary>
        private static float HaloAlpha(float u, float v)
        {
            float r = Mathf.Sqrt(u * u + v * v);
            float dr = r - 0.58f;
            float ring = Mathf.Exp(-(dr / 0.065f) * (dr / 0.065f));
            float glow = Mathf.Exp(-(dr / 0.16f) * (dr / 0.16f)) * 0.30f;
            float dot = Mathf.Exp(-(r / 0.15f) * (r / 0.15f)) * 0.55f;
            float wash = Mathf.Clamp01(1f - r / 0.58f) * 0.085f;
            float outer = 1f - Smooth01((r - 0.78f) / 0.14f);
            float edge = BorderFade(u, v);
            return Mathf.Clamp01((ring * 0.95f + glow + dot + wash) * outer * edge);
        }

        public void Dispose()
        {
            try
            {
                if (m_meshRibbon != null) UnityEngine.Object.Destroy(m_meshRibbon);
                if (m_meshDecal != null) UnityEngine.Object.Destroy(m_meshDecal);
                if (m_matRibbon != null) UnityEngine.Object.Destroy(m_matRibbon);
                if (m_matDecal != null) UnityEngine.Object.Destroy(m_matDecal);
                if (m_texWhite != null) UnityEngine.Object.Destroy(m_texWhite);
                if (m_texAtlas != null) UnityEngine.Object.Destroy(m_texAtlas);
            }
            catch { }
            m_meshRibbon = null; m_meshDecal = null;
            m_matRibbon = null; m_matDecal = null;
            m_texWhite = null; m_texAtlas = null;
            m_ready = false;
            m_initTried = false;
        }
    }
}