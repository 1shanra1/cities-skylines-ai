using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public enum LookOverlay
    {
        Plain,
        Zones,
        Electricity,
        Water,
    }

    public struct InfoViewChoice
    {
        private InfoManager.InfoMode _mode;
        private InfoManager.SubInfoMode _subMode;

        public static InfoViewChoice Current()
        {
            InfoManager info = Singleton<InfoManager>.instance;
            return new InfoViewChoice { _mode = info.NextMode, _subMode = info.CurrentSubMode };
        }

        public static InfoViewChoice For(LookOverlay overlay)
        {
            switch (overlay)
            {
                case LookOverlay.Electricity:
                    return new InfoViewChoice { _mode = InfoManager.InfoMode.Electricity, _subMode = InfoManager.SubInfoMode.Default };
                case LookOverlay.Water:
                    return new InfoViewChoice { _mode = InfoManager.InfoMode.Water, _subMode = InfoManager.SubInfoMode.PipeWater };
                default:
                    return new InfoViewChoice { _mode = InfoManager.InfoMode.None, _subMode = InfoManager.SubInfoMode.Default };
            }
        }

        public void Apply()
        {
            Singleton<InfoManager>.instance.SetCurrentMode(_mode, _subMode);
        }
    }

    public static class CsaiInfoViews
    {
        private struct LegendEntry
        {
            public string GroupKey;
            public string EntryKey;
            public Func<InfoProperties.ModeProperties, Color> Colour;
        }

        private static readonly LegendEntry[] ElectricityLegendEntries =
        {
            new LegendEntry { GroupKey = "INFO_ELECTRICITY_PLANTS", EntryKey = "INFO_ACTIVE", Colour = mode => mode.m_activeColor },
            new LegendEntry { GroupKey = "INFO_ELECTRICITY_PLANTS", EntryKey = "INFO_INACTIVE", Colour = mode => mode.m_inactiveColor },
            new LegendEntry { GroupKey = "INFO_ELECTRICITY_BUILDINGS", EntryKey = "INFO_ELECTRICITY_CONNECTED", Colour = mode => mode.m_targetColor },
            new LegendEntry { GroupKey = "INFO_ELECTRICITY_BUILDINGS", EntryKey = "INFO_ELECTRICITY_DISCONNECTED", Colour = mode => mode.m_negativeColor },
        };

        private static readonly LegendEntry[] WaterLegendEntries =
        {
            new LegendEntry { GroupKey = "INFO_WATER_WATERFACILITIES", EntryKey = "INFO_ACTIVE", Colour = mode => mode.m_activeColor },
            new LegendEntry { GroupKey = "INFO_WATER_WATERFACILITIES", EntryKey = "INFO_INACTIVE", Colour = mode => mode.m_inactiveColor },
            new LegendEntry { GroupKey = "INFO_WATER_SEWAGEFACILITIES", EntryKey = "INFO_ACTIVE", Colour = mode => mode.m_activeColorB },
            new LegendEntry { GroupKey = "INFO_WATER_SEWAGEFACILITIES", EntryKey = "INFO_INACTIVE", Colour = mode => mode.m_inactiveColor },
            new LegendEntry { GroupKey = "INFO_WATER_BUILDINGS", EntryKey = "INFO_WATER_WATERANDSEWAGE", Colour = mode => mode.m_targetColor },
            new LegendEntry { GroupKey = "INFO_WATER_BUILDINGS", EntryKey = "INFO_WATER_WATERONLY", Colour = mode => Color.Lerp(mode.m_negativeColor, mode.m_targetColor, 0.5f) },
            new LegendEntry { GroupKey = "INFO_WATER_BUILDINGS", EntryKey = "INFO_WATER_NOWATERNORSEWAGE", Colour = mode => mode.m_negativeColor },
        };

        public static string[] ElectricityPanel()
        {
            District city = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            return new[]
            {
                Locale.Get("INFO_ELECTRICITY_TITLE"),
                StringUtils.SafeFormat(Locale.Get("INFO_ELECTRICITY_PRODUCTION"), city.GetElectricityCapacity() / 1000),
                StringUtils.SafeFormat(Locale.Get("INFO_ELECTRICITY_CONSUMPTION"), city.GetElectricityConsumption() / 1000),
            };
        }

        public static string[] WaterPanel()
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

        public static string[] Legend(LookOverlay overlay)
        {
            switch (overlay)
            {
                case LookOverlay.Electricity:
                    return LegendRows(InfoManager.InfoMode.Electricity, ElectricityLegendEntries);
                case LookOverlay.Water:
                    return LegendRows(InfoManager.InfoMode.Water, WaterLegendEntries);
                default:
                    throw new ArgumentException($"the {overlay} picture has no info view legend");
            }
        }

        private static string[] LegendRows(InfoManager.InfoMode mode, LegendEntry[] entries)
        {
            InfoProperties.ModeProperties colours = Singleton<InfoManager>.instance.m_properties.m_modeProperties[(int)mode];
            List<string> rows = new List<string>();
            foreach (LegendEntry entry in entries)
                rows.Add(Locale.Get(entry.GroupKey) + CsaiBridgeFormat.Separator + Locale.Get(entry.EntryKey) + CsaiBridgeFormat.Separator + Hex(entry.Colour(colours)));
            return rows.ToArray();
        }

        private static string Hex(Color colour)
        {
            Color32 bytes = colour;
            return bytes.r.ToString("x2") + bytes.g.ToString("x2") + bytes.b.ToString("x2");
        }
    }
}
