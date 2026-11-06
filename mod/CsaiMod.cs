using ICities;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public class CsaiMod : IUserMod
    {
        public string Name => "Cities Skylines AI";

        public string Description => "Bridge between the game and an AI eval harness.";

        public void OnEnabled()
        {
            Resolution display = Screen.currentResolution;
            Debug.Log($"[CSAI] enabled, render {Screen.width}x{Screen.height}, display {display.width}x{display.height}, fullscreen {Screen.fullScreen}, dpi {Screen.dpi}");
            CsaiSession.StartAfterModReload();
        }

        public void OnDisabled()
        {
            Debug.Log("[CSAI] disabled");
            CsaiSession.Stop();
        }
    }
}
