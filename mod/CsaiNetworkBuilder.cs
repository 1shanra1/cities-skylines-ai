using System.Collections.Generic;
using ColossalFramework.Globalization;
using ColossalFramework.Math;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct StraightNetwork
    {
        public NetInfo Info;
        public NetTool.ControlPoint Start;
        public NetTool.ControlPoint Middle;
        public NetTool.ControlPoint End;
    }

    public struct NetworkOutcome
    {
        public string[] Errors;
        public int CostCents;
        public ushort StartJunction;
        public ushort EndJunction;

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

        public static StraightNetwork PlanStraight(NetInfo info, Vector2 from, Vector2 to)
        {
            NetTool.ControlPoint start = PointUnder(info, from);
            NetTool.ControlPoint end = PointUnder(info, to);
            end.m_direction = VectorUtils.NormalizeXZ(end.m_position - start.m_position);

            NetTool.ControlPoint middle = end;
            middle.m_node = 0;
            middle.m_segment = 0;
            middle.m_position = (start.m_position + end.m_position) * 0.5f;
            middle.m_elevation = (start.m_elevation + end.m_elevation) * 0.5f;

            return new StraightNetwork { Info = info, Start = start, Middle = middle, End = end };
        }

        public static NetworkOutcome Preview(StraightNetwork network)
        {
            return Create(network, test: true);
        }

        public static NetworkOutcome Build(StraightNetwork network)
        {
            NetworkOutcome preview = Preview(network);
            if (!preview.Succeeded)
                return preview;
            NetworkOutcome built = Create(network, test: false);
            built.CostCents = preview.CostCents;
            return built;
        }

        public static string DescribeEnd(NetTool.ControlPoint point)
        {
            if (point.m_node != 0)
                return $"joins junction {point.m_node}";
            if (point.m_segment != 0)
                return $"joins road segment {point.m_segment}, splitting it";
            if (point.m_outside)
                return "leaves the map as an outside connection";
            return "ends on open ground";
        }

        private static NetTool.ControlPoint PointUnder(NetInfo info, Vector2 spot)
        {
            Ray straightDown = new Ray(new Vector3(spot.x, RayStartHeight, spot.y), Vector3.down);
            Building.Flags buildingsThatCannotBeJoined = info.m_snapBuildingNodes ? Building.Flags.Untouchable : Building.Flags.All;
            bool hit = NetTool.MakeControlPoint(straightDown, RayLength, info, false, JunctionsThatCannotBeJoined, RoadsThatCannotBeJoined, buildingsThatCannotBeJoined, GroundLevel, false, out NetTool.ControlPoint point);
            if (!hit)
                throw new System.ArgumentException($"({spot.x}, {spot.y}) is outside the map");
            return point;
        }

        private static NetworkOutcome Create(StraightNetwork network, bool test)
        {
            ToolBase.ToolErrors errors = NetTool.CreateNode(
                network.Info, network.Start, network.Middle, network.End,
                new FastList<NetTool.NodePosition>(), MaxSegmentsPerBuild,
                test, testEnds: true, visualize: false, autoFix: true, needMoney: true,
                invert: false, switchDir: false, NoRelocatedBuilding,
                out ushort firstNode, out ushort lastNode, out ushort _, out int cost, out int _);
            return new NetworkOutcome
            {
                Errors = MessagesFor(errors),
                CostCents = cost,
                StartJunction = firstNode,
                EndJunction = lastNode,
            };
        }

        private static string[] MessagesFor(ToolBase.ToolErrors errors)
        {
            List<string> messages = new List<string>();
            for (ulong bit = 1; bit != 0 && bit <= (ulong)ToolBase.ToolErrors.LastVisibleError; bit <<= 1)
            {
                ToolBase.ToolErrors error = (ToolBase.ToolErrors)bit;
                if ((errors & error & ToolBase.ToolErrors.VisibleErrors) != 0)
                    messages.Add(InGameText(error));
            }
            if (messages.Count == 0 && errors != ToolBase.ToolErrors.None)
                messages.Add($"the game refused without a visible reason ({errors})");
            return messages.ToArray();
        }

        private static string InGameText(ToolBase.ToolErrors error)
        {
            string key = error.ToString();
            return Locale.Exists("TOOL_ERROR", key) ? Locale.Get("TOOL_ERROR", key) : key;
        }
    }
}
