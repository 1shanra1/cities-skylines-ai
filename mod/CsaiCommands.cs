using System;
using System.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiCommands
    {
        public static string Stats()
        {
            return CsaiSimulationThread.Run(() =>
            {
                uint frame = CsaiClock.CurrentFrame;
                return CsaiJson.Ok(
                    "frame", frame,
                    "date", DateAt(frame),
                    "paused", CsaiClock.IsPaused,
                    "population", CsaiCity.Population,
                    "money_cents", CsaiCity.MoneyInCents);
            });
        }

        public static string AdvanceTime(double days)
        {
            if (days <= 0)
                return CsaiJson.Error("days must be greater than 0");

            ClockRun run = CsaiClock.Run(CsaiClock.FramesIn(days));
            if (!run.Completed)
                return CsaiJson.Error(StallReason(), "frames_run", run.FramesRun);
            return CsaiJson.Ok(
                "frames_run", run.FramesRun,
                "start_date", DateAt(run.StartFrame),
                "end_date", DateAt(run.EndFrame));
        }

        public static string BuildNetwork(string type, Vector2 from, Vector2 to, bool previewOnly)
        {
            return CsaiSimulationThread.Run(() =>
            {
                StraightNetwork network = CsaiNetworkBuilder.PlanStraight(CsaiNetworks.Find(type), from, to);
                NetworkOutcome outcome = previewOnly ? CsaiNetworkBuilder.Preview(network) : CsaiNetworkBuilder.Build(network);
                return CsaiJson.Ok(
                    "type", network.Info.GetLocalizedTitle(),
                    "built", !previewOnly && outcome.Succeeded,
                    "errors", outcome.Errors,
                    "cost_cents", outcome.CostCents,
                    "start_x", (double)network.Start.m_position.x,
                    "start_z", (double)network.Start.m_position.z,
                    "start", CsaiNetworkBuilder.DescribeEnd(network.Start),
                    "start_junction", outcome.StartJunction,
                    "end_x", (double)network.End.m_position.x,
                    "end_z", (double)network.End.m_position.z,
                    "end", CsaiNetworkBuilder.DescribeEnd(network.End),
                    "end_junction", outcome.EndJunction);
            });
        }

        public static string MapTiles()
        {
            return CsaiSimulationThread.Run(() => CsaiJson.Ok(
                "tiles_per_side", CsaiMapTiles.TilesPerSide,
                "most_you_can_own", CsaiMapTiles.MostTilesYouCanOwn,
                "states", CsaiMapTiles.States()));
        }

        public static string NetworkTypes()
        {
            return CsaiSimulationThread.Run(() => CsaiJson.Ok(
                "unlocked", CsaiNetworks.UnlockedTitles(),
                "locked", CsaiNetworks.LockedWithRequirements()));
        }

        public static string FindNetworks(AreaOnGround area)
        {
            if (area.Width <= 0)
                return CsaiJson.Error("width must be greater than 0");
            return CsaiSimulationThread.Run(() =>
            {
                NetworkRows rows = CsaiNetworkLookup.InArea(area);
                return CsaiJson.Ok("segments", rows.Segments, "junctions", rows.Junctions);
            });
        }

        public static string Look(CameraView view, int pixels, string path)
        {
            if (view.Width <= 0)
                return CsaiJson.Error("width must be greater than 0");
            if (view.Tilt <= 0 || view.Tilt > 90)
                return CsaiJson.Error("tilt must be above 0 and at most 90 degrees");
            CsaiMainThread.RunOverFrames(CsaiScreenshot.Capture(view, pixels, path));
            return CsaiJson.Ok("path", path, "pixels", pixels);
        }

        public static string ZoneTypes()
        {
            return CsaiSimulationThread.Run(() => CsaiJson.Ok("types", CsaiZoneTypes.Rows()));
        }

        public static string ZoneBlocks(AreaOnGround area)
        {
            if (area.Width <= 0)
                return CsaiJson.Error("width must be greater than 0");
            return CsaiSimulationThread.Run(() => CsaiJson.Ok("blocks", CsaiZoneLookup.BlocksNear(area)));
        }

        public static string Zone(string type, Vector2 from, Vector2 to, bool fill)
        {
            return CsaiSimulationThread.Run(() =>
            {
                ItemClass.Zone zone = CsaiZoneTypes.Find(type);
                ZoningOutcome outcome = fill ? CsaiZoning.Fill(zone, from) : CsaiZoning.Rectangle(zone, from, to);
                return CsaiJson.Ok(
                    "type", CsaiZoneTypes.TitleOf(zone),
                    "on_cell", outcome.Start.Found,
                    "start_x", (double)outcome.StartPosition.x,
                    "start_z", (double)outcome.StartPosition.z,
                    "grid_x", (double)outcome.GridDirection.x,
                    "grid_z", (double)outcome.GridDirection.z,
                    "changes", outcome.Changes);
            });
        }

        private static string StallReason()
        {
            return CsaiClock.IsHeldByPopUp
                ? "a pop-up is holding the game paused"
                : "the simulation stopped advancing";
        }

        private static string DateAt(uint frame)
        {
            return CsaiClock.DateAt(frame).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
    }
}
