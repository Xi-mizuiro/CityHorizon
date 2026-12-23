using System;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    public static class GameBridge
    {
        // Helper subclass just to reach ToolBase's protected static RayCast without instantiating anything.
        private class RayHelper : ToolBase
        {
            public static bool Cast(ToolBase.RaycastInput input, out ToolBase.RaycastOutput output)
            {
                return RayCast(input, out output);
            }
        }

        private static ToolBase.RaycastService RoadService()
        {
            return new ToolBase.RaycastService(ItemClass.Service.Road, ItemClass.SubService.None, ItemClass.Layer.Default);
        }

        private static ToolBase.RaycastService NoneService()
        {
            return new ToolBase.RaycastService(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Layer.Default);
        }

        private static ToolBase.RaycastService AllLayersService()
        {
            return new ToolBase.RaycastService(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Layer.None);
        }

        public static float SampleGroundY(float x, float z, float referenceY, out bool onRoad)
        {
            onRoad = false;
            float roadY;
            if (TrySampleRoadY(x, z, referenceY, out roadY))
            {
                onRoad = true;
                return roadY;
            }
            try
            {
                TerrainManager tm = Singleton<TerrainManager>.instance;
                if (tm != null)
                {
                    // The Vector3 overload converts world XZ into the terrain's internal 4x grid + offset;
                    // the float overload expects internal detail coordinates and would return garbage for world XZ.
                    return tm.SampleDetailHeightSmooth(new Vector3(x, 0f, z));
                }
            }
            catch { }
            return referenceY;
        }

        public static bool TrySampleRoadY(float x, float z, float referenceY, out float roadY)
        {
            roadY = referenceY;
            try
            {
                ToolBase.RaycastInput input = new ToolBase.RaycastInput(new Ray(new Vector3(x, referenceY + 1.25f, z), Vector3.down), 12f);
                input.m_ignoreTerrain = true;
                input.m_netService = RoadService();
                input.m_netService2 = new ToolBase.RaycastService(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Layer.Default);
                input.m_ignoreNodeFlags = NetNode.Flags.Deleted | NetNode.Flags.Collapsed;
                input.m_ignoreSegmentFlags = NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed | NetSegment.Flags.Flooded;

                ToolBase.RaycastOutput output;
                if (RayHelper.Cast(input, out output))
                {
                    if (output.m_netSegment != 0 || output.m_netNode != 0)
                    {
                        float y = output.m_hitPos.y;
                        if (y > referenceY - 11.5f && y < referenceY + 2.2f)
                        {
                            roadY = y;
                            return true;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                CHLog.Error("Road ground sampling failed", e);
            }
            return false;
        }

        public static void BuildGroundInfo(PlayerVehicle v, GroundInfo info)
        {
            if (v == null || info == null) return;
            float refY = v.Position.y;
            for (int i = 0; i < 4; i++)
            {
                float x, z;
                v.GetWheelXZ(i, out x, out z);
                bool road;
                float y = SampleGroundY(x, z, refY, out road);
                info.WheelY[i] = y;
                info.WheelOnRoad[i] = road;
            }
            float cx, cz;
            v.GetCenterXZ(out cx, out cz);
            bool centerRoad;
            info.CenterY = SampleGroundY(cx, cz, refY, out centerRoad);
            info.CenterOnRoad = centerRoad;

            // Slope normal from the four wheel samples
            Vector3 fwdH = v.Rotation * Vector3.forward;
            fwdH.y = 0f;
            if (fwdH.sqrMagnitude < 0.0001f) fwdH = Vector3.forward;
            fwdH.Normalize();
            Vector3 rightH = Vector3.Cross(Vector3.up, fwdH);

            float frontAvg = (info.WheelY[0] + info.WheelY[1]) * 0.5f;
            float rearAvg = (info.WheelY[2] + info.WheelY[3]) * 0.5f;
            float rightAvg = (info.WheelY[1] + info.WheelY[3]) * 0.5f;
            float leftAvg = (info.WheelY[0] + info.WheelY[2]) * 0.5f;
            float slopeF = Mathf.Clamp((frontAvg - rearAvg) / Mathf.Max(0.6f, v.Spec.WheelBase), -1.2f, 1.2f);
            float slopeR = Mathf.Clamp((rightAvg - leftAvg) / Mathf.Max(0.5f, v.Spec.Track), -1.2f, 1.2f);

            Vector3 n = Vector3.up - fwdH * slopeF - rightH * slopeR;
            if (n.sqrMagnitude < 0.01f) n = Vector3.up;
            n.Normalize();
            if (n.y < 0.25f) n = Vector3.up;
            info.Normal = n;
        }

        public static void ScanObstacles(PlayerVehicle v, ModSettings s, ObstacleScan scan, float dt)
        {
            if (v == null || s == null || scan == null) return;
            scan.Enabled = s.CollisionEnabled;
            if (!scan.Enabled)
            {
                for (int i = 0; i < 4; i++) scan.Hit[i] = false;
                return;
            }

            float probeH = v.ProbeHeight;
            scan.Origin = v.Position + v.Rotation * new Vector3(0f, probeH, 0f);
            float moveDist = v.Velocity.magnitude * Mathf.Clamp(dt, 0.008f, 0.06f);
            scan.Generation++;

            for (int i = 0; i < 4; i++)
            {
                Vector3 originIgnored, dir;
                float reach;
                v.GetProbeRay(i, out originIgnored, out dir, out reach);
                scan.Dirs[i] = dir;
                scan.Reaches[i] = reach;
                scan.Hit[i] = false;
                scan.Distance[i] = 0f;

                float length = reach + moveDist + 0.8f;
                try
                {
                    ToolBase.RaycastInput input = new ToolBase.RaycastInput(new Ray(scan.Origin, dir), length);
                    input.m_ignoreTerrain = true;
                    input.m_netService = NoneService();
                    input.m_netService2 = NoneService();

                    // Buildings (all services / layers)
                    input.m_buildingService = AllLayersService();
                    input.m_ignoreBuildingFlags = Building.Flags.Deleted;

                    // Vehicles + parked vehicles
                    input.m_ignoreVehicleFlags = Vehicle.Flags.Deleted | Vehicle.Flags.Underground | Vehicle.Flags.InsideBuilding;
                    input.m_ignoreParkedVehicleFlags = VehicleParked.Flags.Deleted;

                    // Pedestrians (optional)
                    if (s.CollidePedestrians)
                    {
                        input.m_ignoreCitizenFlags = CitizenInstance.Flags.Deleted | CitizenInstance.Flags.Underground | CitizenInstance.Flags.InsideBuilding;
                    }

                    ToolBase.RaycastOutput output;
                    if (RayHelper.Cast(input, out output))
                    {
                        float d = Vector3.Dot(output.m_hitPos - scan.Origin, dir);
                        if (d > 0.01f && d < length)
                        {
                            scan.Hit[i] = true;
                            scan.Distance[i] = d;
                        }
                    }
                }
                catch (Exception e)
                {
                    CHLog.Error("Obstacle raycast failed", e);
                }
            }
        }

        public static Transform CreateVehicleVisual(VehicleSpec spec, Transform root)
        {
            if (spec == null || root == null || spec.Info == null || spec.Info.m_mesh == null)
                return null;
            try
            {
                // The actual drawing is done by VehicleMeshRenderer with the game's vehicle shader parameters.
                GameObject body = new GameObject("Body");
                body.transform.SetParent(root, false);
                body.layer = root.gameObject.layer;
                return body.transform;
            }
            catch (Exception e)
            {
                CHLog.Error("CreateVehicleVisual failed", e);
                return null;
            }
        }

        /// <summary>
        /// Returns the surface point where a vehicle should be summoned: the highest road below cameraY
        /// that is not underground (searching nearby rings if the camera target is not on a road),
        /// otherwise the terrain height. roadForward follows the road segment when on a road.
        /// </summary>
        /// Finds where the screen center ray hits the terrain. Works at street level and in the
        /// zoomed-out map view, where the camera sits far outside the city and looks diagonally at it.
        public static Vector3 GetViewGroundPoint(Camera cam, float fallbackY)
        {
            if (cam == null) return new Vector3(0f, fallbackY, 0f);
            Vector3 o = cam.transform.position;
            Vector3 d = cam.transform.forward;
            if (d.y > -0.02f) d = Vector3.down; // looking at the sky: fall back to straight down
            TerrainManager tm = null;
            try { tm = Singleton<TerrainManager>.instance; } catch { }
            if (tm == null) return new Vector3(o.x, fallbackY, o.z);

            float tPrev = 0f;
            float t = 10f;
            bool found = false;
            for (int i = 0; i < 160 && t < 8000f; i++)
            {
                Vector3 p = o + d * t;
                float gy;
                try { gy = tm.SampleDetailHeightSmooth(new Vector3(p.x, 0f, p.z)); } catch { gy = fallbackY; }
                if (p.y <= gy) { found = true; break; }
                tPrev = t;
                float dy = p.y - gy;
                t += Mathf.Clamp(dy * 0.75f, 4f, 250f);
            }
            if (!found) return new Vector3(o.x + d.x * t, fallbackY, o.z + d.z * t);

            // Bisect the last step for a clean hit point
            float lo = tPrev, hi = t;
            for (int i = 0; i < 12; i++)
            {
                float mid = (lo + hi) * 0.5f;
                Vector3 p = o + d * mid;
                float gy;
                try { gy = tm.SampleDetailHeightSmooth(new Vector3(p.x, 0f, p.z)); } catch { gy = fallbackY; }
                if (p.y <= gy) hi = mid; else lo = mid;
            }
            return o + d * hi;
        }

        public static Vector3 FindSpawnPosition(float x, float z, float cameraY, Vector3 preferredForward, out bool onRoad, out Vector3 roadForward)
        {
            onRoad = false;
            roadForward = preferredForward;
            float terrainY = 0f;
            try
            {
                TerrainManager tm = Singleton<TerrainManager>.instance;
                if (tm != null) terrainY = tm.SampleDetailHeightSmooth(new Vector3(x, 0f, z));
            }
            catch { terrainY = 0f; }

            float topY = Mathf.Max(cameraY + 5f, terrainY + 30f);
            Vector3 hit, dir;
            // 1) exact point under the camera target first
            if (RaycastRoadDown(x, z, topY, terrainY, preferredForward, out hit, out dir))
            {
                onRoad = true;
                if (dir.sqrMagnitude > 0.01f) roadForward = dir;
                return hit;
            }

            // 2) nearby road rings so summoning over a park / plaza / building lot still lands on a road
            float[] radii = new float[] { 4f, 8f, 13f, 19f, 26f, 34f, 44f, 56f };
            for (int ri = 0; ri < radii.Length; ri++)
            {
                float r = radii[ri];
                int n = Mathf.Min(48, Mathf.Max(8, Mathf.RoundToInt(r * 1.2f)));
                for (int i = 0; i < n; i++)
                {
                    float ang = (i / (float)n) * Mathf.PI * 2f;
                    float cx = x + Mathf.Cos(ang) * r;
                    float cz = z + Mathf.Sin(ang) * r;
                    if (RaycastRoadDown(cx, cz, topY, terrainY, preferredForward, out hit, out dir))
                    {
                        onRoad = true;
                        if (dir.sqrMagnitude > 0.01f) roadForward = dir;
                        return hit;
                    }
                }
            }
            return new Vector3(x, terrainY, z);
        }

        private static bool RaycastRoadDown(float x, float z, float topY, float terrainY, Vector3 preferredForward, out Vector3 hitPos, out Vector3 roadDir)
        {
            hitPos = new Vector3(x, terrainY, z);
            roadDir = Vector3.zero;
            try
            {
                float length = Mathf.Max(40f, topY - (terrainY - 2f));
                ToolBase.RaycastInput input = new ToolBase.RaycastInput(new Ray(new Vector3(x, topY, z), Vector3.down), length);
                input.m_ignoreTerrain = true;
                input.m_netService = RoadService();
                input.m_netService2 = new ToolBase.RaycastService(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Layer.Default);
                input.m_ignoreNodeFlags = NetNode.Flags.Deleted | NetNode.Flags.Collapsed;
                input.m_ignoreSegmentFlags = NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed | NetSegment.Flags.Flooded;

                ToolBase.RaycastOutput output;
                if (RayHelper.Cast(input, out output) && (output.m_netSegment != 0 || output.m_netNode != 0))
                {
                    float y = output.m_hitPos.y;
                    if (y >= terrainY - 0.6f && y <= terrainY + 30f)
                    {
                        hitPos = output.m_hitPos;
                        if (output.m_netSegment != 0)
                        {
                            try
                            {
                                NetManager nm = Singleton<NetManager>.instance;
                                NetSegment seg = nm.m_segments.m_buffer[output.m_netSegment];
                                Vector3 a = nm.m_nodes.m_buffer[seg.m_startNode].m_position;
                                Vector3 b = nm.m_nodes.m_buffer[seg.m_endNode].m_position;
                                Vector3 d = b - a; d.y = 0f;
                                if (d.sqrMagnitude > 0.01f)
                                {
                                    d.Normalize();
                                    if (Vector3.Dot(d, preferredForward) < 0f) d = -d;
                                    roadDir = d;
                                }
                            }
                            catch { }
                        }
                        return true;
                    }
                }
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("RaycastRoadDown", "Road raycast failed: " + e.Message);
            }
            return false;
        }

        public static bool IsGameReady()
        {
            try
            {
                if (!Singleton<LoadingManager>.exists || !Singleton<LoadingManager>.instance.m_loadingComplete) return false;
                if (Singleton<LoadingManager>.instance.m_currentlyLoading) return false;
                if (ToolsModifierControl.cameraController == null) return false;
                if (Camera.main == null) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}