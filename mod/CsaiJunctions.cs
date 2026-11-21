using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiJunctions
    {
        private const int SegmentSlotsPerJunction = 8;
        private const int MaxStreetWalkSteps = 36864;
        private const VehicleInfo.VehicleType RoadVehicles = VehicleInfo.VehicleType.Car | VehicleInfo.VehicleType.Tram | VehicleInfo.VehicleType.Trolleybus;

        private static readonly MethodInfo RoadCanEnableTrafficLights = typeof(RoadBaseAI).GetMethod(
            "CanEnableTrafficLights", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo RoadCanEnableYield = typeof(RoadBaseAI).GetMethod(
            "CanEnableYield", BindingFlags.NonPublic | BindingFlags.Instance);

        public static string Inspect(ushort nodeId)
        {
            NetManager networks = Singleton<NetManager>.instance;
            if (!TryGetNode(networks, nodeId, out NetNode node))
                return CsaiJson.Ok("found", false, "kind", "");

            NetInfo info = node.Info;
            bool outOfArea = Singleton<GameAreaManager>.instance.PointOutOfArea(node.m_position, 0f);
            bool isJunction = (node.m_flags & NetNode.Flags.Junction) != 0;
            bool lightsOn = (node.m_flags & NetNode.Flags.TrafficLights) != 0;
            string lightsReason = "";
            string yieldReason = "";
            bool canToggleLights = !outOfArea && isJunction && CanToggleTrafficLights(nodeId, node, info, out lightsReason);
            bool canToggleYieldNow = !outOfArea && isJunction && CanToggleYield(nodeId, node, info, ignoreTrafficLights: false, out yieldReason);
            bool canToggleYieldWhenOff = !outOfArea && isJunction && CanToggleYield(nodeId, node, info, ignoreTrafficLights: true, out _);

            List<string> legs = new List<string>();
            for (int slot = 0; slot < SegmentSlotsPerJunction; slot++)
            {
                ushort segId = node.GetSegment(slot);
                if (segId == 0)
                    continue;
                NetSegment seg = networks.m_segments.m_buffer[segId];
                if ((seg.m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) != NetSegment.Flags.Created || seg.Info == null)
                    continue;

                string segType = CsaiNetworkNames.Of(seg.Info);
                string street = networks.GetSegmentName(segId);
                if (string.IsNullOrEmpty(street))
                    street = segType;

                bool isStart = seg.m_startNode == nodeId;
                bool inverted = (seg.m_flags & NetSegment.Flags.Invert) != 0;
                bool hasIncoming = (isStart != inverted) ? seg.Info.m_hasBackwardVehicleLanes : seg.Info.m_hasForwardVehicleLanes;
                bool hasOutgoing = (isStart != inverted) ? seg.Info.m_hasForwardVehicleLanes : seg.Info.m_hasBackwardVehicleLanes;
                string flow = (hasIncoming && hasOutgoing) ? "two-way" : (hasIncoming ? "incoming" : (hasOutgoing ? "outgoing" : "none"));

                NetSegment.Flags yieldFlag = isStart ? NetSegment.Flags.YieldStart : NetSegment.Flags.YieldEnd;
                bool hasStopSign = (seg.m_flags & yieldFlag) != 0;
                bool legEligible = isJunction && IsLegYieldEligible(info, seg.Info) && hasIncoming;
                string bearing = DirectionLabel(seg.GetDirection(nodeId));

                legs.Add(string.Join(CsaiBridgeFormat.Separator.ToString(), new[]
                {
                    segId.ToString(),
                    street,
                    segType,
                    flow,
                    hasStopSign ? "1" : "0",
                    legEligible ? "1" : "0",
                    bearing,
                }));
            }

            return CsaiJson.Ok(
                "found", true,
                "kind", "junction",
                "id", (int)nodeId,
                "network_type", CsaiNetworkNames.Of(info),
                "x", (double)node.m_position.x,
                "z", (double)node.m_position.z,
                "elevation", CsaiNetworkLookup.ElevationOf(node),
                "out_of_area", outOfArea,
                "is_junction", isJunction,
                "segment_count", node.CountSegments(),
                "traffic_lights", lightsOn,
                "can_toggle_lights", canToggleLights,
                "lights_reason", outOfArea ? "outside owned area" : lightsReason,
                "can_toggle_stop_signs", canToggleYieldNow,
                "stop_signs_when_lights_off", canToggleYieldWhenOff,
                "stop_signs_reason", outOfArea ? "outside owned area" : yieldReason,
                "legs", legs.ToArray(),
                "problems", CsaiProblems.ForJunction(nodeId));
        }

        public static string SetTrafficLights(ushort nodeId, bool turnOn)
        {
            NetManager networks = Singleton<NetManager>.instance;
            if (!TryGetNode(networks, nodeId, out NetNode node))
                return CsaiJson.Ok("found", false);

            if (Singleton<GameAreaManager>.instance.PointOutOfArea(node.m_position, 0f))
                throw new InvalidOperationException($"Junction {nodeId} is outside your owned area.");

            if ((node.m_flags & NetNode.Flags.Junction) == 0)
            {
                int count = node.CountSegments();
                throw new InvalidOperationException($"Junction {nodeId} is not an intersection ({count} {(count == 1 ? "segment" : "segments")}).");
            }

            if (!CanToggleTrafficLights(nodeId, node, node.Info, out string reason))
                throw new InvalidOperationException(reason);

            bool wasOn = (node.m_flags & NetNode.Flags.TrafficLights) != 0;
            if (wasOn != turnOn)
            {
                if (turnOn)
                    networks.m_nodes.m_buffer[nodeId].m_flags |= NetNode.Flags.TrafficLights | NetNode.Flags.CustomTrafficLights;
                else
                    networks.m_nodes.m_buffer[nodeId].m_flags = (networks.m_nodes.m_buffer[nodeId].m_flags & ~NetNode.Flags.TrafficLights) | NetNode.Flags.CustomTrafficLights;

                node.Info.m_netAI.UpdateNodeFlags(nodeId, ref networks.m_nodes.m_buffer[nodeId]);
                networks.UpdateNodeRenderer(nodeId, updateGroup: true);
                networks.m_yieldLights.Disable();
            }

            bool nowOn = (networks.m_nodes.m_buffer[nodeId].m_flags & NetNode.Flags.TrafficLights) != 0;
            int stopSignCount = CountStopSignsAt(networks, nodeId);
            return CsaiJson.Ok(
                "found", true,
                "action", "lights",
                "junction_id", (int)nodeId,
                "x", (double)node.m_position.x,
                "z", (double)node.m_position.z,
                "was_on", wasOn,
                "is_on", nowOn,
                "stop_sign_count", stopSignCount);
        }

        public static string SetStopSign(ushort nodeId, ushort segmentId, bool turnOn)
        {
            NetManager networks = Singleton<NetManager>.instance;
            if (!TryGetNode(networks, nodeId, out NetNode node))
                return CsaiJson.Ok("found", false, "missing", "junction");

            if (Singleton<GameAreaManager>.instance.PointOutOfArea(node.m_position, 0f))
                throw new InvalidOperationException($"Junction {nodeId} is outside your owned area.");

            if ((node.m_flags & NetNode.Flags.Junction) == 0)
            {
                int count = node.CountSegments();
                throw new InvalidOperationException($"Junction {nodeId} is not an intersection ({count} {(count == 1 ? "segment" : "segments")}).");
            }

            ResolvedTarget segTarget = CsaiTargets.RawSegment(segmentId);
            if (!segTarget.Found)
                return CsaiJson.Ok("found", false, "missing", "segment");

            NetSegment seg = networks.m_segments.m_buffer[segmentId];
            bool isStart = seg.m_startNode == nodeId;
            bool isEnd = seg.m_endNode == nodeId;
            if (!isStart && !isEnd)
                throw new InvalidOperationException($"Segment {segmentId} is not connected to junction {nodeId}.");

            if (!CanToggleYield(nodeId, node, node.Info, ignoreTrafficLights: false, out string reason))
                throw new InvalidOperationException(reason);

            if (!IsLegYieldEligible(node.Info, seg.Info))
                throw new InvalidOperationException($"Segment {segmentId} ({CsaiNetworkNames.Of(seg.Info)}) does not support stop signs at this junction.");

            bool inverted = (seg.m_flags & NetSegment.Flags.Invert) != 0;
            bool hasIncoming = (isStart != inverted) ? seg.Info.m_hasBackwardVehicleLanes : seg.Info.m_hasForwardVehicleLanes;
            if (!hasIncoming)
                throw new InvalidOperationException($"Segment {segmentId} has no vehicle lanes entering junction {nodeId} (outgoing one-way only).");

            NetSegment.Flags yieldFlag = isStart ? NetSegment.Flags.YieldStart : NetSegment.Flags.YieldEnd;
            bool wasOn = (seg.m_flags & yieldFlag) != 0;
            if (wasOn != turnOn)
            {
                if (turnOn)
                    networks.m_segments.m_buffer[segmentId].m_flags |= yieldFlag;
                else
                    networks.m_segments.m_buffer[segmentId].m_flags &= ~yieldFlag;
                networks.m_segments.m_buffer[segmentId].UpdateLanes(segmentId, loading: true);
                networks.UpdateSegmentRenderer(segmentId, updateGroup: true);
                networks.m_yieldLights.Disable();
            }

            string street = networks.GetSegmentName(segmentId);
            if (string.IsNullOrEmpty(street))
                street = CsaiNetworkNames.Of(seg.Info);

            return CsaiJson.Ok(
                "found", true,
                "action", "stop_sign",
                "junction_id", (int)nodeId,
                "segment_id", (int)segmentId,
                "street", street,
                "x", (double)node.m_position.x,
                "z", (double)node.m_position.z,
                "was_on", wasOn,
                "is_on", turnOn);
        }

        public static string SetPriorityRoadById(ushort segmentId, bool enable)
        {
            ResolvedTarget target = CsaiTargets.RawSegment(segmentId);
            if (!target.Found)
                return CsaiJson.Ok("found", false);
            return ExecutePriorityRoad(target.Id, enable);
        }

        public static string SetPriorityRoadAt(Vector2 spot, TargetLayer layer, bool enable)
        {
            ResolvedTarget target = CsaiTargets.SegmentAt(spot, layer);
            if (!target.Found)
                return CsaiJson.Ok("found", false);
            return ExecutePriorityRoad(target.Id, enable);
        }

        private static string ExecutePriorityRoad(ushort segmentId, bool enable)
        {
            NetManager networks = Singleton<NetManager>.instance;
            NetSegment seg = networks.m_segments.m_buffer[segmentId];
            NetInfo info = seg.Info;

            if ((info.m_vehicleTypes & RoadVehicles) == 0)
                throw new InvalidOperationException($"Priority road is only available for roads ('{CsaiNetworkNames.Of(info)}' is not a road).");

            if (DefaultTool.IsOutOfCityArea(segmentId))
                throw new InvalidOperationException($"Segment {segmentId} is outside your owned area.");

            string street = networks.GetSegmentName(segmentId);
            if (string.IsNullOrEmpty(street))
                street = CsaiNetworkNames.Of(info);

            bool wasPriority = networks.IsPriorityRoad(segmentId, out bool canToggle);
            if (!canToggle)
                throw new InvalidOperationException($"'{street}' has no intersecting side roads to set priority against.");

            CollectStreetJunctionsAndSideLegs(networks, segmentId, out HashSet<ushort> streetJunctions, out List<SideLeg> sideLegs);
            int changedLegs = 0;
            foreach (SideLeg leg in sideLegs)
            {
                bool hasYield = (networks.m_segments.m_buffer[leg.SegmentId].m_flags & leg.YieldFlag) != 0;
                if (hasYield != enable)
                    changedLegs++;
            }

            if (wasPriority != enable || changedLegs > 0)
            {
                IEnumerator<bool> operation = networks.SetPriorityRoad(segmentId, enable);
                while (operation.MoveNext())
                {
                }
                foreach (SideLeg leg in sideLegs)
                    networks.UpdateSegmentRenderer(leg.SegmentId, updateGroup: true);
            }

            List<int> affectedJunctions = new List<int>(streetJunctions.Count);
            List<int> signalizedJunctions = new List<int>();
            foreach (ushort junctionId in streetJunctions)
            {
                affectedJunctions.Add(junctionId);
                if ((networks.m_nodes.m_buffer[junctionId].m_flags & NetNode.Flags.TrafficLights) != 0)
                    signalizedJunctions.Add(junctionId);
            }
            affectedJunctions.Sort();
            signalizedJunctions.Sort();

            bool isPriority = networks.IsPriorityRoad(segmentId, out _);
            return CsaiJson.Ok(
                "found", true,
                "segment_id", (int)segmentId,
                "street", street,
                "was_priority", wasPriority,
                "is_priority", isPriority,
                "side_legs_total", sideLegs.Count,
                "side_legs_changed", changedLegs,
                "junction_count", streetJunctions.Count,
                "junctions", affectedJunctions.ToArray(),
                "signalized_junctions", signalizedJunctions.ToArray());
        }

        private struct SideLeg
        {
            public ushort SegmentId;
            public NetSegment.Flags YieldFlag;
        }

        private static void CollectStreetJunctionsAndSideLegs(NetManager networks, ushort seedSegmentId, out HashSet<ushort> junctions, out List<SideLeg> sideLegs)
        {
            junctions = new HashSet<ushort>();
            sideLegs = new List<SideLeg>();
            HashSet<ulong> seenLegs = new HashSet<ulong>();
            HashSet<ushort> visited = new HashSet<ushort>();

            // Mirror NetManager.SetPriorityRoad's exact traversal in both directions along same-name segments.
            ushort current = seedSegmentId;
            ushort node = networks.m_segments.m_buffer[seedSegmentId].m_startNode;
            int guard = 0;
            while (node != 0 && ++guard < MaxStreetWalkSteps)
            {
                ushort nextNode = 0;
                for (int i = 0; i < SegmentSlotsPerJunction && nextNode == 0; i++)
                {
                    ushort candidate = networks.m_nodes.m_buffer[node].GetSegment(i);
                    if (candidate != 0 && candidate != current && candidate != seedSegmentId
                        && networks.IsSameName(seedSegmentId, candidate) && visited.Add(candidate))
                    {
                        CollectSideLegsForSegment(networks, candidate, current, junctions, sideLegs, seenLegs);
                        current = candidate;
                        nextNode = networks.m_segments.m_buffer[candidate].GetOtherNode(node);
                    }
                }
                node = nextNode;
            }

            current = seedSegmentId;
            node = networks.m_segments.m_buffer[seedSegmentId].m_endNode;
            guard = 0;
            while (node != 0 && ++guard < MaxStreetWalkSteps)
            {
                ushort nextNode = 0;
                for (int i = 0; i < SegmentSlotsPerJunction && nextNode == 0; i++)
                {
                    ushort candidate = networks.m_nodes.m_buffer[node].GetSegment(i);
                    if (candidate != 0 && candidate != current && candidate != seedSegmentId
                        && networks.IsSameName(seedSegmentId, candidate) && visited.Add(candidate))
                    {
                        CollectSideLegsForSegment(networks, candidate, current, junctions, sideLegs, seenLegs);
                        current = candidate;
                        nextNode = networks.m_segments.m_buffer[candidate].GetOtherNode(node);
                    }
                }
                node = nextNode;
            }

            CollectSideLegsForSegment(networks, seedSegmentId, 0, junctions, sideLegs, seenLegs);
        }

        private static void CollectSideLegsForSegment(
            NetManager networks,
            ushort segmentId,
            ushort ignoreSegment,
            HashSet<ushort> junctions,
            List<SideLeg> sideLegs,
            HashSet<ulong> seenLegs)
        {
            NetSegment seg = networks.m_segments.m_buffer[segmentId];
            NetInfo info = seg.Info;
            if (info == null)
                return;

            CheckNodeSideLegs(networks, segmentId, ignoreSegment, info, seg.m_startNode, seg.m_startDirection, junctions, sideLegs, seenLegs);
            CheckNodeSideLegs(networks, segmentId, ignoreSegment, info, seg.m_endNode, seg.m_endDirection, junctions, sideLegs, seenLegs);
        }

        private static void CheckNodeSideLegs(
            NetManager networks,
            ushort segmentId,
            ushort ignoreSegment,
            NetInfo info,
            ushort nodeId,
            Vector3 directionAlong,
            HashSet<ushort> junctions,
            List<SideLeg> sideLegs,
            HashSet<ulong> seenLegs)
        {
            NetNode node = networks.m_nodes.m_buffer[nodeId];
            if ((node.m_flags & NetNode.Flags.Junction) == 0)
                return;

            for (int i = 0; i < SegmentSlotsPerJunction; i++)
            {
                ushort other = node.GetSegment(i);
                if (other == 0 || other == ignoreSegment || other == segmentId)
                    continue;
                NetInfo otherInfo = networks.m_segments.m_buffer[other].Info;
                if (otherInfo == null
                    || info.m_class.m_service != otherInfo.m_class.m_service
                    || info.m_class.m_subService != otherInfo.m_class.m_subService)
                    continue;

                Vector3 otherDir = networks.m_segments.m_buffer[other].GetDirection(nodeId);
                if (directionAlong.x * otherDir.x + directionAlong.z * otherDir.z <= -0.93f)
                    continue;

                junctions.Add(nodeId);
                NetSegment.Flags flag = networks.m_segments.m_buffer[other].m_startNode == nodeId
                    ? NetSegment.Flags.YieldStart
                    : NetSegment.Flags.YieldEnd;
                ulong key = ((ulong)other << 1) | (flag == NetSegment.Flags.YieldStart ? 0UL : 1UL);
                if (seenLegs.Add(key))
                    sideLegs.Add(new SideLeg { SegmentId = other, YieldFlag = flag });
            }
        }

        private static bool TryGetNode(NetManager networks, ushort nodeId, out NetNode node)
        {
            node = default;
            if (nodeId == 0 || nodeId >= networks.m_nodes.m_size)
                return false;
            node = networks.m_nodes.m_buffer[nodeId];
            return (node.m_flags & (NetNode.Flags.Created | NetNode.Flags.Deleted)) == NetNode.Flags.Created && node.Info != null;
        }

        private static bool CanToggleTrafficLights(ushort nodeId, NetNode node, NetInfo info, out string reason)
        {
            if (!(info.m_netAI is RoadBaseAI roadAi))
            {
                reason = "Traffic lights are only available on road junctions.";
                return false;
            }
            object[] args = { nodeId, node };
            bool allowed = (bool)RoadCanEnableTrafficLights.Invoke(roadAi, args);
            if (allowed)
            {
                reason = "";
                return true;
            }
            if ((node.m_flags & NetNode.Flags.OneWayIn) != 0)
            {
                reason = "Traffic lights cannot be enabled on a one-way highway fork without pedestrian crossings.";
                return false;
            }
            reason = "Traffic lights cannot be toggled at this junction (for example, road-rail crossings or pedestrian-only links).";
            return false;
        }

        private static bool CanToggleYield(ushort nodeId, NetNode node, NetInfo info, bool ignoreTrafficLights, out string reason)
        {
            if (info.m_netAI is RoadBaseAI roadAi)
            {
                if (!ignoreTrafficLights && (node.m_flags & NetNode.Flags.TrafficLights) != 0)
                {
                    reason = $"Cannot change stop signs at junction {nodeId} while traffic lights are on (turn lights off first with csai set_junction {nodeId} --lights off).";
                    return false;
                }
                NetNode probe = node;
                if (ignoreTrafficLights)
                    probe.m_flags &= ~NetNode.Flags.TrafficLights;
                object[] args = { nodeId, probe };
                bool allowed = (bool)RoadCanEnableYield.Invoke(roadAi, args);
                if (allowed)
                {
                    reason = "";
                    return true;
                }
                if ((node.m_flags & NetNode.Flags.OneWayIn) != 0)
                {
                    reason = "Stop signs cannot be placed at a one-way split with only one incoming road.";
                    return false;
                }
                reason = "Stop signs cannot be placed at this junction.";
                return false;
            }

            if (info.m_netAI is TrainTrackBaseAI && (info.m_vehicleTypes & VehicleInfo.VehicleType.Train) != 0)
            {
                if ((node.m_flags & NetNode.Flags.OneWayIn) != 0)
                {
                    reason = "Stop signs cannot be placed at a one-way split with only one incoming track.";
                    return false;
                }
                reason = "";
                return true;
            }

            if (info.m_netAI is MetroTrackBaseAI && (info.m_vehicleTypes & VehicleInfo.VehicleType.Metro) != 0)
            {
                if ((node.m_flags & NetNode.Flags.OneWayIn) != 0)
                {
                    reason = "Stop signs cannot be placed at a one-way split with only one incoming track.";
                    return false;
                }
                reason = "";
                return true;
            }

            reason = "Stop signs are only available on road, train and metro junctions.";
            return false;
        }

        private static bool IsLegYieldEligible(NetInfo nodeInfo, NetInfo segInfo)
        {
            if (nodeInfo.m_netAI is RoadBaseAI)
                return (segInfo.m_vehicleTypes & RoadVehicles) != 0 && !segInfo.IsPedestrianZoneRoad();
            if (nodeInfo.m_netAI is TrainTrackBaseAI)
                return (segInfo.m_vehicleTypes & VehicleInfo.VehicleType.Train) != 0;
            if (nodeInfo.m_netAI is MetroTrackBaseAI)
                return (segInfo.m_vehicleTypes & VehicleInfo.VehicleType.Metro) != 0;
            return false;
        }

        private static int CountStopSignsAt(NetManager networks, ushort nodeId)
        {
            NetNode node = networks.m_nodes.m_buffer[nodeId];
            int count = 0;
            for (int slot = 0; slot < SegmentSlotsPerJunction; slot++)
            {
                ushort segId = node.GetSegment(slot);
                if (segId == 0)
                    continue;
                NetSegment seg = networks.m_segments.m_buffer[segId];
                NetSegment.Flags flag = seg.m_startNode == nodeId ? NetSegment.Flags.YieldStart : NetSegment.Flags.YieldEnd;
                if ((seg.m_flags & flag) != 0)
                    count++;
            }
            return count;
        }

        private static string DirectionLabel(Vector3 outward)
        {
            float degrees = (Mathf.Atan2(outward.x, outward.z) * Mathf.Rad2Deg + 360f) % 360f;
            int sector = Mathf.RoundToInt(degrees / 45f) % 8;
            switch (sector)
            {
                case 0: return "+z";
                case 1: return "+x/+z";
                case 2: return "+x";
                case 3: return "+x/-z";
                case 4: return "-z";
                case 5: return "-x/-z";
                case 6: return "-x";
                default: return "-x/+z";
            }
        }
    }
}
