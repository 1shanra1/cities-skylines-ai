using System.Collections.Generic;
using ColossalFramework.Globalization;

namespace CitiesSkylinesAI
{
    public static class CsaiToolErrors
    {
        public static string[] Messages(ToolBase.ToolErrors errors)
        {
            List<string> messages = new List<string>();
            for (ulong bit = 1; bit != 0 && bit <= (ulong)ToolBase.ToolErrors.LastVisibleError; bit <<= 1)
            {
                ToolBase.ToolErrors error = (ToolBase.ToolErrors)bit;
                if ((errors & error & ToolBase.ToolErrors.VisibleErrors) != 0)
                    messages.Add(InGameText(error));
            }
            if (messages.Count == 0 && errors != ToolBase.ToolErrors.None)
                messages.Add($"the game refused without a visible reason ({errors})");
            return messages.ToArray();
        }

        private static string InGameText(ToolBase.ToolErrors error)
        {
            string key = error.ToString();
            return Locale.Exists("TOOL_ERROR", key) ? Locale.Get("TOOL_ERROR", key) : key;
        }
    }
}
