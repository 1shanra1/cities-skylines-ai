using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Threading;
using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct RouteTargetPlan
    {
        public bool Found;
        public string Error;
        public InstanceID Instance;
        public string Kind;
        public ushort Id;
        public string Name;
        public string Street;
        public Vector3 Position;
    }

    public struct RouteTraceCounts
    {
        public int Total;
        public bool Capped;
        public int Pedestrians;
        public int PrivateVehicles;
        public int PublicTransport;
        public int Trucks;
        public int CityServiceVehicles;
    }

    public sealed class RouteTraceScope
    {
        public InstanceID OriginalSelected;
        public bool OriginalPathsVisible;
        public bool OriginalPedestrians;
        public bool OriginalCyclists;
        public bool OriginalPrivateVehicles;
        public bool OriginalPublicTransport;
        public bool OriginalTrucks;
        public bool OriginalCityServiceVehicles;
        public RouteTraceCounts Counts;
    }

    public static class CsaiTrafficRoutes
    {
        private const int VanillaPathCap = 100;

        private static readonly FieldInfo SelectedInstanceField =
            typeof(InstanceManager).GetField("m_selectedInstance", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo InstanceLockField =
            typeof(InstanceManager).GetField("m_lock", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo PathLastInstanceField =
            typeof(PathVisualizer).GetField("m_lastInstance", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo PathsDictField =
            typeof(PathVisualizer).GetField("m_paths", BindingFlags.NonPublic | BindingFlags.Instance);

        public static RouteTargetPlan Resolve(string targetKind, string targetA, string targetB)
        {
            if (string.Equals(targetKind, "segment", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(targetA, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) || id <= 0 || id > ushort.MaxValue)
                    return Missing($"no network segment with id {targetA}");
                ResolvedTarget resolved = CsaiTargets.Segment((ushort)id);
                if (!resolved.Found)
                    return Missing($"no network segment with id {id}");
                return BuildPlan(resolved);
            }

            if (string.Equals(targetKind, "building", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(targetA, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) || id <= 0 || id > ushort.MaxValue)
                    return Missing($"no building with id {targetA}");
                ResolvedTarget resolved = CsaiTargets.Building((ushort)id);
                if (!resolved.Found)
                    return Missing($"no building with id {id}");
                return BuildPlan(resolved);
            }

            if (string.Equals(targetKind, "at", StringComparison.OrdinalIgnoreCase))
            {
                if (!float.TryParse(targetA, NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    || !float.TryParse(targetB, NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                {
                    return Missing("invalid coordinates for route target");
                }
                Vector2 spot = new Vector2(x, z);
                ResolvedTarget resolved = CsaiTargets.At(spot, TargetLayer.Surface);
                if (!resolved.Found)
                    resolved = CsaiTargets.At(spot, TargetLayer.Tunnels);
                if (!resolved.Found)
                    return Missing($"no road or building found at ({x:0.0}, {z:0.0})");
                return BuildPlan(resolved);
            }

            return Missing($"unknown route target kind '{targetKind}'");
        }

        public static RouteTraceScope BeginTrace(InstanceID target)
        {
            InstanceManager instances = Singleton<InstanceManager>.instance;
            PathVisualizer pv = Singleton<NetManager>.instance.PathVisualizer;

            RouteTraceScope scope = new RouteTraceScope
            {
                OriginalSelected = instances.GetSelectedInstance(),
                OriginalPathsVisible = pv.PathsVisible,
                OriginalPedestrians = pv.showPedestrians,
                OriginalCyclists = pv.showCyclists,
                OriginalPrivateVehicles = pv.showPrivateVehicles,
                OriginalPublicTransport = pv.showPublicTransport,
                OriginalTrucks = pv.showTrucks,
                OriginalCityServiceVehicles = pv.showCityServiceVehicles,
            };

            instances.SelectInstance(target);
            pv.showPedestrians = true;
            pv.showCyclists = true;
            pv.showPrivateVehicles = true;
            pv.showPublicTransport = true;
            pv.showTrucks = true;
            pv.showCityServiceVehicles = true;
            pv.PathsVisible = true;

            if (PathLastInstanceField != null)
                PathLastInstanceField.SetValue(pv, InstanceID.Empty);

            // Synchronously scan all vehicles and pedestrians and build route mesh data while paused.
            pv.SimulationStep(0);
            scope.Counts = CountActiveRoutes(pv);
            return scope;
        }

        public static void EndTrace(RouteTraceScope scope)
        {
            if (scope == null)
                return;

            InstanceManager instances = Singleton<InstanceManager>.instance;
            if (!scope.OriginalSelected.IsEmpty)
            {
                instances.SelectInstance(scope.OriginalSelected);
            }
            else
            {
                ClearSelectedInstance(instances);
            }

            PathVisualizer pv = Singleton<NetManager>.instance.PathVisualizer;
            pv.showPedestrians = scope.OriginalPedestrians;
            pv.showCyclists = scope.OriginalCyclists;
            pv.showPrivateVehicles = scope.OriginalPrivateVehicles;
            pv.showPublicTransport = scope.OriginalPublicTransport;
            pv.showTrucks = scope.OriginalTrucks;
            pv.showCityServiceVehicles = scope.OriginalCityServiceVehicles;
            pv.PathsVisible = scope.OriginalPathsVisible;
            if (PathLastInstanceField != null)
                PathLastInstanceField.SetValue(pv, InstanceID.Empty);
            if (!scope.OriginalPathsVisible)
                pv.UpdateData();
        }

        private static void ClearSelectedInstance(InstanceManager instances)
        {
            if (SelectedInstanceField == null)
                return;
            object sync = InstanceLockField != null ? InstanceLockField.GetValue(instances) : null;
            if (sync != null)
            {
                while (!Monitor.TryEnter(sync, SimulationManager.SYNCHRONIZE_TIMEOUT))
                {
                }
                try
                {
                    SelectedInstanceField.SetValue(instances, InstanceID.Empty);
                }
                finally
                {
                    Monitor.Exit(sync);
                }
            }
            else
            {
                SelectedInstanceField.SetValue(instances, InstanceID.Empty);
            }
        }

        private static RouteTraceCounts CountActiveRoutes(PathVisualizer pv)
        {
            RouteTraceCounts counts = default;
            if (PathsDictField == null)
                return counts;
            Dictionary<InstanceID, PathVisualizer.Path> paths = PathsDictField.GetValue(pv) as Dictionary<InstanceID, PathVisualizer.Path>;
            if (paths == null)
                return counts;

            VehicleManager vehicles = Singleton<VehicleManager>.instance;
            while (!Monitor.TryEnter(paths, SimulationManager.SYNCHRONIZE_TIMEOUT))
            {
            }
            try
            {
                foreach (KeyValuePair<InstanceID, PathVisualizer.Path> pair in paths)
                {
                    PathVisualizer.Path path = pair.Value;
                    if (!path.m_stillNeeded || path.m_canRelease)
                        continue;

                    InstanceID id = pair.Key;
                    if (id.Vehicle != 0)
                    {
                        VehicleInfo info = vehicles.m_vehicles.m_buffer[id.Vehicle].Info;
                        if (info == null)
                            continue;
                        counts.Total++;
                        switch (info.m_class.m_service)
                        {
                            case ItemClass.Service.Residential:
                                counts.PrivateVehicles++;
                                break;
                            case ItemClass.Service.PublicTransport:
                                if (info.m_class.m_subService == ItemClass.SubService.PublicTransportPost)
                                    counts.CityServiceVehicles++;
                                else
                                    counts.PublicTransport++;
                                break;
                            case ItemClass.Service.Fishing:
                                if (info.m_vehicleAI is FishingBoatAI)
                                    counts.PublicTransport++;
                                else
                                    counts.Trucks++;
                                break;
                            case ItemClass.Service.Industrial:
                            case ItemClass.Service.PlayerIndustry:
                                counts.Trucks++;
                                break;
                            default:
                                counts.CityServiceVehicles++;
                                break;
                        }
                    }
                    else if (id.CitizenInstance != 0)
                    {
                        counts.Total++;
                        counts.Pedestrians++;
                    }
                }
            }
            finally
            {
                Monitor.Exit(paths);
            }

            counts.Capped = counts.Total >= VanillaPathCap;
            return counts;
        }

        private static RouteTargetPlan BuildPlan(ResolvedTarget resolved)
        {
            if (resolved.Kind == "building")
            {
                BuildingManager buildings = Singleton<BuildingManager>.instance;
                global::Building data = buildings.m_buildings.m_buffer[resolved.Id];
                BuildingInfo info = data.Info;
                string kindTitle;
                if (info != null && info.m_buildingAI is PrivateBuildingAI)
                {
                    ItemClass.Zone zone = info.m_class.GetZone();
                    kindTitle = zone.GetLocalizedBuildingType() ?? zone.ToString();
                }
                else
                {
                    kindTitle = buildings.GetDefaultBuildingName(resolved.Id, InstanceID.Empty)
                        ?? (info != null ? info.GetLocalizedTitle() : "Building");
                }
                string instanceName = buildings.GetBuildingName(resolved.Id, InstanceID.Empty) ?? "";
                string displayName = (!string.IsNullOrEmpty(instanceName) && !string.Equals(instanceName, kindTitle, StringComparison.OrdinalIgnoreCase))
                    ? $"{instanceName} ({kindTitle})"
                    : kindTitle;
                InstanceID instance = InstanceID.Empty;
                instance.Building = resolved.Id;
                return new RouteTargetPlan
                {
                    Found = true,
                    Instance = instance,
                    Kind = "building",
                    Id = resolved.Id,
                    Name = displayName,
                    Street = "",
                    Position = data.m_position,
                };
            }

            NetManager networks = Singleton<NetManager>.instance;
            NetSegment segment = networks.m_segments.m_buffer[resolved.Id];
            string networkName = CsaiNetworkNames.Of(segment.Info);
            string street = networks.GetSegmentName(resolved.Id) ?? "";
            InstanceID segInstance = InstanceID.Empty;
            segInstance.NetSegment = resolved.Id;
            return new RouteTargetPlan
            {
                Found = true,
                Instance = segInstance,
                Kind = "segment",
                Id = resolved.Id,
                Name = networkName,
                Street = street,
                Position = segment.m_middlePosition,
            };
        }

        private static RouteTargetPlan Missing(string error)
        {
            return new RouteTargetPlan { Found = false, Error = error };
        }
    }
}
