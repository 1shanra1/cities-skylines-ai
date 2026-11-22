using System;
using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
using ColossalFramework.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiTransit
    {
        public static bool IsSupportedMode(TransportInfo info)
        {
            if (info == null)
                return false;
            if (info.m_class != null && info.m_class.m_level != ItemClass.Level.Level1)
                return false;
            return info.m_transportType == TransportInfo.TransportType.Bus
                || info.m_transportType == TransportInfo.TransportType.Metro
                || info.m_transportType == TransportInfo.TransportType.Train;
        }

        public static string ModeSlug(TransportInfo.TransportType type)
        {
            switch (type)
            {
                case TransportInfo.TransportType.Bus: return "bus";
                case TransportInfo.TransportType.Metro: return "metro";
                case TransportInfo.TransportType.Train: return "train";
                default: return type.ToString().ToLowerInvariant();
            }
        }

        public static TransportInfo.TransportType? ParseModeFilter(string mode)
        {
            if (string.IsNullOrEmpty(mode))
                return null;
            string norm = mode.Trim().ToLowerInvariant();
            if (norm == "bus" || norm == "buses")
                return TransportInfo.TransportType.Bus;
            if (norm == "metro" || norm == "subway")
                return TransportInfo.TransportType.Metro;
            if (norm == "train" || norm == "trains" || norm == "rail")
                return TransportInfo.TransportType.Train;
            throw new ArgumentException($"unknown transit mode '{mode}' (choose bus, metro, or train)");
        }

        public static string ListLines(string modeFilter)
        {
            TransportInfo.TransportType? filter = ParseModeFilter(modeFilter);
            TransportManager tm = Singleton<TransportManager>.instance;
            List<string> rows = new List<string>();
            bool hasBusLines = false;
            char sep = CsaiBridgeFormat.Separator;

            for (ushort id = 1; id < tm.m_lines.m_size; id++)
            {
                TransportLine line = tm.m_lines.m_buffer[id];
                if (!IsPlayerLine(ref line))
                    continue;

                TransportInfo info = line.Info;
                if (info.m_transportType == TransportInfo.TransportType.Bus)
                    hasBusLines = true;
                if (filter.HasValue && info.m_transportType != filter.Value)
                    continue;

                string name = tm.GetLineName(id);
                string mode = ModeSlug(info.m_transportType);
                int stops = line.CountStops(id);
                float lengthM = ComputeLineLength(ref line, out bool hasBrokenHop);
                string schedule = ScheduleLabel(ref line);
                string status = StatusLabel(ref line, hasBrokenHop);
                int activeVehicles = line.CountVehicles(id);
                line.GetActive(out bool isDay, out bool isNight);
                int targetVehicles = line.Complete && (isDay || isNight) ? line.CalculateTargetVehicleCount() : 0;
                int budgetPct = line.m_budget;
                int residents = (int)line.m_passengers.m_residentPassengers.m_averageCount;
                int tourists = (int)line.m_passengers.m_touristPassengers.m_averageCount;
                int tripsSaved = CalculateTripsSavedPct(ref line);
                string colorHex = ColorHex(tm.GetLineColor(id));

                rows.Add(string.Join(sep.ToString(), new[]
                {
                    id.ToString(CultureInfo.InvariantCulture),
                    name,
                    mode,
                    status,
                    schedule,
                    stops.ToString(CultureInfo.InvariantCulture),
                    Mathf.RoundToInt(lengthM).ToString(CultureInfo.InvariantCulture),
                    activeVehicles.ToString(CultureInfo.InvariantCulture),
                    targetVehicles.ToString(CultureInfo.InvariantCulture),
                    budgetPct.ToString(CultureInfo.InvariantCulture),
                    residents.ToString(CultureInfo.InvariantCulture),
                    tourists.ToString(CultureInfo.InvariantCulture),
                    tripsSaved.ToString(CultureInfo.InvariantCulture),
                    colorHex,
                }));
            }

            CountBusDepots(out int totalDepots, out int activeDepots);

            return CsaiJson.Ok(
                "mode_filter", filter.HasValue ? ModeSlug(filter.Value) : "",
                "lines", rows.ToArray(),
                "has_bus_lines", hasBusLines,
                "bus_depot_count", totalDepots,
                "active_bus_depot_count", activeDepots);
        }

        public static string InspectLine(ushort id)
        {
            TransportManager tm = Singleton<TransportManager>.instance;
            if (id == 0 || id >= tm.m_lines.m_size)
                return CsaiJson.Ok("found", false, "kind", "");

            TransportLine line = tm.m_lines.m_buffer[id];
            if (!IsPlayerLine(ref line))
                return CsaiJson.Ok("found", false, "kind", "");

            TransportInfo info = line.Info;
            NetManager networks = Singleton<NetManager>.instance;
            string name = tm.GetLineName(id);
            string mode = ModeSlug(info.m_transportType);
            string modeTitle = Locale.Exists("TRANSPORT_LINE", info.name)
                ? Locale.Get("TRANSPORT_LINE", info.name)
                : $"{char.ToUpperInvariant(mode[0])}{mode.Substring(1)} Line";

            bool hasBrokenHop = false;
            float totalLengthM = 0f;
            List<string> stopRows = new List<string>();
            List<string> problems = new List<string>();
            HashSet<string> seenProblems = new HashSet<string>();
            char sep = CsaiBridgeFormat.Separator;

            ushort firstStop = line.m_stops;
            ushort current = firstStop;
            int idx = 0;
            while (current != 0 && idx < 256)
            {
                NetNode node = networks.m_nodes.m_buffer[current];
                ushort nextSegId = TransportLine.GetNextSegment(current);
                float hopLength = 0f;
                string hopStatus = "missing";
                if (nextSegId != 0)
                {
                    NetSegment seg = networks.m_segments.m_buffer[nextSegId];
                    hopLength = seg.m_averageLength;
                    totalLengthM += hopLength;
                    if ((seg.m_flags & NetSegment.Flags.PathFailed) != 0 || seg.m_path == 0)
                    {
                        hopStatus = "no path";
                        hasBrokenHop = true;
                    }
                    else if ((seg.m_flags & NetSegment.Flags.WaitingPath) != 0)
                    {
                        hopStatus = "calculating";
                    }
                    else
                    {
                        hopStatus = "ok";
                    }
                }
                else
                {
                    hasBrokenHop = true;
                }

                int waiting = line.CalculatePassengerCount(current);
                string location = DescribeStopLocation(current, info.m_transportType, node.m_position);
                int elevation = CsaiNetworkLookup.ElevationOf(node);

                stopRows.Add(string.Join(sep.ToString(), new[]
                {
                    idx.ToString(CultureInfo.InvariantCulture),
                    current.ToString(CultureInfo.InvariantCulture),
                    node.m_position.x.ToString("0.0", CultureInfo.InvariantCulture),
                    node.m_position.z.ToString("0.0", CultureInfo.InvariantCulture),
                    elevation.ToString(CultureInfo.InvariantCulture),
                    location,
                    waiting.ToString(CultureInfo.InvariantCulture),
                    Mathf.RoundToInt(hopLength).ToString(CultureInfo.InvariantCulture),
                    hopStatus,
                }));

                foreach (string row in CsaiProblems.ForJunction(current))
                {
                    if (seenProblems.Add(row))
                        problems.Add(row);
                }

                ushort next = TransportLine.GetNextStop(current);
                idx++;
                if (next == 0 || next == firstStop)
                    break;
                current = next;
            }

            if (line.m_totalLength > 0f)
                totalLengthM = line.m_totalLength;

            int activeVehicles = line.CountVehicles(id);
            line.GetActive(out bool isDay, out bool isNight);
            int targetVehicles = line.Complete && (isDay || isNight) ? line.CalculateTargetVehicleCount() : 0;
            VehiclePassengers(ref line, out int aboard, out int capacity);

            string busDepotWarning = "";
            if (info.m_transportType == TransportInfo.TransportType.Bus)
            {
                CountBusDepots(out int totalDepots, out int activeDepots);
                if (totalDepots == 0)
                    busDepotWarning = "No Bus Depot is built — this line will stay at 0 vehicles until you place and power a Bus Depot.";
                else if (activeDepots == 0)
                    busDepotWarning = "All Bus Depots are currently turned off or inactive — this line cannot spawn vehicles.";
            }

            return CsaiJson.Ok(
                "found", true,
                "kind", "transit_line",
                "id", (int)id,
                "name", name,
                "mode", mode,
                "mode_title", modeTitle,
                "complete", line.Complete,
                "status", StatusLabel(ref line, hasBrokenHop),
                "schedule", ScheduleLabel(ref line),
                "budget_pct", (int)line.m_budget,
                "color", ColorHex(tm.GetLineColor(id)),
                "length_m", (double)totalLengthM,
                "stop_count", idx,
                "active_vehicles", activeVehicles,
                "target_vehicles", targetVehicles,
                "passengers_aboard", aboard,
                "vehicle_capacity", capacity,
                "weekly_residents", (int)line.m_passengers.m_residentPassengers.m_averageCount,
                "weekly_tourists", (int)line.m_passengers.m_touristPassengers.m_averageCount,
                "trips_saved_pct", CalculateTripsSavedPct(ref line),
                "bus_depot_warning", busDepotWarning,
                "stops", stopRows.ToArray(),
                "problems", problems.ToArray());
        }

        internal static bool IsPlayerLine(ref TransportLine line)
        {
            if ((line.m_flags & (TransportLine.Flags.Created | TransportLine.Flags.Deleted | TransportLine.Flags.Temporary)) != TransportLine.Flags.Created)
                return false;
            if (line.m_building != 0)
                return false;
            return IsSupportedMode(line.Info);
        }

        internal static string ScheduleLabel(ref TransportLine line)
        {
            line.GetActive(out bool day, out bool night);
            if (day && night)
                return "24h";
            if (day)
                return "day";
            if (night)
                return "night";
            return "paused";
        }

        internal static string StatusLabel(ref TransportLine line, bool hasBrokenHop)
        {
            if (!line.Complete)
                return "incomplete";
            if (hasBrokenHop)
                return "broken path";
            line.GetActive(out bool day, out bool night);
            if (!day && !night)
                return "paused";
            return "active";
        }

        internal static float ComputeLineLength(ref TransportLine line, out bool hasBrokenHop)
        {
            hasBrokenHop = false;
            float sum = 0f;
            NetManager networks = Singleton<NetManager>.instance;
            ushort first = line.m_stops;
            ushort current = first;
            int guard = 0;
            while (current != 0 && guard < 256)
            {
                ushort segId = TransportLine.GetNextSegment(current);
                if (segId != 0)
                {
                    NetSegment seg = networks.m_segments.m_buffer[segId];
                    sum += seg.m_averageLength;
                    if ((seg.m_flags & NetSegment.Flags.PathFailed) != 0 || seg.m_path == 0)
                        hasBrokenHop = true;
                }
                else
                {
                    hasBrokenHop = true;
                }
                ushort next = TransportLine.GetNextStop(current);
                guard++;
                if (next == 0 || next == first)
                    break;
                current = next;
            }
            return line.m_totalLength > 0f ? line.m_totalLength : sum;
        }

        internal static int CalculateTripsSavedPct(ref TransportLine line)
        {
            int tourists = (int)line.m_passengers.m_touristPassengers.m_averageCount;
            int residents = (int)line.m_passengers.m_residentPassengers.m_averageCount;
            int total = residents + tourists;
            if (total == 0)
                return 0;

            int teens = (int)line.m_passengers.m_teenPassengers.m_averageCount;
            int young = (int)line.m_passengers.m_youngPassengers.m_averageCount;
            int adults = (int)line.m_passengers.m_adultPassengers.m_averageCount;
            int seniors = (int)line.m_passengers.m_seniorPassengers.m_averageCount;
            int carOwning = (int)line.m_passengers.m_carOwningPassengers.m_averageCount;

            int weighted = 0;
            weighted += teens * 5;
            weighted += young * ((15 * residents + 20 * tourists + (total >> 1)) / total);
            weighted += adults * ((20 * residents + 20 * tourists + (total >> 1)) / total);
            weighted += seniors * ((10 * residents + 20 * tourists + (total >> 1)) / total);
            if (weighted == 0)
                return 0;

            int pct = (int)(((long)carOwning * 10000L + (weighted >> 1)) / weighted);
            return Mathf.Clamp(pct, 0, 100);
        }

        internal static void CountBusDepots(out int total, out int active)
        {
            total = 0;
            active = 0;
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            for (int id = 1; id < buildings.m_buildings.m_size; id++)
            {
                Building data = buildings.m_buildings.m_buffer[id];
                if ((data.m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created)
                    continue;
                if ((data.m_flags & Building.Flags.Untouchable) != 0)
                    continue;
                BuildingInfo info = data.Info;
                if (info == null)
                    continue;
                DepotAI depot = info.m_buildingAI as DepotAI;
                if (depot == null || depot is TransportStationAI)
                    continue;
                if (depot.m_transportInfo == null || depot.m_transportInfo.m_transportType != TransportInfo.TransportType.Bus)
                    continue;
                total++;
                if ((data.m_flags & Building.Flags.Collapsed) == 0 && data.m_fireIntensity == 0 && data.m_productionRate > 0)
                    active++;
            }
        }

        private static void VehiclePassengers(ref TransportLine line, out int aboard, out int capacity)
        {
            aboard = 0;
            capacity = 0;
            VehicleManager vehicles = Singleton<VehicleManager>.instance;
            ushort vid = line.m_vehicles;
            int guard = 0;
            while (vid != 0 && guard++ < 16384)
            {
                VehicleInfo info = vehicles.m_vehicles.m_buffer[vid].Info;
                if (info != null && info.m_vehicleAI != null)
                {
                    info.m_vehicleAI.GetBufferStatus(vid, ref vehicles.m_vehicles.m_buffer[vid], out _, out int cur, out int max);
                    aboard += cur;
                    capacity += max;
                }
                vid = vehicles.m_vehicles.m_buffer[vid].m_nextLineVehicle;
            }
        }

        internal static string DescribeStopLocation(ushort stopNodeId, TransportInfo.TransportType mode, Vector3 pos)
        {
            NetManager networks = Singleton<NetManager>.instance;
            uint laneId = networks.m_nodes.m_buffer[stopNodeId].m_lane;
            ushort hostSegment = laneId != 0 && laneId < networks.m_lanes.m_size
                ? networks.m_lanes.m_buffer[laneId].m_segment
                : (ushort)0;

            if (mode == TransportInfo.TransportType.Metro || mode == TransportInfo.TransportType.Train)
            {
                ushort stationId = FindNearestStation(pos, mode, hostSegment);
                if (stationId != 0)
                {
                    BuildingManager buildings = Singleton<BuildingManager>.instance;
                    string stationName = buildings.GetBuildingName(stationId, InstanceID.Empty)
                        ?? buildings.m_buildings.m_buffer[stationId].Info.GetLocalizedTitle();
                    return $"at {stationName} (building {stationId})";
                }
            }

            if (hostSegment != 0)
            {
                string street = networks.GetSegmentName(hostSegment);
                if (!string.IsNullOrEmpty(street))
                    return $"on {street} (segment {hostSegment})";
                NetInfo info = networks.m_segments.m_buffer[hostSegment].Info;
                if (info != null)
                    return $"on {CsaiNetworkNames.Of(info)} (segment {hostSegment})";
            }

            return "";
        }

        private static ushort FindNearestStation(Vector3 pos, TransportInfo.TransportType mode, ushort hostSegment)
        {
            if (hostSegment != 0)
            {
                ushort owner = NetSegment.FindOwnerBuilding(hostSegment, 200f);
                if (owner != 0)
                {
                    ushort parent = Building.FindParentBuilding(owner);
                    if (parent != 0)
                        owner = parent;
                    return owner;
                }
            }

            BuildingManager buildings = Singleton<BuildingManager>.instance;
            ushort bestId = 0;
            float bestDistSq = 80f * 80f;
            for (int id = 1; id < buildings.m_buildings.m_size; id++)
            {
                Building data = buildings.m_buildings.m_buffer[id];
                if ((data.m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created)
                    continue;
                if ((data.m_flags & Building.Flags.Untouchable) != 0)
                    continue;
                TransportStationAI station = data.Info?.m_buildingAI as TransportStationAI;
                if (station == null)
                    continue;
                TransportInfo p = station.GetTransportLineInfo();
                TransportInfo s = station.GetSecondaryTransportLineInfo();
                bool matches = (p != null && p.m_transportType == mode) || (s != null && s.m_transportType == mode);
                if (!matches)
                    continue;
                float dx = data.m_position.x - pos.x;
                float dz = data.m_position.z - pos.z;
                float d2 = dx * dx + dz * dz;
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestId = (ushort)id;
                }
            }
            return bestId;
        }

        internal static string ColorHex(Color colour)
        {
            Color32 bytes = colour;
            return "#" + bytes.r.ToString("x2") + bytes.g.ToString("x2") + bytes.b.ToString("x2");
        }
    }
}
