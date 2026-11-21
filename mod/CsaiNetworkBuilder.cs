using System;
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
    }

    public struct NetworkOutcome
    {
        public string[] Errors;
        public int CostCents;
        public ushort StartJunction;
        public ushort EndJunction;
        public string[] Collisions;

        public bool Succeeded => Errors.Length == 0;
    }

    public static class CsaiNetworkBuilder
    {
        private const float RayStartHeight = 4000f;
        private const float RayLength = 8000f;
        private const float GroundLevel = 0f;
        private const int MaxSegmentsPerBuild = 1000;
        private const NetNode.Flags JunctionsThatCannotBeJoined = NetNode.Flags.ForbidLaneConnection;
        private const NetSegment.Flags RoadsThatCannotBeJoined = NetSegment.Flags.Untouchable;
        private const ushort NoRelocatedBuilding = 0;

        public static NetworkPlan Plan(NetInfo info, Vector2 from, Vector2? bend, Vector2 to)
        {
            NetTool.ControlPoint start = PointUnder(info, from, ignoreAll: false);
            NetTool.ControlPoint end = PointUnder(info, to, ignoreAll: false);

            if (bend.HasValue)
            {
                NetTool.ControlPoint middle = PointUnder(info, bend.Value, ignoreAll: true);
                Vector3 firstLeg = middle.m_position - start.m_position;
                Vector3 secondLeg = end.m_position - middle.m_position;
                if (VectorUtils.LengthSqrXZ(firstLeg) < 1e-4f || VectorUtils.LengthSqrXZ(secondLeg) < 1e-4f)
                    throw new ArgumentException("--bend must be different from both --from and --to");
                middle.m_direction = VectorUtils.NormalizeXZ(firstLeg);
                end.m_direction = VectorUtils.NormalizeXZ(secondLeg);
                middle.m_elevation = (start.m_elevation + end.m_elevation) * 0.5f;
                return new NetworkPlan { Info = info, Start = start, Middle = middle, End = end, Curved = true };
            }

            end.m_direction = VectorUtils.NormalizeXZ(end.m_position - start.m_position);
            NetTool.ControlPoint straightMiddle = end;
            straightMiddle.m_node = 0;
            straightMiddle.m_segment = 0;
            straightMiddle.m_position = (start.m_position + end.m_position) * 0.5f;
            straightMiddle.m_elevation = (start.m_elevation + end.m_elevation) * 0.5f;
            return new NetworkPlan { Info = info, Start = start, Middle = straightMiddle, End = end, Curved = false };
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
            built.Collisions = preview.Collisions;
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
            return "ends on open ground";
        }

        private static NetTool.ControlPoint PointUnder(NetInfo info, Vector2 spot, bool ignoreAll)
        {
            Ray straightDown = new Ray(new Vector3(spot.x, RayStartHeight, spot.y), Vector3.down);
            NetNode.Flags ignoreNodes = ignoreAll ? NetNode.Flags.All : JunctionsThatCannotBeJoined;
            NetSegment.Flags ignoreSegments = ignoreAll ? NetSegment.Flags.All : RoadsThatCannotBeJoined;
            Building.Flags ignoreBuildings = ignoreAll ? Building.Flags.All : (info.m_snapBuildingNodes ? Building.Flags.Untouchable : Building.Flags.All);
            bool hit = NetTool.MakeControlPoint(straightDown, RayLength, info, false, ignoreNodes, ignoreSegments, ignoreBuildings, GroundLevel, false, out NetTool.ControlPoint point);
            if (!hit)
                throw new ArgumentException($"({spot.x}, {spot.y}) is outside the map");
            return point;
        }

        private static NetworkOutcome Create(NetworkPlan network, bool test)
        {
            NetTool.m_zoneGridFlags = NetSegment.Flags2.ZoneBoth;
            ToolBase.ToolErrors errors = NetTool.CreateNode(
                network.Info, network.Start, network.Middle, network.End,
                new FastList<NetTool.NodePosition>(), MaxSegmentsPerBuild,
                test, testEnds: true, visualize: false, autoFix: true, needMoney: true,
                invert: false, switchDir: false, NoRelocatedBuilding,
                out ushort firstNode, out ushort lastNode, out ushort _, out int cost, out int _);
            return new NetworkOutcome
            {
                Errors = CsaiToolErrors.Messages(errors),
                CostCents = cost,
                StartJunction = firstNode,
                EndJunction = lastNode,
            };
        }
    }
}
