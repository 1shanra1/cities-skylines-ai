using System;
using System.Collections.Generic;
using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct OrderedSegment
    {
        public ushort SegmentId;
        public ushort FromNode;
        public ushort ToNode;
    }

    public struct UpgradeStep
    {
        public ushort SegmentId;
        public NetInfo EffectiveInfo;
        public NetTool.ControlPoint Start;
        public NetTool.ControlPoint Middle;
        public NetTool.ControlPoint End;
        public bool Invert;
        public NetSegment.Flags2 ZoneGridFlags;
        public string OldType;
        public string Level;
    }

    public struct UpgradePlan
    {
        public bool Found;
        public bool IsLine;
        public NetInfo TargetInfo;
        public string StreetName;
        public string OldType;
        public string Level;
        public string Zoning;
        public bool TargetIsOneWay;
        public ushort FlowStartJunction;
        public ushort FlowEndJunction;
        public UpgradeStep[] Steps;
        public string[] PreCheckErrors;
    }

    public struct UpgradeOutcome
    {
        public string[] Errors;
        public int CostCents;
        public int[] OldSegmentIds;
        public int[] NewSegmentIds;
        public string[] Collisions;
        public ulong[] CollidingBuildingsMask;
        public ulong[] CollidingSegmentsMask;

        public bool Succeeded => Errors.Length == 0;
    }

    public static class CsaiNetworkUpgrader
    {
        private const int SegmentSlotsPerJunction = 8;
        private const int MaxLineSegments = 500;
        private const ushort NoRelocatedBuilding = 0;

        public static UpgradePlan PlanById(NetInfo targetInfo, ushort seedId, bool wholeLine, string zoning = "")
        {
            ResolvedTarget resolved = CsaiTargets.RawSegment(seedId);
            if (!resolved.Found)
                return NotFound();
            return BuildPlan(targetInfo, resolved.Id, wholeLine, zoning);
        }

        public static UpgradePlan PlanAt(NetInfo targetInfo, Vector2 spot, TargetLayer layer, string zoning = "")
        {
            ResolvedTarget resolved = CsaiTargets.SegmentAt(spot, layer);
            if (!resolved.Found)
                return NotFound();
            return BuildPlan(targetInfo, resolved.Id, wholeLine: false, zoning);
        }

        public static string ReverseById(ushort seedId, bool wholeLine)
        {
            ResolvedTarget resolved = CsaiTargets.RawSegment(seedId);
            if (!resolved.Found)
                return CsaiJson.Ok("found", false);
            return ExecuteReverse(resolved.Id, wholeLine);
        }

        public static string ReverseAt(Vector2 spot, TargetLayer layer)
        {
            ResolvedTarget resolved = CsaiTargets.SegmentAt(spot, layer);
            if (!resolved.Found)
                return CsaiJson.Ok("found", false);
            return ExecuteReverse(resolved.Id, wholeLine: false);
        }

        private static string ExecuteReverse(ushort seedId, bool wholeLine)
        {
            NetManager networks = Singleton<NetManager>.instance;
            NetSegment seed = networks.m_segments.m_buffer[seedId];
            string streetName = networks.GetSegmentName(seedId);
            string roadType = CsaiNetworkNames.Of(seed.Info);
            if (string.IsNullOrEmpty(streetName))
                streetName = roadType;

            List<OrderedSegment> ordered = wholeLine
                ? TraceLine(seedId)
                : new List<OrderedSegment> { DefaultOrientation(seedId, seed) };

            int baseCount = ordered.Count;
            HashSet<ushort> included = new HashSet<ushort>();
            foreach (OrderedSegment item in ordered)
                included.Add(item.SegmentId);
            for (int i = 0; i < baseCount; i++)
            {
                ushort secondary = DefaultTool.FindSecondarySegment(ordered[i].SegmentId);
                if (secondary != 0 && included.Add(secondary))
                {
                    NetSegment secSeg = networks.m_segments.m_buffer[secondary];
                    ordered.Add(DefaultOrientation(secondary, secSeg));
                }
            }

            List<string> errors = new List<string>();
            List<ushort> buildingOwned = new List<ushort>();
            int[] oldIds = new int[ordered.Count];

            for (int i = 0; i < ordered.Count; i++)
            {
                ushort segId = ordered[i].SegmentId;
                oldIds[i] = segId;
                NetSegment seg = networks.m_segments.m_buffer[segId];

                if ((seg.m_flags & NetSegment.Flags.Collapsed) != 0)
                {
                    AddUnique(errors, "Cannot reverse a collapsed road segment.");
                    continue;
                }

                if ((seg.m_flags & NetSegment.Flags.Untouchable) != 0)
                {
                    if ((seg.m_flags2 & NetSegment.Flags2.Invertible) != 0)
                    {
                        if (DefaultTool.IsOutOfCityArea(segId))
                            AddUnique(errors, CsaiToolErrors.Messages(ToolBase.ToolErrors.OutOfArea));
                        else if (NetSegment.FindOwnerBuilding(segId, 363f) == 0)
                            AddUnique(errors, "Cannot reverse this segment because it belongs to a fixed structure or outside connection.");
                        else
                            buildingOwned.Add(segId);
                    }
                    else
                    {
                        AddUnique(errors, "Cannot reverse this segment because it belongs to a fixed structure or outside connection.");
                    }
                    continue;
                }

                if (!seg.Info.m_netAI.CanChangeDirection())
                {
                    AddUnique(errors, $"Cannot reverse '{CsaiNetworkNames.Of(seg.Info)}' because it is not a one-way or asymmetric road.");
                    continue;
                }

                BuildControlPoints(seg.Info, segId, out NetTool.ControlPoint start, out NetTool.ControlPoint middle, out NetTool.ControlPoint end);
                NetSegment.Flags2 previousZone = NetTool.m_zoneGridFlags;
                NetTool.m_zoneGridFlags = CsaiNetworkBuilder.ZoneFlagsOf(seg);
                try
                {
                    ToolBase.ToolErrors testErrors = NetTool.CreateNode(
                        seg.Info, start, middle, end,
                        new FastList<NetTool.NodePosition>(), 1000,
                        test: true, testEnds: true, visualize: false, autoFix: true, needMoney: false,
                        invert: false, switchDir: true, NoRelocatedBuilding,
                        out ushort _, out ushort _, out ushort _, out int _, out int _);
                    if (testErrors != ToolBase.ToolErrors.None)
                        AddUnique(errors, CsaiToolErrors.Messages(testErrors));
                }
                finally
                {
                    NetTool.m_zoneGridFlags = previousZone;
                }
            }

            ushort oldFlowStart = baseCount > 0 ? ordered[0].FromNode : (ushort)0;
            ushort oldFlowEnd = baseCount > 0 ? ordered[baseCount - 1].ToNode : (ushort)0;

            if (errors.Count > 0)
            {
                return CsaiJson.Ok(
                    "found", true,
                    "reversed", false,
                    "street", streetName,
                    "road_type", roadType,
                    "old_segments", oldIds,
                    "new_segments", new int[0],
                    "old_flow_start", (int)oldFlowStart,
                    "old_flow_end", (int)oldFlowEnd,
                    "new_flow_start", (int)oldFlowStart,
                    "new_flow_end", (int)oldFlowEnd,
                    "errors", errors.ToArray());
            }

            List<int> newIds = new List<int>(ordered.Count);
            HashSet<ushort> buildingOwnedSet = new HashSet<ushort>(buildingOwned);
            for (int i = 0; i < ordered.Count; i++)
            {
                ushort segId = ordered[i].SegmentId;
                if (buildingOwnedSet.Contains(segId))
                {
                    ushort owner = NetSegment.FindOwnerBuilding(segId, 363f);
                    if (owner != 0)
                    {
                        BuildingManager buildings = Singleton<BuildingManager>.instance;
                        buildings.m_buildings.m_buffer[owner].Info.m_buildingAI.InvertRoadDirection(owner, ref buildings.m_buildings.m_buffer[owner], segId);
                    }
                    newIds.Add(segId);
                    continue;
                }

                NetSegment seg = networks.m_segments.m_buffer[segId];
                BuildControlPoints(seg.Info, segId, out NetTool.ControlPoint start, out NetTool.ControlPoint middle, out NetTool.ControlPoint end);
                NetSegment.Flags2 previousZone = NetTool.m_zoneGridFlags;
                NetTool.m_zoneGridFlags = CsaiNetworkBuilder.ZoneFlagsOf(seg);
                try
                {
                    ToolBase.ToolErrors err = NetTool.CreateNode(
                        seg.Info, start, middle, end,
                        new FastList<NetTool.NodePosition>(), 1000,
                        test: false, testEnds: true, visualize: false, autoFix: true, needMoney: false,
                        invert: false, switchDir: true, NoRelocatedBuilding,
                        out ushort _, out ushort _, out ushort newSeg, out int _, out int _);
                    if (err != ToolBase.ToolErrors.None)
                        AddUnique(errors, CsaiToolErrors.Messages(err));
                    if (newSeg != 0)
                        newIds.Add(newSeg);
                }
                finally
                {
                    NetTool.m_zoneGridFlags = previousZone;
                }
            }

            return CsaiJson.Ok(
                "found", true,
                "reversed", errors.Count == 0,
                "street", streetName,
                "road_type", roadType,
                "old_segments", oldIds,
                "new_segments", newIds.ToArray(),
                "old_flow_start", (int)oldFlowStart,
                "old_flow_end", (int)oldFlowEnd,
                "new_flow_start", (int)oldFlowEnd,
                "new_flow_end", (int)oldFlowStart,
                "errors", errors.ToArray());
        }

        public static UpgradeOutcome Preview(UpgradePlan plan)
        {
            List<string> errors = new List<string>();
            if (plan.PreCheckErrors != null)
                AddUnique(errors, plan.PreCheckErrors);

            List<string> collisions = new List<string>();
            ulong[] buildingMask = null;
            ulong[] segmentMask = null;
            int totalCost = 0;
            int[] oldIds = new int[plan.Steps.Length];

            for (int i = 0; i < plan.Steps.Length; i++)
            {
                UpgradeStep step = plan.Steps[i];
                oldIds[i] = step.SegmentId;

                ToolBase.ToolErrors stepErrors = TestStep(step, needMoney: false, out int stepCost);
                if (stepCost > 0)
                    totalCost += stepCost;

                if (stepErrors != ToolBase.ToolErrors.None)
                    AddUnique(errors, CsaiToolErrors.Messages(stepErrors));

                AddUnique(collisions, CsaiCollisions.FromLastCheck());
                CsaiCollisions.MergeLastCheckMasks(ref buildingMask, ref segmentMask);
            }

            if (totalCost > 0 && Singleton<EconomyManager>.instance.PeekResource(EconomyManager.Resource.Construction, totalCost) < totalCost)
                AddUnique(errors, CsaiToolErrors.Messages(ToolBase.ToolErrors.NotEnoughMoney));

            return new UpgradeOutcome
            {
                Errors = errors.ToArray(),
                CostCents = totalCost,
                OldSegmentIds = oldIds,
                NewSegmentIds = new int[0],
                Collisions = collisions.ToArray(),
                CollidingBuildingsMask = buildingMask,
                CollidingSegmentsMask = segmentMask,
            };
        }

        public static UpgradeOutcome Execute(UpgradePlan plan)
        {
            UpgradeOutcome preview = Preview(plan);
            if (!preview.Succeeded)
                return preview;

            List<int> newIds = new List<int>(plan.Steps.Length);
            List<string> runtimeErrors = new List<string>();
            int chargedCost = 0;

            for (int i = 0; i < plan.Steps.Length; i++)
            {
                UpgradeStep step = plan.Steps[i];
                BuildControlPoints(step.EffectiveInfo, step.SegmentId, out NetTool.ControlPoint start, out NetTool.ControlPoint middle, out NetTool.ControlPoint end);
                NetSegment.Flags2 previousZone = NetTool.m_zoneGridFlags;
                NetTool.m_zoneGridFlags = step.ZoneGridFlags;
                try
                {
                    ToolBase.ToolErrors err = NetTool.CreateNode(
                        step.EffectiveInfo, start, middle, end,
                        new FastList<NetTool.NodePosition>(), 1000,
                        test: false, testEnds: true, visualize: false, autoFix: true, needMoney: true,
                        invert: step.Invert, switchDir: false, NoRelocatedBuilding,
                        out ushort _, out ushort _, out ushort newSegment, out int stepCost, out int _);
                    if (err != ToolBase.ToolErrors.None)
                        AddUnique(runtimeErrors, CsaiToolErrors.Messages(err));
                    if (newSegment != 0)
                        newIds.Add(newSegment);
                    if (stepCost > 0)
                        chargedCost += stepCost;
                }
                finally
                {
                    NetTool.m_zoneGridFlags = previousZone;
                }
            }

            return new UpgradeOutcome
            {
                Errors = runtimeErrors.ToArray(),
                CostCents = chargedCost > 0 ? chargedCost : preview.CostCents,
                OldSegmentIds = preview.OldSegmentIds,
                NewSegmentIds = newIds.ToArray(),
                Collisions = preview.Collisions,
            };
        }

        public static void BuildControlPoints(NetInfo targetInfo, ushort segmentId, out NetTool.ControlPoint start, out NetTool.ControlPoint middle, out NetTool.ControlPoint end)
        {
            NetManager networks = Singleton<NetManager>.instance;
            NetSegment seg = networks.m_segments.m_buffer[segmentId];
            NetNode startNode = networks.m_nodes.m_buffer[seg.m_startNode];
            NetNode endNode = networks.m_nodes.m_buffer[seg.m_endNode];

            start = default;
            start.m_node = seg.m_startNode;
            start.m_segment = 0;
            start.m_position = startNode.m_position;
            start.m_direction = seg.m_startDirection;
            start.m_elevation = startNode.Info.m_netAI.IsUnderground() ? -(int)startNode.m_elevation : (int)startNode.m_elevation;
            start.m_outside = (startNode.m_flags & NetNode.Flags.Outside) != 0;

            end = default;
            end.m_node = seg.m_endNode;
            end.m_segment = 0;
            end.m_position = endNode.m_position;
            end.m_direction = -seg.m_endDirection;
            end.m_elevation = endNode.Info.m_netAI.IsUnderground() ? -(int)endNode.m_elevation : (int)endNode.m_elevation;
            end.m_outside = (endNode.m_flags & NetNode.Flags.Outside) != 0;

            NetInfo distanceInfo = (seg.m_flags & NetSegment.Flags.Collapsed) != 0 ? seg.Info : targetInfo;
            middle = default;
            middle.m_node = 0;
            middle.m_segment = segmentId;
            middle.m_position = start.m_position + start.m_direction * (distanceInfo.GetMinNodeDistance() + 1f);
            middle.m_direction = start.m_direction;
            middle.m_elevation = Mathf.Lerp(start.m_elevation, end.m_elevation, 0.5f);
            middle.m_outside = false;
        }

        public static List<OrderedSegment> TraceLine(ushort seedId)
        {
            NetManager networks = Singleton<NetManager>.instance;
            NetSegment seed = networks.m_segments.m_buffer[seedId];
            bool seedOneWay = IsOneWay(seed.Info);
            ushort seedFrom = seed.m_startNode;
            ushort seedTo = seed.m_endNode;
            if (seedOneWay && !FlowsStartToEnd(seed))
            {
                seedFrom = seed.m_endNode;
                seedTo = seed.m_startNode;
            }

            HashSet<ushort> visited = new HashSet<ushort> { seedId };
            List<OrderedSegment> ahead = WalkFrom(seedId, seedTo, visited, seed, seedOneWay, forward: true);
            List<OrderedSegment> behind = WalkFrom(seedId, seedFrom, visited, seed, seedOneWay, forward: false);

            List<OrderedSegment> ordered = new List<OrderedSegment>(behind.Count + 1 + ahead.Count);
            for (int i = behind.Count - 1; i >= 0; i--)
                ordered.Add(behind[i]);
            ordered.Add(new OrderedSegment { SegmentId = seedId, FromNode = seedFrom, ToNode = seedTo });
            ordered.AddRange(ahead);
            return ordered;
        }

        private static List<OrderedSegment> WalkFrom(ushort currentId, ushort nodeId, HashSet<ushort> visited, NetSegment seed, bool seedOneWay, bool forward)
        {
            NetManager networks = Singleton<NetManager>.instance;
            string seedType = CsaiNetworkNames.Of(seed.Info);
            string seedLevel = CsaiNetworkNames.LevelOf(seed.Info);
            int seedLanes = seed.Info.m_forwardVehicleLaneCount + seed.Info.m_backwardVehicleLaneCount;

            List<OrderedSegment> walked = new List<OrderedSegment>();
            while (visited.Count < MaxLineSegments)
            {
                NetNode node = networks.m_nodes.m_buffer[nodeId];
                if (node.CountSegments() != 2)
                    break;

                ushort nextId = OtherSegmentAt(node, currentId);
                if (nextId == 0 || visited.Contains(nextId))
                    break;

                NetSegment next = networks.m_segments.m_buffer[nextId];
                if ((next.m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) != NetSegment.Flags.Created || next.Info == null)
                    break;
                if (CsaiNetworkNames.Of(next.Info) != seedType
                    || CsaiNetworkNames.LevelOf(next.Info) != seedLevel
                    || IsOneWay(next.Info) != seedOneWay
                    || (next.Info.m_forwardVehicleLaneCount + next.Info.m_backwardVehicleLaneCount) != seedLanes)
                    break;

                ushort otherNode = next.m_startNode == nodeId ? next.m_endNode : next.m_startNode;
                if (seedOneWay)
                {
                    ushort nextSource = FlowsStartToEnd(next) ? next.m_startNode : next.m_endNode;
                    bool nextFlowsFromNode = nextSource == nodeId;
                    if (forward ? !nextFlowsFromNode : nextFlowsFromNode)
                        break;
                }

                visited.Add(nextId);
                walked.Add(forward
                    ? new OrderedSegment { SegmentId = nextId, FromNode = nodeId, ToNode = otherNode }
                    : new OrderedSegment { SegmentId = nextId, FromNode = otherNode, ToNode = nodeId });
                currentId = nextId;
                nodeId = otherNode;
            }
            return walked;
        }

        private static ushort OtherSegmentAt(NetNode node, ushort currentId)
        {
            for (int slot = 0; slot < SegmentSlotsPerJunction; slot++)
            {
                ushort seg = node.GetSegment(slot);
                if (seg != 0 && seg != currentId)
                    return seg;
            }
            return 0;
        }

        private static UpgradePlan BuildPlan(NetInfo targetInfo, ushort seedId, bool wholeLine, string zoning)
        {
            NetSegment.Flags2? explicitZoneFlags = string.IsNullOrEmpty(zoning)
                ? (NetSegment.Flags2?)null
                : CsaiNetworkBuilder.ResolveZoneFlags(targetInfo, zoning);
            NetManager networks = Singleton<NetManager>.instance;
            NetSegment seed = networks.m_segments.m_buffer[seedId];
            string streetName = networks.GetSegmentName(seedId);
            string oldType = CsaiNetworkNames.Of(seed.Info);
            if (string.IsNullOrEmpty(streetName))
                streetName = oldType;
            string level = CsaiNetworkNames.LevelOf(seed.Info);

            List<OrderedSegment> ordered = wholeLine
                ? TraceLine(seedId)
                : new List<OrderedSegment> { DefaultOrientation(seedId, seed) };

            // Include paired suspension-bridge secondary segments (matches NetTool.GetSecondaryControlPoints).
            HashSet<ushort> included = new HashSet<ushort>();
            foreach (OrderedSegment item in ordered)
                included.Add(item.SegmentId);
            int baseCount = ordered.Count;
            for (int i = 0; i < baseCount; i++)
            {
                ushort secondary = DefaultTool.FindSecondarySegment(ordered[i].SegmentId);
                if (secondary != 0 && included.Add(secondary))
                {
                    NetSegment secSeg = networks.m_segments.m_buffer[secondary];
                    ordered.Add(DefaultOrientation(secondary, secSeg));
                }
            }

            bool targetOneWay = IsOneWay(targetInfo);
            bool targetForwardOnly = targetInfo.m_hasForwardVehicleLanes && !targetInfo.m_hasBackwardVehicleLanes;
            bool seedOneWay = IsOneWay(seed.Info);

            List<string> preErrors = new List<string>();
            List<UpgradeStep> steps = new List<UpgradeStep>(ordered.Count);

            foreach (OrderedSegment item in ordered)
            {
                NetSegment seg = networks.m_segments.m_buffer[item.SegmentId];
                NetInfo oldInfo = seg.Info;
                bool collapsed = (seg.m_flags & NetSegment.Flags.Collapsed) != 0;

                if ((seg.m_flags & NetSegment.Flags.Untouchable) != 0
                    && (seg.m_flags2 & NetSegment.Flags2.Upgradeable) == 0)
                {
                    AddUnique(preErrors, "Cannot upgrade this segment because it belongs to a fixed structure or outside connection.");
                }
                else if (oldInfo.m_class.m_service != targetInfo.m_class.m_service
                    || oldInfo.m_class.m_subService != targetInfo.m_class.m_subService)
                {
                    AddUnique(preErrors, $"Cannot upgrade '{CsaiNetworkNames.Of(oldInfo)}' to '{targetInfo.GetLocalizedTitle()}' (different network category).");
                }

                NetInfo effectiveInfo = collapsed ? oldInfo : targetInfo;
                BuildControlPoints(effectiveInfo, item.SegmentId, out NetTool.ControlPoint start, out NetTool.ControlPoint middle, out NetTool.ControlPoint end);

                bool invert = false;
                if (targetOneWay && wholeLine && !seedOneWay && !collapsed)
                {
                    bool desiredFinalInvert = (item.FromNode != seg.m_startNode) ^ !targetForwardOnly;
                    bool oldHasInvert = (seg.m_flags & NetSegment.Flags.Invert) != 0;
                    invert = desiredFinalInvert ^ oldHasInvert;
                }

                NetSegment.Flags2 stepZoneFlags = explicitZoneFlags ?? CsaiNetworkBuilder.ZoneFlagsOf(seg);
                steps.Add(new UpgradeStep
                {
                    SegmentId = item.SegmentId,
                    EffectiveInfo = effectiveInfo,
                    Start = start,
                    Middle = middle,
                    End = end,
                    Invert = invert,
                    ZoneGridFlags = stepZoneFlags,
                    OldType = CsaiNetworkNames.Of(oldInfo),
                    Level = CsaiNetworkNames.LevelOf(oldInfo),
                });
            }

            ushort flowStart = 0;
            ushort flowEnd = 0;
            if (targetOneWay && ordered.Count > 0)
            {
                if (wholeLine && !seedOneWay)
                {
                    flowStart = ordered[0].FromNode;
                    flowEnd = ordered[baseCount - 1].ToNode;
                }
                else if (seedOneWay)
                {
                    flowStart = ordered[0].FromNode;
                    flowEnd = ordered[baseCount - 1].ToNode;
                }
                else
                {
                    NetSegment firstSeg = networks.m_segments.m_buffer[ordered[0].SegmentId];
                    bool finalInvert = ((firstSeg.m_flags & NetSegment.Flags.Invert) != 0) ^ steps[0].Invert;
                    bool flowsStartToEnd = targetForwardOnly ? !finalInvert : finalInvert;
                    flowStart = flowsStartToEnd ? firstSeg.m_startNode : firstSeg.m_endNode;
                    flowEnd = flowsStartToEnd ? firstSeg.m_endNode : firstSeg.m_startNode;
                }
            }

            return new UpgradePlan
            {
                Found = true,
                IsLine = wholeLine,
                TargetInfo = targetInfo,
                StreetName = streetName,
                OldType = oldType,
                Level = level,
                Zoning = explicitZoneFlags.HasValue ? CsaiNetworkBuilder.ZoneLabel(explicitZoneFlags.Value) : "",
                TargetIsOneWay = targetOneWay,
                FlowStartJunction = flowStart,
                FlowEndJunction = flowEnd,
                Steps = steps.ToArray(),
                PreCheckErrors = preErrors.ToArray(),
            };
        }

        private static ToolBase.ToolErrors TestStep(UpgradeStep step, bool needMoney, out int cost)
        {
            NetManager networks = Singleton<NetManager>.instance;
            NetSegment.Flags2 originalSegFlags2 = networks.m_segments.m_buffer[step.SegmentId].m_flags2;
            NetSegment.Flags2 currentZone = CsaiNetworkBuilder.ZoneFlagsOf(networks.m_segments.m_buffer[step.SegmentId]);
            bool flipSingleSide = step.EffectiveInfo == networks.m_segments.m_buffer[step.SegmentId].Info
                && ((currentZone == NetSegment.Flags2.ZoneLeft && step.ZoneGridFlags == NetSegment.Flags2.ZoneRight)
                    || (currentZone == NetSegment.Flags2.ZoneRight && step.ZoneGridFlags == NetSegment.Flags2.ZoneLeft));

            NetSegment.Flags2 previousZone = NetTool.m_zoneGridFlags;
            NetTool.m_zoneGridFlags = step.ZoneGridFlags;
            if (flipSingleSide)
                networks.m_segments.m_buffer[step.SegmentId].m_flags2 = (originalSegFlags2 & ~NetSegment.Flags2.ZoneBoth) | NetSegment.Flags2.ZoneNone;
            try
            {
                ToolBase.ToolErrors errors = NetTool.CreateNode(
                    step.EffectiveInfo, step.Start, step.Middle, step.End,
                    new FastList<NetTool.NodePosition>(), 1000,
                    test: true, testEnds: true, visualize: false, autoFix: true, needMoney: needMoney,
                    invert: step.Invert, switchDir: false, NoRelocatedBuilding,
                    out ushort _, out ushort _, out ushort _, out cost, out int _);
                errors |= step.EffectiveInfo.m_netAI.CanUpgradeFrom(step.SegmentId);
                return errors;
            }
            finally
            {
                if (flipSingleSide)
                    networks.m_segments.m_buffer[step.SegmentId].m_flags2 = originalSegFlags2;
                NetTool.m_zoneGridFlags = previousZone;
            }
        }

        private static OrderedSegment DefaultOrientation(ushort segId, NetSegment seg)
        {
            if (IsOneWay(seg.Info) && !FlowsStartToEnd(seg))
                return new OrderedSegment { SegmentId = segId, FromNode = seg.m_endNode, ToNode = seg.m_startNode };
            return new OrderedSegment { SegmentId = segId, FromNode = seg.m_startNode, ToNode = seg.m_endNode };
        }

        private static bool IsOneWay(NetInfo info)
        {
            return info != null && (info.m_hasForwardVehicleLanes != info.m_hasBackwardVehicleLanes);
        }

        private static bool FlowsStartToEnd(NetSegment seg)
        {
            bool forwardOnly = seg.Info.m_hasForwardVehicleLanes && !seg.Info.m_hasBackwardVehicleLanes;
            bool inverted = (seg.m_flags & NetSegment.Flags.Invert) != 0;
            return forwardOnly ? !inverted : inverted;
        }

        private static UpgradePlan NotFound()
        {
            return new UpgradePlan
            {
                Found = false,
                Steps = new UpgradeStep[0],
                PreCheckErrors = new string[0],
            };
        }

        private static void AddUnique(List<string> target, string item)
        {
            if (!string.IsNullOrEmpty(item) && !target.Contains(item))
                target.Add(item);
        }

        private static void AddUnique(List<string> target, string[] items)
        {
            if (items == null)
                return;
            foreach (string item in items)
                AddUnique(target, item);
        }
    }
}
