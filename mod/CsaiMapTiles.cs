using ColossalFramework;

namespace CitiesSkylinesAI
{
    public static class CsaiMapTiles
    {
        public const int TilesPerSide = 5;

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

        private static string StateOf(GameAreaManager areas, int column, int row)
        {
            if (areas.IsUnlocked(column, row))
                return "owned";
            return areas.CanUnlock(column, row) ? "can_buy" : "not_yet";
        }
    }
}
