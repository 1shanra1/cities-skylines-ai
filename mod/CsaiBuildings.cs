using System;
using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
using ColossalFramework.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiBuildings
    {
        public static string List(bool zoned, bool hasArea, AreaOnGround area, string serviceFilter, string typeFilter)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            NetManager networks = Singleton<NetManager>.instance;
            List<BuildingEntry> matches = new List<BuildingEntry>();

            for (int id = 1; id < buildings.m_buildings.m_size; id++)
            {
                Building data = buildings.m_buildings.m_buffer[id];
                if ((data.m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created)
                    continue;
                if ((data.m_flags & Building.Flags.Untouchable) != 0)
                    continue;
                BuildingInfo info = data.Info;
                if (info == null || info.m_buildingAI == null)
                    continue;

                bool isPrivate = info.m_buildingAI is PrivateBuildingAI;
                bool isPlayer = info.m_buildingAI is PlayerBuildingAI;
                if (zoned ? !isPrivate : !isPlayer)
                    continue;

                if (hasArea && !area.Contains(data.m_position))
                    continue;

                string name = buildings.GetBuildingName((ushort)id, InstanceID.Empty) ?? info.GetLocalizedTitle();
                string category;
                string kindName;
                string state;
                string extra;

                if (zoned)
                {
                    ItemClass.Zone zone = info.m_class.GetZone();
                    category = zone.GetLocalizedBuildingType() ?? zone.ToString();
                    kindName = name;
                    int level = data.m_level + 1;
                    int maxLevel = ZonedBuildingWorldInfoPanel.GetMaxLevel(info.m_class);
                    extra = $"L{level}/{maxLevel}";
                    if ((data.m_flags & Building.Flags.Collapsed) != 0)
                        state = "collapsed";
                    else if ((data.m_flags & Building.Flags.Abandoned) != 0)
                        state = "abandoned";
                    else if (data.m_fireIntensity > 0)
                        state = "on fire";
                    else if ((data.m_flags & Building.Flags.Upgrading) != 0)
                        state = "upgrading";
                    else if ((data.m_flags & Building.Flags.Completed) == 0)
                        state = "constructing";
                    else
                        state = "active";
                }
                else
                {
                    category = ServiceLabel(info);
                    kindName = buildings.GetDefaultBuildingName((ushort)id, InstanceID.Empty) ?? info.GetLocalizedTitle();
                    if ((data.m_flags & Building.Flags.Collapsed) != 0)
                        state = "collapsed";
                    else if (data.m_fireIntensity > 0)
                        state = "on fire";
                    else if (data.m_productionRate == 0)
                        state = "off";
                    else if (info.m_buildingAI.CanBeEmptied() && (data.m_flags & Building.Flags.Downgrading) != 0)
                        state = "emptying";
                    else
                        state = "on";
                    extra = CleanOneLine(info.m_buildingAI.GetLocalizedStatus((ushort)id, ref buildings.m_buildings.m_buffer[id]));
                }

                if (!MatchesFilter(serviceFilter, category))
                    continue;
                if (!MatchesFilter(typeFilter, kindName, name, state))
                    continue;

                string street = data.m_accessSegment != 0 ? (networks.GetSegmentName(data.m_accessSegment) ?? "") : "";
                float dx = data.m_position.x - (hasArea ? area.CentreX : 0f);
                float dz = data.m_position.z - (hasArea ? area.CentreZ : 0f);

                matches.Add(new BuildingEntry
                {
                    Id = (ushort)id,
                    Name = name,
                    KindName = kindName,
                    Category = category,
                    X = data.m_position.x,
                    Z = data.m_position.z,
                    Street = street,
                    State = state,
                    Extra = extra,
                    DistanceSq = dx * dx + dz * dz,
                });
            }

            if (hasArea || zoned)
                matches.Sort((a, b) => a.DistanceSq.CompareTo(b.DistanceSq));
            else
                matches.Sort((a, b) =>
                {
                    int cmp = string.Compare(a.Category, b.Category, StringComparison.OrdinalIgnoreCase);
                    if (cmp != 0)
                        return cmp;
                    cmp = string.Compare(a.KindName, b.KindName, StringComparison.OrdinalIgnoreCase);
                    return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
                });

            string[] rows = new string[matches.Count];
            for (int i = 0; i < matches.Count; i++)
            {
                BuildingEntry e = matches[i];
                rows[i] = string.Join(CsaiBridgeFormat.Separator.ToString(), new[]
                {
                    e.Id.ToString(),
                    e.Name,
                    e.KindName,
                    e.Category,
                    e.X.ToString("0.0", CultureInfo.InvariantCulture),
                    e.Z.ToString("0.0", CultureInfo.InvariantCulture),
                    e.Street,
                    e.State,
                    e.Extra,
                });
            }

            return CsaiJson.Ok("zoned", zoned, "total", matches.Count, "rows", rows);
        }

        private struct BuildingEntry
        {
            public ushort Id;
            public string Name;
            public string KindName;
            public string Category;
            public float X;
            public float Z;
            public string Street;
            public string State;
            public string Extra;
            public float DistanceSq;
        }

        private static bool MatchesFilter(string filter, params string[] fields)
        {
            if (string.IsNullOrEmpty(filter))
                return true;
            foreach (string field in fields)
            {
                if (!string.IsNullOrEmpty(field) && field.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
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

        private static string CleanOneLine(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            return text.Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ").Trim();
        }
    }
}
