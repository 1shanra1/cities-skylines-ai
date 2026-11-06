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

        public const char RequirementSeparator = '\t';

        public static string[] UnlockedTitles()
        {
            return UnlockedTitles(Buildable());
        }

        public static string[] LockedWithRequirements()
        {
            List<NetInfo> buildable = Buildable();
            HashSet<string> unlocked = new HashSet<string>(UnlockedTitles(buildable));
            return buildable
                .Where(info => !IsUnlocked(info) && !unlocked.Contains(info.GetLocalizedTitle()))
                .Select(info => new { Title = info.GetLocalizedTitle(), Requirement = RequirementFor(info) })
                .GroupBy(locked => locked.Title)
                .Select(group => group.First().Title + RequirementSeparator + group.First().Requirement)
                .ToArray();
        }

        private static string RequirementFor(NetInfo info)
        {
            ToolsModifierControl.GetUnlockingInfo(info.GetUnlockMilestone(), out string description, out string current, out string target, out string _, out string _);
            return string.Join(RequirementSeparator.ToString(), new[] { description, current, target });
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
