using System;
using System.Collections.Generic;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Finds road-side street lamps near the vehicle at night so the cockpit can pick up a
    /// small, colour-matched lift from them.
    ///
    /// CS1 does not keep a list of placed street lamps: they are generated procedurally from
    /// lane prop templates (NetLane.RenderInstance) and their light effects are batched into
    /// the renderer. Rather than touching the renderer or scene lights, this samples nearby
    /// road segments at 15 Hz, with a 1.5 m movement trigger so fast driving does not wait
    /// out the full interval, and replays the same lane-prop placement rules (repeat distance,
    /// lateral offset, corner-angle munge and local effect offset) for lane props that carry a
    /// LightEffect. Only segments whose AABB is near the camera are entered; their lamp
    /// profile (colour) is cached per prop prefab on first use.
    /// </summary>
    internal static class StreetLampSampler
    {
        // Influence radius around the camera. Street lamp bulbs sit ~7-9 m above the road,
        // so a 28 m radius covers roughly the illuminated sidewalk/kerb area without making
        // the whole cabin glow from lamps on a parallel street.
        private const float LampRadius = 28f;
        private const float LampFullRadius = 5f;

        // Extra horizontal slack for the segment AABB reject, covering lane-prop lateral
        // offsets and light-effect offsets outside the road mesh bounds.
        private const float SegmentBoundsMargin = 24f;

        // Responsive enough to follow lamp pools at city speeds; the movement trigger below
        // shortens the interval on fast roads, capped at ~25 Hz so extreme speeds do not scan
        // every frame. When parked or nearly stationary the scan drops to 4 Hz, which cuts
        // idle/paused CPU cost without affecting night-time cockpit lighting.
        private const float QueryInterval = 1f / 15f;
        private const float IdleQueryInterval = 0.25f;
        private const float QueryMinInterval = 0.04f;
        private const float QueryMoveSqr = 1.5f * 1.5f;
        private const float QueryMovingEpsSqr = 0.1f * 0.1f;

        private static readonly Color s_fallbackLampColor = new Color(1f, 0.86f, 0.68f, 1f);

        private sealed class LampProfile
        {
            public LampLight[] Lights;
        }

        private struct LampLight
        {
            public Vector3 LocalOffset;
            public Color Color;
        }

        private static readonly Dictionary<PropInfo, LampProfile> s_profiles =
            new Dictionary<PropInfo, LampProfile>();

        private static bool s_hasSample;
        private static float s_nextQueryTime;
        private static float s_lastQueryTime;
        private static Vector3 s_queryPos;
        private static float s_lastWeight;
        private static Color s_lastColor = Color.white;

        private static float s_accWeight;
        private static float s_accR;
        private static float s_accG;
        private static float s_accB;

        public static void Reset()
        {
            s_profiles.Clear();
            s_hasSample = false;
            s_nextQueryTime = 0f;
            s_lastQueryTime = 0f;
            s_queryPos = Vector3.zero;
            s_lastWeight = 0f;
            s_lastColor = Color.white;
        }

        /// <summary>
        /// Returns a 0..1 proximity weight for nearby street lamps and their averaged,
        /// normalised light colour. Results are refreshed at 15 Hz (sooner after moving
        /// 1.5 m, or at 4 Hz when stationary) and cached in between.
        /// </summary>
        public static void Sample(Vector3 cameraWorldPos, out float weight, out Color color)
        {
            float now = Time.unscaledTime;
            float moveSqr = s_hasSample
                ? (cameraWorldPos - s_queryPos).sqrMagnitude : float.MaxValue;
            float sinceQuery = now - s_lastQueryTime;
            bool moving = moveSqr > QueryMovingEpsSqr;
            bool movedFar = moveSqr > QueryMoveSqr;
            bool due = now >= s_nextQueryTime && (moving || sinceQuery >= IdleQueryInterval);
            if (!s_hasSample || due || (movedFar && sinceQuery >= QueryMinInterval))
            {
                s_nextQueryTime = now + QueryInterval;
                s_lastQueryTime = now;
                s_queryPos = cameraWorldPos;
                s_lastWeight = Scan(cameraWorldPos, out s_lastColor);
                s_hasSample = true;
            }
            weight = s_lastWeight;
            color = s_lastColor;
        }

        private static float Scan(Vector3 cameraWorldPos, out Color averageColor)
        {
            averageColor = Color.white;
            s_accWeight = 0f;
            s_accR = 0f;
            s_accG = 0f;
            s_accB = 0f;
            s_accCamera = cameraWorldPos;

            try
            {
                NetManager nm = NetManager.instance;
                if (nm == null) return 0f;
                NetSegment[] segments = nm.m_segments.m_buffer;
                if (segments == null || segments.Length == 0) return 0f;

                // A straight pass over the segment slots is cheap at 15 Hz (~65k flag reads)
                // and, unlike the midpoint grid, never misses a long road/bridge whose
                // midpoint cell lies far from the camera even though its lane props are near.
                float reach = LampRadius + SegmentBoundsMargin;
                float reachSqr = reach * reach;
                float cx = cameraWorldPos.x;
                float cz = cameraWorldPos.z;
                for (int i = 1; i < segments.Length; i++)
                {
                    NetSegment.Flags flags = segments[i].m_flags;
                    if ((flags & NetSegment.Flags.Created) == 0) continue;
                    if ((flags & (NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed)) != 0) continue;
                    Vector3 mn = segments[i].m_bounds.min;
                    Vector3 mx = segments[i].m_bounds.max;
                    float bx = cx < mn.x ? mn.x - cx : (cx > mx.x ? cx - mx.x : 0f);
                    float bz = cz < mn.z ? mn.z - cz : (cz > mx.z ? cz - mx.z : 0f);
                    if (bx * bx + bz * bz > reachSqr) continue;
                    EvaluateSegment(nm, (ushort)i, cameraWorldPos);
                }

                float total = s_accWeight;
                if (total <= 0.0001f) return 0f;
                float inv = 1f / total;
                averageColor = new Color(
                    Mathf.Clamp01(s_accR * inv),
                    Mathf.Clamp01(s_accG * inv),
                    Mathf.Clamp01(s_accB * inv),
                    1f);
                return Mathf.Clamp01(total);
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("StreetLampSampler.Scan", e);
                return 0f;
            }
        }

        private static void EvaluateSegment(NetManager nm, ushort segmentId, Vector3 cameraWorldPos)
        {
            try
            {
                NetSegment seg = nm.m_segments.m_buffer[segmentId];
                NetSegment.Flags segFlags = seg.m_flags;
                if ((segFlags & NetSegment.Flags.Created) == 0) return;
                if ((segFlags & (NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed)) != 0) return;
                if (seg.m_lanes == 0) return;

                NetInfo info = seg.Info;
                if (info == null || info.m_lanes == null || info.m_lanes.Length == 0) return;

                NetNode startNode = nm.m_nodes.m_buffer[seg.m_startNode];
                NetNode endNode = nm.m_nodes.m_buffer[seg.m_endNode];
                if ((startNode.m_flags & NetNode.Flags.Deleted) != 0 ||
                    (endNode.m_flags & NetNode.Flags.Deleted) != 0) return;
                if ((startNode.m_flags & NetNode.Flags.Underground) != 0 &&
                    (endNode.m_flags & NetNode.Flags.Underground) != 0) return;

                // The exact lamp positions are distance-filtered in AddLamp; no chord reject
                // is needed here (a curved lane's chord can be far from the actual lane).
                bool invert = (segFlags & NetSegment.Flags.Invert) != 0;
                if (info.m_netAI != null)
                {
                    try { invert = info.m_netAI.ShowLanesInverted(ref seg); }
                    catch { }
                }
                NetNode.FlagsLong segStartFlags;
                NetNode.FlagsLong segEndFlags;
                if (invert)
                {
                    segStartFlags = NetNode.GetFlags(endNode.m_flags, endNode.m_flags2);
                    segEndFlags = NetNode.GetFlags(startNode.m_flags, startNode.m_flags2);
                }
                else
                {
                    segStartFlags = NetNode.GetFlags(startNode.m_flags, startNode.m_flags2);
                    segEndFlags = NetNode.GetFlags(endNode.m_flags, endNode.m_flags2);
                }
                float startAngle = (float)(int)seg.m_cornerAngleStart * (Mathf.PI / 128f);
                float endAngle = (float)(int)seg.m_cornerAngleEnd * (Mathf.PI / 128f);

                uint laneId = seg.m_lanes;
                int laneIndex = 0;
                while (laneId != 0 && laneIndex < info.m_lanes.Length)
                {
                    NetInfo.Lane laneInfo = info.m_lanes[laneIndex];
                    NetLane lane = nm.m_lanes.m_buffer[laneId];
                    if (laneInfo != null && laneInfo.m_laneProps != null && laneInfo.m_laneProps.m_props != null)
                    {
                        EvaluateLane(laneId, lane, laneInfo, invert, segStartFlags, segEndFlags,
                            startAngle, endAngle, cameraWorldPos);
                    }
                    laneId = lane.m_nextLane;
                    laneIndex++;
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("StreetLampSampler.EvaluateSegment", e);
            }
        }

        private static void EvaluateLane(uint laneId, NetLane lane, NetInfo.Lane laneInfo,
            bool invert, NetNode.FlagsLong segStartFlags, NetNode.FlagsLong segEndFlags,
            float startAngle, float endAngle, Vector3 cameraWorldPos)
        {
            try
            {
                NetLaneProps.Prop[] props = laneInfo.m_laneProps.m_props;
                if (props == null || props.Length == 0) return;

                // Same direction / inversion handling as NetLane.RenderInstance.
                bool flag = (laneInfo.m_finalDirection & NetInfo.Direction.Both) == NetInfo.Direction.Backward
                    || (laneInfo.m_finalDirection & NetInfo.Direction.AvoidBoth) == NetInfo.Direction.AvoidForward;
                bool flag2 = flag != invert;
                NetNode.FlagsLong startFlags = segStartFlags;
                NetNode.FlagsLong endFlags = segEndFlags;
                if (flag)
                {
                    NetNode.FlagsLong tmp = startFlags;
                    startFlags = endFlags;
                    endFlags = tmp;
                }
                NetLane.Flags laneFlags = (NetLane.Flags)lane.m_flags;

                for (int i = 0; i < props.Length; i++)
                {
                    NetLaneProps.Prop prop = props[i];
                    if (prop == null) continue;
                    if (lane.m_length < prop.m_minLength) continue;

                    PropInfo propInfo = prop.m_finalProp;
                    if (propInfo == null) propInfo = prop.m_prop;
                    if (propInfo == null) continue;
                    if (propInfo.m_effects == null || propInfo.m_effects.Length == 0) continue;

                    LampProfile profile = GetProfile(propInfo);
                    if (profile == null || profile.Lights == null || profile.Lights.Length == 0) continue;

                    if (!prop.CheckFlags(laneFlags, startFlags, endFlags)) continue;
                    if (prop.m_probability <= 0) continue;
                    // The game rolls probability per placed item with a sequential randomiser that
                    // also drives variation/color picks. For ambient light sampling, weighting the
                    // expected lamp density is smoother and needs no per-item RNG replay.
                    float density = prop.m_probability >= 100 ? 1f : Mathf.Clamp01(prop.m_probability / 100f);

                    int count = 2;
                    if (prop.m_repeatDistance > 1f)
                        count *= Mathf.Max(1, Mathf.RoundToInt(lane.m_length / prop.m_repeatDistance));

                    float baseT = prop.m_segmentOffset * 0.5f;
                    if (lane.m_length != 0f)
                        baseT = Mathf.Clamp(baseT + prop.m_position.z / lane.m_length, -0.5f, 0.5f);
                    if (flag2) baseT = -baseT;

                    for (int j = 1; j <= count; j += 2)
                    {
                        float t = Mathf.Clamp01(baseT + (float)j / (float)count);
                        Vector3 pos = lane.m_bezier.Position(t);
                        Vector3 tangent = lane.m_bezier.Tangent(t);
                        if (flag2) tangent = -tangent;
                        tangent.y = 0f;
                        if (tangent.sqrMagnitude < 1e-8f) continue;
                        if (prop.m_position.x != 0f)
                        {
                            tangent.Normalize();
                            pos.x += tangent.z * prop.m_position.x;
                            pos.z -= tangent.x * prop.m_position.x;
                        }

                        float yaw = Mathf.Atan2(tangent.x, -tangent.z);
                        if (prop.m_cornerAngle != 0f || prop.m_position.x != 0f)
                        {
                            float diff = endAngle - startAngle;
                            if (diff > Mathf.PI) diff -= Mathf.PI * 2f;
                            if (diff < -Mathf.PI) diff += Mathf.PI * 2f;
                            float interpAngle = startAngle + diff * t;
                            float delta = interpAngle - yaw;
                            if (delta > Mathf.PI) delta -= Mathf.PI * 2f;
                            if (delta < -Mathf.PI) delta += Mathf.PI * 2f;
                            yaw += delta * prop.m_cornerAngle;
                            if (delta != 0f && prop.m_position.x != 0f)
                            {
                                float tan = Mathf.Tan(delta);
                                pos.x += tangent.x * tan * prop.m_position.x;
                                pos.z += tangent.z * tan * prop.m_position.x;
                            }
                        }
                        pos.y += prop.m_position.y;

                        yaw += prop.m_angle * 0.01745329252f;
                        float cos = Mathf.Cos(yaw);
                        float sin = Mathf.Sin(yaw);

                        for (int k = 0; k < profile.Lights.Length; k++)
                        {
                            LampLight light = profile.Lights[k];
                            Vector3 local = light.LocalOffset;
                            Vector3 lampPos = new Vector3(
                                pos.x + local.x * cos + local.z * sin,
                                pos.y + local.y,
                                pos.z - local.x * sin + local.z * cos);
                            AddLamp(lampPos, light.Color, density);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("StreetLampSampler.EvaluateLane", e);
            }
        }

        private static void AddLamp(Vector3 lampPos, Color color, float density)
        {
            float dx = lampPos.x - s_accCamera.x;
            float dy = lampPos.y - s_accCamera.y;
            float dz = lampPos.z - s_accCamera.z;
            float d2 = dx * dx + dy * dy + dz * dz;
            if (d2 >= LampRadius * LampRadius) return;

            float d = Mathf.Sqrt(d2);
            float t = 1f - Mathf.InverseLerp(LampFullRadius, LampRadius, d);
            if (t <= 0f) return;
            float w = t * t * (3f - 2f * t) * density;
            s_accWeight += w;
            s_accR += color.r * w;
            s_accG += color.g * w;
            s_accB += color.b * w;
        }

        private static Vector3 s_accCamera;

        private static LampProfile GetProfile(PropInfo info)
        {
            LampProfile profile;
            if (s_profiles.TryGetValue(info, out profile)) return profile;

            try
            {
                PropInfo.Effect[] effects = info.m_effects;
                if (effects == null || effects.Length == 0)
                {
                    s_profiles[info] = null;
                    return null;
                }

                List<LampLight> lights = null;
                for (int i = 0; i < effects.Length; i++)
                {
                    PropInfo.Effect effect = effects[i];
                    LightEffect lightEffect = effect.m_effect as LightEffect;
                    if (lightEffect == null) continue;
                    // Blinking effects are emergency / warning fixtures rather than street lamps.
                    if (lightEffect.m_blinkType != LightEffect.BlinkType.None) continue;
                    if (lightEffect.m_positionIndex >= 0) continue;

                    Color color = ReadLampColor(lightEffect);
                    if (lights == null) lights = new List<LampLight>(2);
                    LampLight lamp;
                    lamp.LocalOffset = effect.m_position;
                    lamp.Color = color;
                    lights.Add(lamp);
                }

                if (lights != null && lights.Count > 0)
                {
                    profile = new LampProfile();
                    profile.Lights = lights.ToArray();
                }
                else
                {
                    profile = null;
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("StreetLampSampler.GetProfile", e);
                profile = null;
            }

            s_profiles[info] = profile;
            return profile;
        }

        private static Color ReadLampColor(LightEffect lightEffect)
        {
            try
            {
                Light light = lightEffect.GetComponent<Light>();
                if (light != null)
                {
                    Color c = light.color;
                    float max = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                    if (max > 0.05f && !float.IsNaN(max))
                    {
                        c.r /= max;
                        c.g /= max;
                        c.b /= max;
                        // Keep only a gentle hue shift on the cabin so warm sodium and cool
                        // LED lamps read differently without dyeing the interior.
                        c = Color.Lerp(Color.white, c, 0.6f);
                        c.a = 1f;
                        return c;
                    }
                }
            }
            catch { }
            return s_fallbackLampColor;
        }
    }
}
