using System;
using System.Collections.Generic;
using System.Linq;

namespace CitiesSkylinesAI
{
    public static class CsaiNetworks
    {
        public static NetInfo Find(string title)
        {
            List<NetInfo> buildable = Buildable();
            NetInfo match = buildable.FirstOrDefault(info => string.Equals(info.GetLocalizedTitle(), title, StringComparison.OrdinalIgnoreCase));
            if (match == null)
                throw new ArgumentException($"no network called '{title}'. Unlocked networks: {string.Join(", ", UnlockedTitles(buildable))}");
            if (!IsUnlocked(match))
                throw new ArgumentException($"'{match.GetLocalizedTitle()}' is not unlocked yet");
            return match;
        }

        public static string[] UnlockedTitles()
        {
            return UnlockedTitles(Buildable());
        }

        private static List<NetInfo> Buildable()
        {
            List<NetInfo> buildable = new List<NetInfo>();
            for (uint i = 0; i < PrefabCollection<NetInfo>.LoadedCount(); i++)
            {
                NetInfo info = PrefabCollection<NetInfo>.GetLoaded(i);
                if (info != null && IsInBuildMenu(info))
                    buildable.Add(info);
            }
            return buildable;
        }

        private static bool IsInBuildMenu(NetInfo info)
        {
            return info.m_placementStyle == ItemClass.Placement.Manual
                && (info.m_availableIn & ItemClass.Availability.Game) != 0;
        }

        private static bool IsUnlocked(NetInfo info)
        {
            return ToolsModifierControl.IsUnlocked(info.GetUnlockMilestone());
        }

        private static string[] UnlockedTitles(List<NetInfo> buildable)
        {
            return buildable.Where(IsUnlocked).Select(info => info.GetLocalizedTitle()).Distinct().ToArray();
        }
    }
}
