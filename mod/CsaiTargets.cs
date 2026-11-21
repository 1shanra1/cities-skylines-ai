using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public enum TargetLayer
    {
        Surface,
        Pipes,
        Tunnels,
    }

    public struct ResolvedTarget
    {
        public bool Found;
        public string Kind;
        public ushort Id;
        public bool Untouchable;
    }

    public static class CsaiTargets
    {
        private const float RayStartHeight = 4000f;
        private const float RayLength = 8000f;
        private const float OwnerBuildingSearchRadius = 363f;

        private sealed class Raycaster : ToolBase
        {
            public static bool Cast(RaycastInput input, out RaycastOutput output)
            {
                return RayCast(input, out output);
            }
        }

        public static ResolvedTarget At(Vector2 spot, TargetLayer layer)
        {
            ToolBase.RaycastInput input = BuildRaycastInput(spot, layer, global::Building.Flags.None);
            if (!Raycaster.Cast(input, out ToolBase.RaycastOutput output))
                return NotFound();

            if (output.m_building != 0)
            {
                ResolvedTarget building = Building(output.m_building);
                if (building.Found && !building.Untouchable)
                    return building;

                // An untouchable building with no parent (for example, a power pole) belongs to a network node.
                // Retry the ray ignoring untouchable buildings so the ray can hit the power line underneath.
                if (layer == TargetLayer.Surface)
                {
                    ToolBase.RaycastInput retry = BuildRaycastInput(spot, layer, global::Building.Flags.Untouchable);
                    if (Raycaster.Cast(retry, out ToolBase.RaycastOutput retryOutput))
                    {
                        if (retryOutput.m_building != 0)
                            return Building(retryOutput.m_building);
                        if (retryOutput.m_netSegment != 0)
                            return Segment(retryOutput.m_netSegment);
                    }
                }
                return NotFound();
            }

            if (output.m_netSegment != 0)
                return Segment(output.m_netSegment);

            return NotFound();
        }

        public static ResolvedTarget SegmentAt(Vector2 spot, TargetLayer layer)
        {
            ToolBase.RaycastInput input = BuildRaycastInput(spot, layer, global::Building.Flags.All);
            if (!Raycaster.Cast(input, out ToolBase.RaycastOutput output) || output.m_netSegment == 0)
                return NotFound();
            return RawSegment(output.m_netSegment);
        }

        public static ResolvedTarget RawSegment(ushort id)
        {
            NetManager networks = Singleton<NetManager>.instance;
            if (id == 0 || id >= networks.m_segments.m_size)
                return NotFound();
            NetSegment segment = networks.m_segments.m_buffer[id];
            if ((segment.m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) != NetSegment.Flags.Created || segment.Info == null)
                return NotFound();
            bool untouchable = (segment.m_flags & NetSegment.Flags.Untouchable) != 0;
            return new ResolvedTarget { Found = true, Kind = "segment", Id = id, Untouchable = untouchable };
        }

        public static ResolvedTarget Building(ushort id)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            if (id == 0 || id >= buildings.m_buildings.m_size)
                return NotFound();

            global::Building data = buildings.m_buildings.m_buffer[id];
            if ((data.m_flags & (global::Building.Flags.Created | global::Building.Flags.Deleted)) != global::Building.Flags.Created || data.Info == null)
                return NotFound();

            if ((data.m_flags & global::Building.Flags.Untouchable) != 0)
            {
                ushort parent = global::Building.FindParentBuilding(id);
                if (parent != 0 && parent != id)
                    return Building(parent);
                return new ResolvedTarget { Found = true, Kind = "building", Id = id, Untouchable = true };
            }

            return new ResolvedTarget { Found = true, Kind = "building", Id = id, Untouchable = false };
        }

        public static ResolvedTarget Segment(ushort id)
        {
            NetManager networks = Singleton<NetManager>.instance;
            if (id == 0 || id >= networks.m_segments.m_size)
                return NotFound();

            NetSegment segment = networks.m_segments.m_buffer[id];
            if ((segment.m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) != NetSegment.Flags.Created || segment.Info == null)
                return NotFound();

            if ((segment.m_flags & NetSegment.Flags.Untouchable) != 0)
            {
                ushort owner = NetSegment.FindOwnerBuilding(id, OwnerBuildingSearchRadius);
                if (owner != 0)
                    return Building(owner);
                return new ResolvedTarget { Found = true, Kind = "segment", Id = id, Untouchable = true };
            }

            return new ResolvedTarget { Found = true, Kind = "segment", Id = id, Untouchable = false };
        }

        private static ToolBase.RaycastInput BuildRaycastInput(Vector2 spot, TargetLayer layer, global::Building.Flags surfaceBuildingIgnore)
        {
            Ray ray = new Ray(new Vector3(spot.x, RayStartHeight, spot.y), Vector3.down);
            ToolBase.RaycastInput input = new ToolBase.RaycastInput(ray, RayLength);
            input.m_rayRight = Vector3.right;
            input.m_ignoreTerrain = true;
            input.m_ignoreNodeFlags = NetNode.Flags.All;
            input.m_ignoreSegmentFlags = NetSegment.Flags.None;
            input.m_ignoreTreeFlags = TreeInstance.Flags.All;
            input.m_ignorePropFlags = PropInstance.Flags.All;
            input.m_ignoreParkedVehicleFlags = VehicleParked.Flags.All;
            input.m_ignoreCitizenFlags = CitizenInstance.Flags.All;
            input.m_ignoreTransportFlags = TransportLine.Flags.All;
            input.m_ignoreDistrictFlags = District.Flags.All;
            input.m_ignoreParkFlags = DistrictPark.Flags.All;
            input.m_ignoreDisasterFlags = DisasterData.Flags.All;

            switch (layer)
            {
                case TargetLayer.Pipes:
                    input.m_netService = new ToolBase.RaycastService(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Layer.WaterPipes);
                    input.m_buildingService = input.m_netService;
                    input.m_ignoreBuildingFlags = global::Building.Flags.All;
                    break;
                case TargetLayer.Tunnels:
                    input.m_netService = new ToolBase.RaycastService(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Layer.MetroTunnels);
                    input.m_buildingService = input.m_netService;
                    input.m_ignoreBuildingFlags = global::Building.Flags.All;
                    break;
                default:
                    input.m_netService = new ToolBase.RaycastService(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Layer.Default);
                    input.m_buildingService = input.m_netService;
                    input.m_ignoreBuildingFlags = surfaceBuildingIgnore;
                    break;
            }
            return input;
        }

        private static ResolvedTarget NotFound()
        {
            return new ResolvedTarget { Found = false, Kind = "", Id = 0, Untouchable = false };
        }
    }
}
