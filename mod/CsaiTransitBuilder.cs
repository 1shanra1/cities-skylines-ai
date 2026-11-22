using System;
using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct SnappedStop
    {
        public Vector2 Requested;
        public Vector3 Position;
        public bool FixedPlatform;
        public ushort StationBuildingId;
        public ushort HostSegmentId;
    }

    public static class CsaiTransitBuilder
    {
        private const float BusSearchRadius = 32f;
        private const float StationSearchRadius = 48f;
        private const int MinLineBudget = 50;
        private const int MaxLineBudget = 500;

        public static string CreateLine(
            string modeName,
            string stopsEncoded,
            string customName,
            string colorText,
            int? budgetPct,
            string scheduleName,
            bool previewOnly)
        {
            TransportInfo.TransportType? parsedMode = CsaiTransit.ParseModeFilter(modeName);
            if (!parsedMode.HasValue)
                throw new ArgumentException("mode is required (bus, metro, or train)");
            TransportInfo.TransportType mode = parsedMode.Value;

            TransportManager tm = Singleton<TransportManager>.instance;
            TransportInfo info = tm.GetTransportInfo(mode);
            if (info == null)
                throw new InvalidOperationException($"transport type '{modeName}' is not available in this game");

            MilestoneInfo milestone = info.GetUnlockMilestone();
            if (!ToolsModifierControl.IsUnlocked(milestone))
            {
                string title = $"{char.ToUpperInvariant(CsaiTransit.ModeSlug(mode)[0])}{CsaiTransit.ModeSlug(mode).Substring(1)} Line";
                throw new InvalidOperationException($"'{title}' is not unlocked yet" + CsaiEconomy.LockSuffix(milestone));
            }

            int budget = budgetPct ?? 100;
            if (budget < MinLineBudget || budget > MaxLineBudget)
                throw new ArgumentException($"budget must be between {MinLineBudget}% and {MaxLineBudget}%");

            ParseSchedule(scheduleName, out bool activeDay, out bool activeNight, out string normalizedSchedule);
            Color? customColor = string.IsNullOrEmpty(colorText) ? (Color?)null : ParseColor(colorText);

            List<Vector2> requestedStops = ParseStopPoints(stopsEncoded);
            if (requestedStops.Count < 2)
                throw new ArgumentException("a transit line needs at least 2 stops");

            List<SnappedStop> snapped = new List<SnappedStop>(requestedStops.Count);
            for (int i = 0; i < requestedStops.Count; i++)
            {
                if (!TrySnapStop(info, mode, requestedStops[i], out SnappedStop stop, out string snapError))
                    throw new ArgumentException($"stop {i} at ({requestedStops[i].x:0.0}, {requestedStops[i].y:0.0}): {snapError}");
                snapped.Add(stop);
            }

            // If the caller explicitly repeated stop 0 at the end to close the loop, drop the duplicate tail.
            bool strippedClosingDuplicate = false;
            if (snapped.Count >= 3 && IsSameStop(mode, snapped[0], snapped[snapped.Count - 1]))
            {
                snapped.RemoveAt(snapped.Count - 1);
                strippedClosingDuplicate = true;
            }

            if (snapped.Count < 2)
                throw new ArgumentException("a transit line needs at least 2 distinct stops");

            for (int i = 0; i < snapped.Count; i++)
            {
                int next = (i + 1) % snapped.Count;
                if (Vector3.Distance(snapped[i].Position, snapped[next].Position) < 1f)
                    throw new ArgumentException($"stop {i} and stop {next} snapped to the exact same spot ({snapped[i].Position.x:0.0}, {snapped[i].Position.z:0.0})");
            }

            if (!tm.CreateLine(out ushort lineId, ref Singleton<SimulationManager>.instance.m_randomizer, info, newNumber: !previewOnly))
                throw new InvalidOperationException("could not create a new transit line (the 255-line limit may be reached)");

            bool keepLine = false;
            try
            {
                for (int i = 0; i < snapped.Count; i++)
                {
                    if (!tm.m_lines.m_buffer[lineId].AddStop(lineId, -1, snapped[i].Position, snapped[i].FixedPlatform))
                        throw new InvalidOperationException($"the game refused to place stop {i} at ({snapped[i].Position.x:0.0}, {snapped[i].Position.z:0.0})");
                }

                ushort firstNode = tm.m_lines.m_buffer[lineId].m_stops;
                if (firstNode == 0)
                    throw new InvalidOperationException("failed to initialize stop 0 on the transit line");

                Vector3 closePos = Singleton<NetManager>.instance.m_nodes.m_buffer[firstNode].m_position;
                if (!tm.m_lines.m_buffer[lineId].AddStop(lineId, -1, closePos, false) || !tm.m_lines.m_buffer[lineId].Complete)
                    throw new InvalidOperationException("failed to close the transit loop back onto stop 0");

                ResolvePathsSynchronously(tm, lineId, snapped.Count);

                // Apply budget and schedule before computing target vehicle count.
                tm.m_lines.m_buffer[lineId].m_budget = (ushort)budget;
                tm.m_lines.m_buffer[lineId].SetActive(activeDay, activeNight);

                List<string> errors = new List<string>();
                string[] stopRows = CollectStopsAndCheckHops(lineId, mode, snapped, errors, out float totalLengthM);

                bool succeeded = errors.Count == 0;
                if (succeeded && !previewOnly)
                {
                    if (customColor.HasValue)
                        RunSync(tm.SetLineColor(lineId, customColor.Value));
                    if (!string.IsNullOrEmpty(customName))
                        RunSync(tm.SetLineName(lineId, customName));
                    tm.UpdateLine(lineId);
                    tm.UpdateLinesNow();
                    keepLine = true;
                }

                string finalName = !string.IsNullOrEmpty(customName)
                    ? customName
                    : (previewOnly ? $"{char.ToUpperInvariant(CsaiTransit.ModeSlug(mode)[0])}{CsaiTransit.ModeSlug(mode).Substring(1)} Line" : tm.GetLineName(lineId));
                string finalColor = customColor.HasValue
                    ? CsaiTransit.ColorHex(customColor.Value)
                    : CsaiTransit.ColorHex(tm.GetLineColor(lineId));

                int targetVehicles = succeeded && (activeDay || activeNight)
                    ? tm.m_lines.m_buffer[lineId].CalculateTargetVehicleCount()
                    : 0;

                string busDepotWarning = "";
                if (mode == TransportInfo.TransportType.Bus)
                {
                    CsaiTransit.CountBusDepots(out int totalDepots, out int activeDepots);
                    if (totalDepots == 0)
                        busDepotWarning = "No Bus Depot is built — buses will not spawn onto this line until you place and power a Bus Depot.";
                    else if (activeDepots == 0)
                        busDepotWarning = "All Bus Depots are currently turned off — buses will not spawn until a Bus Depot is turned on.";
                }

                return CsaiJson.Ok(
                    "created", !previewOnly && succeeded,
                    "valid", succeeded,
                    "line_id", keepLine ? (int)lineId : 0,
                    "name", finalName,
                    "mode", CsaiTransit.ModeSlug(mode),
                    "schedule", normalizedSchedule,
                    "budget_pct", budget,
                    "color", finalColor,
                    "length_m", (double)totalLengthM,
                    "target_vehicles", targetVehicles,
                    "closed_duplicate_tail", strippedClosingDuplicate,
                    "bus_depot_warning", busDepotWarning,
                    "stops", stopRows,
                    "errors", errors.ToArray());
            }
            finally
            {
                if (!keepLine && lineId != 0)
                    tm.ReleaseLine(lineId);
            }
        }

        internal static void ResolvePathsSynchronously(TransportManager tm, ushort lineId, int stopCount)
        {
            FlushNetUpdatesForLine(ref tm.m_lines.m_buffer[lineId]);
            PathManager paths = Singleton<PathManager>.instance;
            int maxPasses = Math.Max(4, stopCount + 4);
            for (int pass = 0; pass < maxPasses; pass++)
            {
                tm.UpdateLine(lineId);
                tm.UpdateLinesNow();
                paths.WaitForAllPaths();
                if (AllHopsFinished(ref tm.m_lines.m_buffer[lineId]))
                    break;
            }
            tm.UpdateLine(lineId);
            tm.UpdateLinesNow();
            RefreshStopNodes(ref tm.m_lines.m_buffer[lineId]);
        }

        private static void FlushNetUpdatesForLine(ref TransportLine line)
        {
            NetManager networks = Singleton<NetManager>.instance;
            List<ushort> nodes = new List<ushort>();
            List<ushort> segs = new List<ushort>();
            ushort first = line.m_stops;
            ushort current = first;
            int guard = 0;
            while (current != 0 && guard++ < 256)
            {
                nodes.Add(current);
                ushort segId = TransportLine.GetNextSegment(current);
                if (segId != 0)
                    segs.Add(segId);
                ushort next = TransportLine.GetNextStop(current);
                if (next == 0 || next == first)
                    break;
                current = next;
            }

            foreach (ushort n in nodes)
                networks.m_nodes.m_buffer[n].CalculateNode(n);
            foreach (ushort s in segs)
                networks.m_segments.m_buffer[s].CalculateSegment(s);
            foreach (ushort s in segs)
            {
                networks.m_segments.m_buffer[s].UpdateBounds(s);
                networks.m_segments.m_buffer[s].UpdateLanes(s, loading: false);
            }
            foreach (ushort n in nodes)
            {
                networks.m_nodes.m_buffer[n].UpdateBounds(n);
                networks.m_nodes.m_buffer[n].UpdateLaneConnection(n);
            }
            foreach (ushort n in nodes)
            {
                networks.m_updatedNodes[n >> 6] &= ~(1uL << (n & 63));
                networks.UpdateNodeRenderer(n, updateGroup: true);
            }
            foreach (ushort s in segs)
            {
                networks.m_updatedSegments[s >> 6] &= ~(1uL << (s & 63));
                networks.UpdateSegmentRenderer(s, updateGroup: true);
            }
        }

        private static void RefreshStopNodes(ref TransportLine line)
        {
            NetManager networks = Singleton<NetManager>.instance;
            ushort first = line.m_stops;
            ushort current = first;
            int guard = 0;
            bool allOk = line.Complete;
            while (current != 0 && guard++ < 256)
            {
                ushort segId = TransportLine.GetNextSegment(current);
                if (segId == 0)
                {
                    allOk = false;
                }
                else
                {
                    NetSegment seg = networks.m_segments.m_buffer[segId];
                    if ((seg.m_flags & NetSegment.Flags.PathFailed) != 0 || seg.m_path == 0)
                        allOk = false;
                    NetInfo segInfo = seg.Info;
                    if (segInfo != null && segInfo.m_netAI != null)
                        segInfo.m_netAI.UpdateSegment(segId, ref networks.m_segments.m_buffer[segId]);
                    if ((seg.m_flags & NetSegment.Flags.PathFailed) == 0 && seg.m_path != 0)
                    {
                        Notification.ProblemStruct oldSp = networks.m_segments.m_buffer[segId].m_problems;
                        Notification.ProblemStruct newSp = Notification.RemoveProblems(oldSp, Notification.Problem1.LineNotConnected);
                        if (newSp != oldSp)
                        {
                            networks.m_segments.m_buffer[segId].m_problems = newSp;
                            networks.UpdateSegmentNotifications(segId, oldSp, newSp);
                        }
                    }
                }
                ushort next = TransportLine.GetNextStop(current);
                if (next == 0 || next == first)
                    break;
                current = next;
            }
            current = first;
            guard = 0;
            while (current != 0 && guard++ < 256)
            {
                NetInfo info = networks.m_nodes.m_buffer[current].Info;
                if (info != null && info.m_netAI != null)
                    info.m_netAI.UpdateNode(current, ref networks.m_nodes.m_buffer[current]);
                if (allOk)
                {
                    Notification.ProblemStruct oldP = networks.m_nodes.m_buffer[current].m_problems;
                    Notification.ProblemStruct newP = Notification.RemoveProblems(oldP, Notification.Problem1.LineNotConnected);
                    if (newP != oldP)
                    {
                        networks.m_nodes.m_buffer[current].m_problems = newP;
                        networks.UpdateNodeNotifications(current, oldP, newP);
                    }
                }
                ushort next = TransportLine.GetNextStop(current);
                if (next == 0 || next == first)
                    break;
                current = next;
            }
        }

        private static bool AllHopsFinished(ref TransportLine line)
        {
            NetManager networks = Singleton<NetManager>.instance;
            ushort first = line.m_stops;
            ushort current = first;
            int guard = 0;
            while (current != 0 && guard++ < 256)
            {
                ushort segId = TransportLine.GetNextSegment(current);
                if (segId == 0)
                    return false;
                NetSegment seg = networks.m_segments.m_buffer[segId];
                if ((seg.m_flags & NetSegment.Flags.WaitingPath) != 0)
                    return false;
                if ((seg.m_flags & NetSegment.Flags.PathFailed) == 0 && seg.m_path == 0)
                    return false;
                ushort next = TransportLine.GetNextStop(current);
                if (next == 0 || next == first)
                    break;
                current = next;
            }
            return true;
        }

        private static string[] CollectStopsAndCheckHops(
            ushort lineId,
            TransportInfo.TransportType mode,
            List<SnappedStop> snapped,
            List<string> errors,
            out float totalLengthM)
        {
            NetManager networks = Singleton<NetManager>.instance;
            TransportLine line = Singleton<TransportManager>.instance.m_lines.m_buffer[lineId];
            char sep = CsaiBridgeFormat.Separator;
            List<string> rows = new List<string>(snapped.Count);
            totalLengthM = 0f;

            ushort first = line.m_stops;
            ushort current = first;
            int idx = 0;
            while (current != 0 && idx < 256)
            {
                NetNode node = networks.m_nodes.m_buffer[current];
                ushort nextSegId = TransportLine.GetNextSegment(current);
                float hopLen = 0f;
                string hopStatus = "ok";
                if (nextSegId == 0)
                {
                    hopStatus = "no path";
                }
                else
                {
                    NetSegment seg = networks.m_segments.m_buffer[nextSegId];
                    hopLen = seg.m_averageLength;
                    totalLengthM += hopLen;
                    if ((seg.m_flags & NetSegment.Flags.PathFailed) != 0 || seg.m_path == 0)
                        hopStatus = "no path";
                    else if ((seg.m_flags & NetSegment.Flags.WaitingPath) != 0)
                        hopStatus = "calculating";
                }

                string location = CsaiTransit.DescribeStopLocation(current, mode, node.m_position);
                if (string.IsNullOrEmpty(location) && idx < snapped.Count)
                    location = FallbackStopLocation(snapped[idx]);
                int elev = CsaiNetworkLookup.ElevationOf(node);
                Vector2 req = idx < snapped.Count ? snapped[idx].Requested : new Vector2(node.m_position.x, node.m_position.z);

                rows.Add(string.Join(sep.ToString(), new[]
                {
                    idx.ToString(CultureInfo.InvariantCulture),
                    current.ToString(CultureInfo.InvariantCulture),
                    node.m_position.x.ToString("0.0", CultureInfo.InvariantCulture),
                    node.m_position.z.ToString("0.0", CultureInfo.InvariantCulture),
                    elev.ToString(CultureInfo.InvariantCulture),
                    req.x.ToString("0.0", CultureInfo.InvariantCulture),
                    req.y.ToString("0.0", CultureInfo.InvariantCulture),
                    location,
                    Mathf.RoundToInt(hopLen).ToString(CultureInfo.InvariantCulture),
                    hopStatus,
                }));

                if (hopStatus != "ok")
                {
                    int nextIdx = (idx + 1) % Math.Max(1, snapped.Count);
                    ushort nextNode = TransportLine.GetNextStop(current);
                    Vector3 nextPos = nextNode != 0 ? networks.m_nodes.m_buffer[nextNode].m_position : Vector3.zero;
                    string modeWord = CsaiTransit.ModeSlug(mode);
                    errors.Add($"no valid {modeWord} route from stop {idx} ({node.m_position.x:0.0}, {node.m_position.z:0.0}) to stop {nextIdx} ({nextPos.x:0.0}, {nextPos.z:0.0})");
                }

                ushort next = TransportLine.GetNextStop(current);
                idx++;
                if (next == 0 || next == first)
                    break;
                current = next;
            }

            if (line.m_totalLength > 0f)
                totalLengthM = line.m_totalLength;
            return rows.ToArray();
        }

        private static string FallbackStopLocation(SnappedStop stop)
        {
            if (stop.StationBuildingId != 0)
            {
                BuildingManager bm = Singleton<BuildingManager>.instance;
                string name = bm.GetBuildingName(stop.StationBuildingId, InstanceID.Empty)
                    ?? bm.m_buildings.m_buffer[stop.StationBuildingId].Info?.GetLocalizedTitle()
                    ?? "Station";
                return $"at {name} (building {stop.StationBuildingId})";
            }
            if (stop.HostSegmentId != 0)
            {
                NetManager networks = Singleton<NetManager>.instance;
                string street = networks.GetSegmentName(stop.HostSegmentId);
                if (!string.IsNullOrEmpty(street))
                    return $"on {street} (segment {stop.HostSegmentId})";
                NetInfo info = networks.m_segments.m_buffer[stop.HostSegmentId].Info;
                if (info != null)
                    return $"on {CsaiNetworkNames.Of(info)} (segment {stop.HostSegmentId})";
            }
            return "";
        }

        internal static bool TrySnapStop(
            TransportInfo info,
            TransportInfo.TransportType mode,
            Vector2 spot,
            out SnappedStop result,
            out string error)
        {
            result = new SnappedStop { Requested = spot };
            error = "";
            float groundY = Singleton<TerrainManager>.instance.SampleRawHeightSmoothWithWater(new Vector3(spot.x, 0f, spot.y), false, 0f);
            Vector3 hitPos = new Vector3(spot.x, groundY, spot.y);

            if (mode == TransportInfo.TransportType.Bus)
                return TrySnapBusStop(info, spot, hitPos, out result, out error);
            return TrySnapStationStop(info, mode, spot, hitPos, out result, out error);
        }

        private static bool TrySnapBusStop(TransportInfo info, Vector2 spot, Vector3 hitPos, out SnappedStop result, out string error)
        {
            result = new SnappedStop { Requested = spot };
            error = "";
            NetManager networks = Singleton<NetManager>.instance;
            BuildingManager buildings = Singleton<BuildingManager>.instance;

            // Check if the point directly hits a Bus Station / Hub building first.
            ResolvedTarget directTarget = CsaiTargets.At(spot, TargetLayer.Surface);
            if (directTarget.Found && directTarget.Kind == "building")
            {
                if (TrySnapOnStationBuilding(info, TransportInfo.TransportType.Bus, directTarget.Id, hitPos, out Vector3 stationPos))
                {
                    result.Position = stationPos;
                    result.FixedPlatform = false;
                    result.StationBuildingId = directTarget.Id;
                    return true;
                }
            }

            ushort segmentId = 0;
            ResolvedTarget segHit = CsaiTargets.SegmentAt(spot, TargetLayer.Surface);
            if (segHit.Found)
            {
                segmentId = segHit.Id;
                NetSegment hitSeg = networks.m_segments.m_buffer[segmentId];
                if ((hitSeg.m_flags & NetSegment.Flags.Untouchable) != 0)
                {
                    ushort owner = NetSegment.FindOwnerBuilding(segmentId, 363f);
                    if (owner != 0 && TrySnapOnStationBuilding(info, TransportInfo.TransportType.Bus, owner, hitPos, out Vector3 stationPos))
                    {
                        result.Position = stationPos;
                        result.FixedPlatform = false;
                        result.StationBuildingId = owner;
                        return true;
                    }
                }
                if (TrySnapBusOnSegment(info, segmentId, hitPos, out Vector3 snappedPos, out string segErr))
                {
                    result.Position = snappedPos;
                    result.FixedPlatform = true;
                    result.HostSegmentId = segmentId;
                    return true;
                }
                error = segErr;
                return false;
            }

            // No road directly under (x, z) — search nearby walkable roads within BusSearchRadius.
            ushort nearest = FindNearestBusRoadSegment(spot, BusSearchRadius);
            if (nearest != 0 && TrySnapBusOnSegment(info, nearest, hitPos, out Vector3 nearPos, out string _))
            {
                result.Position = nearPos;
                result.FixedPlatform = true;
                result.HostSegmentId = nearest;
                return true;
            }

            error = $"no road with sidewalks within {BusSearchRadius:0} m";
            return false;
        }

        private static bool TrySnapBusOnSegment(TransportInfo info, ushort segmentId, Vector3 hitPos, out Vector3 snappedPos, out string error)
        {
            snappedPos = Vector3.zero;
            error = "";
            NetManager networks = Singleton<NetManager>.instance;
            NetSegment seg = networks.m_segments.m_buffer[segmentId];
            NetInfo netInfo = seg.Info;
            string segTitle = CsaiNetworkNames.Of(netInfo);

            if (!seg.GetClosestLanePosition(hitPos, NetInfo.LaneType.Pedestrian, VehicleInfo.VehicleType.None, info.vehicleCategory, info.m_vehicleType, out Vector3 pedPos, out uint pedLaneId, out int _, out float _))
            {
                error = $"{segTitle} (segment {segmentId}) has no sidewalks for bus stops";
                return false;
            }

            if (!seg.GetClosestLanePosition(pedPos, NetInfo.LaneType.Vehicle | NetInfo.LaneType.TransportVehicle, info.m_vehicleType, info.vehicleCategory, out Vector3 _, out uint vehLaneId, out int vehLaneIndex, out float _))
            {
                error = $"{segTitle} (segment {segmentId}) has no vehicle lane for buses";
                return false;
            }

            NetLane.Flags stopFlags = (NetLane.Flags)networks.m_lanes.m_buffer[pedLaneId].m_flags & NetLane.Flags.Stops;
            if (stopFlags != NetLane.Flags.None && info.m_stopFlag != NetLane.Flags.None && stopFlags != info.m_stopFlag)
            {
                error = $"{segTitle} (segment {segmentId}) already has an incompatible transit stop type on that side";
                return false;
            }

            NetInfo.Lane lane = netInfo.m_lanes[vehLaneIndex];
            float stopOffset = lane.m_stopOffset;
            if ((seg.m_flags & NetSegment.Flags.Invert) != 0)
                stopOffset = -stopOffset;

            networks.m_lanes.m_buffer[vehLaneId].CalculateStopPositionAndDirection(128f / 255f, stopOffset, out snappedPos, out _);
            return true;
        }

        private static ushort FindNearestBusRoadSegment(Vector2 spot, float radius)
        {
            NetManager networks = Singleton<NetManager>.instance;
            ushort best = 0;
            float bestDistSq = radius * radius;
            for (ushort id = 1; id < networks.m_segments.m_size; id++)
            {
                NetSegment seg = networks.m_segments.m_buffer[id];
                if ((seg.m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) != NetSegment.Flags.Created)
                    continue;
                if ((seg.m_flags & NetSegment.Flags.Untouchable) != 0)
                    continue;
                NetInfo netInfo = seg.Info;
                if (netInfo == null)
                    continue;
                if ((netInfo.m_laneTypes & NetInfo.LaneType.Pedestrian) == 0)
                    continue;
                if ((netInfo.m_vehicleTypes & VehicleInfo.VehicleType.Car) == 0)
                    continue;

                Vector3 start = networks.m_nodes.m_buffer[seg.m_startNode].m_position;
                Vector3 end = networks.m_nodes.m_buffer[seg.m_endNode].m_position;
                float d2 = DistanceSqPointToSegmentXZ(spot, start, end);
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    best = id;
                }
            }
            return best;
        }

        private static bool TrySnapStationStop(
            TransportInfo info,
            TransportInfo.TransportType mode,
            Vector2 spot,
            Vector3 hitPos,
            out SnappedStop result,
            out string error)
        {
            result = new SnappedStop { Requested = spot };
            error = "";
            string stationKind = mode == TransportInfo.TransportType.Metro ? "metro station" : "passenger train station";

            // 1. Direct surface hit on a building or station platform segment.
            ResolvedTarget direct = CsaiTargets.At(spot, TargetLayer.Surface);
            if (direct.Found && direct.Kind == "building")
            {
                if (TrySnapOnStationBuilding(info, mode, direct.Id, hitPos, out Vector3 snappedPos))
                {
                    result.Position = snappedPos;
                    result.FixedPlatform = false;
                    result.StationBuildingId = direct.Id;
                    return true;
                }
                BuildingManager bm = Singleton<BuildingManager>.instance;
                string bName = bm.GetBuildingName(direct.Id, InstanceID.Empty) ?? bm.m_buildings.m_buffer[direct.Id].Info.GetLocalizedTitle();
                // Still check if a matching station is right next door before failing, unless it's clearly another station type.
                if (bm.m_buildings.m_buffer[direct.Id].Info?.m_buildingAI is TransportStationAI || bm.m_buildings.m_buffer[direct.Id].Info?.m_buildingAI is CargoStationAI)
                {
                    error = $"{bName} (building {direct.Id}) is not a {stationKind}";
                    return false;
                }
            }

            // 2. Nearest matching station within StationSearchRadius.
            ushort stationId = FindNearestMatchingStation(spot, mode, StationSearchRadius);
            if (stationId != 0 && TrySnapOnStationBuilding(info, mode, stationId, hitPos, out Vector3 nearPos))
            {
                result.Position = nearPos;
                result.FixedPlatform = false;
                result.StationBuildingId = stationId;
                return true;
            }

            error = $"no {stationKind} found within {StationSearchRadius:0} m";
            return false;
        }

        private static bool TrySnapOnStationBuilding(TransportInfo info, TransportInfo.TransportType mode, ushort buildingId, Vector3 hitPos, out Vector3 snappedPos)
        {
            snappedPos = Vector3.zero;
            BuildingManager bm = Singleton<BuildingManager>.instance;
            if (buildingId == 0 || buildingId >= bm.m_buildings.m_size)
                return false;
            Building data = bm.m_buildings.m_buffer[buildingId];
            if ((data.m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created || data.Info == null)
                return false;

            if ((data.m_flags & Building.Flags.Untouchable) != 0)
            {
                ushort parent = Building.FindParentBuilding(buildingId);
                if (parent != 0 && parent != buildingId)
                {
                    BuildingInfo bInfo = data.Info;
                    TransportInfo p0 = bInfo.m_buildingAI.GetTransportLineInfo();
                    TransportInfo s0 = bInfo.m_buildingAI.GetSecondaryTransportLineInfo();
                    bool selfMatches = (p0 != null && p0.m_transportType == mode) || (s0 != null && s0.m_transportType == mode);
                    if (!selfMatches)
                    {
                        buildingId = parent;
                        data = bm.m_buildings.m_buffer[buildingId];
                    }
                }
            }

            BuildingInfo buildingInfo = data.Info;
            TransportInfo primary = buildingInfo.m_buildingAI.GetTransportLineInfo();
            TransportInfo secondary = buildingInfo.m_buildingAI.GetSecondaryTransportLineInfo();
            bool matches = (primary != null && primary.m_transportType == info.m_transportType && primary.m_vehicleType == info.m_vehicleType)
                || (secondary != null && secondary.m_transportType == info.m_transportType && secondary.m_vehicleType == info.m_vehicleType);
            if (!matches)
                return false;

            VehicleInfo vehicleInfo = Singleton<VehicleManager>.instance.GetRandomVehicleInfo(
                ref Singleton<SimulationManager>.instance.m_randomizer,
                info.m_class.m_service,
                info.m_class.m_subService,
                info.m_class.m_level,
                info.m_vehicleType);
            if (vehicleInfo == null)
                return false;

            Vector3 bestPos = Vector3.zero;
            int bestLines = 1000000;
            bool foundAny = false;
            for (int i = 0; i < 12; i++)
            {
                Randomizer r = new Randomizer((ulong)i);
                buildingInfo.m_buildingAI.CalculateSpawnPosition(buildingId, ref bm.m_buildings.m_buffer[buildingId], ref r, vehicleInfo, out Vector3 spawnPos, out Vector3 targetPos);
                if (spawnPos == Vector3.zero)
                    continue;
                int lineCount = info.m_avoidSameStopPlatform ? CountExistingLinesAtPlatform(spawnPos, targetPos - spawnPos, mode) : 0;
                if (mode != TransportInfo.TransportType.Metro)
                {
                    if (!foundAny || lineCount < bestLines || (lineCount == bestLines && Vector3.SqrMagnitude(spawnPos - hitPos) < Vector3.SqrMagnitude(bestPos - hitPos)))
                    {
                        bestPos = spawnPos;
                        bestLines = lineCount;
                        foundAny = true;
                    }
                }
                else
                {
                    if (!foundAny || Vector3.SqrMagnitude(spawnPos - hitPos) < Vector3.SqrMagnitude(bestPos - hitPos))
                    {
                        bestPos = spawnPos;
                        bestLines = 0;
                        foundAny = true;
                    }
                }
            }

            if (!foundAny)
                return false;
            snappedPos = bestPos;
            return true;
        }

        private static ushort FindNearestMatchingStation(Vector2 spot, TransportInfo.TransportType mode, float radius)
        {
            BuildingManager bm = Singleton<BuildingManager>.instance;
            ushort bestId = 0;
            float bestDistSq = radius * radius;
            for (int id = 1; id < bm.m_buildings.m_size; id++)
            {
                Building data = bm.m_buildings.m_buffer[id];
                if ((data.m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created)
                    continue;
                if ((data.m_flags & Building.Flags.Untouchable) != 0)
                    continue;
                BuildingInfo info = data.Info;
                if (info == null || !(info.m_buildingAI is TransportStationAI station))
                    continue;
                TransportInfo p = station.GetTransportLineInfo();
                TransportInfo s = station.GetSecondaryTransportLineInfo();
                if (!((p != null && p.m_transportType == mode) || (s != null && s.m_transportType == mode)))
                    continue;
                float dx = data.m_position.x - spot.x;
                float dz = data.m_position.z - spot.y;
                float d2 = dx * dx + dz * dz;
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestId = (ushort)id;
                }
            }
            return bestId;
        }

        private static int CountExistingLinesAtPlatform(Vector3 stopPosition, Vector3 stopDirection, TransportInfo.TransportType mode)
        {
            NetManager networks = Singleton<NetManager>.instance;
            TransportManager tm = Singleton<TransportManager>.instance;
            stopDirection.Normalize();
            int count = 0;
            for (ushort lineId = 1; lineId < tm.m_lines.m_size; lineId++)
            {
                TransportLine line = tm.m_lines.m_buffer[lineId];
                if ((line.m_flags & (TransportLine.Flags.Created | TransportLine.Flags.Deleted | TransportLine.Flags.Temporary)) != TransportLine.Flags.Created)
                    continue;
                if (line.Info == null || line.Info.m_transportType != mode)
                    continue;
                ushort first = line.m_stops;
                ushort cur = first;
                int guard = 0;
                while (cur != 0 && guard++ < 256)
                {
                    Vector3 nodePos = networks.m_nodes.m_buffer[cur].m_position;
                    if (Vector3.SqrMagnitude(nodePos - stopPosition) < 16f)
                    {
                        count++;
                        break;
                    }
                    cur = TransportLine.GetNextStop(cur);
                    if (cur == first)
                        break;
                }
            }
            return count;
        }

        private static bool IsSameStop(TransportInfo.TransportType mode, SnappedStop a, SnappedStop b)
        {
            if (Vector3.Distance(a.Position, b.Position) < 2.5f)
                return true;
            if (mode != TransportInfo.TransportType.Bus && a.StationBuildingId != 0 && a.StationBuildingId == b.StationBuildingId)
                return true;
            return false;
        }

        private static float DistanceSqPointToSegmentXZ(Vector2 p, Vector3 a3, Vector3 b3)
        {
            Vector2 a = new Vector2(a3.x, a3.z);
            Vector2 b = new Vector2(b3.x, b3.z);
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-4f)
                return (p - a).sqrMagnitude;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            Vector2 proj = a + ab * t;
            return (p - proj).sqrMagnitude;
        }

        internal static List<Vector2> ParseStopPoints(string encoded)
        {
            List<Vector2> points = new List<Vector2>();
            if (string.IsNullOrEmpty(encoded))
                return points;
            string[] parts = encoded.Split(';');
            foreach (string part in parts)
            {
                string trimmed = part.Trim();
                if (string.IsNullOrEmpty(trimmed))
                    continue;
                string[] coords = trimmed.Split(',');
                if (coords.Length != 2
                    || !float.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    || !float.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                {
                    throw new ArgumentException($"invalid stop coordinates '{trimmed}'");
                }
                points.Add(new Vector2(x, z));
            }
            return points;
        }

        internal static void ParseSchedule(string schedule, out bool day, out bool night, out string normalized)
        {
            string s = (schedule ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(s) || s == "24h" || s == "both" || s == "all")
            {
                day = true;
                night = true;
                normalized = "24h";
                return;
            }
            if (s == "day")
            {
                day = true;
                night = false;
                normalized = "day";
                return;
            }
            if (s == "night")
            {
                day = false;
                night = true;
                normalized = "night";
                return;
            }
            if (s == "paused" || s == "off")
            {
                day = false;
                night = false;
                normalized = "paused";
                return;
            }
            throw new ArgumentException($"unknown schedule '{schedule}' (choose 24h, day, night, or paused)");
        }

        internal static Color ParseColor(string text)
        {
            string s = (text ?? "").Trim().ToLowerInvariant();
            switch (s)
            {
                case "red": return new Color32(220, 50, 47, 255);
                case "blue": return new Color32(38, 139, 210, 255);
                case "green": return new Color32(42, 161, 82, 255);
                case "orange": return new Color32(230, 126, 34, 255);
                case "yellow": return new Color32(235, 195, 30, 255);
                case "purple": return new Color32(142, 68, 173, 255);
                case "cyan": return new Color32(23, 185, 200, 255);
                case "teal": return new Color32(22, 160, 133, 255);
                case "pink": return new Color32(232, 67, 147, 255);
                case "magenta": return new Color32(205, 45, 165, 255);
                case "white": return new Color32(240, 240, 240, 255);
            }
            string hex = s.StartsWith("#") ? s.Substring(1) : s;
            if (hex.Length == 6
                && byte.TryParse(hex.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
                && byte.TryParse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
                && byte.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                return new Color32(r, g, b, 255);
            }
            throw new ArgumentException($"invalid color '{text}' (use #RRGGBB or a color name such as red, blue, green, orange, yellow, purple, cyan, teal, pink)");
        }

        internal static void RunSync(IEnumerator<bool> routine)
        {
            if (routine == null)
                return;
            while (routine.MoveNext())
            {
            }
        }

        public static string DeleteLine(ushort lineId)
        {
            TransportManager tm = Singleton<TransportManager>.instance;
            if (lineId == 0 || lineId >= tm.m_lines.m_size)
                return CsaiJson.Ok("found", false);

            TransportLine line = tm.m_lines.m_buffer[lineId];
            if (!CsaiTransit.IsPlayerLine(ref line))
                return CsaiJson.Ok("found", false);

            string name = tm.GetLineName(lineId);
            string mode = CsaiTransit.ModeSlug(line.Info.m_transportType);
            int stops = line.CountStops(lineId);
            int vehicles = line.CountVehicles(lineId);
            tm.ReleaseLine(lineId);

            return CsaiJson.Ok(
                "found", true,
                "deleted", true,
                "line_id", (int)lineId,
                "name", name,
                "mode", mode,
                "stops", stops,
                "vehicles", vehicles);
        }

        public static string EditLine(
            ushort lineId,
            string newName,
            string newColor,
            int? newBudget,
            string newSchedule,
            string stopAction,
            int stopIndex,
            Vector2? stopPoint)
        {
            TransportManager tm = Singleton<TransportManager>.instance;
            if (lineId == 0 || lineId >= tm.m_lines.m_size)
                return CsaiJson.Ok("found", false);

            TransportLine line = tm.m_lines.m_buffer[lineId];
            if (!CsaiTransit.IsPlayerLine(ref line))
                return CsaiJson.Ok("found", false);

            if (newBudget.HasValue && (newBudget.Value < MinLineBudget || newBudget.Value > MaxLineBudget))
                throw new ArgumentException($"budget must be between {MinLineBudget}% and {MaxLineBudget}%");

            bool setSchedule = !string.IsNullOrEmpty(newSchedule);
            bool activeDay = true;
            bool activeNight = true;
            string normalizedSchedule = CsaiTransit.ScheduleLabel(ref line);
            if (setSchedule)
                ParseSchedule(newSchedule, out activeDay, out activeNight, out normalizedSchedule);

            Color? parsedColor = string.IsNullOrEmpty(newColor) ? (Color?)null : ParseColor(newColor);

            TransportInfo info = line.Info;
            TransportInfo.TransportType mode = info.m_transportType;
            List<string> changes = new List<string>();
            bool stopsEdited = false;

            if (!string.IsNullOrEmpty(stopAction))
            {
                string action = stopAction.Trim().ToLowerInvariant();
                int countBefore = tm.m_lines.m_buffer[lineId].CountStops(lineId);

                if (action == "add")
                {
                    if (!stopPoint.HasValue)
                        throw new ArgumentException("add stop requires X Z coordinates");
                    int insertAt = stopIndex < 0 ? countBefore : stopIndex;
                    if (insertAt < 0 || insertAt > countBefore)
                        throw new ArgumentException($"stop index {insertAt} is out of range (valid: 0 to {countBefore})");
                    if (!TrySnapStop(info, mode, stopPoint.Value, out SnappedStop snapped, out string snapErr))
                        throw new ArgumentException($"cannot place new stop at ({stopPoint.Value.x:0.0}, {stopPoint.Value.y:0.0}): {snapErr}");

                    // Check against neighboring stops so we don't place an identical duplicate right next to one.
                    NetManager networks = Singleton<NetManager>.instance;
                    if (countBefore > 0)
                    {
                        ushort prevNode = tm.m_lines.m_buffer[lineId].GetStop((insertAt - 1 + countBefore) % countBefore);
                        ushort nextNode = tm.m_lines.m_buffer[lineId].GetStop(insertAt % countBefore);
                        if ((prevNode != 0 && Vector3.Distance(snapped.Position, networks.m_nodes.m_buffer[prevNode].m_position) < 1f)
                            || (nextNode != 0 && Vector3.Distance(snapped.Position, networks.m_nodes.m_buffer[nextNode].m_position) < 1f))
                        {
                            throw new ArgumentException($"new stop snapped to the exact same spot as an adjacent stop ({snapped.Position.x:0.0}, {snapped.Position.z:0.0})");
                        }
                    }

                    // For TransportLine.AddStop on a Complete line, index = countBefore wraps to m_stops (same as index = 0/append before m_stops).
                    int rawIndex = insertAt == countBefore ? -1 : insertAt;
                    if (!tm.m_lines.m_buffer[lineId].AddStop(lineId, rawIndex, snapped.Position, snapped.FixedPlatform))
                        throw new InvalidOperationException("the game refused to add that stop");

                    int insertedIdx = insertAt == countBefore ? countBefore : insertAt;
                    ResolvePathsSynchronously(tm, lineId, countBefore + 1);
                    List<string> hopErrors = CheckLineHops(lineId, mode);
                    if (hopErrors.Count > 0)
                    {
                        tm.m_lines.m_buffer[lineId].RemoveStop(lineId, insertedIdx);
                        ResolvePathsSynchronously(tm, lineId, countBefore);
                        throw new InvalidOperationException("could not add stop (rolled back): " + string.Join("; ", hopErrors.ToArray()));
                    }
                    stopsEdited = true;
                    changes.Add($"added stop {insertedIdx} at ({snapped.Position.x:0.0}, {snapped.Position.z:0.0})");
                }
                else if (action == "move")
                {
                    if (!stopPoint.HasValue)
                        throw new ArgumentException("move stop requires X Z coordinates");
                    if (stopIndex < 0 || stopIndex >= countBefore)
                        throw new ArgumentException($"stop index {stopIndex} is out of range (valid: 0 to {countBefore - 1})");
                    if (!TrySnapStop(info, mode, stopPoint.Value, out SnappedStop snapped, out string snapErr))
                        throw new ArgumentException($"cannot move stop {stopIndex} to ({stopPoint.Value.x:0.0}, {stopPoint.Value.y:0.0}): {snapErr}");

                    if (!tm.m_lines.m_buffer[lineId].MoveStop(lineId, stopIndex, snapped.Position, snapped.FixedPlatform, out Vector3 oldPos))
                        throw new InvalidOperationException($"the game refused to move stop {stopIndex}");

                    ResolvePathsSynchronously(tm, lineId, countBefore);
                    List<string> hopErrors = CheckLineHops(lineId, mode);
                    if (hopErrors.Count > 0)
                    {
                        tm.m_lines.m_buffer[lineId].MoveStop(lineId, stopIndex, oldPos, mode == TransportInfo.TransportType.Bus);
                        ResolvePathsSynchronously(tm, lineId, countBefore);
                        throw new InvalidOperationException($"could not move stop {stopIndex} (rolled back): " + string.Join("; ", hopErrors.ToArray()));
                    }
                    stopsEdited = true;
                    changes.Add($"moved stop {stopIndex} from ({oldPos.x:0.0}, {oldPos.z:0.0}) to ({snapped.Position.x:0.0}, {snapped.Position.z:0.0})");
                }
                else if (action == "remove")
                {
                    if (countBefore <= 2)
                        throw new InvalidOperationException($"line {lineId} only has {countBefore} stops (a loop needs at least 2); use csai delete_transit_line {lineId} to remove the whole line");
                    if (stopIndex < 0 || stopIndex >= countBefore)
                        throw new ArgumentException($"stop index {stopIndex} is out of range (valid: 0 to {countBefore - 1})");

                    if (!tm.m_lines.m_buffer[lineId].RemoveStop(lineId, stopIndex, out Vector3 oldPos))
                        throw new InvalidOperationException($"the game refused to remove stop {stopIndex}");

                    ResolvePathsSynchronously(tm, lineId, countBefore - 1);
                    List<string> hopErrors = CheckLineHops(lineId, mode);
                    if (hopErrors.Count > 0)
                    {
                        int restoreIdx = stopIndex >= countBefore - 1 ? -1 : stopIndex;
                        tm.m_lines.m_buffer[lineId].AddStop(lineId, restoreIdx, oldPos, mode == TransportInfo.TransportType.Bus);
                        ResolvePathsSynchronously(tm, lineId, countBefore);
                        throw new InvalidOperationException($"could not remove stop {stopIndex} (rolled back): " + string.Join("; ", hopErrors.ToArray()));
                    }
                    stopsEdited = true;
                    changes.Add($"removed stop {stopIndex} at ({oldPos.x:0.0}, {oldPos.z:0.0})");
                }
                else
                {
                    throw new ArgumentException($"unknown stop edit action '{stopAction}'");
                }
            }

            if (newBudget.HasValue)
            {
                int prevBudget = tm.m_lines.m_buffer[lineId].m_budget;
                tm.m_lines.m_buffer[lineId].m_budget = (ushort)newBudget.Value;
                changes.Add($"budget {prevBudget}% → {newBudget.Value}%");
            }

            if (setSchedule)
            {
                string prevSchedule = CsaiTransit.ScheduleLabel(ref tm.m_lines.m_buffer[lineId]);
                tm.m_lines.m_buffer[lineId].SetActive(activeDay, activeNight);
                changes.Add($"schedule {prevSchedule} → {normalizedSchedule}");
            }

            if (parsedColor.HasValue)
            {
                RunSync(tm.SetLineColor(lineId, parsedColor.Value));
                changes.Add($"color {CsaiTransit.ColorHex(parsedColor.Value)}");
            }

            if (!string.IsNullOrEmpty(newName))
            {
                RunSync(tm.SetLineName(lineId, newName));
                changes.Add($"name '{newName}'");
            }

            tm.UpdateLine(lineId);
            tm.UpdateLinesNow();

            TransportLine updated = tm.m_lines.m_buffer[lineId];
            float totalLengthM = CsaiTransit.ComputeLineLength(ref updated, out _);
            int stopCount = updated.CountStops(lineId);
            int activeVehicles = updated.CountVehicles(lineId);
            updated.GetActive(out bool isDay, out bool isNight);
            int targetVehicles = updated.Complete && (isDay || isNight) ? updated.CalculateTargetVehicleCount() : 0;
            string[] stopRows = stopsEdited ? CollectCurrentStopRows(lineId, mode) : new string[0];

            return CsaiJson.Ok(
                "found", true,
                "line_id", (int)lineId,
                "name", tm.GetLineName(lineId),
                "mode", CsaiTransit.ModeSlug(mode),
                "schedule", CsaiTransit.ScheduleLabel(ref updated),
                "budget_pct", (int)updated.m_budget,
                "color", CsaiTransit.ColorHex(tm.GetLineColor(lineId)),
                "length_m", (double)totalLengthM,
                "stop_count", stopCount,
                "active_vehicles", activeVehicles,
                "target_vehicles", targetVehicles,
                "changes", changes.ToArray(),
                "stops", stopRows);
        }

        private static List<string> CheckLineHops(ushort lineId, TransportInfo.TransportType mode)
        {
            List<string> errors = new List<string>();
            NetManager networks = Singleton<NetManager>.instance;
            TransportLine line = Singleton<TransportManager>.instance.m_lines.m_buffer[lineId];
            int count = line.CountStops(lineId);
            ushort first = line.m_stops;
            ushort current = first;
            int idx = 0;
            while (current != 0 && idx < 256)
            {
                ushort segId = TransportLine.GetNextSegment(current);
                bool failed = segId == 0;
                if (!failed)
                {
                    NetSegment seg = networks.m_segments.m_buffer[segId];
                    failed = (seg.m_flags & NetSegment.Flags.PathFailed) != 0 || seg.m_path == 0;
                }
                if (failed)
                {
                    int nextIdx = (idx + 1) % Math.Max(1, count);
                    Vector3 curPos = networks.m_nodes.m_buffer[current].m_position;
                    ushort nextNode = TransportLine.GetNextStop(current);
                    Vector3 nextPos = nextNode != 0 ? networks.m_nodes.m_buffer[nextNode].m_position : Vector3.zero;
                    errors.Add($"no valid {CsaiTransit.ModeSlug(mode)} route from stop {idx} ({curPos.x:0.0}, {curPos.z:0.0}) to stop {nextIdx} ({nextPos.x:0.0}, {nextPos.z:0.0})");
                }
                ushort next = TransportLine.GetNextStop(current);
                idx++;
                if (next == 0 || next == first)
                    break;
                current = next;
            }
            return errors;
        }

        private static string[] CollectCurrentStopRows(ushort lineId, TransportInfo.TransportType mode)
        {
            NetManager networks = Singleton<NetManager>.instance;
            TransportLine line = Singleton<TransportManager>.instance.m_lines.m_buffer[lineId];
            char sep = CsaiBridgeFormat.Separator;
            List<string> rows = new List<string>();
            ushort first = line.m_stops;
            ushort current = first;
            int idx = 0;
            while (current != 0 && idx < 256)
            {
                NetNode node = networks.m_nodes.m_buffer[current];
                ushort segId = TransportLine.GetNextSegment(current);
                float hopLen = segId != 0 ? networks.m_segments.m_buffer[segId].m_averageLength : 0f;
                string loc = CsaiTransit.DescribeStopLocation(current, mode, node.m_position);
                int elev = CsaiNetworkLookup.ElevationOf(node);
                rows.Add(string.Join(sep.ToString(), new[]
                {
                    idx.ToString(CultureInfo.InvariantCulture),
                    node.m_position.x.ToString("0.0", CultureInfo.InvariantCulture),
                    node.m_position.z.ToString("0.0", CultureInfo.InvariantCulture),
                    elev.ToString(CultureInfo.InvariantCulture),
                    loc,
                    Mathf.RoundToInt(hopLen).ToString(CultureInfo.InvariantCulture),
                }));
                ushort next = TransportLine.GetNextStop(current);
                idx++;
                if (next == 0 || next == first)
                    break;
                current = next;
            }
            return rows.ToArray();
        }
    }
}
