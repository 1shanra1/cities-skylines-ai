using System.Collections.Generic;
using ColossalFramework.Globalization;

namespace CitiesSkylinesAI
{
    public static class CsaiNetworkNames
    {
        private const string TitleTable = "NET_TITLE";
        private static Dictionary<NetInfo, NetInfo> s_groundVersions;
        private static Dictionary<NetInfo, string> s_variantLevels;

        public static string Of(NetInfo info)
        {
            if (HasTitle(info))
                return info.GetLocalizedTitle();
            if (GroundVersions().TryGetValue(info, out NetInfo ground) && HasTitle(ground))
                return ground.GetLocalizedTitle();
            return info.name;
        }

        public static string LevelOf(NetInfo info)
        {
            if (info == null)
                return "ground";
            EnsureVariantMaps();
            if (s_variantLevels.TryGetValue(info, out string variantLevel))
                return variantLevel;
            if (info.m_netAI.IsUnderground() || info.m_class.m_layer == ItemClass.Layer.WaterPipes)
                return "tunnel";
            if (info.m_netAI.IsBridge())
                return "bridge";
            return info.m_netAI.IsOverground() ? "elevated" : "ground";
        }

        private static bool HasTitle(NetInfo info)
        {
            return Locale.Exists(TitleTable, info.name);
        }

        private static Dictionary<NetInfo, NetInfo> GroundVersions()
        {
            EnsureVariantMaps();
            return s_groundVersions;
        }

        private static void EnsureVariantMaps()
        {
            if (s_groundVersions != null)
                return;
            s_groundVersions = new Dictionary<NetInfo, NetInfo>();
            s_variantLevels = new Dictionary<NetInfo, string>();
            int count = PrefabCollection<NetInfo>.LoadedCount();
            for (uint i = 0; i < count; i++)
            {
                NetInfo ground = PrefabCollection<NetInfo>.GetLoaded(i);
                if (ground != null && IsPlayerBuildable(ground))
                    RegisterVariants(ground);
            }
            for (uint i = 0; i < count; i++)
            {
                NetInfo ground = PrefabCollection<NetInfo>.GetLoaded(i);
                if (ground != null && !IsPlayerBuildable(ground))
                    RegisterVariants(ground);
            }
        }

        private static bool IsPlayerBuildable(NetInfo info)
        {
            return info.m_placementStyle == ItemClass.Placement.Manual
                && (info.m_availableIn & ItemClass.Availability.Game) != 0;
        }

        private static void RegisterVariants(NetInfo ground)
        {
            switch (ground.m_netAI)
            {
                case RoadAI road:
                    Register(ground, road.m_elevatedInfo, "elevated");
                    Register(ground, road.m_bridgeInfo, "bridge");
                    Register(ground, road.m_slopeInfo, "slope");
                    Register(ground, road.m_tunnelInfo, "tunnel");
                    break;
                case TrainTrackAI track:
                    Register(ground, track.m_elevatedInfo, "elevated");
                    Register(ground, track.m_bridgeInfo, "bridge");
                    Register(ground, track.m_slopeInfo, "slope");
                    Register(ground, track.m_tunnelInfo, "tunnel");
                    break;
                case PedestrianPathAI path:
                    Register(ground, path.m_elevatedInfo, "elevated");
                    Register(ground, path.m_bridgeInfo, "bridge");
                    Register(ground, path.m_slopeInfo, "slope");
                    Register(ground, path.m_tunnelInfo, "tunnel");
                    break;
                case MetroTrackAI metro:
                    Register(ground, metro.m_elevatedInfo, "elevated");
                    Register(ground, metro.m_bridgeInfo, "bridge");
                    Register(ground, metro.m_slopeInfo, "slope");
                    Register(ground, metro.m_tunnelInfo, "tunnel");
                    break;
            }
        }

        private static void Register(NetInfo ground, NetInfo variant, string level)
        {
            if (variant == null)
                return;
            if (!s_groundVersions.ContainsKey(variant))
                s_groundVersions.Add(variant, ground);
            if (!s_variantLevels.ContainsKey(variant))
                s_variantLevels.Add(variant, level);
        }
    }
}
