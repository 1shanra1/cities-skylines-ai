using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct TilePurchaseOutcome
    {
        public bool Bought;
        public bool Owned;
        public float MinX;
        public float MaxX;
        public float MinZ;
        public float MaxZ;
        public int PriceCents;
        public int BuildablePercent;
        public bool HasWater;
        public string[] Connections;
        public int FertilePercent;
        public int ForestryPercent;
        public int OilPercent;
        public int OrePercent;
        public int OwnedCount;
        public int MostYouCanOwn;
        public string[] Errors;
    }

    public static class CsaiMapTiles
    {
        public const int TilesPerSide = 5;
        private const float MaxTileResource = 3686400f / 1139.0625f * 255f;

        public static string[] States()
        {
            GameAreaManager areas = Singleton<GameAreaManager>.instance;
            string[] states = new string[TilesPerSide * TilesPerSide];
            for (int row = 0; row < TilesPerSide; row++)
                for (int column = 0; column < TilesPerSide; column++)
                    states[row * TilesPerSide + column] = StateOf(areas, column, row);
            return states;
        }

        public static int MostTilesYouCanOwn => Singleton<GameAreaManager>.instance.MaxAreaCount;

        public static TilePurchaseOutcome Buy(Vector2 at, bool previewOnly)
        {
            GameAreaManager areas = Singleton<GameAreaManager>.instance;
            int index = areas.GetAreaIndex(new Vector3(at.x, 0f, at.y));
            if (index < 0)
                throw new ArgumentException($"({at.x:0.#}, {at.y:0.#}) is outside the {TilesPerSide} x {TilesPerSide} buildable area");

            areas.GetTileXZ(index, out int x, out int z);
            areas.GetAreaBounds(x, z, out float minX, out float minZ, out float maxX, out float maxZ);

            Singleton<NaturalResourceManager>.instance.GetTileResources(x, z, out uint ore, out uint oil, out uint forest, out uint fertility, out uint water);
            float flatness = Singleton<TerrainManager>.instance.GetTileFlatness(x, z);
            int buildablePercent = Mathf.Clamp(Mathf.FloorToInt(flatness * (MaxTileResource - water) / MaxTileResource * 100f), 0, 100);

            bool highway = HasConnection(x, z, ItemClass.Service.Road, ItemClass.SubService.None, checkTileNodes: true);
            bool train = HasConnection(x, z, ItemClass.Service.PublicTransport, ItemClass.SubService.PublicTransportTrain, checkTileNodes: true);
            bool ship = HasConnection(x, z, ItemClass.Service.PublicTransport, ItemClass.SubService.PublicTransportShip, checkTileNodes: true);
            bool plane = HasConnection(x, z, ItemClass.Service.PublicTransport, ItemClass.SubService.PublicTransportPlane, checkTileNodes: false);
            string[] connections = ConnectionNames(highway, train, ship, plane);

            bool canUnlock = areas.CanUnlock(x, z);
            int priceCents = canUnlock
                ? areas.CalculateTilePrice(index)
                : areas.CalculateTilePrice(ore, oil, forest, fertility, water, highway, train, ship, plane, flatness);

            List<string> errors = RefusalReasons(areas, x, z, canUnlock, priceCents);
            bool bought = false;
            if (!previewOnly && errors.Count == 0)
            {
                if (priceCents > 0)
                    Singleton<EconomyManager>.instance.FetchResource(EconomyManager.Resource.LandPrice, priceCents, ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Level.Level1);
                areas.UnlockArea(index);
                bought = areas.IsUnlocked(x, z);
                if (!bought)
                {
                    if (priceCents > 0)
                        Singleton<EconomyManager>.instance.AddResource(EconomyManager.Resource.RefundAmount, priceCents, ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Level.Level1);
                    errors.Add("the game did not unlock the tile");
                }
            }

            return new TilePurchaseOutcome
            {
                Bought = bought,
                Owned = areas.IsUnlocked(x, z),
                MinX = minX,
                MaxX = maxX,
                MinZ = minZ,
                MaxZ = maxZ,
                PriceCents = priceCents,
                BuildablePercent = buildablePercent,
                HasWater = water != 0,
                Connections = connections,
                FertilePercent = ResourcePercent(fertility),
                ForestryPercent = ResourcePercent(forest),
                OilPercent = ResourcePercent(oil),
                OrePercent = ResourcePercent(ore),
                OwnedCount = areas.m_areaCount,
                MostYouCanOwn = areas.MaxAreaCount,
                Errors = errors.ToArray(),
            };
        }

        private static string StateOf(GameAreaManager areas, int column, int row)
        {
            if (areas.IsUnlocked(column, row))
                return "owned";
            return areas.CanUnlock(column, row) ? "can_buy" : "not_yet";
        }

        private static bool HasConnection(int x, int z, ItemClass.Service service, ItemClass.SubService subService, bool checkTileNodes)
        {
            Singleton<BuildingManager>.instance.CalculateOutsideConnectionCount(service, subService, out int incoming, out int outgoing);
            if (incoming == 0 && outgoing == 0)
                return false;
            return !checkTileNodes || Singleton<NetManager>.instance.GetTileNodeCount(x, z, service, subService) > 0;
        }

        private static string[] ConnectionNames(bool highway, bool train, bool ship, bool plane)
        {
            List<string> names = new List<string>();
            if (highway) names.Add("highway");
            if (train) names.Add("train");
            if (ship) names.Add("ship");
            if (plane) names.Add("plane");
            return names.ToArray();
        }

        private static int ResourcePercent(uint raw)
        {
            if (raw == 0)
                return 0;
            return Math.Max(1, Mathf.Clamp(Mathf.RoundToInt(raw / MaxTileResource * 100f), 0, 100));
        }

        private static List<string> RefusalReasons(GameAreaManager areas, int x, int z, bool canUnlock, int priceCents)
        {
            List<string> errors = new List<string>();
            if (areas.IsUnlocked(x, z))
            {
                errors.Add("you already own this tile");
                return errors;
            }
            if (areas.m_areaCount >= areas.MaxAreaCount)
                errors.Add($"you already own the maximum of {areas.MaxAreaCount} tiles");
            else if (!Singleton<UnlockManager>.instance.Unlocked(areas.m_areaCount))
                errors.Add(MilestoneRequirement(areas.m_areaCount));

            bool adjacent = areas.IsUnlocked(x, z - 1) || areas.IsUnlocked(x - 1, z) || areas.IsUnlocked(x + 1, z) || areas.IsUnlocked(x, z + 1);
            if (!adjacent)
                errors.Add("a new tile must touch a tile you already own");

            if (errors.Count == 0 && !canUnlock)
                errors.Add("this tile cannot be bought right now");

            if (priceCents > 0 && Singleton<EconomyManager>.instance.PeekResource(EconomyManager.Resource.LandPrice, priceCents) != priceCents)
                errors.Add(Locale.Exists("TOOL_ERROR", "NotEnoughMoney") ? Locale.Get("TOOL_ERROR", "NotEnoughMoney") : "Not enough money!");

            return errors;
        }

        private static string MilestoneRequirement(int areaCount)
        {
            MilestoneInfo[] milestones = Singleton<UnlockManager>.instance.m_properties?.m_AreaMilestones;
            if (milestones != null && milestones.Length > 0)
            {
                MilestoneInfo next = milestones[Mathf.Clamp(areaCount, 0, milestones.Length - 1)];
                if (next != null)
                    return $"reach the {next.GetLocalizedName()} milestone before buying another tile";
            }
            return "reach the next milestone before buying another tile";
        }
    }
}
