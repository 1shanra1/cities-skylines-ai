using System.Collections.Generic;
using ColossalFramework.Globalization;

namespace CitiesSkylinesAI
{
    public static class CsaiNetworkNames
    {
        private const string TitleTable = "NET_TITLE";
        private static Dictionary<NetInfo, NetInfo> s_groundVersions;

        public static string Of(NetInfo info)
        {
            if (HasTitle(info))
                return info.GetLocalizedTitle();
            if (GroundVersions().TryGetValue(info, out NetInfo ground) && HasTitle(ground))
                return ground.GetLocalizedTitle();
            return info.name;
        }

        private static bool HasTitle(NetInfo info)
        {
            return Locale.Exists(TitleTable, info.name);
        }

        private static Dictionary<NetInfo, NetInfo> GroundVersions()
        {
            if (s_groundVersions != null)
                return s_groundVersions;
            s_groundVersions = new Dictionary<NetInfo, NetInfo>();
            for (uint i = 0; i < PrefabCollection<NetInfo>.LoadedCount(); i++)
            {
                NetInfo ground = PrefabCollection<NetInfo>.GetLoaded(i);
                if (ground != null)
                    foreach (NetInfo variant in RaisedAndSunkenVariantsOf(ground))
                        if (variant != null && !s_groundVersions.ContainsKey(variant))
                            s_groundVersions.Add(variant, ground);
            }
            return s_groundVersions;
        }

        private static NetInfo[] RaisedAndSunkenVariantsOf(NetInfo ground)
        {
            switch (ground.m_netAI)
            {
                case RoadAI road:
                    return new[] { road.m_elevatedInfo, road.m_bridgeInfo, road.m_slopeInfo, road.m_tunnelInfo };
                case TrainTrackAI track:
                    return new[] { track.m_elevatedInfo, track.m_bridgeInfo, track.m_slopeInfo, track.m_tunnelInfo };
                case PedestrianPathAI path:
                    return new[] { path.m_elevatedInfo, path.m_bridgeInfo, path.m_slopeInfo, path.m_tunnelInfo };
                default:
                    return new NetInfo[0];
            }
        }
    }
}
