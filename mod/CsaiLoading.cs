using ColossalFramework;
using ICities;
using UnityEngine;

namespace CitiesSkylinesAI
{
    // Called by the game's loader for every enabled mod. OnLevelLoaded runs on
    // the main thread once a city (or map, asset, etc.) has finished loading.
    public class CsaiLoading : LoadingExtensionBase
    {
        public override void OnLevelLoaded(LoadMode mode)
        {
            // District 0 is the whole city. A direct read off the main thread is
            // fine for logging; the value can be one stats refresh stale.
            uint population = Singleton<DistrictManager>.instance.m_districts.m_buffer[0].m_populationData.m_finalCount;
            Debug.Log($"[CSAI] city loaded, mode {mode}, pop {population}");

            Camera camera = Camera.main;
            if (camera != null)
                Debug.Log($"[CSAI] main camera renders {camera.pixelWidth}x{camera.pixelHeight}");
        }

        public override void OnLevelUnloading()
        {
            Debug.Log("[CSAI] city unloading");
        }
    }
}
