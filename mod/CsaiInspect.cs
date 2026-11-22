using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Globalization;
using ColossalFramework.Math;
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
                return InspectSegment(target.Id);
            return CsaiJson.Ok("found", false, "kind", "");
        }

        private static string InspectSegment(ushort id)
        {
            NetManager networks = Singleton<NetManager>.instance;
            NetSegment segment = networks.m_segments.m_buffer[id];
            NetInfo info = segment.Info;

            string networkType = CsaiNetworkNames.Of(info);
            string name = networks.GetSegmentName(id);
            if (string.IsNullOrEmpty(name))
                name = networkType;

            bool hasPriorityRoad = (info.m_vehicleTypes & (VehicleInfo.VehicleType.Car | VehicleInfo.VehicleType.Tram | VehicleInfo.VehicleType.Trolleybus)) != 0;
            bool canTogglePriority = false;
            bool priorityRoad = hasPriorityRoad && networks.IsPriorityRoad(id, out canTogglePriority);
            string zoning = CsaiNetworkBuilder.SupportsZoning(info) ? CsaiNetworkBuilder.ZoneLabel(CsaiNetworkBuilder.ZoneFlagsOf(segment)) : "";

            bool forwardOnly = info.m_hasForwardVehicleLanes && !info.m_hasBackwardVehicleLanes;
            bool backwardOnly = info.m_hasBackwardVehicleLanes && !info.m_hasForwardVehicleLanes;
            bool oneWay = forwardOnly || backwardOnly;
            bool inverted = (segment.m_flags & NetSegment.Flags.Invert) != 0;
            bool flowsFromStartToEnd = forwardOnly ? !inverted : inverted;
            int lanes = info.m_forwardVehicleLaneCount + info.m_backwardVehicleLaneCount;
            string level = CsaiNetworkLookup.LevelOf(info);
            double length = CsaiNetworkLookup.LengthAlong(segment, networks);
            bool outOfArea = DefaultTool.IsOutOfCityArea(id);

            ushort firstNodeId = (oneWay && !flowsFromStartToEnd) ? segment.m_endNode : segment.m_startNode;
            ushort secondNodeId = (oneWay && !flowsFromStartToEnd) ? segment.m_startNode : segment.m_endNode;
            NetSegment.Flags firstYield = (firstNodeId == segment.m_startNode) ? NetSegment.Flags.YieldStart : NetSegment.Flags.YieldEnd;
            NetSegment.Flags secondYield = (secondNodeId == segment.m_startNode) ? NetSegment.Flags.YieldStart : NetSegment.Flags.YieldEnd;

            NetNode firstNode = networks.m_nodes.m_buffer[firstNodeId];
            NetNode secondNode = networks.m_nodes.m_buffer[secondNodeId];
            string[] junctions = new[]
            {
                JunctionRow(firstNodeId, firstNode, segment.m_flags, firstYield, lanes > 0),
                JunctionRow(secondNodeId, secondNode, segment.m_flags, secondYield, lanes > 0),
            };

            List<string> problems = new List<string>(CsaiProblems.ForSegment(id));
            AddJunctionProblems(problems, firstNodeId);
            if (secondNodeId != firstNodeId)
                AddJunctionProblems(problems, secondNodeId);

            byte districtId = Singleton<DistrictManager>.instance.GetDistrict(segment.m_middlePosition);
            string districtName = districtId != 0 ? Singleton<DistrictManager>.instance.GetDistrictName(districtId) ?? "" : "";

            return CsaiJson.Ok(
                "found", true,
                "kind", "segment",
                "id", (int)id,
                "name", name,
                "network_type", networkType,
                "x", (double)segment.m_middlePosition.x,
                "z", (double)segment.m_middlePosition.z,
                "district_id", (int)districtId,
                "district_name", districtName,
                "out_of_area", outOfArea,
                "level", level,
                "start_elevation", CsaiNetworkLookup.ElevationOf(firstNode),
                "end_elevation", CsaiNetworkLookup.ElevationOf(secondNode),
                "lanes", lanes,
                "one_way", oneWay,
                "from_junction", (int)firstNodeId,
                "to_junction", (int)secondNodeId,
                "length_m", length,
                "traffic_flow_pct", lanes > 0 ? Mathf.Clamp(100 - segment.m_trafficDensity, 0, 100) : -1,
                "has_priority_road", hasPriorityRoad,
                "priority_road", priorityRoad,
                "can_toggle_priority", canTogglePriority,
                "zoning", zoning,
                "junctions", junctions,
                "problems", problems.ToArray());
        }

        private static void AddJunctionProblems(List<string> target, ushort junctionId)
        {
            foreach (string row in CsaiProblems.ForJunction(junctionId))
            {
                int sep = row.IndexOf(CsaiBridgeFormat.Separator);
                if (sep >= 0)
                    target.Add(row.Substring(0, sep + 1) + $"Junction {junctionId}: " + row.Substring(sep + 1));
            }
        }

        private static string JunctionRow(ushort nodeId, NetNode node, NetSegment.Flags segmentFlags, NetSegment.Flags yieldFlag, bool hasLanes)
        {
            string control = "";
            if (hasLanes && (node.m_flags & NetNode.Flags.Junction) != 0)
            {
                if ((node.m_flags & NetNode.Flags.TrafficLights) != 0)
                    control = "traffic lights";
                else if ((segmentFlags & yieldFlag) != 0)
                    control = "stop sign";
                else
                    control = "no signals";
            }
            return string.Join(CsaiBridgeFormat.Separator.ToString(), new[]
            {
                nodeId.ToString(),
                node.m_position.x.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                node.m_position.z.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                node.CountSegments().ToString(),
                control,
                CsaiNetworkLookup.ElevationOf(node).ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        private static string InspectBuilding(ushort id)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            Building data = buildings.m_buildings.m_buffer[id];
            BuildingInfo info = data.Info;
            BuildingAI ai = info.m_buildingAI;

            if (ai is PrivateBuildingAI privateAi)
                return InspectZonedBuilding(id, ref buildings.m_buildings.m_buffer[id], info, privateAi);

            return InspectServiceBuilding(id, ref buildings.m_buildings.m_buffer[id], info, ai);
        }

        private static string InspectZonedBuilding(ushort id, ref Building data, BuildingInfo info, PrivateBuildingAI ai)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            string name = buildings.GetBuildingName(id, InstanceID.Empty) ?? "";
            ItemClass.Zone zone = info.m_class.GetZone();
            string zoneType = zone.GetLocalizedBuildingType() ?? zone.ToString();
            string specialization = BaseSpecializationLabel(info.GetSubService());
            string street = data.m_accessSegment != 0
                ? Singleton<NetManager>.instance.GetSegmentName(data.m_accessSegment) ?? ""
                : "";
            string status = CleanText(ai.GetLocalizedStatus(id, ref data));

            bool abandoned = (data.m_flags & global::Building.Flags.Abandoned) != 0;
            bool collapsed = (data.m_flags & global::Building.Flags.Collapsed) != 0;
            bool upgrading = (data.m_flags & global::Building.Flags.Upgrading) != 0;
            bool completed = (data.m_flags & global::Building.Flags.Completed) != 0;
            bool historical = ai.IsHistorical(id, ref data, out _);

            int level = data.m_level + 1;
            int maxLevel = ZonedBuildingWorldInfoPanel.GetMaxLevel(info.m_class);
            string levelUpHint = CleanText(ai.GetLevelUpInfo(id, ref data, out float levelProgress));
            int levelProgressPct = Mathf.Clamp(Mathf.RoundToInt(levelProgress * 100f), 0, 100);
            string happiness = (abandoned || collapsed) ? "" : HappinessLabel(Citizen.GetHappinessLevel(data.m_happiness));
            byte districtId = Singleton<DistrictManager>.instance.GetDistrict(data.m_position);
            string districtName = districtId != 0 ? Singleton<DistrictManager>.instance.GetDistrictName(districtId) ?? "" : "";

            bool isResidential = zone == ItemClass.Zone.ResidentialLow || zone == ItemClass.Zone.ResidentialHigh;
            if (isResidential)
            {
                CountResidents(ref data, out int residents, out int children, out int teens, out int youngAdults, out int adults, out int seniors,
                    out int uneducated, out int educated, out int wellEducated, out int highlyEducated);
                return CsaiJson.Ok(
                    "found", true,
                    "kind", "zoned_building",
                    "id", (int)id,
                    "name", name,
                    "zone_type", zoneType,
                    "specialization", specialization,
                    "is_residential", true,
                    "x", (double)data.m_position.x,
                    "z", (double)data.m_position.z,
                    "district_id", (int)districtId,
                    "district_name", districtName,
                    "street", street,
                    "status", status,
                    "abandoned", abandoned,
                    "collapsed", collapsed,
                    "upgrading", upgrading,
                    "completed", completed,
                    "historical", historical,
                    "level", level,
                    "max_level", maxLevel,
                    "level_progress_pct", levelProgressPct,
                    "level_up_hint", levelUpHint,
                    "happiness", happiness,
                    "residents", residents,
                    "age_counts", new[] { children, teens, youngAdults, adults, seniors },
                    "education_counts", new[] { uneducated, educated, wellEducated, highlyEducated },
                    "problems", CsaiProblems.ForBuilding(id));
            }

            CountWorkplaces(id, ref data, ai, abandoned || collapsed,
                out int places0, out int places1, out int places2, out int places3,
                out int workers0, out int workers1, out int workers2, out int workers3,
                out int overeducated);
            return CsaiJson.Ok(
                "found", true,
                "kind", "zoned_building",
                "id", (int)id,
                "name", name,
                "zone_type", zoneType,
                "specialization", specialization,
                "is_residential", false,
                "x", (double)data.m_position.x,
                "z", (double)data.m_position.z,
                "district_id", (int)districtId,
                "district_name", districtName,
                "street", street,
                "status", status,
                "abandoned", abandoned,
                "collapsed", collapsed,
                "upgrading", upgrading,
                "completed", completed,
                "historical", historical,
                "level", level,
                "max_level", maxLevel,
                "level_progress_pct", levelProgressPct,
                "level_up_hint", levelUpHint,
                "happiness", happiness,
                "workplace_counts", new[] { places0, places1, places2, places3 },
                "worker_counts", new[] { workers0, workers1, workers2, workers3 },
                "overeducated_workers", overeducated,
                "problems", CsaiProblems.ForBuilding(id));
        }

        private static void CountResidents(
            ref Building data,
            out int total,
            out int children,
            out int teens,
            out int youngAdults,
            out int adults,
            out int seniors,
            out int uneducated,
            out int educated,
            out int wellEducated,
            out int highlyEducated)
        {
            total = children = teens = youngAdults = adults = seniors = 0;
            uneducated = educated = wellEducated = highlyEducated = 0;
            CitizenManager citizens = Singleton<CitizenManager>.instance;
            uint unit = data.m_citizenUnits;
            int guard = 0;
            while (unit != 0 && ++guard <= 524288)
            {
                CitizenUnit entry = citizens.m_units.m_buffer[unit];
                if ((entry.m_flags & CitizenUnit.Flags.Home) != 0)
                {
                    for (int i = 0; i < 5; i++)
                    {
                        uint citizenId = entry.GetCitizen(i);
                        if (citizenId == 0)
                            continue;
                        Citizen citizen = citizens.m_citizens.m_buffer[citizenId];
                        if (citizen.Dead || (citizen.m_flags & Citizen.Flags.MovingIn) != 0)
                            continue;
                        total++;
                        switch (citizen.EducationLevel)
                        {
                            case Citizen.Education.Uneducated: uneducated++; break;
                            case Citizen.Education.OneSchool: educated++; break;
                            case Citizen.Education.TwoSchools: wellEducated++; break;
                            case Citizen.Education.ThreeSchools: highlyEducated++; break;
                        }
                        switch (Citizen.GetAgeGroup(citizen.Age))
                        {
                            case Citizen.AgeGroup.Child: children++; break;
                            case Citizen.AgeGroup.Teen: teens++; break;
                            case Citizen.AgeGroup.Young: youngAdults++; break;
                            case Citizen.AgeGroup.Adult: adults++; break;
                            case Citizen.AgeGroup.Senior: seniors++; break;
                        }
                    }
                }
                unit = entry.m_nextUnit;
            }
        }

        private static void CountWorkplaces(
            ushort id,
            ref Building data,
            PrivateBuildingAI ai,
            bool inactive,
            out int places0,
            out int places1,
            out int places2,
            out int places3,
            out int workers0,
            out int workers1,
            out int workers2,
            out int workers3,
            out int overeducated)
        {
            places0 = places1 = places2 = places3 = 0;
            workers0 = workers1 = workers2 = workers3 = 0;
            overeducated = 0;
            if (!inactive)
            {
                ai.CalculateWorkplaceCount((ItemClass.Level)data.m_level, new Randomizer(id), data.Width, data.Length,
                    out places0, out places1, out places2, out places3);
                ai.AdjustWorkplaceCount(id, ref data, ref places0, ref places1, ref places2, ref places3);
            }

            CitizenManager citizens = Singleton<CitizenManager>.instance;
            uint unit = data.m_citizenUnits;
            int guard = 0;
            while (unit != 0 && ++guard <= 524288)
            {
                CitizenUnit entry = citizens.m_units.m_buffer[unit];
                if ((entry.m_flags & CitizenUnit.Flags.Work) != 0)
                {
                    for (int i = 0; i < 5; i++)
                    {
                        uint citizenId = entry.GetCitizen(i);
                        if (citizenId == 0)
                            continue;
                        Citizen citizen = citizens.m_citizens.m_buffer[citizenId];
                        if (citizen.Dead || (citizen.m_flags & Citizen.Flags.MovingIn) != 0)
                            continue;
                        switch (citizen.EducationLevel)
                        {
                            case Citizen.Education.Uneducated: workers0++; break;
                            case Citizen.Education.OneSchool: workers1++; break;
                            case Citizen.Education.TwoSchools: workers2++; break;
                            case Citizen.Education.ThreeSchools: workers3++; break;
                        }
                    }
                }
                unit = entry.m_nextUnit;
            }

            int unfilledLower = places0 - workers0;
            if (workers1 > places1)
                overeducated += Mathf.Max(0, Mathf.Min(unfilledLower, workers1 - places1));
            unfilledLower += places1 - workers1;
            if (workers2 > places2)
                overeducated += Mathf.Max(0, Mathf.Min(unfilledLower, workers2 - places2));
            unfilledLower += places2 - workers2;
            if (workers3 > places3)
                overeducated += Mathf.Max(0, Mathf.Min(unfilledLower, workers3 - places3));
        }

        private static string BaseSpecializationLabel(ItemClass.SubService subService)
        {
            string spec;
            switch (subService)
            {
                case ItemClass.SubService.IndustrialFarming: spec = "Farming"; break;
                case ItemClass.SubService.IndustrialForestry: spec = "Forest"; break;
                case ItemClass.SubService.IndustrialOil: spec = "Oil"; break;
                case ItemClass.SubService.IndustrialOre: spec = "Ore"; break;
                default: return "";
            }
            string key = "Specialization" + spec;
            return Locale.Exists("DISTRICT_TITLE", key) ? Locale.Get("DISTRICT_TITLE", key) : spec;
        }

        private static string HappinessLabel(Citizen.Happiness happiness)
        {
            switch (happiness)
            {
                case Citizen.Happiness.Bad: return "Bad";
                case Citizen.Happiness.Poor: return "Poor";
                case Citizen.Happiness.Good: return "Good";
                case Citizen.Happiness.Excellent: return "Excellent";
                case Citizen.Happiness.Suberb: return "Superb";
                default: return happiness.ToString();
            }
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
            bool emptying = canBeEmptied && (data.m_flags & global::Building.Flags.Downgrading) != 0;
            bool canToggleEmptying = canBeEmptied && ai.CanBeEmptied(id, ref data);
            bool supportsIntercityTrains = CsaiBuildingActions.SupportsIntercityTrains(ai);
            bool allowIntercityTrains = supportsIntercityTrains && (data.m_flags & global::Building.Flags.Downgrading) == 0;

            string relocateTooltipKey = "";
            bool canBeRelocated = isPlayerBuilding && !collapsed && !onFire
                && ai.CanBeRelocated(id, ref data, out relocateTooltipKey);
            string relocateReason = "";
            if (isPlayerBuilding && !collapsed && !onFire && !canBeRelocated && !string.IsNullOrEmpty(relocateTooltipKey))
                relocateReason = Locale.Exists(relocateTooltipKey) ? CleanText(Locale.Get(relocateTooltipKey)) : relocateTooltipKey;
            int relocateCostCents = isPlayerBuilding ? ai.GetRelocationCost() : 0;
            byte districtId = Singleton<DistrictManager>.instance.GetDistrict(data.m_position);
            string districtName = districtId != 0 ? Singleton<DistrictManager>.instance.GetDistrictName(districtId) ?? "" : "";

            return CsaiJson.Ok(
                "found", true,
                "kind", "service_building",
                "id", (int)id,
                "name", name,
                "building_type", buildingType,
                "service", service,
                "x", (double)data.m_position.x,
                "z", (double)data.m_position.z,
                "district_id", (int)districtId,
                "district_name", districtName,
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
                "supports_intercity_trains", supportsIntercityTrains,
                "allow_intercity_trains", allowIntercityTrains,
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
