using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiBridge
    {
        public const int Port = 47800;

        private const char FieldSeparator = '\t';

        private static readonly Dictionary<string, Func<CsaiArguments, string>> Commands = new Dictionary<string, Func<CsaiArguments, string>>
        {
            { "stats", arguments => CsaiCommands.Stats() },
            { "map_tiles", arguments => CsaiCommands.MapTiles() },
            { "buy_tile", arguments => CsaiCommands.BuyTile(
                at: arguments.Point(0),
                previewOnly: arguments.Flag(2, "preview", "buy")) },
            { "network_types", arguments => CsaiCommands.NetworkTypes() },
            { "advance_time", arguments => CsaiCommands.AdvanceTime(arguments.Number(0)) },
            { "build_network", arguments => CsaiCommands.BuildNetwork(
                type: arguments.Text(0),
                from: arguments.Point(1),
                bend: string.IsNullOrEmpty(arguments.OptionalText(8)) ? (Vector2?)null : arguments.Point(8),
                to: arguments.Point(3),
                startElevation: arguments.Number(5),
                endElevation: arguments.Number(6),
                previewOnly: arguments.Flag(7, "preview", "build"),
                previewOutPath: arguments.OptionalText(10),
                previewTilt: string.IsNullOrEmpty(arguments.OptionalText(11)) ? (float?)null : arguments.Number(11),
                previewRotation: string.IsNullOrEmpty(arguments.OptionalText(12)) ? (float?)null : arguments.Number(12),
                previewPixels: string.IsNullOrEmpty(arguments.OptionalText(13)) ? 1536 : arguments.Integer(13),
                zoning: arguments.OptionalText(14)) },
            { "upgrade_network_id", arguments => CsaiCommands.UpgradeNetworkById(
                type: arguments.Text(0),
                id: arguments.Integer(1),
                wholeLine: arguments.Flag(2, "line", "segment"),
                previewOnly: arguments.Flag(3, "preview", "upgrade"),
                previewOutPath: arguments.OptionalText(4),
                previewTilt: string.IsNullOrEmpty(arguments.OptionalText(5)) ? (float?)null : arguments.Number(5),
                previewRotation: string.IsNullOrEmpty(arguments.OptionalText(6)) ? (float?)null : arguments.Number(6),
                previewPixels: string.IsNullOrEmpty(arguments.OptionalText(7)) ? 1536 : arguments.Integer(7),
                zoning: arguments.OptionalText(8)) },
            { "upgrade_network_at", arguments => CsaiCommands.UpgradeNetworkAt(
                type: arguments.Text(0),
                at: arguments.Point(1),
                layer: arguments.Choice<TargetLayer>(3),
                previewOnly: arguments.Flag(4, "preview", "upgrade"),
                previewOutPath: arguments.OptionalText(5),
                previewTilt: string.IsNullOrEmpty(arguments.OptionalText(6)) ? (float?)null : arguments.Number(6),
                previewRotation: string.IsNullOrEmpty(arguments.OptionalText(7)) ? (float?)null : arguments.Number(7),
                previewPixels: string.IsNullOrEmpty(arguments.OptionalText(8)) ? 1536 : arguments.Integer(8),
                zoning: arguments.OptionalText(9)) },
            { "reverse_road_id", arguments => CsaiCommands.ReverseRoadById(
                id: arguments.Integer(0),
                wholeLine: arguments.Flag(1, "line", "segment")) },
            { "reverse_road_at", arguments => CsaiCommands.ReverseRoadAt(
                at: arguments.Point(0),
                layer: arguments.Choice<TargetLayer>(2)) },
            { "find_networks", arguments => CsaiCommands.FindNetworks(new AreaOnGround
                {
                    CentreX = arguments.Number(0),
                    CentreZ = arguments.Number(1),
                    Width = arguments.Number(2),
                }) },
            { "look", arguments => CsaiCommands.Look(
                new CameraView
                {
                    TargetX = arguments.Number(0),
                    TargetZ = arguments.Number(1),
                    Width = arguments.Number(2),
                    Rotation = arguments.Number(3),
                    Tilt = arguments.Number(4),
                },
                pixels: (int)arguments.Number(5),
                path: arguments.Text(6),
                overlayName: arguments.Text(7),
                tabName: arguments.OptionalText(8),
                targetKind: arguments.OptionalText(9),
                targetA: arguments.OptionalText(10),
                targetB: arguments.OptionalText(11)) },
            { "zone_types", arguments => CsaiCommands.ZoneTypes() },
            { "info_views", arguments => CsaiCommands.InfoViews() },
            { "info_view", arguments => CsaiCommands.InfoView(arguments.Text(0), arguments.OptionalText(1) == "guide") },
            { "info_view_legend", arguments => CsaiCommands.InfoViewLegend(arguments.Text(0), arguments.OptionalText(1)) },
            { "demand", arguments => CsaiCommands.Demand() },
            { "economy", arguments => CsaiCommands.Economy(arguments.Flag(0, "details", "overview")) },
            { "set_tax", arguments => CsaiCommands.SetTax(arguments.Text(0), arguments.Integer(1)) },
            { "set_budget", arguments => CsaiCommands.SetBudget(arguments.Text(0), arguments.Integer(1)) },
            { "loan", arguments => CsaiCommands.Loan(arguments.Flag(0, "take", "repay"), arguments.Text(1)) },
            { "zone_blocks", arguments => CsaiCommands.ZoneBlocks(new AreaOnGround
                {
                    CentreX = arguments.Number(0),
                    CentreZ = arguments.Number(1),
                    Width = arguments.Number(2),
                }) },
            { "zone", arguments => CsaiCommands.Zone(
                type: arguments.Text(0),
                from: arguments.Point(1),
                to: arguments.Point(3),
                fill: arguments.Flag(5, "fill", "rectangle")) },
            { "problems", arguments => CsaiCommands.Problems() },
            { "building_types", arguments => CsaiCommands.BuildingTypes() },
            { "list_buildings", arguments => CsaiCommands.ListBuildings(
                zoned: arguments.Flag(0, "zoned", "service"),
                hasArea: arguments.Flag(1, "area", "all"),
                area: new AreaOnGround
                {
                    CentreX = string.IsNullOrEmpty(arguments.OptionalText(2)) ? 0f : arguments.Number(2),
                    CentreZ = string.IsNullOrEmpty(arguments.OptionalText(3)) ? 0f : arguments.Number(3),
                    Width = string.IsNullOrEmpty(arguments.OptionalText(4)) ? 0f : arguments.Number(4),
                },
                serviceFilter: arguments.OptionalText(5),
                typeFilter: arguments.OptionalText(6)) },
            { "place_building", arguments => CsaiCommands.PlaceBuilding(
                type: arguments.Text(0),
                at: arguments.Point(1),
                rotation: arguments.Text(3) == "auto" ? (float?)null : arguments.Number(3),
                previewOnly: arguments.Flag(4, "preview", "build")) },
            { "bulldoze_at", arguments => CsaiCommands.BulldozeAt(
                at: arguments.Point(0),
                layer: arguments.Choice<TargetLayer>(2),
                previewOnly: arguments.Flag(3, "preview", "bulldoze")) },
            { "bulldoze_segment", arguments => CsaiCommands.BulldozeSegment(
                id: arguments.Integer(0),
                previewOnly: arguments.Flag(1, "preview", "bulldoze")) },
            { "bulldoze_building", arguments => CsaiCommands.BulldozeBuilding(
                id: arguments.Integer(0),
                previewOnly: arguments.Flag(1, "preview", "bulldoze")) },
            { "inspect_at", arguments => CsaiCommands.InspectAt(
                at: arguments.Point(0),
                layer: arguments.Choice<TargetLayer>(2)) },
            { "inspect_segment", arguments => CsaiCommands.InspectSegment(
                id: arguments.Integer(0)) },
            { "inspect_building", arguments => CsaiCommands.InspectBuilding(
                id: arguments.Integer(0)) },
            { "inspect_junction", arguments => CsaiCommands.InspectJunction(
                id: arguments.Integer(0)) },
            { "transit_lines", arguments => CsaiCommands.TransitLines(
                modeFilter: arguments.OptionalText(0)) },
            { "inspect_line", arguments => CsaiCommands.InspectLine(
                id: arguments.Integer(0)) },
            { "create_transit_line", arguments => CsaiCommands.CreateTransitLine(
                mode: arguments.Text(0),
                stopsEncoded: arguments.Text(1),
                name: arguments.OptionalText(2),
                color: arguments.OptionalText(3),
                budgetPct: string.IsNullOrEmpty(arguments.OptionalText(4)) ? (int?)null : arguments.Integer(4),
                schedule: arguments.OptionalText(5),
                previewOnly: arguments.Flag(6, "preview", "create")) },
            { "set_transit_line", arguments => CsaiCommands.SetTransitLine(
                lineId: arguments.Integer(0),
                name: arguments.OptionalText(1),
                color: arguments.OptionalText(2),
                budgetPct: string.IsNullOrEmpty(arguments.OptionalText(3)) ? (int?)null : arguments.Integer(3),
                schedule: arguments.OptionalText(4),
                stopAction: arguments.OptionalText(5),
                stopIndex: string.IsNullOrEmpty(arguments.OptionalText(6)) ? -1 : arguments.Integer(6),
                stopPoint: string.IsNullOrEmpty(arguments.OptionalText(7)) ? (Vector2?)null : arguments.Point(7)) },
            { "delete_transit_line", arguments => CsaiCommands.DeleteTransitLine(
                lineId: arguments.Integer(0)) },
            { "set_junction_lights", arguments => CsaiCommands.SetJunctionLights(
                junctionId: arguments.Integer(0),
                turnOn: arguments.Flag(1, "on", "off")) },
            { "set_junction_stop_sign", arguments => CsaiCommands.SetJunctionStopSign(
                junctionId: arguments.Integer(0),
                segmentId: arguments.Integer(1),
                turnOn: arguments.Flag(2, "on", "off")) },
            { "priority_road_id", arguments => CsaiCommands.PriorityRoadById(
                segmentId: arguments.Integer(0),
                enable: arguments.Flag(1, "on", "off")) },
            { "priority_road_at", arguments => CsaiCommands.PriorityRoadAt(
                at: arguments.Point(0),
                layer: arguments.Choice<TargetLayer>(2),
                enable: arguments.Flag(3, "on", "off")) },
            { "switch_building_id", arguments => CsaiCommands.SwitchBuildingById(
                id: arguments.Integer(0),
                turnOn: arguments.Flag(1, "on", "off")) },
            { "switch_building_at", arguments => CsaiCommands.SwitchBuildingAt(
                at: arguments.Point(0),
                turnOn: arguments.Flag(2, "on", "off")) },
            { "empty_building_id", arguments => CsaiCommands.EmptyBuildingById(
                id: arguments.Integer(0),
                start: arguments.Flag(1, "start", "stop")) },
            { "empty_building_at", arguments => CsaiCommands.EmptyBuildingAt(
                at: arguments.Point(0),
                start: arguments.Flag(2, "start", "stop")) },
            { "relocate_building_id", arguments => CsaiCommands.RelocateBuildingById(
                id: arguments.Integer(0),
                to: arguments.Point(1),
                rotation: arguments.Text(3) == "auto" ? (float?)null : arguments.Number(3),
                previewOnly: arguments.Flag(4, "preview", "relocate")) },
            { "relocate_building_from", arguments => CsaiCommands.RelocateBuildingFrom(
                from: arguments.Point(0),
                to: arguments.Point(2),
                rotation: arguments.Text(4) == "auto" ? (float?)null : arguments.Number(4),
                previewOnly: arguments.Flag(5, "preview", "relocate")) },
            { "allow_intercity_trains_id", arguments => CsaiCommands.AllowIntercityTrainsById(
                id: arguments.Integer(0),
                allow: arguments.Flag(1, "on", "off")) },
            { "allow_intercity_trains_at", arguments => CsaiCommands.AllowIntercityTrainsAt(
                at: arguments.Point(0),
                allow: arguments.Flag(2, "on", "off")) },
            { "districts", arguments => CsaiCommands.Districts() },
            { "inspect_district", arguments => CsaiCommands.InspectDistrict(
                districtRef: arguments.Text(0)) },
            { "paint_district", arguments => CsaiCommands.PaintDistrict(
                shape: arguments.Text(0),
                start: arguments.Point(1),
                end: string.IsNullOrEmpty(arguments.OptionalText(3)) ? (Vector2?)null : arguments.Point(3),
                radius: string.IsNullOrEmpty(arguments.OptionalText(5)) ? 0f : arguments.Number(5),
                districtRef: arguments.OptionalText(6),
                customName: arguments.OptionalText(7),
                overwrite: arguments.Flag(8, "overwrite", "preserve"),
                previewOnly: arguments.Flag(9, "preview", "paint")) },
            { "erase_district", arguments => CsaiCommands.EraseDistrict(
                mode: arguments.Text(0),
                districtRef: arguments.OptionalText(1),
                start: string.IsNullOrEmpty(arguments.OptionalText(2)) ? (Vector2?)null : arguments.Point(2),
                end: string.IsNullOrEmpty(arguments.OptionalText(4)) ? (Vector2?)null : arguments.Point(4),
                radius: string.IsNullOrEmpty(arguments.OptionalText(6)) ? 0f : arguments.Number(6),
                previewOnly: arguments.Flag(7, "preview", "erase")) },
            { "rename_district", arguments => CsaiCommands.RenameDistrict(
                districtRef: arguments.Text(0),
                newName: arguments.Text(1)) },
            { "policies", arguments => CsaiCommands.Policies(
                districtRef: arguments.OptionalText(0),
                categoryFilter: arguments.OptionalText(1)) },
            { "set_policy", arguments => CsaiCommands.SetPolicy(
                policyName: arguments.Text(0),
                enable: arguments.Flag(1, "on", "off"),
                districtRef: arguments.OptionalText(2)) },
            { "set_specialization", arguments => CsaiCommands.SetSpecialization(
                specName: arguments.Text(0),
                districtRef: arguments.Text(1)) },
            { "terrain", arguments => CsaiCommands.InspectTerrain(
                mode: arguments.Text(0),
                a: arguments.Point(1),
                b: string.IsNullOrEmpty(arguments.OptionalText(3)) ? (Vector2?)null : arguments.Point(3),
                width: string.IsNullOrEmpty(arguments.OptionalText(5)) ? 0f : arguments.Number(5)) },
            { "terraform", arguments => CsaiCommands.Terraform(
                mode: arguments.Text(0),
                shape: arguments.OptionalText(1),
                start: string.IsNullOrEmpty(arguments.OptionalText(2)) ? (Vector2?)null : arguments.Point(2),
                end: string.IsNullOrEmpty(arguments.OptionalText(4)) ? (Vector2?)null : arguments.Point(4),
                radius: string.IsNullOrEmpty(arguments.OptionalText(6)) ? 0f : arguments.Number(6),
                heightOrDelta: string.IsNullOrEmpty(arguments.OptionalText(7)) ? (float?)null : arguments.Number(7),
                endHeight: string.IsNullOrEmpty(arguments.OptionalText(8)) ? (float?)null : arguments.Number(8),
                force: arguments.Flag(9, "force", "safe"),
                previewOnly: arguments.Flag(10, "preview", "apply")) },
            { "tree_types", arguments => CsaiCommands.TreeTypes() },
            { "plant_trees", arguments => CsaiCommands.PlantTrees(
                treeType: arguments.OptionalText(0),
                shape: arguments.Text(1),
                start: arguments.Point(2),
                end: string.IsNullOrEmpty(arguments.OptionalText(4)) ? (Vector2?)null : arguments.Point(4),
                radius: string.IsNullOrEmpty(arguments.OptionalText(6)) ? 0f : arguments.Number(6),
                spacing: string.IsNullOrEmpty(arguments.OptionalText(7)) ? 0f : arguments.Number(7),
                previewOnly: arguments.Flag(8, "preview", "plant")) },
            { "remove_trees", arguments => CsaiCommands.RemoveTrees(
                shape: arguments.Text(0),
                start: arguments.Point(1),
                end: string.IsNullOrEmpty(arguments.OptionalText(3)) ? (Vector2?)null : arguments.Point(3),
                radius: string.IsNullOrEmpty(arguments.OptionalText(5)) ? 0f : arguments.Number(5),
                treeTypeFilter: arguments.OptionalText(6),
                previewOnly: arguments.Flag(7, "preview", "remove")) },
            { "history", arguments => CsaiCommands.History(
                metricsCsv: arguments.OptionalText(0),
                points: string.IsNullOrEmpty(arguments.OptionalText(1)) ? 16 : arguments.Integer(1)) },
            { "city_bounds", arguments => CsaiCinema.CityBounds() },
            { "telemetry", arguments => CsaiTelemetry.SnapshotJson(arguments.OptionalText(0)) },
            { "telemetry_drain", arguments => CsaiTelemetry.DrainSamplesJson() },
            { "list_builtin_mods", _ => CsaiSaves.ListBuiltinMods() },
            { "set_builtin_mod", arguments => CsaiSaves.SetBuiltinMod(
                modName: arguments.Text(0),
                enabled: arguments.Flag(1, "on", "off")) },
            { "set_disable_despawning", arguments =>
                {
                    bool enabled = arguments.Flag(0, "on", "off");
                    bool prev = CsaiClock.DisableDespawning;
                    CsaiClock.DisableDespawning = enabled;
                    return CsaiJson.Ok("previous", prev, "enabled", CsaiClock.DisableDespawning, "blocked_vehicles", CsaiClock.LastBlockedVehicles);
                } },
            { "get_disable_despawning", _ => CsaiJson.Ok("enabled", CsaiClock.DisableDespawning, "blocked_vehicles", CsaiClock.LastBlockedVehicles) },
            { "list_saves", arguments => CsaiSaves.ListSaves() },
            { "save_city", arguments => CsaiSaves.SaveCity(
                rawName: arguments.Text(0),
                overwrite: arguments.OptionalText(1) == "overwrite") },
            { "load_save", arguments => CsaiSaves.LoadSave(arguments.Text(0)) },
            { "list_maps", _ => CsaiSaves.ListMaps() },
            { "new_game", arguments => CsaiSaves.NewGame(
                rawMapName: arguments.Text(0),
                rawCityName: arguments.OptionalText(1)) },
            { "cinema_shot", arguments => CsaiCinema.CinemaShot(
                new CameraView
                {
                    TargetX = arguments.Number(0),
                    TargetZ = arguments.Number(1),
                    Width = arguments.Number(2),
                    Rotation = arguments.Number(3),
                    Tilt = arguments.Number(4),
                },
                widthPx: arguments.Integer(5),
                heightPx: arguments.Integer(6),
                path: arguments.Text(7),
                jpgQuality: string.IsNullOrEmpty(arguments.OptionalText(8)) ? 90 : arguments.Integer(8),
                overlayName: arguments.OptionalText(9)) },
            { "cinema_tour", arguments => CsaiCinema.CinemaTour(
                framesDir: arguments.Text(0),
                widthPx: arguments.Integer(1),
                heightPx: arguments.Integer(2),
                fps: arguments.Integer(3),
                durationSeconds: arguments.Number(4),
                liveTraffic: arguments.Flag(5, "live", "paused"),
                waypointsSpec: arguments.Text(6),
                overlayName: arguments.OptionalText(7)) },
        };

        private const int PortAttempts = 25;
        private const int PortRetryDelayMs = 200;

        private static TcpListener s_listener;

        public static void Start()
        {
            if (s_listener != null)
                return;
            TcpListener listener = new TcpListener(IPAddress.Loopback, Port);
            s_listener = listener;
            new Thread(() =>
            {
                if (ListenOnceThePortIsFree(listener))
                    AnswerRequestsUntilStopped(listener);
            }) { IsBackground = true, Name = "CSAI bridge" }.Start();
        }

        private static bool ListenOnceThePortIsFree(TcpListener listener)
        {
            for (int attempt = 1; s_listener == listener; attempt++)
            {
                try
                {
                    listener.Start();
                    Debug.Log($"[CSAI] bridge listening on 127.0.0.1:{Port}");
                    return true;
                }
                catch (SocketException) when (attempt < PortAttempts)
                {
                    Thread.Sleep(PortRetryDelayMs);
                }
                catch (SocketException e)
                {
                    Debug.LogError($"[CSAI] port {Port} stayed busy: {e.Message}");
                    return false;
                }
            }
            return false;
        }

        public static void Stop()
        {
            if (s_listener == null)
                return;
            s_listener.Stop();
            s_listener = null;
            Debug.Log("[CSAI] bridge stopped");
        }

        private static void AnswerRequestsUntilStopped(TcpListener listener)
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (Exception e) when (e is SocketException || e is ObjectDisposedException)
                {
                    return;
                }

                try
                {
                    Answer(client.GetStream());
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
                finally
                {
                    client.Close();
                }
            }
        }

        private static void Answer(NetworkStream stream)
        {
            string request = new StreamReader(stream, Encoding.UTF8).ReadLine() ?? "";
            StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(Reply(request) + "\n");
            writer.Flush();
        }

        private static string Reply(string request)
        {
            string[] fields = request.Split(FieldSeparator);
            string command = fields[0];
            CsaiArguments arguments = new CsaiArguments(fields.Skip(1).ToArray());

            if (!Commands.TryGetValue(command, out Func<CsaiArguments, string> run))
                return CsaiJson.Error($"unknown command '{command}'");
            try
            {
                return run(arguments);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return CsaiJson.Error(e.Message);
            }
        }
    }
}
