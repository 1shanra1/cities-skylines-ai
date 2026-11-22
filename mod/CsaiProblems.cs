using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
using ColossalFramework.Globalization;

namespace CitiesSkylinesAI
{
    public static class CsaiProblems
    {
        private static readonly PositionData<Notification.Problem1>[] Problems1 = Utils.GetOrderedEnumData<Notification.Problem1>("Text");
        private static readonly PositionData<Notification.Problem2>[] Problems2 = Utils.GetOrderedEnumData<Notification.Problem2>("Text");

        public static string[] All()
        {
            List<string> rows = new List<string>();
            AddBuildings(rows);
            AddRoads(rows);
            AddJunctions(rows);
            return rows.ToArray();
        }

        public static string[] ForBuilding(ushort id)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            Building building = buildings.m_buildings.m_buffer[id];
            Notification.ProblemStruct problems = building.m_problems;
            if ((building.m_flags & Building.Flags.Abandoned) != 0)
                problems |= Notification.Problem1.FatalProblem;
            return ShortRows(problems, building.Info);
        }

        public static string[] ForSegment(ushort id)
        {
            NetSegment segment = Singleton<NetManager>.instance.m_segments.m_buffer[id];
            return ShortRows(segment.m_problems, null);
        }

        public static string[] ForJunction(ushort id)
        {
            NetNode node = Singleton<NetManager>.instance.m_nodes.m_buffer[id];
            return ShortRows(node.m_problems, null);
        }

        private static string[] ShortRows(Notification.ProblemStruct problems, BuildingInfo info)
        {
            List<string> rows = new List<string>();
            foreach (string[] problem in Described(problems, info))
                rows.Add(problem[0] + CsaiBridgeFormat.Separator + problem[1].Replace("\n", " "));
            return rows.ToArray();
        }

        private static void AddBuildings(List<string> rows)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            for (int id = 1; id < buildings.m_buildings.m_size; id++)
            {
                Building building = buildings.m_buildings.m_buffer[id];
                if ((building.m_flags & Building.Flags.Created) == 0 || building.Info == null)
                    continue;
                Notification.ProblemStruct problems = building.m_problems;
                if ((building.m_flags & Building.Flags.Abandoned) != 0)
                    problems |= Notification.Problem1.FatalProblem;
                foreach (string[] problem in Described(problems, building.Info))
                    rows.Add(Row("building", id, buildings.GetBuildingName((ushort)id, InstanceID.Empty), building.m_position.x, building.m_position.z, StreetOf(building.m_accessSegment), problem));
            }
        }

        private static void AddRoads(List<string> rows)
        {
            NetManager networks = Singleton<NetManager>.instance;
            for (int id = 1; id < networks.m_segments.m_size; id++)
            {
                NetSegment segment = networks.m_segments.m_buffer[id];
                if ((segment.m_flags & NetSegment.Flags.Created) == 0 || segment.Info == null)
                    continue;
                foreach (string[] problem in Described(segment.m_problems, null))
                    rows.Add(Row("segment", id, CsaiNetworkNames.Of(segment.Info), segment.m_middlePosition.x, segment.m_middlePosition.z, StreetOf((ushort)id), problem));
            }
        }

        private static void AddJunctions(List<string> rows)
        {
            NetManager networks = Singleton<NetManager>.instance;
            for (int id = 1; id < networks.m_nodes.m_size; id++)
            {
                NetNode node = networks.m_nodes.m_buffer[id];
                if ((node.m_flags & NetNode.Flags.Created) == 0 || node.Info == null)
                    continue;
                foreach (string[] problem in Described(node.m_problems, null))
                {
                    string location = node.m_transportLine != 0
                        ? $"{Singleton<TransportManager>.instance.GetLineName(node.m_transportLine)} (line {node.m_transportLine})"
                        : StreetOf(node.GetSegment(0));
                    rows.Add(Row("junction", id, CsaiNetworkNames.Of(node.Info), node.m_position.x, node.m_position.z, location, problem));
                }
            }
        }

        private static IEnumerable<string[]> Described(Notification.ProblemStruct problems, BuildingInfo info)
        {
            if (problems.IsNone)
                yield break;
            string severity = Severity(problems);
            foreach (PositionData<Notification.Problem1> problem in Problems1)
                if ((problems & problem.enumValue).IsNotNone)
                    yield return new[] { severity, GameText(severity, problem.enumName, info) };
            foreach (PositionData<Notification.Problem2> problem in Problems2)
                if ((problems & problem.enumValue).IsNotNone)
                    yield return new[] { severity, GameText(severity, problem.enumName, info) };
        }

        private static string Severity(Notification.ProblemStruct problems)
        {
            if ((problems & Notification.Problem1.FatalProblem).IsNotNone)
                return "fatal";
            return (problems & Notification.Problem1.MajorProblem).IsNotNone ? "major" : "normal";
        }

        private static string GameText(string severity, string problem, BuildingInfo info)
        {
            string table = "NOTIFICATION_" + severity.ToUpperInvariant();
            if (info != null && info.m_placementStyle == ItemClass.Placement.Manual && Locale.Exists(table + "_PLAYER", problem))
                return Locale.Get(table + "_PLAYER", problem);
            return Locale.Exists(table, problem) ? Locale.Get(table, problem) : problem;
        }

        private static string StreetOf(ushort segment)
        {
            return segment == 0 ? "" : Singleton<NetManager>.instance.GetSegmentName(segment) ?? "";
        }

        private static string Row(string kind, int id, string name, float x, float z, string street, string[] problem)
        {
            return string.Join(CsaiBridgeFormat.Separator.ToString(), new[]
            {
                kind,
                id.ToString(),
                name,
                x.ToString("0.0", CultureInfo.InvariantCulture),
                z.ToString("0.0", CultureInfo.InvariantCulture),
                street,
                problem[0],
                problem[1].Replace("\n", " "),
            });
        }
    }
}
