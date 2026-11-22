using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct NetworkPlan
    {
        public NetInfo Info;
        public NetTool.ControlPoint Start;
        public NetTool.ControlPoint Middle;
        public NetTool.ControlPoint End;
        public bool Curved;
        public NetSegment.Flags2 ZoneGridFlags;
    }

    public struct NetworkOutcome
    {
        public string[] Errors;
        public int CostCents;
        public string Estimate;
        public ushort StartJunction;
        public ushort EndJunction;
        public string[] Collisions;
        public string[] Levels;

        public bool Succeeded => Errors.Length == 0;
    }

    public static class CsaiNetworkBuilder
    {
        private const float RayStartHeight = 4000f;
        private const float RayLength = 8000f;
        private const float ElevationStepUnitMetres = 12f;
        private const float ElevationIncrementMetres = 3f;
        private const float TunnelMinDepthMetres = -12f;
        private const int MaxSegmentsPerBuild = 1000;
        private const NetNode.Flags JunctionsThatCannotBeJoined = NetNode.Flags.ForbidLaneConnection;
        private const NetSegment.Flags RoadsThatCannotBeJoined = NetSegment.Flags.Untouchable;
        private const ushort NoRelocatedBuilding = 0;

        public static NetworkPlan Plan(NetInfo info, Vector2 from, Vector2? bend, Vector2 to, float startElevation, float endElevation, string zoning = "")
        {
            ValidateElevation(info, startElevation);
            ValidateElevation(info, endElevation);
            NetSegment.Flags2 zoneFlags = ResolveZoneFlags(info, zoning);

            NetTool.ControlPoint start = PointUnder(info, from, startElevation, ignoreAll: false);
            NetTool.ControlPoint end = PointUnder(info, to, endElevation, ignoreAll: false);

            if (bend.HasValue)
            {
                float middleElevation = (start.m_elevation + end.m_elevation) * 0.5f;
                NetTool.ControlPoint middle = PointUnder(info, bend.Value, middleElevation, ignoreAll: true);
                Vector3 firstLeg = middle.m_position - start.m_position;
                Vector3 secondLeg = end.m_position - middle.m_position;
                if (VectorUtils.LengthSqrXZ(firstLeg) < 1e-4f || VectorUtils.LengthSqrXZ(secondLeg) < 1e-4f)
                    throw new ArgumentException("--bend must be different from both --from and --to");
                middle.m_direction = VectorUtils.NormalizeXZ(firstLeg);
                end.m_direction = VectorUtils.NormalizeXZ(secondLeg);
                middle.m_elevation = middleElevation;
                return new NetworkPlan { Info = info, Start = start, Middle = middle, End = end, Curved = true, ZoneGridFlags = zoneFlags };
            }

            end.m_direction = VectorUtils.NormalizeXZ(end.m_position - start.m_position);
            NetTool.ControlPoint straightMiddle = end;
            straightMiddle.m_node = 0;
            straightMiddle.m_segment = 0;
            straightMiddle.m_position = (start.m_position + end.m_position) * 0.5f;
            straightMiddle.m_elevation = (start.m_elevation + end.m_elevation) * 0.5f;
            return new NetworkPlan { Info = info, Start = start, Middle = straightMiddle, End = end, Curved = false, ZoneGridFlags = zoneFlags };
        }

        public static bool SupportsZoning(NetInfo info)
        {
            return info != null && info.m_netAI is RoadAI road && road.m_enableZoning;
        }

        public static NetSegment.Flags2 ParseZoneFlags(string zoning)
        {
            if (string.IsNullOrEmpty(zoning))
                return NetSegment.Flags2.ZoneBoth;
            switch (zoning.ToLowerInvariant())
            {
                case "both": return NetSegment.Flags2.ZoneBoth;
                case "left": return NetSegment.Flags2.ZoneLeft;
                case "right": return NetSegment.Flags2.ZoneRight;
                case "none": return NetSegment.Flags2.ZoneNone;
                default: throw new ArgumentException($"unknown zoning '{zoning}' (expected both, left, right, or none)");
            }
        }

        public static NetSegment.Flags2 ResolveZoneFlags(NetInfo info, string zoning)
        {
            NetSegment.Flags2 flags = ParseZoneFlags(zoning);
            if (!string.IsNullOrEmpty(zoning) && !SupportsZoning(info))
                throw new ArgumentException($"'{info.GetLocalizedTitle()}' does not have roadside zoning grids");
            return flags;
        }

        public static NetSegment.Flags2 ZoneFlagsOf(NetSegment segment)
        {
            NetSegment.Flags2 bits = segment.m_flags2 & (NetSegment.Flags2.ZoneBoth | NetSegment.Flags2.ZoneNone);
            if ((bits & NetSegment.Flags2.ZoneBoth) == NetSegment.Flags2.ZoneBoth)
                return NetSegment.Flags2.ZoneBoth;
            if ((bits & NetSegment.Flags2.ZoneLeft) != 0)
                return NetSegment.Flags2.ZoneLeft;
            if ((bits & NetSegment.Flags2.ZoneRight) != 0)
                return NetSegment.Flags2.ZoneRight;
            if ((bits & NetSegment.Flags2.ZoneNone) != 0)
                return NetSegment.Flags2.ZoneNone;
            return NetSegment.Flags2.ZoneBoth;
        }

        public static string ZoneLabel(NetSegment.Flags2 flags)
        {
            if ((flags & NetSegment.Flags2.ZoneBoth) == NetSegment.Flags2.ZoneBoth)
                return "both";
            if ((flags & NetSegment.Flags2.ZoneLeft) != 0)
                return "left";
            if ((flags & NetSegment.Flags2.ZoneRight) != 0)
                return "right";
            if ((flags & NetSegment.Flags2.ZoneNone) != 0)
                return "none";
            return "both";
        }

        public static NetworkOutcome Preview(NetworkPlan network)
        {
            NetworkOutcome outcome = Create(network, test: true);
            outcome.Collisions = CsaiCollisions.FromLastCheck();
            return outcome;
        }

        public static NetworkOutcome Build(NetworkPlan network)
        {
            NetworkOutcome preview = Preview(network);
            if (!preview.Succeeded)
                return preview;
            NetworkOutcome built = Create(network, test: false);
            built.CostCents = preview.CostCents;
            built.Estimate = preview.Estimate;
            built.Collisions = preview.Collisions;
            if (built.Levels.Length == 0)
                built.Levels = preview.Levels;
            return built;
        }

        public static string DescribeEnd(NetTool.ControlPoint point)
        {
            if (point.m_node != 0)
                return $"joins junction {point.m_node}";
            if (point.m_segment != 0)
                return $"joins {CsaiNetworkNames.Of(Singleton<NetManager>.instance.m_segments.m_buffer[point.m_segment].Info)} segment {point.m_segment}, splitting it";
            if (point.m_outside)
                return "leaves the map as an outside connection";
            if (point.m_elevation < -0.5f)
                return "ends underground";
            if (point.m_elevation > 0.5f)
                return "ends elevated";
            return "ends on open ground";
        }

        private static void ValidateElevation(NetInfo info, float elevation)
        {
            info.m_netAI.GetElevationLimits(out int minStep, out int maxStep);
            float minMetres = minStep * ElevationStepUnitMetres;
            float maxMetres = maxStep * ElevationStepUnitMetres;
            string title = info.GetLocalizedTitle();

            if (minStep == maxStep)
            {
                if (Mathf.Abs(elevation) > 1e-3f)
                    throw new ArgumentException($"'{title}' cannot be elevated or underground (must stay at 0 m)");
                return;
            }

            if (elevation < minMetres - 1e-3f || elevation > maxMetres + 1e-3f)
            {
                string minText = minMetres < 0f ? $"{minMetres:0} m" : "0 m";
                string maxText = maxMetres > 0f ? $"+{maxMetres:0} m" : "0 m";
                throw new ArgumentException($"elevation {FormatElevation(elevation)} is out of range for '{title}' (allowed: {minText} to {maxText})");
            }

            float steps = elevation / ElevationIncrementMetres;
            if (Mathf.Abs(steps - Mathf.Round(steps)) > 1e-3f)
                throw new ArgumentException($"elevation {FormatElevation(elevation)} must be a multiple of 3 m (e.g. 0, 3, 6, 9, 12, or -12 for tunnels)");

            if (elevation < -1e-3f && elevation > TunnelMinDepthMetres + 1e-3f)
                throw new ArgumentException($"elevation {FormatElevation(elevation)} is not allowed: tunnels start at -12 m (use 0 m for ground or -12 m and deeper for tunnels)");
        }

        private static string FormatElevation(float elevation)
        {
            if (elevation > 1e-3f)
                return $"+{elevation:0.##} m";
            if (elevation < -1e-3f)
                return $"{elevation:0.##} m";
            return "0 m";
        }

        private static NetTool.ControlPoint PointUnder(NetInfo info, Vector2 spot, float elevation, bool ignoreAll)
        {
            Ray straightDown = new Ray(new Vector3(spot.x, RayStartHeight, spot.y), Vector3.down);
            NetNode.Flags ignoreNodes = ignoreAll ? NetNode.Flags.All : JunctionsThatCannotBeJoined;
            NetSegment.Flags ignoreSegments = ignoreAll ? NetSegment.Flags.All : RoadsThatCannotBeJoined;
            Building.Flags ignoreBuildings = ignoreAll ? Building.Flags.All : (info.m_snapBuildingNodes ? Building.Flags.Untouchable : Building.Flags.All);
            bool tunnels = elevation < -1e-3f || info.m_netAI.BuildUnderground();
            bool hit = NetTool.MakeControlPoint(straightDown, RayLength, info, false, ignoreNodes, ignoreSegments, ignoreBuildings, elevation, tunnels, out NetTool.ControlPoint point);
            if (!hit)
                throw new ArgumentException($"({spot.x}, {spot.y}) is outside the map");
            return point;
        }

        private static NetworkOutcome Create(NetworkPlan network, bool test)
        {
            NetSegment.Flags2 previousZoneFlags = NetTool.m_zoneGridFlags;
            NetTool.m_zoneGridFlags = network.ZoneGridFlags;
            try
            {
                FastList<NetTool.NodePosition> nodeBuffer = new FastList<NetTool.NodePosition>();
                ToolBase.ToolErrors errors = NetTool.CreateNode(
                    network.Info, network.Start, network.Middle, network.End,
                    nodeBuffer, MaxSegmentsPerBuild,
                    test, testEnds: true, visualize: false, autoFix: true, needMoney: true,
                    invert: false, switchDir: false, NoRelocatedBuilding,
                    out ushort firstNode, out ushort lastNode, out ushort _, out int cost, out int productionRate);
                string estimate = (network.Info.m_netAI.GetConstructionInfo(productionRate) ?? "").Trim();
                return new NetworkOutcome
                {
                    Errors = CsaiToolErrors.Messages(errors),
                    CostCents = cost,
                    Estimate = estimate,
                    StartJunction = firstNode,
                    EndJunction = lastNode,
                    Levels = DetectLevels(network, nodeBuffer),
                };
            }
            finally
            {
                NetTool.m_zoneGridFlags = previousZoneFlags;
            }
        }

        private static string[] DetectLevels(NetworkPlan network, FastList<NetTool.NodePosition> nodeBuffer)
        {
            List<string> levels = new List<string>();
            if (nodeBuffer == null || nodeBuffer.m_size < 2)
                return levels.ToArray();

            for (int i = 1; i < nodeBuffer.m_size; i++)
            {
                NetTool.NodePosition a = nodeBuffer.m_buffer[i - 1];
                NetTool.NodePosition b = nodeBuffer.m_buffer[i];
                float elevA = a.m_position.y - a.m_terrainHeight;
                float elevB = b.m_position.y - b.m_terrainHeight;
                if (Mathf.Abs(elevA) < 11f && a.m_elevation > -1f && a.m_elevation < 1f)
                    elevA = 0f;
                if (Mathf.Abs(elevB) < 11f && b.m_elevation > -1f && b.m_elevation < 1f)
                    elevB = 0f;
                float minElev = Mathf.Min(elevA, elevB);
                float maxElev = Mathf.Max(elevA, elevB);
                float length = VectorUtils.LengthXZ(b.m_position - a.m_position);
                ToolBase.ToolErrors ignored = ToolBase.ToolErrors.None;
                NetInfo segInfo = network.Info.m_useFixedHeight
                    ? network.Info
                    : network.Info.m_netAI.GetInfo(minElev, maxElev, length, incoming: false, outgoing: false, curved: network.Curved, enableDouble: a.m_double || b.m_double, ref ignored);
                string level = CsaiNetworkNames.LevelOf(segInfo);
                if (levels.Count == 0 || levels[levels.Count - 1] != level)
                    levels.Add(level);
            }
            return levels.ToArray();
        }
    }
}
