using System.Collections;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.UI;

namespace CitiesSkylinesAI
{
    public static class CsaiPopUps
    {
        private const string MilestonePanelName = "UnlockingPanel";

        public static bool CloseMilestonePanelIfOpen()
        {
            bool closed = false;
            CsaiMainThread.RunOverFrames(Close(() => closed = true));
            return closed;
        }

        private static IEnumerator Close(System.Action onClosed)
        {
            UnlockingPanel panel = UIView.library.Get<UnlockingPanel>(MilestonePanelName);
            if (panel != null && panel.component.isVisible)
            {
                panel.OnClosed();
                onClosed();
            }
            yield break;
        }

        public static HashSet<MilestoneInfo> PassedMilestones()
        {
            HashSet<MilestoneInfo> passed = new HashSet<MilestoneInfo>();
            foreach (MilestoneInfo milestone in Singleton<UnlockManager>.instance.m_properties.m_progressionMilestones)
                if (milestone.IsPassed())
                    passed.Add(milestone);
            return passed;
        }

        public static string[] NewlyPassed(HashSet<MilestoneInfo> before)
        {
            List<string> rows = new List<string>();
            foreach (MilestoneInfo milestone in PassedMilestones())
                if (!before.Contains(milestone))
                    rows.Add(milestone.GetLocalizedName() + CsaiBridgeFormat.Separator + milestone.m_rewardCash);
            return rows.ToArray();
        }
    }
}
