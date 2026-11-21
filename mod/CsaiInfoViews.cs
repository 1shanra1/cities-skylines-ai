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
                Legend = _ => HealthLegend(),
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
            string buildings = Locale.Exists("INFO_EDUCATION_BUILDING", ((int)subMode).ToString())
                ? Locale.Get("INFO_EDUCATION_BUILDING", (int)subMode)
                : Locale.Get("INFO_EDUCATION_SCHOOLS");
            string rateLabel = subMode == InfoManager.SubInfoMode.LibraryEducation
                ? Locale.Get("INFO_EDUCATION_LIBRARYAVAILABILITY")
                : Locale.Get("INFO_EDUCATION_GRADUATED");
            return new[]
            {
                LegendRow.Swatch(buildings, Locale.Get("INFO_ACTIVE"), c.m_activeColor),
                LegendRow.Swatch(buildings, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Gradient(rateLabel, "Low", "High", 0, c.m_negativeColor, c.m_targetColor),
                LegendRow.Gradient(Locale.Get("INFO_EDUCATION_COVERAGE"), "Poor", "Good", 0, cov.m_badCoverage, cov.m_goodCoverage),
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

        private static LegendRow[] HealthLegend()
        {
            InfoProperties.ModeProperties c = ModeColours(InfoManager.InfoMode.Health);
            CoverageProperties cov = Singleton<CoverageManager>.instance.m_properties;
            string buildings = Locale.Get("INFO_HEALTH_BUILDINGS");
            return new[]
            {
                LegendRow.Swatch(buildings, Locale.Get("INFO_ACTIVE"), c.m_activeColor),
                LegendRow.Swatch(buildings, Locale.Get("INFO_INACTIVE"), c.m_inactiveColor),
                LegendRow.Gradient(Locale.Get("INFO_HEALTH_HEALTH"), "Low", "High", 6, c.m_negativeColor, c.m_targetColor),
                LegendRow.Gradient(Locale.Get("INFO_HEALTH_COVERAGE"), "Poor", "Good", 0, cov.m_badCoverage, cov.m_goodCoverage),
            };
        }

        private static LegendRow[] WindLegend()
        {
            InfoProperties properties = Singleton<InfoManager>.instance.m_properties;
            InfoProperties.ModeProperties c = properties.m_modeProperties[(int)InfoManager.InfoMode.Wind];
            return new[]
            {
                LegendRow.Gradient(Locale.Get("INFO_WIND_TITLE"), Locale.Get("INFO_WIND_CALM"), Locale.Get("INFO_WIND_STRONG"), 0, c.m_negativeColor, c.m_targetColor),
                LegendRow.Gradient(Locale.Get("INFO_WIND_BUILDINGS"), "Low", "High", 6, properties.m_neutralColor, c.m_activeColor),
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
                LegendRow.Gradient(Locale.Get("INFO_TRAFFIC_TITLE"), "Flowing", "Congested", 0, c.m_targetColor, c.m_negativeColor),
            };
        }
    }
}
