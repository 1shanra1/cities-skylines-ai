using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ColossalFramework;

namespace CitiesSkylinesAI
{
    public static class CsaiZoneLookup
    {
        public const char Separator = '\t';
        public const char NoCell = '-';
        private const float FarthestCellFromBlockPosition = 46f;
        private const int CellsDeep = (int)ZoneBlock.COLUMN_COUNT;

        public static string[] BlocksNear(AreaOnGround area)
        {
            AreaOnGround reach = new AreaOnGround
            {
                CentreX = area.CentreX,
                CentreZ = area.CentreZ,
                Width = area.Width + 2 * FarthestCellFromBlockPosition,
            };
            ZoneManager zones = Singleton<ZoneManager>.instance;
            List<string> rows = new List<string>();
            for (int id = 1; id < zones.m_blocks.m_size; id++)
            {
                ZoneBlock block = zones.m_blocks.m_buffer[id];
                if (Exists(block) && reach.Contains(block.m_position))
                    rows.Add(Row(id, block));
            }
            return rows.ToArray();
        }

        public static bool Exists(ZoneBlock block)
        {
            return (block.m_flags & (ZoneBlock.FLAG_CREATED | ZoneBlock.FLAG_DELETED)) == ZoneBlock.FLAG_CREATED;
        }

        public static bool IsUsableCell(ZoneBlock block, int deep, int along)
        {
            return ((block.m_valid & ~block.m_shared) & Bit(deep, along)) != 0;
        }

        private static bool HasBuilding(ZoneBlock block, int deep, int along)
        {
            return ((block.m_occupied1 | block.m_occupied2) & Bit(deep, along)) != 0;
        }

        private static ulong Bit(int deep, int along)
        {
            return 1UL << ((along << 3) | deep);
        }

        private static string Row(int id, ZoneBlock block)
        {
            StringBuilder zones = new StringBuilder();
            StringBuilder buildings = new StringBuilder();
            for (int along = 0; along < block.RowCount; along++)
            {
                for (int deep = 0; deep < CellsDeep; deep++)
                {
                    bool usable = IsUsableCell(block, deep, along);
                    zones.Append(usable ? ((int)block.GetZone(deep, along)).ToString() : NoCell.ToString());
                    buildings.Append(usable && HasBuilding(block, deep, along) ? '1' : '0');
                }
            }
            return string.Join(Separator.ToString(), new[]
            {
                id.ToString(),
                block.m_segment.ToString(),
                block.m_position.x.ToString("0.00", CultureInfo.InvariantCulture),
                block.m_position.z.ToString("0.00", CultureInfo.InvariantCulture),
                block.m_angle.ToString("0.000000", CultureInfo.InvariantCulture),
                block.RowCount.ToString(),
                zones.ToString(),
                buildings.ToString(),
            });
        }
    }
}
