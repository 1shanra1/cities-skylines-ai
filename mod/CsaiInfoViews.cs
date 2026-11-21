using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct LegendRow
    {
        public bool IsGradient;
        public string Group;
        public string Label;
        public string HighLabel;
        public Color[] Colours;
        public int Steps;

        public static LegendRow Swatch(string group, string label, Color colour)
        {
            return new LegendRow
            {
                IsGradient = false,
                Group = group,
                Label = label,
                Colours = new[] { colour },
            };
        }

        public static LegendRow Gradient(string group, string lowLabel, string highLabel, int steps, params Color[] colours)
        {
            return new LegendRow
            {
                IsGradient = true,
                Group = group,
                Label = lowLabel,
                HighLabel = highLabel,
                Colours = colours,
                Steps = steps,
            };
        }

        public string Serialize()
        {
            char sep = CsaiBridgeFormat.Separator;
            if (!IsGradient)
                return "swatch" + sep + Group + sep + Label + sep + Hex(Colours[0]);
            string[] hexes = Array.ConvertAll(Colours, Hex);
            return "gradient" + sep + Group + sep + Label + sep + HighLabel + sep + string.Join(",", hexes) + sep + Steps;
        }

        private static string Hex(Color colour)
        {
            Color32 bytes = colour;
            return bytes.r.ToString("x2") + bytes.g.ToString("x2") + bytes.b.ToString("x2");
        }
    }

    public sealed class InfoTabSpec
    {
        public string Slug;
        public string Title;
        public InfoManager.SubInfoMode SubMode;
        public Func<bool> IsUnlocked;
        public Func<MilestoneInfo> Milestone;
    }

    public sealed class InfoViewSpec
    {
        public string Slug;
        public InfoManager.InfoMode Mode;
        public string TitleKey;
        public string FallbackTitle;
        public bool HasStats;
        public InfoManager.SubInfoMode DefaultSubMode;
        public InfoTabSpec[] Tabs;
        public Func<string[]> Stats;
        public Func<InfoManager.SubInfoMode, LegendRow[]> Legend;

        public string Title()
        {
            if (!string.IsNullOrEmpty(TitleKey) && Locale.Exists(TitleKey))
                return Locale.Get(TitleKey);
            return FallbackTitle ?? Slug;
        }
    }

    public struct ResolvedInfoView
    {
        public InfoViewSpec View;
        public InfoManager.SubInfoMode SubMode;
        public string TabSlug;
        public string TabTitle;
    }

    public static class CsaiInfoViews
    {
        private static readonly InfoViewSpec[] Views =
        {
            new InfoViewSpec
            {
                Slug = "electricity",
                Mode = InfoManager.InfoMode.Electricity,
                TitleKey = "INFO_ELECTRICITY_TITLE",
                FallbackTitle = "Electricity",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = ElectricityPanel,
                Legend = _ => ElectricityLegend(),
            },
            new InfoViewSpec
            {
                Slug = "water",
                Mode = InfoManager.InfoMode.Water,
                TitleKey = "INFO_WATER_TITLE",
                FallbackTitle = "Water",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = WaterPanel,
                Legend = _ => WaterLegend(),
            },
            new InfoViewSpec
            {
                Slug = "garbage",
                Mode = InfoManager.InfoMode.Garbage,
                TitleKey = "INFO_GARBAGE_TITLE",
                FallbackTitle = "Garbage",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = GarbagePanel,
                Legend = _ => GarbageLegend(),
            },
        };

        public static string[] ListRows()
        {
            List<string> rows = new List<string>(Views.Length);
            char sep = CsaiBridgeFormat.Separator;
            foreach (InfoViewSpec view in Views)
            {
                bool unlocked = IsModeUnlocked(view.Mode);
                string unlockText = unlocked ? "" : CsaiEconomy.UnlockText(ModeMilestone(view.Mode));
                rows.Add(string.Join(sep.ToString(), new[]
                {
                    view.Slug,
                    view.Title(),
                    unlocked ? "1" : "0",
                    view.HasStats ? "1" : "0",
                    FormatTabList(view),
                    unlockText,
                }));
            }
            return rows.ToArray();
        }

        public static ResolvedInfoView Resolve(string viewName, string tabName = "")
        {
            InfoViewSpec view = FindView(viewName);
            string title = view.Title();
            if (!IsModeUnlocked(view.Mode))
                throw new InvalidOperationException($"'{title}' info view is not unlocked yet" + CsaiEconomy.LockSuffix(ModeMilestone(view.Mode)));

            if (string.IsNullOrEmpty(tabName))
            {
                if (view.Tabs != null && view.Tabs.Length > 0)
                {
                    InfoTabSpec first = view.Tabs[0];
                    if (first.IsUnlocked != null && !first.IsUnlocked())
                        throw new InvalidOperationException($"'{title}' ({first.Title}) is not unlocked yet" + CsaiEconomy.LockSuffix(first.Milestone?.Invoke()));
                    return new ResolvedInfoView { View = view, SubMode = first.SubMode, TabSlug = first.Slug, TabTitle = first.Title };
                }
                return new ResolvedInfoView { View = view, SubMode = view.DefaultSubMode, TabSlug = "", TabTitle = "" };
            }

            if (view.Tabs == null || view.Tabs.Length == 0)
                throw new ArgumentException($"'{title}' does not have tabs");

            InfoTabSpec tab = FindTab(view, tabName);
            if (tab.IsUnlocked != null && !tab.IsUnlocked())
                throw new InvalidOperationException($"'{title}' tab '{tab.Title}' is not unlocked yet" + CsaiEconomy.LockSuffix(tab.Milestone?.Invoke()));

            return new ResolvedInfoView { View = view, SubMode = tab.SubMode, TabSlug = tab.Slug, TabTitle = tab.Title };
        }

        public static string[] PanelLines(ResolvedInfoView resolved)
        {
            if (!resolved.View.HasStats || resolved.View.Stats == null)
                return new string[0];
            return resolved.View.Stats();
        }

        public static string GuideText(InfoManager.InfoMode mode)
        {
            string buttonName = mode.Name("Game");
            if (string.IsNullOrEmpty(buttonName))
                return "";
            string key = "InfoView" + buttonName;
            return Locale.Exists("TUTORIAL_ADVISER", key) ? Locale.Get("TUTORIAL_ADVISER", key).Trim() : "";
        }

        public static string[] LegendRows(ResolvedInfoView resolved)
        {
            if (resolved.View.Legend == null)
                return new string[0];
            LegendRow[] rows = resolved.View.Legend(resolved.SubMode);
            return Array.ConvertAll(rows, row => row.Serialize());
        }

        private static InfoViewSpec FindView(string query)
        {
            string normalized = Normalize(query);
            foreach (InfoViewSpec view in Views)
            {
                if (Normalize(view.Slug) == normalized || Normalize(view.Title()) == normalized)
                    return view;
            }
            string known = string.Join(", ", Array.ConvertAll(Views, v => v.Slug));
            throw new ArgumentException($"no info view called '{query}'. Known views: {known}");
        }

        private static InfoTabSpec FindTab(InfoViewSpec view, string query)
        {
            string normalized = Normalize(query);
            foreach (InfoTabSpec tab in view.Tabs)
            {
                if (Normalize(tab.Slug) == normalized || Normalize(tab.Title) == normalized)
                    return tab;
            }
            string known = string.Join(", ", Array.ConvertAll(view.Tabs, t => t.Slug));
            throw new ArgumentException($"'{view.Title()}' has no tab called '{query}'. Tabs: {known}");
        }

        private static string FormatTabList(InfoViewSpec view)
        {
            if (view.Tabs == null || view.Tabs.Length == 0)
                return "";
            List<string> items = new List<string>(view.Tabs.Length);
            foreach (InfoTabSpec tab in view.Tabs)
            {
                bool unlocked = tab.IsUnlocked == null || tab.IsUnlocked();
                items.Add(unlocked ? tab.Slug : tab.Slug + " (locked)");
            }
            return string.Join(", ", items.ToArray());
        }

        private static string Normalize(string text)
        {
            return (text ?? "").Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        }

        internal static bool IsModeUnlocked(InfoManager.InfoMode mode)
        {
            return ToolsModifierControl.IsUnlocked(mode);
        }

        internal static MilestoneInfo ModeMilestone(InfoManager.InfoMode mode)
        {
            MilestoneInfo[] milestones = Singleton<UnlockManager>.instance.m_properties?.m_InfoModeMilestones;
            if (milestones == null)
                return null;
            int index = (int)mode;
            if (index < 0 || index >= milestones.Length)
                return null;
            return milestones[index];
        }

        private static InfoProperties.ModeProperties ModeColours(InfoManager.InfoMode mode)
        {
            return Singleton<InfoManager>.instance.m_properties.m_modeProperties[(int)mode];
        }

        private static string[] ElectricityPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            return new[]
            {
                Locale.Get("INFO_ELECTRICITY_TITLE"),
                StringUtils.SafeFormat(Locale.Get("INFO_ELECTRICITY_PRODUCTION"), city.GetElectricityCapacity() / 1000),
                StringUtils.SafeFormat(Locale.Get("INFO_ELECTRICITY_CONSUMPTION"), city.GetElectricityConsumption() / 1000),
            };
        }

        private static LegendRow[] ElectricityLegend()
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Electricity);
            string plants = Locale.Get("INFO_ELECTRICITY_PLANTS");
            string buildings = Locale.Get("INFO_ELECTRICITY_BUILDINGS");
            return new[]
            {
                LegendRow.Swatch(plants, Locale.Get("INFO_ACTIVE"), c.m_activeColor),
                LegendRow.Swatch(plants, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Swatch(buildings, Locale.Get("INFO_ELECTRICITY_CONNECTED"), c.m_targetColor),
                LegendRow.Swatch(buildings, Locale.Get("INFO_ELECTRICITY_DISCONNECTED"), c.m_negativeColor),
            };
        }

        private static string[] WaterPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            return new[]
            {
                Locale.Get("INFO_WATER_TITLE"),
                StringUtils.SafeFormat(Locale.Get("INFO_WATER_CONSUMPTION"), city.GetWaterConsumption()),
                StringUtils.SafeFormat(Locale.Get("INFO_WATER_PRODUCTION"), city.GetWaterCapacity()),
                StringUtils.SafeFormat(Locale.Get("INFO_WATER_SEWAGEACCUMULATION"), city.GetSewageAccumulation()),
                StringUtils.SafeFormat(Locale.Get("INFO_WATER_SEWAGECAPACITY"), city.GetSewageCapacity()),
            };
        }

        private static LegendRow[] WaterLegend()
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Water);
            string water = Locale.Get("INFO_WATER_WATERFACILITIES");
            string sewage = Locale.Get("INFO_WATER_SEWAGEFACILITIES");
            string buildings = Locale.Get("INFO_WATER_BUILDINGS");
            return new[]
            {
                LegendRow.Swatch(water, Locale.Get("INFO_ACTIVE"), c.m_activeColor),
                LegendRow.Swatch(water, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Swatch(sewage, Locale.Get("INFO_ACTIVE"), c.m_activeColorB),
                LegendRow.Swatch(sewage, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Swatch(buildings, Locale.Get("INFO_WATER_WATERANDSEWAGE"), c.m_targetColor),
                LegendRow.Swatch(buildings, Locale.Get("INFO_WATER_WATERONLY"), Color.Lerp(c.m_negativeColor, c.m_targetColor, 0.5f)),
                LegendRow.Swatch(buildings, Locale.Get("INFO_WATER_NOWATERNORSEWAGE"), c.m_negativeColor),
            };
        }

        private static string[] GarbagePanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            int capacity = city.GetGarbageCapacity();
            int stored = city.GetGarbageAmount();
            int incinCapacity = city.GetIncinerationCapacity();
            int production = city.GetGarbageAccumulation();
            int usagePct = capacity > 0 ? Mathf.RoundToInt((float)stored / capacity * 100f) : 0;
            return new[]
            {
                Locale.Get("INFO_GARBAGE_TITLE"),
                $"{Locale.Get("INFO_GARBAGE_LANDFILL")} - {usagePct}%",
                StringUtils.SafeFormat(Locale.Get("INFO_GARBAGE_LANDFILLCAPACITY"), capacity),
                StringUtils.SafeFormat(Locale.Get("INFO_GARBAGE_LANDFILLSTORAGE"), stored),
                StringUtils.SafeFormat(Locale.Get("INFO_GARBAGE_INCINERATORCAPACITY"), incinCapacity),
                StringUtils.SafeFormat(Locale.Get("INFO_GARBAGE_GARBAGEPRODUCTION"), production),
            };
        }

        private static LegendRow[] GarbageLegend()
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Garbage);
            CoverageProperties cov = Singleton<CoverageManager>.instance.m_properties;
            string facilities = Locale.Get("INFO_GARBAGE_BUILDINGS");
            return new[]
            {
                LegendRow.Swatch(facilities, Locale.Get("INFO_ACTIVE"), c.m_activeColor),
                LegendRow.Swatch(facilities, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Gradient(Locale.Get("INFO_GARBAGE_AMOUNT"), "Low", "High", 0, c.m_targetColor, c.m_negativeColor),
                LegendRow.Gradient(Locale.Get("INFO_GARBAGE_LANDFILL"), "Empty", "Full", 0, c.m_targetColor, c.m_negativeColor),
                LegendRow.Gradient(Locale.Get("INFO_GARBAGE_COVERAGE"), "Poor", "Good", 0, cov.m_badCoverage, cov.m_goodCoverage),
            };
        }
    }
}
