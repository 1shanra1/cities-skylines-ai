using ColossalFramework;

namespace CitiesSkylinesAI
{
    public static class CsaiCity
    {
        private const byte WholeCityDistrict = 0;

        public static uint Population =>
            Singleton<DistrictManager>.instance.m_districts.m_buffer[WholeCityDistrict].m_populationData.m_finalCount;

        public static long MoneyInCents => Singleton<EconomyManager>.instance.LastCashAmount;

        public static long CashDeltaInCents => Singleton<EconomyManager>.instance.LastCashDelta;
    }
}
