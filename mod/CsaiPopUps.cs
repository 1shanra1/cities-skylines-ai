using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.Globalization;
using ColossalFramework.UI;

namespace CitiesSkylinesAI
{
    public static class CsaiPopUps
    {
        private const string ListSeparator = "|";
        private static readonly FieldInfo MilestonePanel = typeof(UnlockManager).GetField("m_UnlockingPanel", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo BailoutShowing = typeof(EconomyManager).GetField("m_bailoutShowing", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly PositionData<UnlockManager.Feature>[] GeneralFeatures = Utils.GetOrderedEnumData<UnlockManager.Feature>("General");
        private static readonly PositionData<DistrictPolicies.Types>[] PolicyTypes = Utils.GetOrderedEnumData<DistrictPolicies.Types>();
        private static readonly PositionData<ItemClass.Service>[] GameServices = Utils.GetOrderedEnumData<ItemClass.Service>("Game");
        private static readonly PositionData<UnlockManager.Feature>[] ServiceFeatures = Utils.GetOrderedEnumData<UnlockManager.Feature>("Services");
        private static readonly PositionData<ItemClass.SubService>[] GameSubServices = Utils.GetOrderedEnumData<ItemClass.SubService>("Game");

        public static bool IsBailoutOffered()
        {
            EconomyManager economy = Singleton<EconomyManager>.instance;
            return economy != null && (bool)BailoutShowing.GetValue(economy);
        }

        public static bool CloseMilestonePanelIfOpen()
        {
            bool closed = false;
            CsaiMainThread.RunOverFrames(Close(() => closed = true));
            return closed;
        }

        private static IEnumerator Close(System.Action onClosed)
        {
            UnlockingPanel panel = (UnlockingPanel)MilestonePanel.GetValue(Singleton<UnlockManager>.instance);
            if (panel != null && panel.component.isVisible)
            {
                panel.OnClosed();
                onClosed();
            }
            yield break;
        }

        public static int CloseStoryMessagePanelIfOpen()
        {
            int closed = 0;
            CsaiMainThread.RunOverFrames(CloseStoryMessages(() => closed++));
            return closed;
        }

        private static IEnumerator CloseStoryMessages(System.Action onClosed)
        {
            StoryMessagePanel panel = UIView.library?.Get<StoryMessagePanel>("StoryMessagePanel");
            if (panel != null && panel.component != null)
            {
                for (int i = 0; i < 16 && panel.component.isVisible; i++)
                {
                    panel.OnOkayButton();
                    onClosed();
                }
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
            {
                if (!before.Contains(milestone))
                {
                    string features = string.Join(ListSeparator, UnlockedFeatures(milestone).ToArray());
                    string services = string.Join(ListSeparator, UnlockedServices(milestone).ToArray());
                    rows.Add(string.Join(CsaiBridgeFormat.Separator.ToString(), new[]
                    {
                        milestone.GetLocalizedName(),
                        milestone.m_rewardCash.ToString(),
                        features,
                        services,
                    }));
                }
            }
            return rows.ToArray();
        }

        private static List<string> UnlockedFeatures(MilestoneInfo milestone)
        {
            UnlockController properties = Singleton<UnlockManager>.instance.m_properties;
            List<string> names = new List<string>();
            foreach (PositionData<UnlockManager.Feature> feature in GeneralFeatures)
                if (properties.m_FeatureMilestones[(int)feature.enumValue] == milestone && IsShownGeneralFeature(feature.enumValue))
                    names.Add(feature.GetLocalizedName());
            if (properties.m_FeatureMilestones != null
                && (int)UnlockManager.Feature.IndustrySpecializations < properties.m_FeatureMilestones.Length
                && properties.m_FeatureMilestones[(int)UnlockManager.Feature.IndustrySpecializations] == milestone)
            {
                string label = Locale.Exists("FEATURES", "IndustrySpecializations")
                    ? Locale.Get("FEATURES", "IndustrySpecializations")
                    : Locale.Exists("DISTRICT_CATEGORY", "DistrictSpecializationIndustrial")
                        ? Locale.Get("DISTRICT_CATEGORY", "DistrictSpecializationIndustrial")
                        : "Industrial Specialization";
                if (!names.Contains(label))
                    names.Add(label);
            }
            foreach (PositionData<DistrictPolicies.Types> type in PolicyTypes)
                if (Singleton<DistrictManager>.instance.IsAnyPolicyLoaded(type.enumValue) && properties.m_PolicyTypeMilestones[(int)type.enumValue] == milestone)
                    names.Add(type.GetLocalizedName());
            return names;
        }

        private static List<string> UnlockedServices(MilestoneInfo milestone)
        {
            UnlockController properties = Singleton<UnlockManager>.instance.m_properties;
            List<string> names = new List<string>();
            foreach (PositionData<ItemClass.Service> service in GameServices)
                if (properties.m_ServiceMilestones[(int)service.enumValue] == milestone && IsShownService(service.enumValue))
                    names.Add(service.GetLocalizedName());
            foreach (PositionData<UnlockManager.Feature> feature in ServiceFeatures)
                if (properties.m_FeatureMilestones[(int)feature.enumValue] == milestone && IsShownServiceFeature(feature.enumValue))
                    names.Add(feature.GetLocalizedName());
            foreach (PositionData<ItemClass.SubService> subService in GameSubServices)
                if (Singleton<TransportManager>.instance.TransportServiceLoaded(subService.enumValue)
                    && properties.m_SubServiceMilestones[(int)subService.enumValue] == milestone
                    && IsShownSubService(subService.enumValue))
                    names.Add(subService.GetLocalizedName());
            return names;
        }

        private static bool IsShownGeneralFeature(UnlockManager.Feature feature)
        {
            return (feature != UnlockManager.Feature.ParkAreas || SteamHelper.IsDLCOwned(SteamHelper.DLC.ParksDLC))
                && (feature != UnlockManager.Feature.IndustryAreas || SteamHelper.IsDLCOwned(SteamHelper.DLC.IndustryDLC))
                && (feature != UnlockManager.Feature.CampusAreas || SteamHelper.IsDLCOwned(SteamHelper.DLC.CampusDLC))
                && feature != UnlockManager.Feature.IndustryAreasOil
                && feature != UnlockManager.Feature.IndustryAreasOre
                && feature != UnlockManager.Feature.CampusAreasLiberalArts
                && feature != UnlockManager.Feature.CampusAreasUniversity
                && (feature != UnlockManager.Feature.AirportAreas || SteamHelper.IsDLCOwned(SteamHelper.DLC.AirportDLC))
                && (feature != UnlockManager.Feature.PedestrianZones || SteamHelper.IsDLCOwned(SteamHelper.DLC.PlazasAndPromenadesDLC));
        }

        private static bool IsShownService(ItemClass.Service service)
        {
            return (service != ItemClass.Service.PlayerIndustry || SteamHelper.IsDLCOwned(SteamHelper.DLC.IndustryDLC))
                && ((service != ItemClass.Service.PlayerEducation && service != ItemClass.Service.VarsitySports) || SteamHelper.IsDLCOwned(SteamHelper.DLC.CampusDLC))
                && (service != ItemClass.Service.Fishing || SteamHelper.IsDLCOwned(SteamHelper.DLC.UrbanDLC));
        }

        private static bool IsShownServiceFeature(UnlockManager.Feature feature)
        {
            return (feature != UnlockManager.Feature.Football || Singleton<DistrictManager>.instance.IsPolicyLoaded(DistrictPolicies.Policies.MatchSecurity))
                && ((feature != UnlockManager.Feature.Ferry && feature != UnlockManager.Feature.Blimp) || SteamHelper.IsDLCOwned(SteamHelper.DLC.InMotionDLC))
                && (feature != UnlockManager.Feature.Concerts || SteamHelper.IsDLCOwned(SteamHelper.DLC.MusicFestival))
                && ((feature != UnlockManager.Feature.SightseeingBus && feature != UnlockManager.Feature.WalkingTour) || SteamHelper.IsDLCOwned(SteamHelper.DLC.ParksDLC))
                && ((feature != UnlockManager.Feature.IntercityBus && feature != UnlockManager.Feature.Helicopter) || SteamHelper.IsDLCOwned(SteamHelper.DLC.UrbanDLC));
        }

        private static bool IsShownSubService(ItemClass.SubService subService)
        {
            return ((subService != ItemClass.SubService.PlayerEducationLiberalArts
                    && subService != ItemClass.SubService.PlayerEducationTradeSchool
                    && subService != ItemClass.SubService.PlayerEducationUniversity) || SteamHelper.IsDLCOwned(SteamHelper.DLC.CampusDLC))
                && (subService != ItemClass.SubService.PublicTransportTrolleybus || SteamHelper.IsDLCOwned(SteamHelper.DLC.UrbanDLC));
        }
    }
}
