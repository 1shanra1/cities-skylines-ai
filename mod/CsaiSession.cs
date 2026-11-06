using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiSession
    {
        public static bool CityIsOpen =>
            Singleton<LoadingManager>.exists
            && Singleton<LoadingManager>.instance.m_loadingComplete
            && Singleton<ToolManager>.exists
            && Singleton<ToolManager>.instance.m_properties != null
            && Singleton<ToolManager>.instance.m_properties.m_mode == ItemClass.Availability.Game;

        public static void StartForNewlyLoadedCity()
        {
            CsaiClock.Pause();
            Start();
        }

        public static void StartAfterModReload()
        {
            if (CityIsOpen)
                Start();
        }

        public static void Stop()
        {
            CsaiBridge.Stop();
            CsaiMainThread.Uninstall();
        }

        private static void Start()
        {
            CsaiMainThread.Install();
            CsaiBridge.Start();
            Debug.Log($"[CSAI] session started by {typeof(CsaiSession).Assembly.GetName().Version}");
        }
    }
}
