using System.Collections.Generic;
using System.IO;
using ColossalFramework.IO;
using ColossalFramework.UI;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiUiDump
    {
        private const string Header = "path\ttype\tvisible\tenabled\ttext\ttooltip\tdetails";

        public static void Write(string label)
        {
            List<string> rows = new List<string> { Header };
            foreach (UIComponent component in Resources.FindObjectsOfTypeAll<UIComponent>())
            {
                if (IsPartOfLoadedScene(component) && IsClickableControl(component, out string details))
                    rows.Add(Row(component, details));
            }

            string file = OutputFile(label);
            File.WriteAllText(file, string.Join("\n", rows.ToArray()) + "\n");
            Debug.Log($"[CSAI] wrote {rows.Count - 1} UI controls to {file}");
        }

        private static bool IsPartOfLoadedScene(UIComponent component)
        {
            return component.gameObject.scene.IsValid();
        }

        private static bool IsClickableControl(UIComponent component, out string details)
        {
            details = "";
            switch (component)
            {
                case UISlider slider:
                    details = $"min {slider.minValue}, max {slider.maxValue}, step {slider.stepSize}";
                    return true;
                case UIDropDown dropDown:
                    details = dropDown.items != null ? string.Join(" | ", dropDown.items) : "";
                    return true;
                case UICheckBox checkBox:
                    details = "checked " + checkBox.isChecked;
                    return true;
                case UITabstrip tabstrip:
                    details = "tabs " + tabstrip.tabCount;
                    return true;
                default:
                    return component is UIButton || component is UIMultiStateButton || component is UITextField;
            }
        }

        private static string Row(UIComponent component, string details)
        {
            return string.Join("\t", new[]
            {
                PathOf(component),
                component.GetType().Name,
                component.isVisible.ToString(),
                component.isEnabled.ToString(),
                SingleLine(TextOf(component)),
                SingleLine(TooltipOf(component)),
                SingleLine(details),
            });
        }

        private static string TextOf(UIComponent component)
        {
            switch (component)
            {
                case UITextComponent textComponent: return textComponent.text;
                case UICheckBox checkBox: return checkBox.text;
                case UIMultiStateButton multiStateButton: return multiStateButton.text;
                default: return null;
            }
        }

        private static string TooltipOf(UIComponent component)
        {
            return string.IsNullOrEmpty(component.tooltipLocaleID) ? component.tooltip : "#" + component.tooltipLocaleID;
        }

        private static string PathOf(UIComponent component)
        {
            List<string> names = new List<string>();
            for (UIComponent current = component; current != null; current = current.parent)
                names.Add(current.cachedName);
            names.Reverse();
            return string.Join("/", names.ToArray());
        }

        private static string SingleLine(string text)
        {
            return text == null ? "" : text.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        }

        private static string OutputFile(string label)
        {
            string directory = Path.Combine(DataLocation.localApplicationData, "CSAI");
            Directory.CreateDirectory(directory);
            return Path.Combine(directory, "ui-" + label + ".tsv");
        }
    }
}
