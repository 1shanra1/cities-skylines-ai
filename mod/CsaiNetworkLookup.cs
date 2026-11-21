using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct AreaOnGround
    {
        public float CentreX;
        public float CentreZ;
        public float Width;

        public bool Contains(Vector3 point)
        {
            float half = Width / 2f;
            return Mathf.Abs(point.x - CentreX) <= half && Mathf.Abs(point.z - CentreZ) <= half;
        }
    }

    public struct NetworkRows
    {
        public string[] Segments;
        public string[] Junctions;
    }

    public static class CsaiNetworkLookup
    {
        public const char Separator = '\t';
        private const ItemClass.Layer VisibleLayers = ItemClass.Layer.Default | ItemClass.Layer.WaterPipes | ItemClass.Layer.MetroTunnels;
        private const int PiecesWhereARoadSimplyContinues = 2;
        private const int SegmentSlotsPerJunction = 8;
        private const int MostSegmentsFollowed = 5000;
        private const int CurveSamples = 16;

        public static NetworkRows InArea(AreaOnGround area)
        {
            NetManager networks = Singleton<NetManager>.instance;
            HashSet<ushort> inArea = new HashSet<ushort>();
            for (int id = 1; id < networks.m_segments.m_size; id++)
            {
                NetSegment segment = networks.m_segments.m_buffer[id];
                if (IsVisibleNetwork(segment) && Touches(area, segment, networks))
                    inArea.Add((ushort)id);
            }

            HashSet<ushort> listed = FollowedToTheirEnds(inArea, networks);
            List<string> segments = new List<string>();
            HashSet<ushort> junctions = new HashSet<ushort>();
            foreach (ushort id in listed)
            {
                NetSegment segment = networks.m_segments.m_buffer[id];
                segments.Add(SegmentRow(id, segment, inArea.Contains(id)));
                junctions.Add(segment.m_startNode);
                junctions.Add(segment.m_endNode);
            }

            List<string> junctionRows = new List<string>();
            foreach (ushort junction in junctions)
                junctionRows.Add(JunctionRow(junction, networks.m_nodes.m_buffer[junction], area));
            return new NetworkRows { Segments = segments.ToArray(), Junctions = junctionRows.ToArray() };
        }

        private static HashSet<ushort> FollowedToTheirEnds(HashSet<ushort> inArea, NetManager networks)
        {
            HashSet<ushort> listed = new HashSet<ushort>(inArea);
            Queue<ushort> toFollow = new Queue<ushort>(inArea);
            while (toFollow.Count > 0 && listed.Count < MostSegmentsFollowed)
            {
                NetSegment segment = networks.m_segments.m_buffer[toFollow.Dequeue()];
                foreach (ushort junction in new[] { segment.m_startNode, segment.m_endNode })
                {
                    NetNode node = networks.m_nodes.m_buffer[junction];
                    if (node.CountSegments() != PiecesWhereARoadSimplyContinues)
                        continue;
                    for (int slot = 0; slot < SegmentSlotsPerJunction; slot++)
                    {
                        ushort next = node.GetSegment(slot);
                        if (next != 0 && IsVisibleNetwork(networks.m_segments.m_buffer[next]) && listed.Add(next))
                            toFollow.Enqueue(next);
                    }
                }
            }
            return listed;
        }

        private static bool IsVisibleNetwork(NetSegment segment)
        {
            if ((segment.m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) != NetSegment.Flags.Created)
                return false;
            NetInfo info = segment.Info;
            return info != null && (info.m_class.m_layer & VisibleLayers) != 0;
        }

        private static bool Touches(AreaOnGround area, NetSegment segment, NetManager networks)
        {
            return area.Contains(segment.m_middlePosition)
                || area.Contains(networks.m_nodes.m_buffer[segment.m_startNode].m_position)
                || area.Contains(networks.m_nodes.m_buffer[segment.m_endNode].m_position);
        }

        private static string SegmentRow(ushort id, NetSegment segment, bool insideArea)
        {
            NetManager networks = Singleton<NetManager>.instance;
            NetInfo info = segment.Info;
            bool forwardOnly = info.m_hasForwardVehicleLanes && !info.m_hasBackwardVehicleLanes;
            bool backwardOnly = info.m_hasBackwardVehicleLanes && !info.m_hasForwardVehicleLanes;
            bool inverted = (segment.m_flags & NetSegment.Flags.Invert) != 0;
            bool flowsFromStartToEnd = forwardOnly ? !inverted : inverted;
            return Row(
                id,
                segment.m_startNode,
                segment.m_endNode,
                CsaiNetworkNames.Of(info),
                LevelOf(info),
                forwardOnly || backwardOnly ? 1 : 0,
                flowsFromStartToEnd ? 1 : 0,
                info.m_forwardVehicleLaneCount + info.m_backwardVehicleLaneCount,
                LengthAlong(segment, networks),
                insideArea ? 1 : 0);
        }

        public static float LengthAlong(NetSegment segment, NetManager networks)
        {
            Vector3 start = networks.m_nodes.m_buffer[segment.m_startNode].m_position;
            Vector3 end = networks.m_nodes.m_buffer[segment.m_endNode].m_position;
            NetSegment.CalculateMiddlePoints(start, segment.m_startDirection, end, segment.m_endDirection, true, true, out Vector3 middle1, out Vector3 middle2);
            Bezier3 curve = new Bezier3(start, middle1, middle2, end);
            float length = 0f;
            Vector3 previous = start;
            for (int step = 1; step <= CurveSamples; step++)
            {
                Vector3 next = curve.Position((float)step / CurveSamples);
                length += VectorUtils.LengthXZ(next - previous);
                previous = next;
            }
            return length;
        }

        private static string JunctionRow(ushort id, NetNode node, AreaOnGround area)
        {
            return Row(id, node.m_position.x, node.m_position.z, node.CountSegments(), area.Contains(node.m_position) ? 1 : 0, ElevationOf(node));
        }

        public static int ElevationOf(NetNode node)
        {
            NetInfo info = node.Info;
            if (info == null || info.m_class.m_layer == ItemClass.Layer.WaterPipes)
                return 0;
            bool underground = (node.m_flags & NetNode.Flags.Underground) != 0 || info.m_netAI.IsUnderground();
            return underground ? -(int)node.m_elevation : (int)node.m_elevation;
        }

        public static string LevelOf(NetInfo info)
        {
            return CsaiNetworkNames.LevelOf(info);
        }

        private static string Row(params object[] fields)
        {
            string[] texts = new string[fields.Length];
            for (int i = 0; i < fields.Length; i++)
                texts[i] = fields[i] is float number ? number.ToString("0.0", CultureInfo.InvariantCulture) : fields[i].ToString();
            return string.Join(Separator.ToString(), texts);
        }
    }
}
