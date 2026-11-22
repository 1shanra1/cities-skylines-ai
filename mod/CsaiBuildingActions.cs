using System;
using ColossalFramework;
using ColossalFramework.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiBuildingActions
    {
        public static string SwitchById(ushort id, bool turnOn)
        {
            return SwitchTarget(CsaiTargets.Building(id), turnOn);
        }

        public static string SwitchAt(Vector2 spot, bool turnOn)
        {
            return SwitchTarget(CsaiTargets.At(spot, TargetLayer.Surface), turnOn);
        }

        public static string EmptyById(ushort id, bool start)
        {
            return EmptyTarget(CsaiTargets.Building(id), start);
        }

        public static string EmptyAt(Vector2 spot, bool start)
        {
            return EmptyTarget(CsaiTargets.At(spot, TargetLayer.Surface), start);
        }

        public static string RelocateById(ushort id, Vector2 to, float? rotation, bool previewOnly)
        {
            return RelocateTarget(CsaiTargets.Building(id), to, rotation, previewOnly);
        }

        public static string RelocateFrom(Vector2 from, Vector2 to, float? rotation, bool previewOnly)
        {
            return RelocateTarget(CsaiTargets.At(from, TargetLayer.Surface), to, rotation, previewOnly);
        }

        public static string AllowIntercityTrainsById(ushort id, bool allow)
        {
            return AllowIntercityTrainsTarget(CsaiTargets.Building(id), allow);
        }

        public static string AllowIntercityTrainsAt(Vector2 spot, bool allow)
        {
            return AllowIntercityTrainsTarget(CsaiTargets.At(spot, TargetLayer.Surface), allow);
        }

        public static bool SupportsIntercityTrains(BuildingAI ai)
        {
            TransportStationAI station = ai as TransportStationAI;
            if (station == null)
                return false;
            TransportInfo primary = station.GetTransportLineInfo();
            TransportInfo secondary = station.GetSecondaryTransportLineInfo();
            return (primary != null && primary.m_class.m_subService == ItemClass.SubService.PublicTransportTrain)
                || (secondary != null && secondary.m_class.m_subService == ItemClass.SubService.PublicTransportTrain);
        }

        private static string AllowIntercityTrainsTarget(ResolvedTarget target, bool allow)
        {
            if (!target.Found)
                return CsaiJson.Ok("found", false);
            if (target.Kind != "building")
                throw new ArgumentException(NotABuildingError(target, "configured for intercity trains"));

            ushort id = target.Id;
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            Building data = buildings.m_buildings.m_buffer[id];
            string name = buildings.GetBuildingName(id, InstanceID.Empty) ?? data.Info.GetLocalizedTitle();
            BuildingAI ai = data.Info.m_buildingAI;

            if (target.Untouchable || !SupportsIntercityTrains(ai))
                throw new ArgumentException($"{name} (building {id}) does not have an Allow Intercity Trains toggle (only passenger train stations do)");
            if ((data.m_flags & Building.Flags.Collapsed) != 0)
                throw new InvalidOperationException($"{name} (building {id}) is collapsed and cannot be updated");
            if (data.m_fireIntensity > 0)
                throw new InvalidOperationException($"{name} (building {id}) is on fire and cannot be updated");

            bool wasAllowed = (data.m_flags & Building.Flags.Downgrading) == 0;
            if (wasAllowed != allow)
                ai.SetEmptying(id, ref buildings.m_buildings.m_buffer[id], !allow);

            bool nowAllowed = (buildings.m_buildings.m_buffer[id].m_flags & Building.Flags.Downgrading) == 0;
            bool enabled = buildings.m_buildings.m_buffer[id].m_productionRate != 0;
            string status = (ai.GetLocalizedStatus(id, ref buildings.m_buildings.m_buffer[id]) ?? "").Trim();

            return CsaiJson.Ok(
                "found", true,
                "id", (int)id,
                "name", name,
                "x", (double)data.m_position.x,
                "z", (double)data.m_position.z,
                "was_allowed", wasAllowed,
                "allowed", nowAllowed,
                "enabled", enabled,
                "status", status);
        }

        private static string RelocateTarget(ResolvedTarget target, Vector2 to, float? rotation, bool previewOnly)
        {
            if (!target.Found)
                return CsaiJson.Ok("found", false);
            if (target.Kind != "building")
                throw new ArgumentException(NotABuildingError(target, "relocated"));

            ushort id = target.Id;
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            Building data = buildings.m_buildings.m_buffer[id];
            BuildingInfo info = data.Info;
            BuildingAI ai = info.m_buildingAI;
            string name = buildings.GetBuildingName(id, InstanceID.Empty) ?? info.GetLocalizedTitle();

            if (target.Untouchable || !(ai is PlayerBuildingAI))
                throw new ArgumentException($"{name} (building {id}) is not a service building and cannot be relocated");
            if ((data.m_flags & Building.Flags.Collapsed) != 0)
                throw new InvalidOperationException($"{name} (building {id}) is collapsed and cannot be relocated");
            if (data.m_fireIntensity > 0)
                throw new InvalidOperationException($"{name} (building {id}) is on fire and cannot be relocated");

            string reasonKey = "";
            if (!ai.CanBeRelocated(id, ref buildings.m_buildings.m_buffer[id], out reasonKey))
            {
                string reason = !string.IsNullOrEmpty(reasonKey) && Locale.Exists(reasonKey) ? Locale.Get(reasonKey).Trim() : reasonKey;
                string suffix = string.IsNullOrEmpty(reason) ? "" : $": {reason}";
                throw new InvalidOperationException($"{name} (building {id}) cannot be relocated{suffix}");
            }

            bool rotatable = CsaiBuildingTypes.PlayerCanRotate(info);
            if (rotation.HasValue && !rotatable)
                throw new ArgumentException($"the game sets the direction of '{info.GetLocalizedTitle()}' itself ({info.m_placementMode} placement), so it can't be rotated");

            float rotationDegrees = rotation ?? (data.m_angle * Mathf.Rad2Deg);
            Vector3 oldPosition = data.m_position;
            PlacementOutcome outcome = previewOnly
                ? CsaiBuildingPlacer.PreviewRelocate(id, info, to, rotationDegrees)
                : CsaiBuildingPlacer.Relocate(id, info, to, rotationDegrees);

            return CsaiJson.Ok(
                "found", true,
                "building", (int)id,
                "name", name,
                "type", info.GetLocalizedTitle(),
                "relocated", !previewOnly && outcome.Succeeded,
                "old_x", (double)oldPosition.x,
                "old_z", (double)oldPosition.z,
                "x", (double)outcome.Position.x,
                "z", (double)outcome.Position.z,
                "angle", (double)outcome.Angle,
                "cost_cents", outcome.CostCents,
                "estimate", outcome.Estimate ?? "",
                "errors", outcome.Errors,
                "collisions", outcome.Collisions);
        }

        private static string EmptyTarget(ResolvedTarget target, bool start)
        {
            if (!target.Found)
                return CsaiJson.Ok("found", false);
            if (target.Kind != "building")
                throw new ArgumentException(NotABuildingError(target, "emptied"));

            ushort id = target.Id;
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            Building data = buildings.m_buildings.m_buffer[id];
            string name = buildings.GetBuildingName(id, InstanceID.Empty) ?? data.Info.GetLocalizedTitle();
            BuildingAI ai = data.Info.m_buildingAI;

            if (target.Untouchable || !(ai is PlayerBuildingAI) || !ai.CanBeEmptied())
                throw new ArgumentException($"{name} (building {id}) cannot be emptied (only landfills and cemeteries can be emptied)");
            if ((data.m_flags & Building.Flags.Collapsed) != 0)
                throw new InvalidOperationException($"{name} (building {id}) is collapsed and cannot be emptied");
            if (data.m_fireIntensity > 0)
                throw new InvalidOperationException($"{name} (building {id}) is on fire and cannot be emptied");

            bool wasEmptying = (data.m_flags & Building.Flags.Downgrading) != 0;
            if (start && !wasEmptying && !ai.CanBeEmptied(id, ref buildings.m_buildings.m_buffer[id]))
                throw new InvalidOperationException($"{name} (building {id}) cannot start emptying: there is no other active, non-full facility to receive it");

            if (wasEmptying != start)
                ai.SetEmptying(id, ref buildings.m_buildings.m_buffer[id], start);

            string status = (ai.GetLocalizedStatus(id, ref buildings.m_buildings.m_buffer[id]) ?? "").Trim();
            bool enabled = buildings.m_buildings.m_buffer[id].m_productionRate != 0;

            return CsaiJson.Ok(
                "found", true,
                "id", (int)id,
                "name", name,
                "x", (double)data.m_position.x,
                "z", (double)data.m_position.z,
                "was_emptying", wasEmptying,
                "emptying", start,
                "enabled", enabled,
                "status", status);
        }

        private static string SwitchTarget(ResolvedTarget target, bool turnOn)
        {
            if (!target.Found)
                return CsaiJson.Ok("found", false);
            if (target.Kind != "building")
                throw new ArgumentException(NotABuildingError(target, "turned on or off"));

            ushort id = target.Id;
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            Building data = buildings.m_buildings.m_buffer[id];
            string name = buildings.GetBuildingName(id, InstanceID.Empty) ?? data.Info.GetLocalizedTitle();

            if (target.Untouchable || !(data.Info.m_buildingAI is PlayerBuildingAI))
                throw new ArgumentException($"{name} (building {id}) is not a service building and cannot be turned on or off");
            if ((data.m_flags & Building.Flags.Collapsed) != 0)
                throw new InvalidOperationException($"{name} (building {id}) is collapsed and cannot be turned on or off");
            if (data.m_fireIntensity > 0)
                throw new InvalidOperationException($"{name} (building {id}) is on fire and cannot be turned on or off");

            bool wasEnabled = data.m_productionRate != 0;
            BuildingAI ai = data.Info.m_buildingAI;
            if (wasEnabled != turnOn)
                ai.SetProductionRate(id, ref buildings.m_buildings.m_buffer[id], (byte)(turnOn ? 100 : 0));

            string status = (ai.GetLocalizedStatus(id, ref buildings.m_buildings.m_buffer[id]) ?? "").Trim();
            int upkeepRate = ai.GetResourceRate(id, ref buildings.m_buildings.m_buffer[id], EconomyManager.Resource.Maintenance);
            string upkeep = (LocaleFormatter.FormatUpkeep(upkeepRate, isDistanceBased: false) ?? "").Trim();
            bool emptying = ai.CanBeEmptied() && (buildings.m_buildings.m_buffer[id].m_flags & Building.Flags.Downgrading) != 0;

            return CsaiJson.Ok(
                "found", true,
                "id", (int)id,
                "name", name,
                "x", (double)data.m_position.x,
                "z", (double)data.m_position.z,
                "was_enabled", wasEnabled,
                "enabled", turnOn,
                "status", status,
                "upkeep", upkeep,
                "emptying", emptying);
        }

        private static string NotABuildingError(ResolvedTarget target, string action)
        {
            if (target.Kind == "segment")
            {
                NetManager networks = Singleton<NetManager>.instance;
                NetSegment segment = networks.m_segments.m_buffer[target.Id];
                string segName = networks.GetSegmentName(target.Id);
                if (string.IsNullOrEmpty(segName))
                    segName = CsaiNetworkNames.Of(segment.Info);
                return $"{segName} (segment {target.Id}) is a network segment, not a service building, and cannot be {action}";
            }
            return $"that target is not a service building and cannot be {action}";
        }
    }
}
