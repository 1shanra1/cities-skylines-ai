using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiCollisions
    {
        private const string Demolished = "demolished";
        private const string InTheWay = "in the way";
        private const int BitsPerWord = 64;
        private static readonly FieldInfo CollidingBuildings = typeof(ToolController).GetField("m_collidingBuildings1", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo CollidingBuildings2 = typeof(ToolController).GetField("m_collidingBuildings2", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo CollidingSegments = typeof(ToolController).GetField("m_collidingSegments1", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo CollidingSegments2 = typeof(ToolController).GetField("m_collidingSegments2", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo IsImportantBuilding = typeof(BuildingTool).GetMethod("IsImportantBuilding", BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(BuildingInfo), typeof(ushort) }, null);

        public static string[] FromLastCheck()
        {
            ToolController tools = Singleton<ToolManager>.instance.m_properties;
            List<string> rows = new List<string>();
            foreach (ushort id in Members((ulong[])CollidingBuildings.GetValue(tools)))
                rows.Add(BuildingRow(id));
            foreach (ushort id in Members((ulong[])CollidingSegments.GetValue(tools)))
                rows.Add(SegmentRow(id));
            rows.RemoveAll(row => row == null);
            return rows.ToArray();
        }

        public static void MergeLastCheckMasks(ref ulong[] buildings, ref ulong[] segments)
        {
            ToolController tools = Singleton<ToolManager>.instance.m_properties;
            if (tools == null)
                return;
            MergeMask(ref buildings, (ulong[])CollidingBuildings.GetValue(tools));
            MergeMask(ref segments, (ulong[])CollidingSegments.GetValue(tools));
        }

        public static void ApplyMasks(ulong[] buildings, ulong[] segments)
        {
            ToolController tools = Singleton<ToolManager>.instance.m_properties;
            if (tools == null)
                return;
            tools.ClearColliding();
            CopyMask(buildings, (ulong[])CollidingBuildings.GetValue(tools));
            CopyMask(buildings, (ulong[])CollidingBuildings2.GetValue(tools));
            CopyMask(segments, (ulong[])CollidingSegments.GetValue(tools));
            CopyMask(segments, (ulong[])CollidingSegments2.GetValue(tools));
        }

        private static void MergeMask(ref ulong[] target, ulong[] source)
        {
            if (source == null)
                return;
            if (target == null || target.Length != source.Length)
                target = new ulong[source.Length];
            for (int i = 0; i < source.Length; i++)
                target[i] |= source[i];
        }

        private static void CopyMask(ulong[] source, ulong[] target)
        {
            if (source == null || target == null)
                return;
            int count = Mathf.Min(source.Length, target.Length);
            for (int i = 0; i < count; i++)
                target[i] = source[i];
        }

        private static IEnumerable<ushort> Members(ulong[] mask)
        {
            for (int word = 0; word < mask.Length; word++)
                if (mask[word] != 0)
                    for (int bit = 0; bit < BitsPerWord; bit++)
                        if ((mask[word] & (1UL << bit)) != 0)
                            yield return (ushort)(word * BitsPerWord + bit);
        }

        private static string BuildingRow(ushort id)
        {
            Building building = Singleton<BuildingManager>.instance.m_buildings.m_buffer[id];
            if (building.Info == null)
                return null;
            bool important = (bool)IsImportantBuilding.Invoke(null, new object[] { building.Info, id });
            string verdict = important ? InTheWay : Demolished;
            ushort junction = JunctionCarrying(id);
            if (junction != 0)
            {
                NetNode node = Singleton<NetManager>.instance.m_nodes.m_buffer[junction];
                return Row(verdict, "junction", junction, CsaiNetworkNames.Of(node.Info), node.m_position);
            }
            return Row(verdict, "building", id, Singleton<BuildingManager>.instance.GetBuildingName(id, InstanceID.Empty), building.m_position);
        }

        private static ushort JunctionCarrying(ushort building)
        {
            NetNode[] nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            for (int node = 1; node < nodes.Length; node++)
                if (nodes[node].m_flags != NetNode.Flags.None && nodes[node].m_building == building)
                    return (ushort)node;
            return 0;
        }

        private static string SegmentRow(ushort id)
        {
            NetSegment segment = Singleton<NetManager>.instance.m_segments.m_buffer[id];
            NetInfo info = segment.Info;
            if (info == null)
                return null;
            bool untouchable = (segment.m_flags & NetSegment.Flags.Untouchable) != 0;
            bool publicService = ItemClass.GetPublicServiceIndex(info.m_class.m_service) != -1;
            bool privateService = ItemClass.GetPrivateServiceIndex(info.m_class.m_service) != -1;
            if (untouchable || (publicService && !info.m_autoRemove))
                return Row(InTheWay, "segment", id, CsaiNetworkNames.Of(info), segment.m_middlePosition);
            if (privateService || info.m_autoRemove)
                return Row(Demolished, "segment", id, CsaiNetworkNames.Of(info), segment.m_middlePosition);
            return null;
        }

        private static string Row(string verdict, string kind, ushort id, string name, Vector3 position)
        {
            return string.Join(CsaiBridgeFormat.Separator.ToString(), new[]
            {
                verdict,
                kind,
                id.ToString(),
                name,
                position.x.ToString("0.0", CultureInfo.InvariantCulture),
                position.z.ToString("0.0", CultureInfo.InvariantCulture),
            });
        }
    }
}
