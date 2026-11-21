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
