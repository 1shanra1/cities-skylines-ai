using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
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

        public static NetworkRows InArea(AreaOnGround area)
        {
            NetManager networks = Singleton<NetManager>.instance;
            List<string> segments = new List<string>();
            HashSet<ushort> junctions = new HashSet<ushort>();

            for (int id = 1; id < networks.m_segments.m_size; id++)
            {
                NetSegment segment = networks.m_segments.m_buffer[id];
                if (!IsVisibleNetwork(segment) || !Touches(area, segment, networks))
                    continue;
                segments.Add(SegmentRow((ushort)id, segment));
                junctions.Add(segment.m_startNode);
                junctions.Add(segment.m_endNode);
            }

            List<string> junctionRows = new List<string>();
            foreach (ushort junction in junctions)
                junctionRows.Add(JunctionRow(junction, networks.m_nodes.m_buffer[junction], area));
            return new NetworkRows { Segments = segments.ToArray(), Junctions = junctionRows.ToArray() };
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

        private static string SegmentRow(ushort id, NetSegment segment)
        {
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
                segment.m_averageLength);
        }

        private static string JunctionRow(ushort id, NetNode node, AreaOnGround area)
        {
            return Row(id, node.m_position.x, node.m_position.z, node.CountSegments(), area.Contains(node.m_position) ? 1 : 0);
        }

        private static string LevelOf(NetInfo info)
        {
            if (info.m_netAI.IsUnderground())
                return "tunnel";
            return info.m_netAI.IsOverground() ? "raised" : "ground";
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
