using System;
using System.Collections.Generic;
using System.Reflection;
using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct ZoneCellUnder
    {
        public bool Found;
        public Vector3 Position;
        public Vector3 Direction;
        public ItemClass.Zone Zone;
        public bool Occupied1;
        public bool Occupied2;
    }

    public struct ZoningOutcome
    {
        public ZoneCellUnder Start;
        public Vector3 StartPosition;
        public Vector3 GridDirection;
        public string[] Changes;
    }

    public static class CsaiZoning
    {
        public const char Separator = '\t';
        private const float NearestBlockReachSquared = 256f;
        private const int CloseSegmentsLimit = 16;
        private const int CellsDeep = (int)ZoneBlock.COLUMN_COUNT;
        private const int CellSlotsPerBlock = 64;
        private static readonly Vector3 GridWhenNoCellIsUnderTheStart = Vector3.forward;
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        public static ZoningOutcome Rectangle(ItemClass.Zone zone, Vector2 from, Vector2 to)
        {
            ZoneTool tool = Tool();
            ZoneCellUnder start = CellUnder(tool, Ground(from));
            ZoningOutcome outcome = new ZoningOutcome
            {
                Start = start,
                StartPosition = start.Found ? start.Position : Ground(from),
                GridDirection = start.Found ? start.Direction : GridWhenNoCellIsUnderTheStart,
            };
            outcome.Changes = ChangesWhile(() => WithZoneTool(tool, zone, () =>
            {
                Set(tool, "m_startPosition", outcome.StartPosition);
                Set(tool, "m_startDirection", outcome.GridDirection);
                Set(tool, "m_mousePosition", Ground(to));
                Call(tool, "ApplyZoning", Type.EmptyTypes);
            }));
            return outcome;
        }

        public static ZoningOutcome Fill(ItemClass.Zone zone, Vector2 at)
        {
            ZoneTool tool = Tool();
            ZoneCellUnder start = CellUnder(tool, Ground(at));
            ZoningOutcome outcome = new ZoningOutcome { Start = start, StartPosition = start.Found ? start.Position : Ground(at), Changes = new string[0] };
            if (!start.Found)
                return outcome;
            outcome.GridDirection = start.Direction;
            outcome.Changes = ChangesWhile(() => WithZoneTool(tool, zone, () =>
            {
                bool fillable = (bool)Call(tool, "CalculateFillBuffer",
                    new[] { typeof(Vector3), typeof(Vector3), typeof(ItemClass.Zone), typeof(bool), typeof(bool) },
                    start.Position, start.Direction, start.Zone, start.Occupied1, start.Occupied2);
                if (!fillable)
                    return;
                Set(tool, "m_mousePosition", start.Position);
                Set(tool, "m_mouseDirection", start.Direction);
                Set(tool, "m_validPosition", true);
                Call(tool, "ApplyFill", Type.EmptyTypes);
                Set(tool, "m_validPosition", false);
            }));
            return outcome;
        }

        private static ZoneTool Tool()
        {
            ZoneTool tool = ToolsModifierControl.GetTool<ZoneTool>();
            if (tool == null)
                throw new InvalidOperationException("the game's zoning tool is not available");
            return tool;
        }

        private static void WithZoneTool(ZoneTool tool, ItemClass.Zone zone, Action apply)
        {
            ItemClass.Zone chosenBefore = tool.m_zone;
            tool.m_zone = zone;
            Set(tool, "m_zoning", true);
            try
            {
                apply();
            }
            finally
            {
                Set(tool, "m_zoning", false);
                tool.m_zone = chosenBefore;
            }
        }

        private static ZoneCellUnder CellUnder(ZoneTool tool, Vector3 point)
        {
            NetManager networks = Singleton<NetManager>.instance;
            ushort[] close = new ushort[CloseSegmentsLimit];
            networks.GetClosestSegments(point, close, out int count);
            float distanceSquared = NearestBlockReachSquared;
            ushort block = 0;
            for (int i = 0; i < count; i++)
                networks.m_segments.m_buffer[close[i]].GetClosestZoneBlock(point, ref distanceSquared, ref block);
            if (block == 0)
                return new ZoneCellUnder();

            object[] snapped = { point, Vector3.forward, ItemClass.Zone.Unzoned, false, false, Singleton<ZoneManager>.instance.m_blocks.m_buffer[block] };
            Call(tool, "Snap", new[]
            {
                typeof(Vector3).MakeByRefType(), typeof(Vector3).MakeByRefType(), typeof(ItemClass.Zone).MakeByRefType(),
                typeof(bool).MakeByRefType(), typeof(bool).MakeByRefType(), typeof(ZoneBlock).MakeByRefType(),
            }, snapped);
            return new ZoneCellUnder
            {
                Found = true,
                Position = (Vector3)snapped[0],
                Direction = (Vector3)snapped[1],
                Zone = (ItemClass.Zone)snapped[2],
                Occupied1 = (bool)snapped[3],
                Occupied2 = (bool)snapped[4],
            };
        }

        private static string[] ChangesWhile(Action apply)
        {
            Dictionary<int, ItemClass.Zone> before = ZonedCells();
            apply();
            Dictionary<int, ItemClass.Zone> after = ZonedCells();

            Dictionary<string, int> counted = new Dictionary<string, int>();
            foreach (KeyValuePair<int, ItemClass.Zone> cell in after)
            {
                if (!before.TryGetValue(cell.Key, out ItemClass.Zone was) || was == cell.Value)
                    continue;
                string change = (int)was + Separator.ToString() + (int)cell.Value;
                counted[change] = counted.TryGetValue(change, out int sofar) ? sofar + 1 : 1;
            }
            List<string> rows = new List<string>();
            foreach (KeyValuePair<string, int> change in counted)
                rows.Add(change.Key + Separator + change.Value);
            return rows.ToArray();
        }

        private static Dictionary<int, ItemClass.Zone> ZonedCells()
        {
            ZoneManager zones = Singleton<ZoneManager>.instance;
            Dictionary<int, ItemClass.Zone> cells = new Dictionary<int, ItemClass.Zone>();
            for (int id = 1; id < zones.m_blocks.m_size; id++)
            {
                ZoneBlock block = zones.m_blocks.m_buffer[id];
                if (!CsaiZoneLookup.Exists(block))
                    continue;
                for (int along = 0; along < block.RowCount; along++)
                    for (int deep = 0; deep < CellsDeep; deep++)
                        if (CsaiZoneLookup.IsUsableCell(block, deep, along))
                            cells[id * CellSlotsPerBlock + (along << 3) + deep] = block.GetZone(deep, along);
            }
            return cells;
        }

        private static Vector3 Ground(Vector2 point)
        {
            Vector3 position = new Vector3(point.x, 0f, point.y);
            position.y = Singleton<TerrainManager>.instance.SampleRawHeightSmooth(position);
            return position;
        }

        private static void Set(ZoneTool tool, string field, object value)
        {
            typeof(ZoneTool).GetField(field, Private).SetValue(tool, value);
        }

        private static object Call(ZoneTool tool, string method, Type[] parameters, params object[] arguments)
        {
            MethodInfo found = typeof(ZoneTool).GetMethod(method, Private, null, parameters, null);
            if (found == null)
                throw new MissingMethodException(nameof(ZoneTool), method);
            return found.Invoke(tool, arguments);
        }
    }
}
