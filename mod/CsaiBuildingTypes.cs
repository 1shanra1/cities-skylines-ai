using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ColossalFramework.Globalization;

namespace CitiesSkylinesAI
{
    public struct BuildingTypeRows
    {
        public string[] Rows;
        public string[] Tooltips;
    }

    public static class CsaiBuildingTypes
    {
        public const char Separator = '\t';
        private const string ServiceTitleTable = "MAIN_TOOL";

        public static BuildingInfo Find(string title)
        {
            List<BuildingInfo> menu = InBuildMenu();
            BuildingInfo match = menu.FirstOrDefault(info => string.Equals(info.GetLocalizedTitle(), title, StringComparison.OrdinalIgnoreCase));
            if (match == null)
                throw new ArgumentException($"no building called '{title}'. csai building_types lists them");
            if (!IsUnlocked(match))
                throw new ArgumentException($"'{match.GetLocalizedTitle()}' is not unlocked yet");
            return match;
        }

        public static BuildingTypeRows All()
        {
            List<string> rows = new List<string>();
            List<string> tooltips = new List<string>();
            foreach (BuildingInfo info in InBuildMenu())
            {
                ToolsModifierControl.GetUnlockingInfo(info.GetUnlockMilestone(), out string description, out string current, out string target, out string _, out string _);
                rows.Add(string.Join(Separator.ToString(), new[]
                {
                    info.GetLocalizedTitle(),
                    ServiceTitle(info.GetService()),
                    IsUnlocked(info) ? "1" : "0",
                    info.m_cellWidth.ToString(),
                    info.m_cellLength.ToString(),
                    info.m_placementMode.ToString(),
                    description ?? "",
                    current ?? "",
                    target ?? "",
                }));
                tooltips.Add(info.GetLocalizedTooltip());
            }
            return new BuildingTypeRows { Rows = rows.ToArray(), Tooltips = tooltips.ToArray() };
        }

        public static bool PlayerCanRotate(BuildingInfo info)
        {
            switch (info.m_placementMode)
            {
                case BuildingInfo.PlacementMode.OnGround:
                case BuildingInfo.PlacementMode.OnSurface:
                case BuildingInfo.PlacementMode.OnTerrain:
                case BuildingInfo.PlacementMode.OnWater:
                case BuildingInfo.PlacementMode.ShorelineOrGround:
                case BuildingInfo.PlacementMode.PathsideOrGround:
                    return true;
                default:
                    return false;
            }
        }

        private static string ServiceTitle(ItemClass.Service service)
        {
            string key = service.ToString();
            return Locale.Exists(ServiceTitleTable, key) ? Locale.Get(ServiceTitleTable, key) : Regex.Replace(key, "(?<=[a-z])(?=[A-Z])", " ");
        }

        private static bool IsUnlocked(BuildingInfo info)
        {
            return ToolsModifierControl.IsUnlocked(info.GetUnlockMilestone());
        }

        private static List<BuildingInfo> InBuildMenu()
        {
            List<BuildingInfo> menu = new List<BuildingInfo>();
            for (uint i = 0; i < PrefabCollection<BuildingInfo>.LoadedCount(); i++)
            {
                BuildingInfo info = PrefabCollection<BuildingInfo>.GetLoaded(i);
                if (info != null && info.m_placementStyle == ItemClass.Placement.Manual && (info.m_availableIn & ItemClass.Availability.Game) != 0)
                    menu.Add(info);
            }
            return menu;
        }
    }
}
