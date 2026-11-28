using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct TourWaypoint
    {
        public float T;
        public float TargetX;
        public float TargetZ;
        public float Width;
        public float Rotation;
        public float Tilt;
    }

    public static class CsaiCinema
    {
        private const int ShotWarmupFrames = 15;
        private const int MaxOverlayWarmupFrames = 180;
        private const int ExtraOverlayFrames = 3;
        private const int TourWarmupFrames = 25;
        private const float AutomaticAspect = 0f;
        private const float BucketSize = 200f;
        private const float SecondaryMinDistanceSq = 420f * 420f;

        public static string CityBounds()
        {
            return CsaiSimulationThread.Run(() =>
            {
                GameAreaManager areas = Singleton<GameAreaManager>.instance;
                float ownedMinX = float.MaxValue, ownedMaxX = float.MinValue;
                float ownedMinZ = float.MaxValue, ownedMaxZ = float.MinValue;
                int ownedTiles = 0;

                for (int row = 0; row < CsaiMapTiles.TilesPerSide; row++)
                {
                    for (int col = 0; col < CsaiMapTiles.TilesPerSide; col++)
                    {
                        if (!areas.IsUnlocked(col, row))
                            continue;
                        areas.GetAreaBounds(col, row, out float minX, out float minZ, out float maxX, out float maxZ);
                        ownedMinX = Mathf.Min(ownedMinX, minX);
                        ownedMaxX = Mathf.Max(ownedMaxX, maxX);
                        ownedMinZ = Mathf.Min(ownedMinZ, minZ);
                        ownedMaxZ = Mathf.Max(ownedMaxZ, maxZ);
                        ownedTiles++;
                    }
                }
                if (ownedTiles == 0)
                {
                    ownedMinX = -960f; ownedMaxX = 960f;
                    ownedMinZ = -960f; ownedMaxZ = 960f;
                }

                float builtMinX = float.MaxValue, builtMaxX = float.MinValue;
                float builtMinZ = float.MaxValue, builtMaxZ = float.MinValue;
                double sumX = 0, sumZ = 0;
                int builtCount = 0;
                Dictionary<long, int[]> buckets = new Dictionary<long, int[]>();
                Dictionary<long, double[]> bucketSums = new Dictionary<long, double[]>();

                Building[] buildings = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
                for (int i = 1; i < buildings.Length; i++)
                {
                    Building b = buildings[i];
                    if ((b.m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created)
                        continue;
                    if ((b.m_flags & Building.Flags.Untouchable) != 0)
                        continue;
                    if (b.Info == null || b.Info.m_buildingAI == null)
                        continue;
                    // Count only real city buildings (zoned PrivateBuildingAI or placed PlayerBuildingAI),
                    // skipping map ruins, highway/bridge pillars, and decorative props.
                    if (!(b.Info.m_buildingAI is PrivateBuildingAI || b.Info.m_buildingAI is PlayerBuildingAI))
                        continue;
                    Vector3 pos = b.m_position;
                    if (areas.PointOutOfArea(pos))
                        continue;

                    builtCount++;
                    builtMinX = Mathf.Min(builtMinX, pos.x);
                    builtMaxX = Mathf.Max(builtMaxX, pos.x);
                    builtMinZ = Mathf.Min(builtMinZ, pos.z);
                    builtMaxZ = Mathf.Max(builtMaxZ, pos.z);
                    sumX += pos.x;
                    sumZ += pos.z;

                    int bx = Mathf.FloorToInt(pos.x / BucketSize);
                    int bz = Mathf.FloorToInt(pos.z / BucketSize);
                    long key = ((long)bx << 32) ^ (uint)bz;
                    if (!buckets.TryGetValue(key, out int[] countArr))
                    {
                        countArr = new[] { 0 };
                        buckets[key] = countArr;
                        bucketSums[key] = new[] { 0.0, 0.0 };
                    }
                    countArr[0]++;
                    bucketSums[key][0] += pos.x;
                    bucketSums[key][1] += pos.z;
                }

                float builtCx = builtCount > 0 ? (float)(sumX / builtCount) : (ownedMinX + ownedMaxX) * 0.5f;
                float builtCz = builtCount > 0 ? (float)(sumZ / builtCount) : (ownedMinZ + ownedMaxZ) * 0.5f;
                if (builtCount == 0)
                {
                    builtMinX = ownedMinX; builtMaxX = ownedMaxX;
                    builtMinZ = ownedMinZ; builtMaxZ = ownedMaxZ;
                }

                // Densest building cluster (city core)
                float coreX = builtCx, coreZ = builtCz;
                int bestCoreCount = 0;
                foreach (KeyValuePair<long, int[]> kv in buckets)
                {
                    if (kv.Value[0] > bestCoreCount)
                    {
                        bestCoreCount = kv.Value[0];
                        double[] sums = bucketSums[kv.Key];
                        coreX = (float)(sums[0] / kv.Value[0]);
                        coreZ = (float)(sums[1] / kv.Value[0]);
                    }
                }

                // Secondary cluster far from core (e.g., East Bank, Industrial, or suburb)
                bool hasSecondary = false;
                float secondaryX = coreX, secondaryZ = coreZ;
                int bestSecondaryCount = 0;
                foreach (KeyValuePair<long, int[]> kv in buckets)
                {
                    int c = kv.Value[0];
                    if (c < 4 || c <= bestSecondaryCount)
                        continue;
                    double[] sums = bucketSums[kv.Key];
                    float cx = (float)(sums[0] / c);
                    float cz = (float)(sums[1] / c);
                    float dx = cx - coreX, dz = cz - coreZ;
                    if (dx * dx + dz * dz < SecondaryMinDistanceSq)
                        continue;
                    bestSecondaryCount = c;
                    secondaryX = cx;
                    secondaryZ = cz;
                    hasSecondary = true;
                }

                // Most central player-area bridge / elevated road segment
                bool hasBridge = false;
                float bridgeX = coreX, bridgeZ = coreZ;
                float bestBridgeScore = float.MaxValue;
                NetManager net = Singleton<NetManager>.instance;
                NetSegment[] segments = net.m_segments.m_buffer;
                NetNode[] nodes = net.m_nodes.m_buffer;
                for (int i = 1; i < segments.Length; i++)
                {
                    NetSegment seg = segments[i];
                    if ((seg.m_flags & NetSegment.Flags.Created) == 0 || seg.Info == null)
                        continue;
                    if (!(seg.Info.m_netAI is RoadBridgeAI))
                        continue;
                    Vector3 mid = seg.m_middlePosition;
                    if (areas.PointOutOfArea(mid))
                        continue;
                    NetNode start = nodes[seg.m_startNode];
                    NetNode end = nodes[seg.m_endNode];
                    if (((start.m_flags | end.m_flags) & NetNode.Flags.Underground) != 0)
                        continue;
                    float dx = mid.x - builtCx, dz = mid.z - builtCz;
                    float distSq = dx * dx + dz * dz;
                    if (distSq < bestBridgeScore)
                    {
                        bestBridgeScore = distSq;
                        bridgeX = mid.x;
                        bridgeZ = mid.z;
                        hasBridge = true;
                    }
                }

                // Largest painted district
                bool hasDistrict = false;
                float districtX = coreX, districtZ = coreZ;
                string districtName = "";
                uint bestDistrictAlpha = 0;
                DistrictManager dm = Singleton<DistrictManager>.instance;
                for (byte id = 1; id < dm.m_districts.m_size; id++)
                {
                    District d = dm.m_districts.m_buffer[id];
                    if ((d.m_flags & District.Flags.Created) == 0 || d.m_totalAlpha <= bestDistrictAlpha)
                        continue;
                    bestDistrictAlpha = d.m_totalAlpha;
                    districtX = d.m_nameLocation.x;
                    districtZ = d.m_nameLocation.z;
                    districtName = dm.GetDistrictName(id);
                    hasDistrict = true;
                }

                return CsaiJson.Ok(
                    "owned_tiles", ownedTiles,
                    "owned_min_x", (double)ownedMinX,
                    "owned_max_x", (double)ownedMaxX,
                    "owned_min_z", (double)ownedMinZ,
                    "owned_max_z", (double)ownedMaxZ,
                    "built_count", builtCount,
                    "built_min_x", (double)builtMinX,
                    "built_max_x", (double)builtMaxX,
                    "built_min_z", (double)builtMinZ,
                    "built_max_z", (double)builtMaxZ,
                    "built_cx", (double)builtCx,
                    "built_cz", (double)builtCz,
                    "core_x", (double)coreX,
                    "core_z", (double)coreZ,
                    "has_secondary", hasSecondary,
                    "secondary_x", (double)secondaryX,
                    "secondary_z", (double)secondaryZ,
                    "has_bridge", hasBridge,
                    "bridge_x", (double)bridgeX,
                    "bridge_z", (double)bridgeZ,
                    "has_district", hasDistrict,
                    "district_x", (double)districtX,
                    "district_z", (double)districtZ,
                    "district_name", districtName);
            });
        }

        public static string CinemaShot(
            CameraView view,
            int widthPx,
            int heightPx,
            string path,
            int jpgQuality,
            string overlayName = "")
        {
            if (widthPx <= 0 || heightPx <= 0)
                return CsaiJson.Error("width and height must be greater than 0");
            if (view.Width <= 0f)
                return CsaiJson.Error("camera width must be greater than 0");
            if (view.Tilt <= 0f || view.Tilt > 90f)
                return CsaiJson.Error("tilt must be above 0 and at most 90 degrees");
            if (string.IsNullOrEmpty(path))
                return CsaiJson.Error("path is required");

            view.RenderZones = false;
            view.InfoMode = InfoManager.InfoMode.None;
            view.InfoSubMode = InfoManager.SubInfoMode.Default;

            if (string.Equals(overlayName, "zones", StringComparison.OrdinalIgnoreCase))
            {
                view.RenderZones = true;
            }
            else if (!string.IsNullOrEmpty(overlayName) && !string.Equals(overlayName, "plain", StringComparison.OrdinalIgnoreCase))
            {
                ResolvedInfoView resolved = CsaiSimulationThread.Run(() => CsaiInfoViews.ResolveHostOverlay(overlayName));
                view.InfoMode = resolved.View.Mode;
                view.InfoSubMode = resolved.SubMode;
            }

            CsaiMainThread.RunOverFrames(CaptureShotRoutine(view, widthPx, heightPx, path, jpgQuality), timeoutMs: 60000);
            return CsaiJson.Ok("path", path, "width_px", widthPx, "height_px", heightPx, "overlay", overlayName ?? "");
        }

        public static string CinemaTour(
            string framesDir,
            int widthPx,
            int heightPx,
            int fps,
            float durationSeconds,
            bool liveTraffic,
            string waypointsSpec,
            string overlayName = "")
        {
            if (string.IsNullOrEmpty(framesDir))
                return CsaiJson.Error("framesDir is required");
            if (widthPx <= 0 || heightPx <= 0)
                return CsaiJson.Error("width and height must be greater than 0");
            if (fps <= 0 || fps > 60)
                return CsaiJson.Error("fps must be between 1 and 60");
            if (durationSeconds <= 0f || durationSeconds > 60f)
                return CsaiJson.Error("durationSeconds must be between 0 and 60");

            TourWaypoint[] waypoints = ParseWaypoints(waypointsSpec);
            if (waypoints.Length < 2)
                return CsaiJson.Error("at least 2 waypoints are required");

            bool renderZones = false;
            InfoManager.InfoMode infoMode = InfoManager.InfoMode.None;
            InfoManager.SubInfoMode infoSubMode = InfoManager.SubInfoMode.Default;
            if (string.Equals(overlayName, "zones", StringComparison.OrdinalIgnoreCase))
            {
                renderZones = true;
            }
            else if (!string.IsNullOrEmpty(overlayName) && !string.Equals(overlayName, "plain", StringComparison.OrdinalIgnoreCase))
            {
                ResolvedInfoView resolved = CsaiSimulationThread.Run(() => CsaiInfoViews.ResolveHostOverlay(overlayName));
                infoMode = resolved.View.Mode;
                infoSubMode = resolved.SubMode;
            }

            Directory.CreateDirectory(framesDir);
            int totalFrames = Mathf.Max(2, Mathf.RoundToInt(fps * durationSeconds));
            bool originalPaused = CsaiSimulationThread.Run(() => Singleton<SimulationManager>.instance.SimulationPaused);
            int originalSpeed = CsaiSimulationThread.Run(() => Singleton<SimulationManager>.instance.SelectedSimulationSpeed);
            try
            {
                CsaiMainThread.RunOverFrames(RecordTourRoutine(waypoints, widthPx, heightPx, totalFrames, liveTraffic, framesDir, renderZones, infoMode, infoSubMode), timeoutMs: 180000);
            }
            finally
            {
                if (liveTraffic)
                {
                    CsaiSimulationThread.Run(() =>
                    {
                        SimulationManager sim = Singleton<SimulationManager>.instance;
                        sim.SelectedSimulationSpeed = originalSpeed;
                        sim.SimulationPaused = originalPaused;
                        return 0;
                    });
                }
            }
            return CsaiJson.Ok(
                "frames_dir", framesDir,
                "frames", totalFrames,
                "fps", fps,
                "width_px", widthPx,
                "height_px", heightPx,
                "overlay", overlayName ?? "");
        }

        private static IEnumerator CaptureShotRoutine(
            CameraView view,
            int widthPx,
            int heightPx,
            string path,
            int jpgQuality)
        {
            CameraController controller = ToolsModifierControl.cameraController;
            Camera camera = Camera.main;
            CameraPose original = CameraPose.Of(controller, camera);
            TerrainManager terrain = Singleton<TerrainManager>.instance;
            InfoManager info = Singleton<InfoManager>.instance;
            SimulationManager sim = Singleton<SimulationManager>.instance;
            bool zonesWereShown = terrain.RenderZones;
            InfoManager.InfoMode originalMode = info.NextMode;
            InfoManager.SubInfoMode originalSubMode = info.NextSubMode;
            bool originalDayNight = sim.m_enableDayNight;

            Singleton<RenderManager>.instance.RequiredAspect = (float)widthPx / heightPx;
            try
            {
                controller.enabled = false;
                terrain.RenderZones = view.RenderZones;
                info.SetCurrentMode(view.InfoMode, view.InfoSubMode);
                sim.m_enableDayNight = false;
                original.SwitchOffBlurAndHaze();

                int warmup = 0;
                while (warmup < ShotWarmupFrames
                    || (view.InfoMode != InfoManager.InfoMode.None && !OverlayReady(info, view) && warmup < MaxOverlayWarmupFrames))
                {
                    CsaiScreenshot.Hold(camera, view);
                    yield return new WaitForEndOfFrame();
                    warmup++;
                }

                if (view.InfoMode != InfoManager.InfoMode.None)
                {
                    if (Singleton<DistrictManager>.exists
                        && Singleton<DistrictManager>.instance.NamesVisible
                        && Singleton<DistrictManager>.instance.m_districtCount > 0)
                    {
                        Singleton<DistrictManager>.instance.NamesModified();
                    }
                    for (int extra = 0; extra < ExtraOverlayFrames; extra++)
                    {
                        CsaiScreenshot.Hold(camera, view);
                        yield return new WaitForEndOfFrame();
                    }
                }

                yield return null;
                CsaiScreenshot.Hold(camera, view);
                using (FrameTarget target = new FrameTarget(camera, widthPx, heightPx))
                {
                    yield return new WaitForEndOfFrame();
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    bool isJpg = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);
                    CsaiScreenshot.WriteBytesAtomic(path, isJpg ? target.ReadJpg(jpgQuality) : target.ReadPng());
                }
            }
            finally
            {
                Singleton<RenderManager>.instance.RequiredAspect = AutomaticAspect;
                sim.m_enableDayNight = originalDayNight;
                terrain.RenderZones = zonesWereShown;
                info.SetCurrentMode(originalMode, originalSubMode);
                original.RestoreTo(controller, camera);
            }
        }

        private static bool OverlayReady(InfoManager info, CameraView view)
        {
            if (info.CurrentMode != view.InfoMode || info.CurrentSubMode != view.InfoSubMode)
                return false;
            if (Singleton<CoverageManager>.exists && Singleton<CoverageManager>.instance.WaitingForIt())
                return false;
            return true;
        }

        private static IEnumerator RecordTourRoutine(
            TourWaypoint[] waypoints,
            int widthPx,
            int heightPx,
            int totalFrames,
            bool liveTraffic,
            string framesDir,
            bool renderZones,
            InfoManager.InfoMode infoMode,
            InfoManager.SubInfoMode infoSubMode)
        {
            CameraController controller = ToolsModifierControl.cameraController;
            Camera camera = Camera.main;
            CameraPose original = CameraPose.Of(controller, camera);
            TerrainManager terrain = Singleton<TerrainManager>.instance;
            InfoManager info = Singleton<InfoManager>.instance;
            SimulationManager sim = Singleton<SimulationManager>.instance;
            bool zonesWereShown = terrain.RenderZones;
            InfoManager.InfoMode originalMode = info.NextMode;
            InfoManager.SubInfoMode originalSubMode = info.NextSubMode;
            bool originalDayNight = sim.m_enableDayNight;
            bool originalPaused = sim.SimulationPaused;
            int originalSpeed = sim.SelectedSimulationSpeed;

            UnwrapRotations(waypoints);
            Singleton<RenderManager>.instance.RequiredAspect = (float)widthPx / heightPx;
            try
            {
                controller.enabled = false;
                terrain.RenderZones = renderZones;
                info.SetCurrentMode(infoMode, infoSubMode);
                sim.m_enableDayNight = false;
                original.SwitchOffBlurAndHaze();

                CameraView startView = SampleTour(waypoints, 0f);
                startView.RenderZones = renderZones;
                startView.InfoMode = infoMode;
                startView.InfoSubMode = infoSubMode;
                int w = 0;
                while (w < TourWarmupFrames
                    || (infoMode != InfoManager.InfoMode.None && !OverlayReady(info, startView) && w < MaxOverlayWarmupFrames))
                {
                    CsaiScreenshot.Hold(camera, startView);
                    yield return new WaitForEndOfFrame();
                    w++;
                }
                if (infoMode != InfoManager.InfoMode.None)
                {
                    if (Singleton<DistrictManager>.exists
                        && Singleton<DistrictManager>.instance.NamesVisible
                        && Singleton<DistrictManager>.instance.m_districtCount > 0)
                    {
                        Singleton<DistrictManager>.instance.NamesModified();
                    }
                    for (int extra = 0; extra < ExtraOverlayFrames; extra++)
                    {
                        CsaiScreenshot.Hold(camera, startView);
                        yield return new WaitForEndOfFrame();
                    }
                }

                if (liveTraffic)
                {
                    sim.AddAction(() =>
                    {
                        sim.SelectedSimulationSpeed = 1;
                        sim.SimulationPaused = false;
                    });
                }

                using (FrameTarget target = new FrameTarget(camera, widthPx, heightPx))
                {
                    for (int frame = 0; frame < totalFrames; frame++)
                    {
                        float rawT = totalFrames > 1 ? (float)frame / (totalFrames - 1) : 0f;
                        // Gentle ease-in/out blended with linear motion so starts & stops glide smoothly
                        float smoothT = rawT * rawT * (3f - 2f * rawT);
                        float t = Mathf.Lerp(rawT, smoothT, 0.35f);
                        CameraView pose = SampleTour(waypoints, t);
                        CsaiScreenshot.Hold(camera, pose);
                        yield return new WaitForEndOfFrame();
                        string framePath = Path.Combine(framesDir, $"frame_{frame:D5}.jpg");
                        CsaiScreenshot.WriteBytesAtomic(framePath, target.ReadJpg(95));
                    }
                }
            }
            finally
            {
                sim.AddAction(() =>
                {
                    sim.SimulationPaused = originalPaused;
                    sim.SelectedSimulationSpeed = originalSpeed;
                });
                sim.m_enableDayNight = originalDayNight;
                Singleton<RenderManager>.instance.RequiredAspect = AutomaticAspect;
                terrain.RenderZones = zonesWereShown;
                info.SetCurrentMode(originalMode, originalSubMode);
                original.RestoreTo(controller, camera);
            }
        }

        private static TourWaypoint[] ParseWaypoints(string spec)
        {
            if (string.IsNullOrEmpty(spec))
                return new TourWaypoint[0];
            string[] parts = spec.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            List<TourWaypoint> list = new List<TourWaypoint>(parts.Length);
            foreach (string part in parts)
            {
                string[] f = part.Split(',');
                if (f.Length != 6)
                    throw new ArgumentException($"Invalid waypoint '{part}'; expected t,x,z,width,rotation,tilt");
                list.Add(new TourWaypoint
                {
                    T = float.Parse(f[0], CultureInfo.InvariantCulture),
                    TargetX = float.Parse(f[1], CultureInfo.InvariantCulture),
                    TargetZ = float.Parse(f[2], CultureInfo.InvariantCulture),
                    Width = float.Parse(f[3], CultureInfo.InvariantCulture),
                    Rotation = float.Parse(f[4], CultureInfo.InvariantCulture),
                    Tilt = float.Parse(f[5], CultureInfo.InvariantCulture),
                });
            }
            list.Sort((a, b) => a.T.CompareTo(b.T));
            return list.ToArray();
        }

        private static void UnwrapRotations(TourWaypoint[] pts)
        {
            for (int i = 1; i < pts.Length; i++)
            {
                float delta = Mathf.DeltaAngle(pts[i - 1].Rotation, pts[i].Rotation);
                pts[i].Rotation = pts[i - 1].Rotation + delta;
            }
        }

        private static CameraView SampleTour(TourWaypoint[] pts, float t)
        {
            int n = pts.Length;
            if (t <= pts[0].T)
                return ToCameraView(pts[0]);
            if (t >= pts[n - 1].T)
                return ToCameraView(pts[n - 1]);

            int seg = 0;
            while (seg < n - 2 && t > pts[seg + 1].T)
                seg++;

            float span = Mathf.Max(0.0001f, pts[seg + 1].T - pts[seg].T);
            float u = Mathf.Clamp01((t - pts[seg].T) / span);

            TourWaypoint p0 = pts[Mathf.Max(0, seg - 1)];
            TourWaypoint p1 = pts[seg];
            TourWaypoint p2 = pts[seg + 1];
            TourWaypoint p3 = pts[Mathf.Min(n - 1, seg + 2)];

            return new CameraView
            {
                TargetX = CatmullRom(p0.TargetX, p1.TargetX, p2.TargetX, p3.TargetX, u),
                TargetZ = CatmullRom(p0.TargetZ, p1.TargetZ, p2.TargetZ, p3.TargetZ, u),
                Width = Mathf.Max(20f, CatmullRom(p0.Width, p1.Width, p2.Width, p3.Width, u)),
                Rotation = CatmullRom(p0.Rotation, p1.Rotation, p2.Rotation, p3.Rotation, u),
                Tilt = Mathf.Clamp(CatmullRom(p0.Tilt, p1.Tilt, p2.Tilt, p3.Tilt, u), 2f, 89f),
                RenderZones = false,
                InfoMode = InfoManager.InfoMode.None,
                InfoSubMode = InfoManager.SubInfoMode.Default,
            };
        }

        private static float CatmullRom(float p0, float p1, float p2, float p3, float u)
        {
            float u2 = u * u;
            float u3 = u2 * u;
            return 0.5f * (
                (2f * p1)
                + (-p0 + p2) * u
                + (2f * p0 - 5f * p1 + 4f * p2 - p3) * u2
                + (-p0 + 3f * p1 - 3f * p2 + p3) * u3);
        }

        private static CameraView ToCameraView(TourWaypoint w)
        {
            return new CameraView
            {
                TargetX = w.TargetX,
                TargetZ = w.TargetZ,
                Width = Mathf.Max(20f, w.Width),
                Rotation = w.Rotation,
                Tilt = Mathf.Clamp(w.Tilt, 2f, 89f),
                RenderZones = false,
                InfoMode = InfoManager.InfoMode.None,
                InfoSubMode = InfoManager.SubInfoMode.Default,
            };
        }
    }
}
