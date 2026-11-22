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
            new InfoViewSpec
            {
                Slug = "education",
                Mode = InfoManager.InfoMode.Education,
                TitleKey = "INFO_EDUCATION_TITLE",
                FallbackTitle = "Education",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new[]
                {
                    new InfoTabSpec { Slug = "elementary", Title = "Elementary", SubMode = InfoManager.SubInfoMode.Default },
                    new InfoTabSpec { Slug = "high_school", Title = "High School", SubMode = InfoManager.SubInfoMode.WaterPower },
                    new InfoTabSpec { Slug = "university", Title = "University", SubMode = InfoManager.SubInfoMode.WindPower },
                    new InfoTabSpec
                    {
                        Slug = "library",
                        Title = "Public Library",
                        SubMode = InfoManager.SubInfoMode.LibraryEducation,
                        IsUnlocked = () => ToolsModifierControl.IsUnlocked(ItemClass.Service.Beautification),
                        Milestone = () => CsaiEconomy.ServiceMilestone(ItemClass.Service.Beautification),
                    },
                },
                Stats = EducationPanel,
                Legend = EducationLegend,
            },
            new InfoViewSpec
            {
                Slug = "happiness",
                Mode = InfoManager.InfoMode.Happiness,
                TitleKey = "INFO_HAPPINESS_TITLE",
                FallbackTitle = "Citizen Happiness",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = HappinessPanel,
                Legend = _ => HappinessLegend(),
            },
            new InfoViewSpec
            {
                Slug = "health",
                Mode = InfoManager.InfoMode.Health,
                TitleKey = "INFO_HEALTH_TITLE",
                FallbackTitle = "Health",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new[]
                {
                    new InfoTabSpec { Slug = "healthcare", Title = "Healthcare", SubMode = InfoManager.SubInfoMode.Default },
                    new InfoTabSpec { Slug = "deathcare", Title = "Deathcare", SubMode = InfoManager.SubInfoMode.WaterPower },
                    new InfoTabSpec
                    {
                        Slug = "childcare",
                        Title = "Childcare",
                        SubMode = InfoManager.SubInfoMode.WindPower,
                        IsUnlocked = () => IsMilestoneUnlocked(ProgressionMilestone(3)),
                        Milestone = () => ProgressionMilestone(3),
                    },
                    new InfoTabSpec
                    {
                        Slug = "eldercare",
                        Title = "Eldercare",
                        SubMode = InfoManager.SubInfoMode.PipeWater,
                        IsUnlocked = () => IsMilestoneUnlocked(ProgressionMilestone(3)),
                        Milestone = () => ProgressionMilestone(3),
                    },
                },
                Stats = HealthPanel,
                Legend = HealthLegend,
            },
            new InfoViewSpec
            {
                Slug = "levels",
                Mode = InfoManager.InfoMode.BuildingLevel,
                TitleKey = "INFO_LEVELS_TITLE",
                FallbackTitle = "Levels",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = LevelsPanel,
                Legend = _ => LevelsLegend(),
            },
            new InfoViewSpec
            {
                Slug = "wind",
                Mode = InfoManager.InfoMode.Wind,
                TitleKey = "INFO_WIND_TITLE",
                FallbackTitle = "Wind",
                HasStats = false,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = null,
                Legend = _ => WindLegend(),
            },
            new InfoViewSpec
            {
                Slug = "traffic",
                Mode = InfoManager.InfoMode.Traffic,
                TitleKey = "INFO_TRAFFIC_TITLE",
                FallbackTitle = "Traffic",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = TrafficPanel,
                Legend = _ => TrafficLegend(),
            },
            new InfoViewSpec
            {
                Slug = "pollution",
                Mode = InfoManager.InfoMode.Pollution,
                TitleKey = "INFO_POLLUTION_TITLE",
                FallbackTitle = "Pollution",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = PollutionPanel,
                Legend = _ => PollutionLegend(),
            },
            new InfoViewSpec
            {
                Slug = "noise_pollution",
                Mode = InfoManager.InfoMode.NoisePollution,
                TitleKey = "INFO_NOISEPOLLUTION_TITLE",
                FallbackTitle = "Noise Pollution",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = NoisePollutionPanel,
                Legend = _ => NoisePollutionLegend(),
            },
            new InfoViewSpec
            {
                Slug = "fire_safety",
                Mode = InfoManager.InfoMode.FireSafety,
                TitleKey = "INFO_FIRE_TITLE",
                FallbackTitle = "Fire Safety",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = FireSafetyPanel,
                Legend = _ => FireSafetyLegend(),
            },
            new InfoViewSpec
            {
                Slug = "crime",
                Mode = InfoManager.InfoMode.CrimeRate,
                TitleKey = "INFO_CRIMERATE_TITLE",
                FallbackTitle = "Crime",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = CrimePanel,
                Legend = _ => CrimeLegend(),
            },
            new InfoViewSpec
            {
                Slug = "transport",
                Mode = InfoManager.InfoMode.Transport,
                TitleKey = "INFO_PUBLICTRANSPORT_TITLE",
                FallbackTitle = "Transport",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = TransportPanel,
                Legend = _ => TransportLegend(),
            },
            new InfoViewSpec
            {
                Slug = "population",
                Mode = InfoManager.InfoMode.Density,
                TitleKey = "INFO_POPULATION_TITLE",
                FallbackTitle = "Population",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = PopulationPanel,
                Legend = _ => PopulationLegend(),
            },
            new InfoViewSpec
            {
                Slug = "outside_connections",
                Mode = InfoManager.InfoMode.Connections,
                TitleKey = "INFO_CONNECTIONS_TITLE",
                FallbackTitle = "Outside Connections",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new[]
                {
                    new InfoTabSpec { Slug = "import", Title = "Import", SubMode = InfoManager.SubInfoMode.Default },
                    new InfoTabSpec { Slug = "export", Title = "Export", SubMode = InfoManager.SubInfoMode.WaterPower },
                },
                Stats = OutsideConnectionsPanel,
                Legend = OutsideConnectionsLegend,
            },
            new InfoViewSpec
            {
                Slug = "land_value",
                Mode = InfoManager.InfoMode.LandValue,
                TitleKey = "INFO_LANDVALUE_TITLE",
                FallbackTitle = "Land Value",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = LandValuePanel,
                Legend = _ => LandValueLegend(),
            },
            new InfoViewSpec
            {
                Slug = "natural_resources",
                Mode = InfoManager.InfoMode.NaturalResources,
                TitleKey = "INFO_RES_TITLE",
                FallbackTitle = "Natural Resources",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = NaturalResourcesPanel,
                Legend = _ => NaturalResourcesLegend(),
            },
            new InfoViewSpec
            {
                Slug = "districts",
                Mode = InfoManager.InfoMode.Districts,
                TitleKey = "",
                FallbackTitle = "Districts",
                HasStats = false,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = null,
                Legend = _ => DistrictsLegend(),
            },
            new InfoViewSpec
            {
                Slug = "leisure",
                Mode = InfoManager.InfoMode.Entertainment,
                TitleKey = "INFO_ENTERTAINMENT_TITLE",
                FallbackTitle = "Leisure",
                HasStats = false,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new[]
                {
                    new InfoTabSpec { Slug = "unique_buildings", Title = "Unique Buildings", SubMode = InfoManager.SubInfoMode.Default },
                    new InfoTabSpec
                    {
                        Slug = "parks",
                        Title = "Parks & Plazas",
                        SubMode = InfoManager.SubInfoMode.WaterPower,
                        IsUnlocked = () => ToolsModifierControl.IsUnlocked(ItemClass.Service.Beautification),
                        Milestone = () => CsaiEconomy.ServiceMilestone(ItemClass.Service.Beautification),
                    },
                    new InfoTabSpec
                    {
                        Slug = "libraries",
                        Title = "Libraries",
                        SubMode = InfoManager.SubInfoMode.PipeWater,
                        IsUnlocked = () => ToolsModifierControl.IsUnlocked(ItemClass.Service.Beautification),
                        Milestone = () => CsaiEconomy.ServiceMilestone(ItemClass.Service.Beautification),
                    },
                },
                Stats = null,
                Legend = LeisureLegend,
            },
            new InfoViewSpec
            {
                Slug = "terrain_heights",
                Mode = InfoManager.InfoMode.TerrainHeight,
                TitleKey = "",
                FallbackTitle = "Terrain Heights",
                HasStats = false,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new InfoTabSpec[0],
                Stats = null,
                Legend = _ => TerrainHeightLegend(),
            },
            new InfoViewSpec
            {
                Slug = "traffic_routes",
                Mode = InfoManager.InfoMode.TrafficRoutes,
                TitleKey = "INFO_TRAFFICROUTES_TITLE",
                FallbackTitle = "Traffic Routes",
                HasStats = false,
                DefaultSubMode = InfoManager.SubInfoMode.WaterPower,
                Tabs = new[]
                {
                    new InfoTabSpec { Slug = "junctions", Title = "Junctions", SubMode = InfoManager.SubInfoMode.WaterPower },
                    new InfoTabSpec { Slug = "routes", Title = "Routes", SubMode = InfoManager.SubInfoMode.Default },
                    new InfoTabSpec { Slug = "adjust_roads", Title = "Adjust Roads", SubMode = InfoManager.SubInfoMode.WindPower },
                },
                Stats = null,
                Legend = TrafficRoutesLegend,
            },
            new InfoViewSpec
            {
                Slug = "tourism",
                Mode = InfoManager.InfoMode.Tourism,
                TitleKey = "INFO_CONNECTIONS_TOURISTS",
                FallbackTitle = "Tourism",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new[]
                {
                    new InfoTabSpec { Slug = "tourists", Title = "Tourists", SubMode = InfoManager.SubInfoMode.Default },
                    new InfoTabSpec { Slug = "attractiveness", Title = "Attractiveness", SubMode = InfoManager.SubInfoMode.WaterPower },
                },
                Stats = TourismPanel,
                Legend = TourismLegend,
            },
            new InfoViewSpec
            {
                Slug = "employment",
                Mode = InfoManager.InfoMode.Employment,
                TitleKey = "INFO_EMPLOYMENT_TITLE",
                FallbackTitle = "Employment",
                HasStats = true,
                DefaultSubMode = InfoManager.SubInfoMode.Default,
                Tabs = new[]
                {
                    new InfoTabSpec { Slug = "overall", Title = "Overall", SubMode = InfoManager.SubInfoMode.Default },
                    new InfoTabSpec { Slug = "uneducated", Title = "Uneducated", SubMode = InfoManager.SubInfoMode.WaterPower },
                    new InfoTabSpec { Slug = "educated", Title = "Educated", SubMode = InfoManager.SubInfoMode.WindPower },
                    new InfoTabSpec { Slug = "well_educated", Title = "Well Educated", SubMode = InfoManager.SubInfoMode.PipeWater },
                    new InfoTabSpec { Slug = "highly_educated", Title = "Highly Educated", SubMode = InfoManager.SubInfoMode.LibraryEducation },
                },
                Stats = EmploymentPanel,
                Legend = _ => EmploymentLegend(),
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
            return ResolveCore(viewName, tabName, enforceUnlock: true);
        }

        internal static ResolvedInfoView ResolveHostOverlay(string viewName, string tabName = "")
        {
            return ResolveCore(viewName, tabName, enforceUnlock: false);
        }

        private static ResolvedInfoView ResolveCore(string viewName, string tabName, bool enforceUnlock)
        {
            InfoViewSpec view = FindView(viewName);
            string title = view.Title();
            if (enforceUnlock && !IsModeUnlocked(view.Mode))
                throw new InvalidOperationException($"'{title}' info view is not unlocked yet" + CsaiEconomy.LockSuffix(ModeMilestone(view.Mode)));

            if (string.IsNullOrEmpty(tabName))
            {
                if (view.Tabs != null && view.Tabs.Length > 0)
                {
                    InfoTabSpec first = view.Tabs[0];
                    if (enforceUnlock && first.IsUnlocked != null && !first.IsUnlocked())
                        throw new InvalidOperationException($"'{title}' ({first.Title}) is not unlocked yet" + CsaiEconomy.LockSuffix(first.Milestone?.Invoke()));
                    return new ResolvedInfoView { View = view, SubMode = first.SubMode, TabSlug = first.Slug, TabTitle = first.Title };
                }
                return new ResolvedInfoView { View = view, SubMode = view.DefaultSubMode, TabSlug = "", TabTitle = "" };
            }

            if (view.Tabs == null || view.Tabs.Length == 0)
                throw new ArgumentException($"'{title}' does not have tabs");

            InfoTabSpec tab = FindTab(view, tabName);
            if (enforceUnlock && tab.IsUnlocked != null && !tab.IsUnlocked())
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
            throw new ArgumentException($"'{view.Title()}' has no tab called '{query}'. Tabs: {FormatTabList(view)}");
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
                LegendRow.Gradient("Buildings (garbage)", "Low", "High", 0, c.m_targetColor, c.m_negativeColor),
                LegendRow.Gradient("Landfills (usage)", "Empty", "Full", 0, c.m_targetColor, c.m_negativeColor),
                LegendRow.Gradient("Road coverage", "Poor", "Good", 0, cov.m_badCoverage, cov.m_goodCoverage),
            };
        }

        private static MilestoneInfo ProgressionMilestone(int index)
        {
            MilestoneInfo[] milestones = Singleton<UnlockManager>.instance.m_properties?.m_progressionMilestones;
            if (milestones == null || index < 0 || index >= milestones.Length)
                return null;
            return milestones[index];
        }

        private static bool IsMilestoneUnlocked(MilestoneInfo milestone)
        {
            return milestone == null || Singleton<UnlockManager>.instance.Unlocked(milestone);
        }

        private static int PercentOf(int value, int total)
        {
            if (total <= 0)
                return 0;
            return Mathf.Clamp(Mathf.RoundToInt((float)value / total * 100f), 0, 100);
        }

        private static string[] EducationPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            int ed0 = (int)city.m_educated0Data.m_finalCount;
            int ed1 = (int)city.m_educated1Data.m_finalCount;
            int ed2 = (int)city.m_educated2Data.m_finalCount;
            int ed3 = (int)city.m_educated3Data.m_finalCount;
            int total = ed0 + ed1 + ed2 + ed3;
            int p0 = PercentOf(ed0, total);
            int p1 = PercentOf(ed1, total);
            int p2 = PercentOf(ed2, total);
            int p3 = PercentOf(ed3, total);
            int sum = p0 + p1 + p2 + p3;
            if (sum != 0 && sum != 100)
                p0 = 100 - (p1 + p2 + p3);

            List<string> lines = new List<string>
            {
                Locale.Get("INFO_EDUCATION_TITLE"),
                $"Citizens: Uneducated {p0}%, Educated {p1}%, Well Educated {p2}%, Highly Educated {p3}%",
                "",
                Locale.Get("INFO_EDUCATION_ELEMENTARY"),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_GRADUATEPERCENT"), city.GetEducation1Rate()),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_ELIGIBLE"), city.GetEducation1Need()),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_CAPACITY"), city.GetEducation1Capacity()),
                Locale.Get("INFO_EDUCATION_HIGH"),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_GRADUATEPERCENT"), city.GetEducation2Rate()),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_ELIGIBLE"), city.GetEducation2Need()),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_CAPACITY"), city.GetEducation2Capacity()),
                Locale.Get("INFO_EDUCATION_UNIVERSITY"),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_GRADUATEPERCENT"), city.GetEducation3Rate()),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_ELIGIBLE"), city.GetEducation3Need()),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_CAPACITY"), city.GetEducation3Capacity()),
            };

            if (ToolsModifierControl.IsUnlocked(ItemClass.Service.Beautification))
            {
                lines.Add(Locale.Get("INFO_EDUCATION_LIBRARY"));
                lines.Add("  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_LIBRARYVISITORS"), city.GetLibraryVisitorCount()));
                lines.Add("  " + StringUtils.SafeFormat(Locale.Get("INFO_EDUCATION_LIBRARYCAPACITY"), city.GetLibraryCapacity()));
            }
            else
            {
                lines.Add(Locale.Get("INFO_EDUCATION_LIBRARY") + ": locked" + CsaiEconomy.LockSuffix(CsaiEconomy.ServiceMilestone(ItemClass.Service.Beautification)));
            }
            return lines.ToArray();
        }

        private static LegendRow[] EducationLegend(InfoManager.SubInfoMode subMode)
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Education);
            CoverageProperties cov = Singleton<CoverageManager>.instance.m_properties;
            string buildings = subMode == InfoManager.SubInfoMode.WaterPower
                ? "High schools"
                : subMode == InfoManager.SubInfoMode.WindPower
                    ? "Universities"
                    : subMode == InfoManager.SubInfoMode.LibraryEducation
                        ? "Public libraries"
                        : "Elementary schools";
            string rateLabel = subMode == InfoManager.SubInfoMode.LibraryEducation
                ? "Buildings (library access)"
                : "Buildings (graduated)";
            return new[]
            {
                LegendRow.Swatch(buildings, Locale.Get("INFO_ACTIVE"), c.m_activeColor),
                LegendRow.Swatch(buildings, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Gradient(rateLabel, "Low", "High", 0, c.m_negativeColor, c.m_targetColor),
                LegendRow.Gradient("Road coverage", "Poor", "Good", 0, cov.m_badCoverage, cov.m_goodCoverage),
            };
        }

        private static string[] HappinessPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            return new[]
            {
                Locale.Get("INFO_HAPPINESS_TITLE"),
                HappinessLine("INFO_HAPPINESS_RESIDENTIAL", city.m_residentialData),
                HappinessLine("INFO_HAPPINESS_COMMERCIAL", city.m_commercialData),
                HappinessLine("INFO_HAPPINESS_INDUSTRIAL", city.m_industrialData),
                HappinessLine("INFO_HAPPINESS_OFFICE", city.m_officeData),
            };
        }

        private static string HappinessLine(string key, DistrictPrivateData data)
        {
            string label = Locale.Get(key);
            if (data.m_finalHomeOrWorkCount == 0)
                return $"{label} - no buildings";
            return $"{label} - {data.m_finalHappiness}%";
        }

        private static LegendRow[] HappinessLegend()
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Happiness);
            return new[]
            {
                LegendRow.Gradient(Locale.Get("INFO_HAPPINESS_TITLE"), "Unhappy", "Happy", 5, c.m_negativeColor, c.m_targetColor),
            };
        }

        private static string[] HealthPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            int deadCapacity = city.GetDeadCapacity();
            int deadStored = city.GetDeadAmount();
            int cemeteryUsage = deadCapacity > 0 ? Mathf.RoundToInt((float)deadStored / deadCapacity * 100f) : 0;

            List<string> lines = new List<string>
            {
                Locale.Get("INFO_HEALTH_TITLE"),
                "",
                Locale.Get("INFO_HEALTH_HEALTHCARE"),
                $"  {Locale.Get("INFO_HEALTH_AVERAGE")} - {city.m_residentialData.m_finalHealth}%",
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_SICKS"), city.GetSickCount()),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_HEALCAPACITY"), city.GetHealCapacity()),
                Locale.Get("INFO_HEALTH_DEATHCARE"),
                $"  {Locale.Get("INFO_HEALTH_CEMETARYUSAGE")} - {cemeteryUsage}%",
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_DEADS"), deadStored),
                "  Cemetery " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_CEMETARYCAPACITY"), deadCapacity).ToLowerInvariant(),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_DECEASED"), city.GetDeadCount()),
                "  Crematorium " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_CREMATORIUMCAPACITY"), city.GetCremateCapacity()).ToLowerInvariant(),
            };

            MilestoneInfo careMilestone = ProgressionMilestone(3);
            if (IsMilestoneUnlocked(careMilestone))
            {
                int children = (int)(city.m_childData.m_finalCount + city.m_teenData.m_finalCount);
                int childHealth = children != 0 ? (int)city.m_childHealthData.m_finalCount / children : 0;
                lines.Add(Locale.Get("INFO_HEALTH_CHILDCARE"));
                lines.Add($"  {Locale.Get("INFO_HEALTH_AVERAGE")} - {childHealth}%");
                lines.Add("  " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_CHILDCARE_CHILDCOUNT"), children));
                lines.Add("  " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_CHILDCARE_SICKCHILDCOUNT"), (int)city.m_childSickData.m_finalCount));
                lines.Add("  " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_CHILDCARE_BIRTHRATE"), (int)city.m_birthData.m_finalCount));

                int seniors = (int)city.m_seniorData.m_finalCount;
                int seniorHealth = seniors != 0 ? (int)city.m_seniorHealthData.m_finalCount / seniors : 0;
                lines.Add(Locale.Get("INFO_HEALTH_ELDERCARE"));
                lines.Add($"  {Locale.Get("INFO_HEALTH_AVERAGE")} - {seniorHealth}%");
                lines.Add("  " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_ELDERCARE_SENIORCOUNT"), seniors));
                lines.Add("  " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_ELDERCARE_SICKSENIORCOUNT"), (int)city.m_seniorSickData.m_finalCount));
                lines.Add("  " + StringUtils.SafeFormat(Locale.Get("INFO_HEALTH_ELDERCARE_AVERAGELIFESPAN"), city.GetAverageLifespan()));
            }
            else
            {
                string lockSuffix = CsaiEconomy.LockSuffix(careMilestone);
                lines.Add($"{Locale.Get("INFO_HEALTH_CHILDCARE")}: locked{lockSuffix}");
                lines.Add($"{Locale.Get("INFO_HEALTH_ELDERCARE")}: locked{lockSuffix}");
            }
            return lines.ToArray();
        }

        private static LegendRow[] HealthLegend(InfoManager.SubInfoMode subMode)
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Health);
            CoverageProperties cov = Singleton<CoverageManager>.instance.m_properties;
            string buildings = subMode == InfoManager.SubInfoMode.WaterPower
                ? "Deathcare buildings"
                : subMode == InfoManager.SubInfoMode.WindPower
                    ? "Childcare buildings"
                    : subMode == InfoManager.SubInfoMode.PipeWater
                        ? "Eldercare buildings"
                        : "Healthcare buildings";
            return new[]
            {
                LegendRow.Swatch(buildings, Locale.Get("INFO_ACTIVE"), c.m_activeColor),
                LegendRow.Swatch(buildings, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Gradient("Buildings (health)", "Low", "High", 6, c.m_negativeColor, c.m_targetColor),
                LegendRow.Gradient("Road coverage", "Poor", "Good", 0, cov.m_badCoverage, cov.m_goodCoverage),
            };
        }

        private static LegendRow[] WindLegend()
        {
            InfoProperties properties = Singleton<InfoManager>.instance.m_properties;
            InfoProperties.ModeProperties c = properties.m_modeProperties[(int)InfoManager.InfoMode.Wind];
            return new[]
            {
                LegendRow.Gradient("Wind strength (terrain)", Locale.Get("INFO_WIND_CALM"), Locale.Get("INFO_WIND_STRONG"), 6, properties.m_neutralColor, c.m_activeColor),
                LegendRow.Gradient(Locale.Get("INFO_WIND_BUILDINGS"), "Low", "High", 0, c.m_negativeColor, c.m_targetColor),
            };
        }

        private static string[] TrafficPanel()
        {
            int flow = Mathf.RoundToInt(Singleton<VehicleManager>.instance.m_lastTrafficFlow);
            return new[]
            {
                Locale.Get("INFO_TRAFFIC_TITLE"),
                LocaleFormatter.FormatGeneric("INFO_TRAFFIC_AVGTRAFFICFLOW", flow),
            };
        }

        private static LegendRow[] TrafficLegend()
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Traffic);
            return new[]
            {
                LegendRow.Gradient("Roads (traffic)", "Flowing", "Congested", 0, c.m_targetColor, c.m_negativeColor),
            };
        }

        private static string[] PollutionPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            return new[]
            {
                Locale.Get("INFO_POLLUTION_TITLE"),
                $"{Locale.Get("INFO_POLLUTION_GROUND")} - {city.GetGroundPollution()}%",
                $"{Locale.Get("INFO_POLLUTION_WATER")} - {city.GetWaterPollution()}%",
            };
        }

        private static LegendRow[] PollutionLegend()
        {
            InfoProperties properties = Singleton<InfoManager>.instance.m_properties;
            InfoProperties.ModeProperties c = properties.m_modeProperties[(int)InfoManager.InfoMode.Pollution];
            return new[]
            {
                LegendRow.Gradient(Locale.Get("INFO_POLLUTION_TITLE"), "None", "High", 6, properties.m_neutralColor, c.m_activeColor),
            };
        }

        private static string[] NoisePollutionPanel()
        {
            Singleton<ImmaterialResourceManager>.instance.CheckTotalResource(ImmaterialResourceManager.Resource.NoisePollution, out int total);
            return new[]
            {
                Locale.Get("INFO_NOISEPOLLUTION_TITLE"),
                $"{Locale.Get("INFO_NOISEPOLLUTION_AVERAGE")} - {total}%",
            };
        }

        private static LegendRow[] NoisePollutionLegend()
        {
            InfoProperties properties = Singleton<InfoManager>.instance.m_properties;
            InfoProperties.ModeProperties c = properties.m_modeProperties[(int)InfoManager.InfoMode.NoisePollution];
            return new[]
            {
                LegendRow.Gradient(Locale.Get("INFO_NOISEPOLLUTION_TITLE"), "Quiet", "Loud", 6, properties.m_neutralColor, c.m_activeColorB, c.m_activeColor),
            };
        }

        private static string[] OutsideConnectionsPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            List<string> lines = new List<string> { Locale.Get("INFO_CONNECTIONS_TITLE") };
            AddTradeSection(lines, "INFO_CONNECTIONS_IMPORT", "INFO_CONNECTIONS_IMPORTTOTAL", city.m_importData);
            AddTradeSection(lines, "INFO_CONNECTIONS_EXPORT", "INFO_CONNECTIONS_EXPORTTOTAL", city.m_exportData);
            return lines.ToArray();
        }

        private static void AddTradeSection(List<string> lines, string headingKey, string totalKey, DistrictResourceData data)
        {
            int oil = (int)(data.m_averageOil + 99) / 100;
            int ore = (int)(data.m_averageOre + 99) / 100;
            int forestry = (int)(data.m_averageForestry + 99) / 100;
            int goods = (int)(data.m_averageGoods + 99) / 100;
            int agriculture = (int)(data.m_averageAgricultural + 99) / 100;
            int total = oil + ore + forestry + goods + agriculture;
            lines.Add("");
            lines.Add(Locale.Get(headingKey));
            lines.Add("  " + StringUtils.SafeFormat(Locale.Get(totalKey), total));
            lines.Add($"  {Locale.Get("INFO_CONNECTIONS_OIL")}: {oil} ({PercentOf(oil, total)}%)");
            lines.Add($"  {Locale.Get("INFO_CONNECTIONS_ORE")}: {ore} ({PercentOf(ore, total)}%)");
            lines.Add($"  {Locale.Get("INFO_CONNECTIONS_FORESTRY")}: {forestry} ({PercentOf(forestry, total)}%)");
            lines.Add($"  {Locale.Get("INFO_CONNECTIONS_GOODS")}: {goods} ({PercentOf(goods, total)}%)");
            lines.Add($"  {Locale.Get("INFO_CONNECTIONS_AGRICULTURE")}: {agriculture} ({PercentOf(agriculture, total)}%)");
        }

        private static LegendRow[] OutsideConnectionsLegend(InfoManager.SubInfoMode subMode)
        {
            Color[] colors = Singleton<TransferManager>.instance.m_properties.m_resourceColors;
            string group = subMode == InfoManager.SubInfoMode.WaterPower
                ? Locale.Get("INFO_CONNECTIONS_EXPORT")
                : Locale.Get("INFO_CONNECTIONS_IMPORT");
            return new[]
            {
                LegendRow.Swatch(group, Locale.Get("INFO_CONNECTIONS_OIL"), colors[13]),
                LegendRow.Swatch(group, Locale.Get("INFO_CONNECTIONS_ORE"), colors[14]),
                LegendRow.Swatch(group, Locale.Get("INFO_CONNECTIONS_FORESTRY"), colors[15]),
                LegendRow.Swatch(group, Locale.Get("INFO_CONNECTIONS_GOODS"), colors[17]),
                LegendRow.Swatch(group, Locale.Get("INFO_CONNECTIONS_AGRICULTURE"), colors[16]),
            };
        }

        private static LegendRow[] TrafficRoutesLegend(InfoManager.SubInfoMode subMode)
        {
            if (subMode != InfoManager.SubInfoMode.Default)
                return new LegendRow[0];
            Color[] routes = Singleton<InfoManager>.instance.m_properties.m_routeColors;
            string group = Locale.Get("INFO_TRAFFICROUTES_ROUTES");
            return new[]
            {
                LegendRow.Swatch(group, "Pedestrians", routes[0]),
                LegendRow.Swatch(group, "Private Vehicles", routes[2]),
                LegendRow.Swatch(group, "Public Transport", routes[3]),
                LegendRow.Swatch(group, "Trucks", routes[4]),
                LegendRow.Swatch(group, "City Service Vehicles", routes[5]),
            };
        }

        private static string[] EmploymentPanel()
        {
            StatisticsManager stats = Singleton<StatisticsManager>.instance;
            StatisticBase unemployedStat = stats.Get(StatisticType.Unemployed);
            StatisticBase eligibleStat = stats.Get(StatisticType.EligibleWorkers);
            StatisticBase workplaceStat = stats.Get(StatisticType.WorkplaceCount);
            StatisticBase vacancyStat = stats.Get(StatisticType.JobVacancyCount);

            int totalUnemployed = 0;
            int totalEligible = 0;
            int[] tierUnemployed = new int[4];
            int[] tierEligible = new int[4];
            for (int i = 0; i < 4; i++)
            {
                tierUnemployed[i] = unemployedStat != null ? unemployedStat.Get(i).GetLatestInt32() : 0;
                tierEligible[i] = eligibleStat != null ? eligibleStat.Get(i).GetLatestInt32() : 0;
                totalUnemployed += tierUnemployed[i];
                totalEligible += tierEligible[i];
            }

            string[] tierNames = { "Uneducated", "Educated", "Well Educated", "Highly Educated" };
            List<string> lines = new List<string>
            {
                Locale.Get("INFO_EMPLOYMENT_TITLE"),
                FormatUnemploymentRow("Overall", totalUnemployed, totalEligible),
            };
            for (int i = 0; i < 4; i++)
                lines.Add(FormatUnemploymentRow(tierNames[i], tierUnemployed[i], tierEligible[i]));

            lines.Add("");
            lines.Add("Job Vacancy Rates");
            lines.Add($"  Commercial: {FormatVacancy(vacancyStat, workplaceStat, 0)}");
            lines.Add($"  Industry: {FormatVacancy(vacancyStat, workplaceStat, 1)}");
            lines.Add($"  Office: {FormatVacancy(vacancyStat, workplaceStat, 2)}");
            return lines.ToArray();
        }

        private static string FormatUnemploymentRow(string label, int unemployed, int eligible)
        {
            float pct = eligible > 0 ? 100f * unemployed / eligible : 0f;
            return $"  {label}: {pct:0.0}% unemployed ({eligible} working-age citizens)";
        }

        private static string FormatVacancy(StatisticBase vacancyStat, StatisticBase workplaceStat, int index)
        {
            int workplaces = workplaceStat != null ? workplaceStat.Get(index).GetLatestInt32() : 0;
            int vacancies = vacancyStat != null ? vacancyStat.Get(index).GetLatestInt32() : 0;
            float pct = workplaces > 0 ? 100f * vacancies / workplaces : 0f;
            return $"{pct:0.0}% ({vacancies} / {workplaces})";
        }

        private static LegendRow[] EmploymentLegend()
        {
            Color neutral = Singleton<InfoManager>.instance.m_properties.m_neutralColor;
            Color[] zones = Singleton<ZoneManager>.instance.m_properties.m_zoneColors;
            return new[]
            {
                LegendRow.Gradient("Residential Unemployment", "0%", "100%", 0, neutral, Color.Lerp(zones[2], zones[3], 0.5f)),
                LegendRow.Gradient("Commercial Vacancies", "0%", "100%", 0, neutral, Color.Lerp(zones[4], zones[5], 0.5f)),
                LegendRow.Gradient("Industrial Vacancies", "0%", "100%", 0, neutral, zones[6]),
                LegendRow.Gradient("Office Vacancies", "0%", "100%", 0, neutral, zones[7]),
            };
        }

        private static string[] LevelsPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            int[] res = new int[5];
            int[] com = new int[3];
            int[] ind = new int[3];
            int[] off = new int[3];
            city.m_residentialData.GetLevelPercentages(res);
            city.m_commercialData.GetLevelPercentages(com);
            city.m_industrialData.GetLevelPercentages(ind);
            city.m_officeData.GetLevelPercentages(off);
            return new[]
            {
                Locale.Get("INFO_LEVELS_TITLE"),
                FormatLevels(Locale.Get("INFO_LEVELS_RESIDENTIAL"), res),
                FormatLevels(Locale.Get("INFO_LEVELS_COMMERCIAL"), com),
                FormatLevels(Locale.Get("INFO_LEVELS_INDUSTRIAL"), ind),
                FormatLevels(Locale.Get("INFO_LEVELS_OFFICES"), off),
            };
        }

        private static string FormatLevels(string label, int[] levels)
        {
            string[] parts = new string[levels.Length];
            for (int i = 0; i < levels.Length; i++)
                parts[i] = $"L{i + 1} {levels[i]}%";
            return $"  {label}: {string.Join(", ", parts)}";
        }

        private static LegendRow[] LevelsLegend()
        {
            Color neutral = Singleton<InfoManager>.instance.m_properties.m_neutralColor;
            Color[] zones = Singleton<ZoneManager>.instance.m_properties.m_zoneColors;
            Color resEnd = Color.Lerp(zones[2], zones[3], 0.5f) * 0.5f;
            Color comEnd = Color.Lerp(zones[4], zones[5], 0.5f) * 0.5f;
            Color indEnd = zones[6] * 0.5f;
            Color offEnd = zones[7] * 0.5f;
            return new[]
            {
                LegendRow.Gradient(Locale.Get("INFO_LEVELS_RESIDENTIAL"), "L1", "L5", 5, Color.Lerp(neutral, resEnd, 0.2f), resEnd),
                LegendRow.Gradient(Locale.Get("INFO_LEVELS_COMMERCIAL"), "L1", "L3", 3, Color.Lerp(neutral, comEnd, 0.333f), comEnd),
                LegendRow.Gradient(Locale.Get("INFO_LEVELS_INDUSTRIAL"), "L1", "L3", 3, Color.Lerp(neutral, indEnd, 0.333f), indEnd),
                LegendRow.Gradient(Locale.Get("INFO_LEVELS_OFFICES"), "L1", "L3", 3, Color.Lerp(neutral, offEnd, 0.333f), offEnd),
            };
        }

        private static string[] FireSafetyPanel()
        {
            Singleton<ImmaterialResourceManager>.instance.CheckTotalResource(ImmaterialResourceManager.Resource.FireHazard, out int total);
            total = Mathf.Clamp(total, 0, 100);
            return new[]
            {
                Locale.Get("INFO_FIRE_TITLE"),
                $"{Locale.Get("INFO_FIRE_SAFETY")} - {total}%",
            };
        }

        private static LegendRow[] FireSafetyLegend()
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.FireSafety);
            CoverageProperties cov = Singleton<CoverageManager>.instance.m_properties;
            string stations = Locale.Get("INFO_FIRE_FIRESTATIONS");
            return new[]
            {
                LegendRow.Swatch(stations, Locale.Get("INFO_ACTIVE"), c.m_activeColor),
                LegendRow.Swatch(stations, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Gradient("Buildings (fire hazard)", "Low", "High", 0, c.m_targetColor, c.m_negativeColor),
                LegendRow.Gradient("Road coverage", "Poor", "Good", 0, cov.m_badCoverage, cov.m_goodCoverage),
            };
        }

        private static string[] CrimePanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            return new[]
            {
                Locale.Get("INFO_CRIMERATE_TITLE"),
                $"{Locale.Get("INFO_CRIMERATE_METER")} - {city.m_finalCrimeRate}%",
                StringUtils.SafeFormat(Locale.Get("INFO_CRIME_PRISONERS"), city.GetCriminalAmount()),
                StringUtils.SafeFormat(Locale.Get("INFO_CRIME_JAILCAPACITY"), city.GetCriminalCapacity()),
            };
        }

        private static LegendRow[] CrimeLegend()
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.CrimeRate);
            CoverageProperties cov = Singleton<CoverageManager>.instance.m_properties;
            string buildings = Locale.Get("INFO_CRIMERATE_BUILDINGS");
            return new[]
            {
                LegendRow.Swatch(buildings, Locale.Get("INFO_ACTIVE"), c.m_activeColor),
                LegendRow.Swatch(buildings, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Gradient("Buildings (crime)", "Low", "High", 0, c.m_targetColor, c.m_negativeColor),
                LegendRow.Gradient("Road coverage", "Poor", "Good", 0, cov.m_badCoverage, cov.m_goodCoverage),
            };
        }

        private static string[] TransportPanel()
        {
            TransportManager tm = Singleton<TransportManager>.instance;
            uint busRes = tm.m_passengers[0].m_residentPassengers.m_averageCount;
            uint busTour = tm.m_passengers[0].m_touristPassengers.m_averageCount;
            uint metroRes = tm.m_passengers[1].m_residentPassengers.m_averageCount;
            uint metroTour = tm.m_passengers[1].m_touristPassengers.m_averageCount;
            uint trainRes = tm.m_passengers[2].m_residentPassengers.m_averageCount;
            uint trainTour = tm.m_passengers[2].m_touristPassengers.m_averageCount;
            uint shipRes = tm.m_passengers[3].m_residentPassengers.m_averageCount;
            uint shipTour = tm.m_passengers[3].m_touristPassengers.m_averageCount;
            uint planeRes = tm.m_passengers[4].m_residentPassengers.m_averageCount + tm.m_passengers[16].m_residentPassengers.m_averageCount;
            uint planeTour = tm.m_passengers[4].m_touristPassengers.m_averageCount + tm.m_passengers[16].m_touristPassengers.m_averageCount;
            uint totalRes = busRes + metroRes + trainRes + shipRes + planeRes;
            uint totalTour = busTour + metroTour + trainTour + shipTour + planeTour;

            return new[]
            {
                Locale.Get("INFO_PUBLICTRANSPORT_TITLE") + " (weekly passengers)",
                $"  {Locale.Get("INFO_PUBLICTRANSPORT_BUS")}: {busRes} residents, {busTour} tourists",
                $"  {Locale.Get("INFO_PUBLICTRANSPORT_METRO")}: {metroRes} residents, {metroTour} tourists",
                $"  {Locale.Get("INFO_PUBLICTRANSPORT_TRAIN")}: {trainRes} residents, {trainTour} tourists",
                $"  {Locale.Get("INFO_PUBLICTRANSPORT_SHIP")}: {shipRes} residents, {shipTour} tourists",
                $"  {Locale.Get("INFO_PUBLICTRANSPORT_PLANE")}: {planeRes} residents, {planeTour} tourists",
                $"  {Locale.Get("INFO_PUBLICTRANSPORT_TOTAL")}: {totalRes} residents, {totalTour} tourists",
            };
        }

        private static LegendRow[] TransportLegend()
        {
            TransportProperties tp = Singleton<TransportManager>.instance.m_properties;
            string[] keys =
            {
                "INFO_PUBLICTRANSPORT_BUS",
                "INFO_PUBLICTRANSPORT_METRO",
                "INFO_PUBLICTRANSPORT_TRAIN",
                "INFO_PUBLICTRANSPORT_SHIP",
                "INFO_PUBLICTRANSPORT_PLANE",
            };
            List<LegendRow> rows = new List<LegendRow>(10);
            for (int i = 0; i < keys.Length; i++)
            {
                string mode = Locale.Get(keys[i]);
                rows.Add(LegendRow.Swatch(mode, Locale.Get("INFO_ACTIVE"), tp.m_transportColors[i]));
                rows.Add(LegendRow.Swatch(mode, Locale.Get("INFO_INACTIVE"), tp.m_inactiveColors[i]));
            }
            return rows.ToArray();
        }

        private static string[] PopulationPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            int pop = (int)city.m_populationData.m_finalCount;
            int child = FloorPercent((int)city.m_childData.m_finalCount, pop);
            int teen = FloorPercent((int)city.m_teenData.m_finalCount, pop);
            int young = FloorPercent((int)city.m_youngData.m_finalCount, pop);
            int adult = FloorPercent((int)city.m_adultData.m_finalCount, pop);
            int senior = FloorPercent((int)city.m_seniorData.m_finalCount, pop);
            int sum = child + teen + young + adult + senior;
            if (sum != 0 && sum != 100)
                adult = 100 - (child + teen + young + senior);

            return new[]
            {
                Locale.Get("INFO_POPULATION_TITLE"),
                StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_POPULATION"), pop),
                StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_WORKERS"), city.GetWorkerCount()),
                StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_WORKPLACES"), city.GetWorkplaceCount()),
                StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_UNEMPLOYMENT"), city.GetUnemployment()),
                "",
                "Age distribution",
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_CHILD"), $"{child}%"),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_TEEN"), $"{teen}%"),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_YOUNG"), $"{young}%"),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_ADULT"), $"{adult}%"),
                "  " + StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_SENIOR"), $"{senior}%"),
                "",
                StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_BIRTHS"), city.m_birthData.m_finalCount),
                StringUtils.SafeFormat(Locale.Get("INFO_POPULATION_DEATHS"), city.m_deathData.m_finalCount),
            };
        }

        private static int FloorPercent(int value, int total)
        {
            if (total <= 0)
                return 0;
            return Mathf.Clamp(Mathf.FloorToInt((float)value / total * 100f), 0, 100);
        }

        private static LegendRow[] PopulationLegend()
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Density);
            string group = Locale.Get("INFO_POPULATION_TITLE");
            return new[]
            {
                LegendRow.Swatch(group, Locale.Get("INFO_POPULATION_FAMILIES"), c.m_activeColor),
                LegendRow.Swatch(group, Locale.Get("INFO_POPULATION_ADULTS"), c.m_activeColorB),
                LegendRow.Swatch(group, Locale.Get("INFO_POPULATION_SENIORS"), c.m_negativeColor),
            };
        }

        private static string[] LandValuePanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            return new[]
            {
                Locale.Get("INFO_LANDVALUE_TITLE"),
                StringUtils.SafeFormat(Locale.Get("INFO_LANDVALUE_AVERAGE"), city.GetLandValue(), Locale.Get("MONEY_CURRENCY")),
            };
        }

        private static LegendRow[] LandValueLegend()
        {
            InfoProperties properties = Singleton<InfoManager>.instance.m_properties;
            InfoProperties.ModeProperties c = properties.m_modeProperties[(int)InfoManager.InfoMode.LandValue];
            return new[]
            {
                LegendRow.Gradient(Locale.Get("INFO_LANDVALUE_TITLE"), "Low", "High", 6, properties.m_neutralColor, c.m_activeColorB, c.m_activeColor),
            };
        }

        private static string[] NaturalResourcesPanel()
        {
            NaturalResourceManager nr = Singleton<NaturalResourceManager>.instance;
            nr.CalculateUnlockedResources(out uint ore, out uint oil, out uint forest, out uint fertility, out uint _);
            nr.CalculateUsedResources(out uint oreUsed, out uint oilUsed, out uint forestUsed, out uint fertilityUsed);
            forest = (uint)Mathf.CeilToInt(forest * 0.1116728f);
            forestUsed = Math.Min(forest, forestUsed);
            fertility = (uint)Mathf.CeilToInt(fertility * 0.00044669118f);
            fertilityUsed = Math.Min(fertility, (uint)Mathf.CeilToInt(fertilityUsed * 0.0039999997f));
            return new[]
            {
                Locale.Get("INFO_RES_TITLE"),
                $"  {Locale.Get("INFO_RES_OIL")}: {StringUtils.SafeFormat(Locale.Get("INFO_RES_OILAMOUNT"), oil)} available, {StringUtils.SafeFormat(Locale.Get("INFO_RES_OILUSED"), oilUsed)} used",
                $"  {Locale.Get("INFO_RES_ORE")}: {StringUtils.SafeFormat(Locale.Get("INFO_RES_OREAMOUNT"), ore)} available, {StringUtils.SafeFormat(Locale.Get("INFO_RES_OREUSED"), oreUsed)} used",
                $"  {Locale.Get("INFO_RES_FOREST")}: {StringUtils.SafeFormat(Locale.Get("INFO_RES_FORESTAMOUNT"), forest)} available, {StringUtils.SafeFormat(Locale.Get("INFO_RES_FORESTUSED"), forestUsed)} used",
                $"  {Locale.Get("INFO_RES_FERTILELAND")}: {StringUtils.SafeFormat(Locale.Get("INFO_RES_FERTILELANDAMOUNT"), fertility)} available, {StringUtils.SafeFormat(Locale.Get("INFO_RES_FERTILELANDUSED"), fertilityUsed)} used",
            };
        }

        private static LegendRow[] NaturalResourcesLegend()
        {
            Color[] colors = Singleton<NaturalResourceManager>.instance.m_properties.m_resourceColors;
            string group = Locale.Get("INFO_RES_TITLE");
            return new[]
            {
                LegendRow.Swatch(group, Locale.Get("INFO_RES_OIL"), colors[2]),
                LegendRow.Swatch(group, Locale.Get("INFO_RES_ORE"), colors[0]),
                LegendRow.Swatch(group, Locale.Get("INFO_RES_FOREST"), colors[4]),
                LegendRow.Swatch(group, Locale.Get("INFO_RES_FERTILELAND"), colors[3]),
            };
        }

        private static LegendRow[] DistrictsLegend()
        {
            DistrictProperties props = Singleton<DistrictManager>.instance?.m_properties;
            if (props != null)
            {
                return new[]
                {
                    LegendRow.Swatch("Districts", "District area", props.m_districtAreaColorInfo),
                    LegendRow.Swatch("Districts", "District border", props.m_districtEdgeColorInfo),
                };
            }
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Districts);
            return new[]
            {
                LegendRow.Swatch("Districts", "District area", c.m_activeColor),
                LegendRow.Swatch("Districts", "District border", c.m_targetColor),
            };
        }

        private static LegendRow[] LeisureLegend(InfoManager.SubInfoMode subMode)
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Entertainment);
            CoverageProperties cov = Singleton<CoverageManager>.instance.m_properties;
            string buildings = subMode == InfoManager.SubInfoMode.WaterPower
                ? Locale.Get("INFO_ENTERTAINMENT_PARKS")
                : subMode == InfoManager.SubInfoMode.PipeWater
                    ? Locale.Get("INFO_ENTERTAINMENT_LIBRARIES")
                    : Locale.Get("INFO_ENTERTAINMENT_BUILDINGS");
            return new[]
            {
                LegendRow.Swatch(buildings, Locale.Get("INFO_ACTIVE"), c.m_activeColor),
                LegendRow.Swatch(buildings, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Gradient("Buildings (leisure)", "Low", "High", 0, c.m_negativeColor, c.m_targetColor),
                LegendRow.Gradient("Road coverage", "Poor", "Good", 0, cov.m_badCoverage, cov.m_goodCoverage),
            };
        }

        private static LegendRow[] TerrainHeightLegend()
        {
            InfoProperties properties = Singleton<InfoManager>.instance.m_properties;
            InfoProperties.ModeProperties c = properties.m_modeProperties[(int)InfoManager.InfoMode.TerrainHeight];
            return new[]
            {
                LegendRow.Gradient("Terrain Heights", "Low", "High", 6, properties.m_neutralColor, c.m_inactiveColor),
            };
        }

        private static string[] TourismPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            int low = (int)city.m_tourist1Data.m_averageVisits;
            int medium = (int)city.m_tourist2Data.m_averageVisits;
            int high = (int)city.m_tourist3Data.m_averageVisits;
            int total = low + medium + high;
            int attractiveness = Singleton<ImmaterialResourceManager>.instance.CheckActualTourismResource();
            return new[]
            {
                Locale.Get("INFO_CONNECTIONS_TOURISTS"),
                StringUtils.SafeFormat(Locale.Get("INFO_CONNECTIONS_TOURISTSTOTAL"), total),
                $"  {Locale.Get("INFO_CONNECTIONS_LOWWEALTH")}: {low} ({PercentOf(low, total)}%)",
                $"  {Locale.Get("INFO_CONNECTIONS_MEDIUMWEALTH")}: {medium} ({PercentOf(medium, total)}%)",
                $"  {Locale.Get("INFO_CONNECTIONS_HIGHWEALTH")}: {high} ({PercentOf(high, total)}%)",
                $"{Locale.Get("INFO_TOURISM_ATTRACTIVENESS")}: {attractiveness}%",
            };
        }

        private static LegendRow[] TourismLegend(InfoManager.SubInfoMode subMode)
        {
            InfoProperties properties = Singleton<InfoManager>.instance.m_properties;
            InfoProperties.ModeProperties c = properties.m_modeProperties[(int)InfoManager.InfoMode.Tourism];
            if (subMode == InfoManager.SubInfoMode.WaterPower)
            {
                return new[]
                {
                    LegendRow.Gradient(Locale.Get("INFO_TOURISM_ATTRACTIVENESS"), "Low", "High", 0, properties.m_neutralColor, c.m_negativeColor, c.m_activeColor),
                };
            }
            return new[]
            {
                LegendRow.Gradient(Locale.Get("INFO_CONNECTIONS_TOURISTS"), Locale.Get("INFO_TOURISM_NONE"), Locale.Get("INFO_TOURISM_MANY"), 0, properties.m_neutralColor, c.m_activeColorB, c.m_targetColor),
            };
        }
    }
}
