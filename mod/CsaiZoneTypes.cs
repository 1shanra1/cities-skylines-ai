using System;
using System.Collections.Generic;
using System.Linq;
using ColossalFramework;
using ColossalFramework.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiZoneTypes
    {
        public const char Separator = '\t';
        private const string TitleTable = "ZONING_TITLE";

        private static PositionData<ItemClass.Zone>[] InZoningPanel()
        {
            return Utils.GetOrderedEnumData<ItemClass.Zone>();
        }

        public static ItemClass.Zone Find(string title)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Zoning))
                throw new ArgumentException("zoning is not unlocked yet");
            PositionData<ItemClass.Zone>[] panel = InZoningPanel();
            foreach (PositionData<ItemClass.Zone> zone in panel)
            {
                if (!string.Equals(TitleOf(zone.enumValue), title, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!ToolsModifierControl.IsUnlocked(zone.enumValue))
                    throw new ArgumentException($"'{TitleOf(zone.enumValue)}' is not unlocked yet");
                return zone.enumValue;
            }
            string known = string.Join(", ", panel.Select(zone => TitleOf(zone.enumValue)).ToArray());
            throw new ArgumentException($"no zone type called '{title}'. Zone types: {known}");
        }

        public static string TitleOf(ItemClass.Zone zone)
        {
            return Locale.Get(TitleTable, zone.ToString());
        }

        public static string[] Rows()
        {
            List<string> rows = new List<string>();
            foreach (PositionData<ItemClass.Zone> zone in InZoningPanel())
            {
                bool unlocked = ToolsModifierControl.IsUnlocked(zone.enumValue);
                ToolsModifierControl.GetUnlockingInfo(MilestoneOf(zone.enumValue), out string description, out string current, out string target, out string _, out string _);
                rows.Add(string.Join(Separator.ToString(), new[]
                {
                    ((int)zone.enumValue).ToString(),
                    TitleOf(zone.enumValue),
                    unlocked ? "1" : "0",
                    description ?? "",
                    current ?? "",
                    target ?? "",
                    ColourOf(zone.enumValue),
                }));
            }
            return rows.ToArray();
        }

        private static string ColourOf(ItemClass.Zone zone)
        {
            Color32 colour = Singleton<ZoneManager>.instance.m_properties.m_zoneColors[(int)zone];
            return colour.r.ToString("x2") + colour.g.ToString("x2") + colour.b.ToString("x2");
        }

        private static MilestoneInfo MilestoneOf(ItemClass.Zone zone)
        {
            return Singleton<UnlockManager>.instance.m_properties.m_ZoneMilestones[(int)zone];
        }
    }
}
