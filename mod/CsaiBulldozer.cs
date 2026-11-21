using System;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct BulldozeOutcome
    {
        public bool Found;
        public string Kind;
        public ushort Id;
        public ushort SecondaryId;
        public string Name;
        public Vector3 Position;
        public int RefundCents;
        public string[] Errors;

        public bool Succeeded => Found && Errors.Length == 0;
    }

    public static class CsaiBulldozer
    {
        public static BulldozeOutcome At(Vector2 spot, TargetLayer layer, bool previewOnly)
        {
            EnsureUnlocked();
            return Execute(CsaiTargets.At(spot, layer), previewOnly);
        }

        public static BulldozeOutcome Segment(ushort id, bool previewOnly)
        {
            EnsureUnlocked();
            return Execute(CsaiTargets.Segment(id), previewOnly);
        }

        public static BulldozeOutcome Building(ushort id, bool previewOnly)
        {
            EnsureUnlocked();
            return Execute(CsaiTargets.Building(id), previewOnly);
        }

        private static BulldozeOutcome Execute(ResolvedTarget target, bool previewOnly)
        {
            if (!target.Found)
                return NotFound();
            if (target.Kind == "building")
                return BulldozeResolvedBuilding(target.Id, target.Untouchable, previewOnly);
            if (target.Kind == "segment")
                return BulldozeResolvedSegment(target.Id, target.Untouchable, previewOnly);
            return NotFound();
        }

        private static BulldozeOutcome BulldozeResolvedSegment(ushort id, bool untouchable, bool previewOnly)
        {
            NetManager networks = Singleton<NetManager>.instance;
            NetSegment segment = networks.m_segments.m_buffer[id];
            if (untouchable)
                return Refused("segment", id, CsaiNetworkNames.Of(segment.Info), segment.m_middlePosition, "this network segment cannot be bulldozed directly");

            ushort secondary = DefaultTool.FindSecondarySegment(id);
            ToolBase.ToolErrors errors = ToolBase.ToolErrors.None;
            if (!InEditor() && (DefaultTool.IsOutOfCityArea(id) || (secondary != 0 && DefaultTool.IsOutOfCityArea(secondary))))
                errors |= ToolBase.ToolErrors.OutOfArea;

            int refund = SegmentRefundCents(id) + (secondary != 0 ? SegmentRefundCents(secondary) : 0);
            string name = CsaiNetworkNames.Of(segment.Info);
            Vector3 position = segment.m_middlePosition;

            if (!previewOnly && errors == ToolBase.ToolErrors.None)
            {
                DeleteSegment(id);
                if (secondary != 0)
                    DeleteSegment(secondary);
            }

            return new BulldozeOutcome
            {
                Found = true,
                Kind = "segment",
                Id = id,
                SecondaryId = secondary,
                Name = name,
                Position = position,
                RefundCents = refund,
                Errors = CsaiToolErrors.Messages(errors),
            };
        }

        private static BulldozeOutcome BulldozeResolvedBuilding(ushort id, bool untouchable, bool previewOnly)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            global::Building data = buildings.m_buildings.m_buffer[id];
            if (untouchable)
                return Refused("building", id, buildings.GetBuildingName(id, InstanceID.Empty), data.m_position, "this building is part of a network and cannot be bulldozed directly");

            ToolBase.ToolErrors errors = ToolBase.ToolErrors.None;
            if (!InEditor() && IsBuildingOutOfCityArea(id))
                errors |= ToolBase.ToolErrors.OutOfArea;
            errors |= data.Info.m_buildingAI.CheckBulldozing(id, ref buildings.m_buildings.m_buffer[id]);

            int refund = BuildingRefundCents(id);
            string name = buildings.GetBuildingName(id, InstanceID.Empty);
            Vector3 position = data.m_position;

            if (!previewOnly && errors == ToolBase.ToolErrors.None)
                DeleteBuilding(id);

            return new BulldozeOutcome
            {
                Found = true,
                Kind = "building",
                Id = id,
                SecondaryId = 0,
                Name = name,
                Position = position,
                RefundCents = refund,
                Errors = CsaiToolErrors.Messages(errors),
            };
        }

        private static void EnsureUnlocked()
        {
            if (!InEditor() && !ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Bulldozer))
                throw new InvalidOperationException("the bulldozer is not unlocked yet");
        }

        private static bool InEditor()
        {
            return (Singleton<ToolManager>.instance.m_properties.m_mode & ItemClass.Availability.Editors) != 0;
        }

        private static bool IsBuildingOutOfCityArea(ushort id)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            global::Building data = buildings.m_buildings.m_buffer[id];
            if ((data.m_flags & global::Building.Flags.Original) == 0)
                return false;

            BuildingInfo info = data.Info;
            float angle = data.m_angle;
            Vector2 right = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            Vector2 forward = new Vector2(right.y, -right.x);
            if (info.m_placementMode == BuildingInfo.PlacementMode.Roadside || info.m_placementMode == BuildingInfo.PlacementMode.PathsideOrGround)
            {
                right *= data.Width * 4f - 0.8f;
                forward *= data.Length * 4f - 0.8f;
            }
            else
            {
                right *= data.Width * 4f;
                forward *= data.Length * 4f;
            }
            if (info.m_circular)
            {
                right *= 0.7f;
                forward *= 0.7f;
            }
            Vector2 centre = VectorUtils.XZ(data.m_position);
            Quad2 quad = new Quad2
            {
                a = centre - right - forward,
                b = centre + right - forward,
                c = centre + right + forward,
                d = centre - right + forward,
            };
            return Singleton<GameAreaManager>.instance.QuadOutOfArea(quad);
        }

        private static int SegmentRefundCents(ushort segment)
        {
            NetManager networks = Singleton<NetManager>.instance;
            if (!Singleton<SimulationManager>.instance.IsRecentBuildIndex(networks.m_segments.m_buffer[segment].m_buildIndex))
                return 0;

            NetInfo info = networks.m_segments.m_buffer[segment].Info;
            ushort startNode = networks.m_segments.m_buffer[segment].m_startNode;
            ushort endNode = networks.m_segments.m_buffer[segment].m_endNode;
            Vector3 startPos = networks.m_nodes.m_buffer[startNode].m_position;
            Vector3 endPos = networks.m_nodes.m_buffer[endNode].m_position;
            float startElevation = networks.m_nodes.m_buffer[startNode].m_elevation;
            float endElevation = networks.m_nodes.m_buffer[endNode].m_elevation;
            if (info.m_netAI.IsUnderground())
            {
                startElevation = -startElevation;
                endElevation = -endElevation;
            }
            int cost = info.m_netAI.GetConstructionCost(startPos, endPos, startElevation, endElevation);
            int refund = cost * 3 / 4;
            Singleton<EconomyManager>.instance.m_EconomyWrapper.OnGetRefundAmount(cost, ref refund, info.m_class.m_service, info.m_class.m_subService, info.m_class.m_level);
            return refund;
        }

        private static int BuildingRefundCents(ushort building)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            if (!Singleton<SimulationManager>.instance.IsRecentBuildIndex(buildings.m_buildings.m_buffer[building].m_buildIndex))
                return 0;

            BuildingInfo info = buildings.m_buildings.m_buffer[building].Info;
            return info.m_buildingAI.GetRefundAmount(building, ref buildings.m_buildings.m_buffer[building]);
        }

        private static void DeleteSegment(ushort segment)
        {
            NetManager networks = Singleton<NetManager>.instance;
            if (networks.m_segments.m_buffer[segment].m_flags == NetSegment.Flags.None)
                return;

            NetInfo info = networks.m_segments.m_buffer[segment].Info;
            ushort startNode = networks.m_segments.m_buffer[segment].m_startNode;
            ushort endNode = networks.m_segments.m_buffer[segment].m_endNode;
            Vector3 startPos = networks.m_nodes.m_buffer[startNode].m_position;
            Vector3 endPos = networks.m_nodes.m_buffer[endNode].m_position;
            Vector3 startDir = networks.m_segments.m_buffer[segment].m_startDirection;
            Vector3 endDir = networks.m_segments.m_buffer[segment].m_endDirection;

            int refund = SegmentRefundCents(segment);
            if (refund != 0)
                Singleton<EconomyManager>.instance.AddResource(EconomyManager.Resource.RefundAmount, refund, info.m_class);

            bool smoothStart = (networks.m_nodes.m_buffer[startNode].m_flags & NetNode.Flags.Middle) != 0;
            bool smoothEnd = (networks.m_nodes.m_buffer[endNode].m_flags & NetNode.Flags.Middle) != 0;
            NetSegment.CalculateMiddlePoints(startPos, startDir, endPos, endDir, smoothStart, smoothEnd, out Vector3 middle1, out Vector3 middle2);

            info.m_netAI.ManualDeactivation(segment, ref networks.m_segments.m_buffer[segment]);
            info.m_netAI.BulldozeSucceeded();
            networks.ReleaseSegment(segment, keepNodes: false);
            if (info.m_class.m_service == ItemClass.Service.Road)
                Singleton<CoverageManager>.instance.CoverageUpdated(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Level.None);
            NetTool.DispatchPlacementEffect(startPos, middle1, middle2, endPos, info.m_halfWidth, bulldozing: true);
        }

        private static void DeleteBuilding(ushort building)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            if (buildings.m_buildings.m_buffer[building].m_flags == global::Building.Flags.None)
                return;

            BuildingInfo info = buildings.m_buildings.m_buffer[building].Info;
            if (info.m_buildingAI.CheckBulldozing(building, ref buildings.m_buildings.m_buffer[building]) != ToolBase.ToolErrors.None)
                return;

            int refund = BuildingRefundCents(building);
            if (refund != 0)
                Singleton<EconomyManager>.instance.AddResource(EconomyManager.Resource.RefundAmount, refund, info.m_class);

            Vector3 position = buildings.m_buildings.m_buffer[building].m_position;
            float angle = buildings.m_buildings.m_buffer[building].m_angle;
            int width = buildings.m_buildings.m_buffer[building].Width;
            int length = buildings.m_buildings.m_buffer[building].Length;
            bool collapsed = (buildings.m_buildings.m_buffer[building].m_flags & global::Building.Flags.Collapsed) != 0;

            buildings.ReleaseBuilding(building);
            if (ItemClass.GetPublicServiceIndex(info.m_class.m_service) != -1)
                Singleton<CoverageManager>.instance.CoverageUpdated(info.m_class.m_service, info.m_class.m_subService, info.m_class.m_level);
            BuildingTool.DispatchPlacementEffect(info, building, position, angle, width, length, bulldozing: true, collapsed);
        }

        private static BulldozeOutcome NotFound()
        {
            return new BulldozeOutcome
            {
                Found = false,
                Kind = "",
                Name = "",
                Errors = new string[0],
            };
        }

        private static BulldozeOutcome Refused(string kind, ushort id, string name, Vector3 position, string reason)
        {
            return new BulldozeOutcome
            {
                Found = true,
                Kind = kind,
                Id = id,
                Name = name,
                Position = position,
                Errors = new[] { reason },
            };
        }
    }
}
