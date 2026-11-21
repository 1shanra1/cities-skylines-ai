using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiInspect
    {
        public static string At(Vector2 spot, TargetLayer layer)
        {
            return FormatTarget(CsaiTargets.At(spot, layer));
        }

        public static string Building(ushort id)
        {
            return FormatTarget(CsaiTargets.Building(id));
        }

        public static string Segment(ushort id)
        {
            return FormatTarget(CsaiTargets.Segment(id));
        }

        private static string FormatTarget(ResolvedTarget target)
        {
            if (!target.Found)
                return CsaiJson.Ok("found", false, "kind", "");
            if (target.Kind == "building")
                return InspectBuilding(target.Id);
            if (target.Kind == "segment")
                return CsaiJson.Error("road and network segment inspect is not implemented yet");
            return CsaiJson.Ok("found", false, "kind", "");
        }

        private static string InspectBuilding(ushort id)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            Building data = buildings.m_buildings.m_buffer[id];
            BuildingInfo info = data.Info;
            BuildingAI ai = info.m_buildingAI;

            if (ai is PrivateBuildingAI)
                return CsaiJson.Error("zoned building inspect is not implemented yet");

            return InspectServiceBuilding(id, ref buildings.m_buildings.m_buffer[id], info, ai);
        }

        private static string InspectServiceBuilding(ushort id, ref Building data, BuildingInfo info, BuildingAI ai)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            string name = buildings.GetBuildingName(id, InstanceID.Empty) ?? "";
            string buildingType = buildings.GetDefaultBuildingName(id, InstanceID.Empty) ?? info.GetLocalizedTitle();
            string service = ServiceLabel(info);
            string street = data.m_accessSegment != 0
                ? Singleton<NetManager>.instance.GetSegmentName(data.m_accessSegment) ?? ""
                : "";
            string description = CleanText(info.GetLocalizedDescriptionShortWithEnviroment());
            string status = CleanText(ai.GetLocalizedStatus(id, ref data));

            int upkeepRate = ai.GetResourceRate(id, ref data, EconomyManager.Resource.Maintenance);
            string upkeep = CleanText(LocaleFormatter.FormatUpkeep(upkeepRate, isDistanceBased: false));

            string rawStats = ai.GetLocalizedStats(id, ref data) ?? "";
            string[] stats = SplitLines(rawStats);

            bool enabled = data.m_productionRate != 0;
            bool collapsed = (data.m_flags & global::Building.Flags.Collapsed) != 0;
            bool onFire = data.m_fireIntensity > 0;
            bool isPlayerBuilding = ai is PlayerBuildingAI;

            bool canBeEmptied = ai.CanBeEmptied();
            bool emptying = (data.m_flags & global::Building.Flags.Downgrading) != 0;
            bool canToggleEmptying = canBeEmptied && ai.CanBeEmptied(id, ref data);

            string relocateTooltipKey = "";
            bool canBeRelocated = isPlayerBuilding && !collapsed && !onFire
                && ai.CanBeRelocated(id, ref data, out relocateTooltipKey);
            string relocateReason = "";
            if (isPlayerBuilding && !collapsed && !onFire && !canBeRelocated && !string.IsNullOrEmpty(relocateTooltipKey))
                relocateReason = Locale.Exists(relocateTooltipKey) ? CleanText(Locale.Get(relocateTooltipKey)) : relocateTooltipKey;
            int relocateCostCents = isPlayerBuilding ? ai.GetRelocationCost() : 0;

            return CsaiJson.Ok(
                "found", true,
                "kind", "service_building",
                "id", (int)id,
                "name", name,
                "building_type", buildingType,
                "service", service,
                "x", (double)data.m_position.x,
                "z", (double)data.m_position.z,
                "street", street,
                "description", description,
                "status", status,
                "upkeep", upkeep,
                "stats", stats,
                "is_player_building", isPlayerBuilding,
                "enabled", enabled,
                "collapsed", collapsed,
                "on_fire", onFire,
                "can_be_emptied", canBeEmptied,
                "emptying", emptying,
                "can_toggle_emptying", canToggleEmptying,
                "can_be_relocated", canBeRelocated,
                "relocate_cost_cents", relocateCostCents,
                "relocate_reason", relocateReason,
                "problems", CsaiProblems.ForBuilding(id));
        }

        private static string ServiceLabel(BuildingInfo info)
        {
            ItemClass.Service service = info.GetService();
            if (service == ItemClass.Service.Disaster)
                service = ItemClass.Service.FireDepartment;
            if (service == ItemClass.Service.None)
                return "";
            string key = Utils.GetNameByValue(service, "Game");
            if (service == ItemClass.Service.PlayerEducation || service == ItemClass.Service.VarsitySports)
                key = "Education";
            return Locale.Exists("MAIN_TOOL", key) ? Locale.Get("MAIN_TOOL", key) : service.ToString();
        }

        private static string CleanText(string text)
        {
            return string.IsNullOrEmpty(text) ? "" : text.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
        }

        private static string[] SplitLines(string text)
        {
            if (string.IsNullOrEmpty(text))
                return new string[0];
            string[] raw = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            List<string> lines = new List<string>();
            foreach (string line in raw)
            {
                string trimmed = line.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                    lines.Add(trimmed);
            }
            return lines.ToArray();
        }
    }
}
