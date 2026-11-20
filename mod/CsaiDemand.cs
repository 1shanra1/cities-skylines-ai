using ColossalFramework;
using ColossalFramework.Globalization;

namespace CitiesSkylinesAI
{
    public static class CsaiDemand
    {
        public static string[] Bars()
        {
            ZoneManager zones = Singleton<ZoneManager>.instance;
            return new[]
            {
                Bar("MAIN_RESIDENTIAL_DEMAND", zones.m_residentialDemand),
                Bar("MAIN_COMMERCIAL_DEMAND", zones.m_commercialDemand),
                Bar("MAIN_INDUSTRYOFFICE_DEMAND", zones.m_workplaceDemand),
            };
        }

        private static string Bar(string tooltipKey, int demand)
        {
            return Locale.Get(tooltipKey, TooltipLevel(demand)) + CsaiBridgeFormat.Separator + demand;
        }

        private static string TooltipLevel(int demand)
        {
            if (demand <= 0)
                return "None";
            if (demand <= 20)
                return "Low";
            if (demand <= 50)
                return "Medium";
            if (demand <= 90)
                return "High";
            return "Critical";
        }
    }
}
