using ICities;
using UnityEngine;

namespace CitiesSkylinesAI
{
    // The game finds this class by scanning mod DLLs for IUserMod; it supplies
    // the name and description shown in Content Manager > Mods.
    public class CsaiMod : IUserMod
    {
        public string Name => "Cities Skylines AI";

        public string Description => "Bridge between the game and an AI eval harness.";

        // Not part of IUserMod: the game looks this method up by name and calls
        // it when the mod is enabled, including at startup.
        public void OnEnabled()
        {
            Resolution display = Screen.currentResolution;
            Debug.Log($"[CSAI] enabled, render {Screen.width}x{Screen.height}, display {display.width}x{display.height}, fullscreen {Screen.fullScreen}, dpi {Screen.dpi}");
        }
    }
}
