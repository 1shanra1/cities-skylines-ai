using System;
using ICities;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public class CsaiLoading : LoadingExtensionBase
    {
        private static readonly LoadMode[] CityModes = { LoadMode.NewGame, LoadMode.LoadGame, LoadMode.NewGameFromScenario };

        public override void OnLevelLoaded(LoadMode mode)
        {
            LogLoadedCity(mode);
            CsaiUiDump.Write("load");

            if (Array.IndexOf(CityModes, mode) < 0)
                return;
            CsaiClock.Pause();
            CsaiBridge.Start();
        }

        public override void OnLevelUnloading()
        {
            Debug.Log("[CSAI] city unloading");
            CsaiBridge.Stop();
            CsaiUiDump.Write("unload");
        }

        private static void LogLoadedCity(LoadMode mode)
        {
            Debug.Log($"[CSAI] city loaded, mode {mode}, pop {CsaiCity.Population}");
            Camera camera = Camera.main;
            if (camera != null)
                Debug.Log($"[CSAI] main camera renders {camera.pixelWidth}x{camera.pixelHeight}");
        }
    }
}
