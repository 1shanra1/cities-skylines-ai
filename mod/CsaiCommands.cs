using System;
using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
using ColossalFramework.Math;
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
                    "money_cents", CsaiCity.MoneyInCents,
                    "cash_delta_cents", CsaiCity.CashDeltaInCents);
            });
        }

        public static string AdvanceTime(double days)
        {
            if (days <= 0)
                return CsaiJson.Error("days must be greater than 0");

            HashSet<MilestoneInfo> passedBefore = CsaiSimulationThread.Run(CsaiPopUps.PassedMilestones);
            ClockRun run = CsaiClock.Run(CsaiClock.FramesIn(days));
            string[] milestones = CsaiSimulationThread.Run(() => CsaiPopUps.NewlyPassed(passedBefore));
            if (run.BailoutOffered)
            {
                return CsaiSimulationThread.Run(() => CsaiJson.Ok(
                    "bailout", true,
                    "frames_run", run.FramesRun,
                    "start_date", DateAt(run.StartFrame),
                    "end_date", DateAt(run.EndFrame),
                    "population", CsaiCity.Population,
                    "money_cents", CsaiCity.MoneyInCents,
                    "milestones", milestones,
                    "milestone_popups_closed", run.PopUpsClosed));
            }
            if (!run.Completed)
                return CsaiJson.Error(StallReason(), "frames_run", run.FramesRun, "milestones", milestones, "milestone_popups_closed", run.PopUpsClosed);
            return CsaiJson.Ok(
                "bailout", false,
                "frames_run", run.FramesRun,
                "start_date", DateAt(run.StartFrame),
                "end_date", DateAt(run.EndFrame),
                "milestones", milestones,
                "milestone_popups_closed", run.PopUpsClosed);
        }

        public static string BuildNetwork(
            string type,
            Vector2 from,
            Vector2? bend,
            Vector2 to,
            float startElevation,
            float endElevation,
            bool previewOnly,
            string previewOutPath = "",
            float? previewTilt = null,
            float? previewRotation = null,
            int previewPixels = 1536,
            string zoning = "")
        {
            bool captureImage = !string.IsNullOrEmpty(previewOutPath);
            if (captureImage && !previewOnly)
                return CsaiJson.Error("--out can only be used with --preview");
            if (previewTilt.HasValue && (previewTilt.Value <= 0f || previewTilt.Value > 90f))
                return CsaiJson.Error("tilt must be above 0 and at most 90 degrees");
            if (captureImage && previewPixels <= 0)
                return CsaiJson.Error("pixels must be greater than 0");

            NetworkPlan network = default;
            NetworkOutcome outcome = default;
            CsaiSimulationThread.Run(() =>
            {
                network = CsaiNetworkBuilder.Plan(CsaiNetworks.Find(type), from, bend, to, startElevation, endElevation, zoning);
                outcome = previewOnly ? CsaiNetworkBuilder.Preview(network) : CsaiNetworkBuilder.Build(network);
                return 0;
            });

            CameraView previewView = default;
            string previewInfoMode = "";
            if (captureImage)
            {
                previewView = FrameNetworkPreview(network, previewTilt, previewRotation);
                previewInfoMode = previewView.InfoMode == InfoManager.InfoMode.None ? "" : previewView.InfoMode.ToString();
                CsaiPreviewOverlay.Show(NetworkPreviewSpec.From(network, !outcome.Succeeded));
                try
                {
                    CsaiMainThread.RunOverFrames(CsaiScreenshot.Capture(previewView, previewPixels, previewOutPath));
                }
                finally
                {
                    CsaiPreviewOverlay.Clear();
                    CsaiSimulationThread.Run(() =>
                    {
                        ToolController controller = Singleton<ToolManager>.instance.m_properties;
                        if (controller != null)
                            controller.ClearColliding();
                        return 0;
                    });
                }
            }

            return CsaiJson.Ok(
                "type", network.Info.GetLocalizedTitle(),
                "curved", network.Curved,
                "built", !previewOnly && outcome.Succeeded,
                "errors", outcome.Errors,
                "cost_cents", outcome.CostCents,
                "estimate", outcome.Estimate ?? "",
                "zoning", string.IsNullOrEmpty(zoning) ? "" : CsaiNetworkBuilder.ZoneLabel(network.ZoneGridFlags),
                "levels", outcome.Levels,
                "start_x", (double)network.Start.m_position.x,
                "start_z", (double)network.Start.m_position.z,
                "start_elevation", (double)network.Start.m_elevation,
                "start", CsaiNetworkBuilder.DescribeEnd(network.Start),
                "start_junction", outcome.StartJunction,
                "bend_x", (double)network.Middle.m_position.x,
                "bend_z", (double)network.Middle.m_position.z,
                "end_x", (double)network.End.m_position.x,
                "end_z", (double)network.End.m_position.z,
                "end_elevation", (double)network.End.m_elevation,
                "end", CsaiNetworkBuilder.DescribeEnd(network.End),
                "end_junction", outcome.EndJunction,
                "collisions", outcome.Collisions,
                "preview_path", captureImage ? previewOutPath : "",
                "preview_pixels", captureImage ? previewPixels : 0,
                "preview_centre_x", captureImage ? (double)previewView.TargetX : 0.0,
                "preview_centre_z", captureImage ? (double)previewView.TargetZ : 0.0,
                "preview_width", captureImage ? (double)previewView.Width : 0.0,
                "preview_tilt", captureImage ? (double)previewView.Tilt : 0.0,
                "preview_rotation", captureImage ? (double)previewView.Rotation : 0.0,
                "preview_info_mode", previewInfoMode);
        }

        private static CameraView FrameNetworkPreview(NetworkPlan network, float? tiltOverride, float? rotationOverride)
        {
            Vector3 start = network.Start.m_position;
            Vector3 end = network.End.m_position;
            float minX = Mathf.Min(start.x, end.x);
            float maxX = Mathf.Max(start.x, end.x);
            float minZ = Mathf.Min(start.z, end.z);
            float maxZ = Mathf.Max(start.z, end.z);

            if (network.Curved)
            {
                Bezier3 bezier = default;
                bezier.a = start;
                bezier.d = end;
                NetSegment.CalculateMiddlePoints(bezier.a, network.Middle.m_direction, bezier.d, -network.End.m_direction, true, true, out bezier.b, out bezier.c);
                foreach (float t in new[] { 0.25f, 0.5f, 0.75f })
                {
                    Vector3 sample = bezier.Position(t);
                    minX = Mathf.Min(minX, sample.x);
                    maxX = Mathf.Max(maxX, sample.x);
                    minZ = Mathf.Min(minZ, sample.z);
                    maxZ = Mathf.Max(maxZ, sample.z);
                }
            }

            float minElev = Mathf.Min(network.Start.m_elevation, network.End.m_elevation);
            float maxAbsElev = Mathf.Max(Mathf.Abs(network.Start.m_elevation), Mathf.Abs(network.End.m_elevation));
            bool hasElevation = maxAbsElev > 0.5f;

            float tilt = tiltOverride ?? (hasElevation ? 40f : 90f);
            float rotation;
            if (rotationOverride.HasValue)
            {
                rotation = rotationOverride.Value;
            }
            else if (hasElevation)
            {
                float dx = end.x - start.x;
                float dz = end.z - start.z;
                float vx = -dz;
                float vz = dx;
                if (vz < 0f || (Mathf.Abs(vz) < 1e-3f && vx < 0f))
                {
                    vx = -vx;
                    vz = -vz;
                }
                rotation = (Mathf.Atan2(vx, vz) * Mathf.Rad2Deg + 360f) % 360f;
            }
            else
            {
                rotation = 0f;
            }

            float span = Mathf.Max(maxX - minX, maxZ - minZ);
            float width = hasElevation
                ? Mathf.Max(150f, span * 1.35f + maxAbsElev * 2.0f)
                : Mathf.Max(160f, span * 1.55f);

            network.Info.m_netAI.GetPlacementInfoMode(out InfoManager.InfoMode mode, out InfoManager.SubInfoMode subMode, minElev);

            return new CameraView
            {
                TargetX = (minX + maxX) * 0.5f,
                TargetZ = (minZ + maxZ) * 0.5f,
                Width = width,
                Rotation = rotation,
                Tilt = tilt,
                InfoMode = mode,
                InfoSubMode = subMode,
            };
        }

        public static string UpgradeNetworkById(
            string type,
            int id,
            bool wholeLine,
            bool previewOnly,
            string previewOutPath = "",
            float? previewTilt = null,
            float? previewRotation = null,
            int previewPixels = 1536,
            string zoning = "")
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false);
            return RunUpgradeNetwork(
                type,
                targetInfo => CsaiNetworkUpgrader.PlanById(targetInfo, (ushort)id, wholeLine, zoning),
                previewOnly,
                previewOutPath,
                previewTilt,
                previewRotation,
                previewPixels);
        }

        public static string UpgradeNetworkAt(
            string type,
            Vector2 at,
            TargetLayer layer,
            bool previewOnly,
            string previewOutPath = "",
            float? previewTilt = null,
            float? previewRotation = null,
            int previewPixels = 1536,
            string zoning = "")
        {
            return RunUpgradeNetwork(
                type,
                targetInfo => CsaiNetworkUpgrader.PlanAt(targetInfo, at, layer, zoning),
                previewOnly,
                previewOutPath,
                previewTilt,
                previewRotation,
                previewPixels);
        }

        private static string RunUpgradeNetwork(
            string type,
            Func<NetInfo, UpgradePlan> planFactory,
            bool previewOnly,
            string previewOutPath,
            float? previewTilt,
            float? previewRotation,
            int previewPixels)
        {
            bool captureImage = !string.IsNullOrEmpty(previewOutPath);
            if (captureImage && !previewOnly)
                return CsaiJson.Error("--out can only be used with --preview");
            if (previewTilt.HasValue && (previewTilt.Value <= 0f || previewTilt.Value > 90f))
                return CsaiJson.Error("tilt must be above 0 and at most 90 degrees");
            if (captureImage && previewPixels <= 0)
                return CsaiJson.Error("pixels must be greater than 0");

            UpgradePlan plan = default;
            UpgradeOutcome outcome = default;
            CsaiSimulationThread.Run(() =>
            {
                NetInfo targetInfo = CsaiNetworks.Find(type);
                plan = planFactory(targetInfo);
                if (!plan.Found)
                    return 0;
                outcome = previewOnly ? CsaiNetworkUpgrader.Preview(plan) : CsaiNetworkUpgrader.Execute(plan);
                if (captureImage)
                    CsaiCollisions.ApplyMasks(outcome.CollidingBuildingsMask, outcome.CollidingSegmentsMask);
                return 0;
            });

            if (!plan.Found)
                return CsaiJson.Ok("found", false);

            CameraView previewView = default;
            string previewInfoMode = "";
            if (captureImage && plan.Steps.Length > 0)
            {
                previewView = FrameUpgradePreview(plan, previewTilt, previewRotation);
                previewInfoMode = previewView.InfoMode == InfoManager.InfoMode.None ? "" : previewView.InfoMode.ToString();
                NetworkPreviewSpec[] specs = new NetworkPreviewSpec[plan.Steps.Length];
                for (int i = 0; i < plan.Steps.Length; i++)
                {
                    UpgradeStep step = plan.Steps[i];
                    specs[i] = new NetworkPreviewSpec
                    {
                        Info = step.EffectiveInfo,
                        Start = step.Start,
                        Middle = step.Middle,
                        End = step.End,
                        Curved = false,
                        HasErrors = !outcome.Succeeded,
                        Invert = step.Invert,
                    };
                }
                CsaiPreviewOverlay.Show(specs);
                try
                {
                    CsaiMainThread.RunOverFrames(CsaiScreenshot.Capture(previewView, previewPixels, previewOutPath));
                }
                finally
                {
                    CsaiPreviewOverlay.Clear();
                    CsaiSimulationThread.Run(() =>
                    {
                        ToolController controller = Singleton<ToolManager>.instance.m_properties;
                        if (controller != null)
                            controller.ClearColliding();
                        return 0;
                    });
                }
            }

            return CsaiJson.Ok(
                "found", true,
                "upgraded", !previewOnly && outcome.Succeeded,
                "is_line", plan.IsLine,
                "street", plan.StreetName,
                "old_type", plan.OldType,
                "new_type", plan.TargetInfo.GetLocalizedTitle(),
                "level", plan.Level,
                "zoning", plan.Zoning ?? "",
                "one_way", plan.TargetIsOneWay,
                "flow_start", (int)plan.FlowStartJunction,
                "flow_end", (int)plan.FlowEndJunction,
                "old_segments", outcome.OldSegmentIds,
                "new_segments", outcome.NewSegmentIds,
                "cost_cents", outcome.CostCents,
                "errors", outcome.Errors,
                "collisions", outcome.Collisions,
                "preview_path", captureImage ? previewOutPath : "",
                "preview_pixels", captureImage ? previewPixels : 0,
                "preview_centre_x", captureImage ? (double)previewView.TargetX : 0.0,
                "preview_centre_z", captureImage ? (double)previewView.TargetZ : 0.0,
                "preview_width", captureImage ? (double)previewView.Width : 0.0,
                "preview_tilt", captureImage ? (double)previewView.Tilt : 0.0,
                "preview_rotation", captureImage ? (double)previewView.Rotation : 0.0,
                "preview_info_mode", previewInfoMode);
        }

        private static CameraView FrameUpgradePreview(UpgradePlan plan, float? tiltOverride, float? rotationOverride)
        {
            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minZ = float.MaxValue;
            float maxZ = float.MinValue;
            float minElev = 0f;
            float maxAbsElev = 0f;

            foreach (UpgradeStep step in plan.Steps)
            {
                Vector3[] points = { step.Start.m_position, step.End.m_position };
                foreach (Vector3 p in points)
                {
                    minX = Mathf.Min(minX, p.x);
                    maxX = Mathf.Max(maxX, p.x);
                    minZ = Mathf.Min(minZ, p.z);
                    maxZ = Mathf.Max(maxZ, p.z);
                }
                minElev = Mathf.Min(minElev, Mathf.Min(step.Start.m_elevation, step.End.m_elevation));
                maxAbsElev = Mathf.Max(maxAbsElev, Mathf.Max(Mathf.Abs(step.Start.m_elevation), Mathf.Abs(step.End.m_elevation)));
            }

            bool hasElevation = maxAbsElev > 0.5f;
            float tilt = tiltOverride ?? (hasElevation ? 40f : 90f);
            float rotation;
            if (rotationOverride.HasValue)
            {
                rotation = rotationOverride.Value;
            }
            else if (hasElevation)
            {
                Vector3 first = plan.Steps[0].Start.m_position;
                Vector3 last = plan.Steps[plan.Steps.Length - 1].End.m_position;
                float vx = -(last.z - first.z);
                float vz = last.x - first.x;
                if (vz < 0f || (Mathf.Abs(vz) < 1e-3f && vx < 0f))
                {
                    vx = -vx;
                    vz = -vz;
                }
                rotation = (Mathf.Atan2(vx, vz) * Mathf.Rad2Deg + 360f) % 360f;
            }
            else
            {
                rotation = 0f;
            }

            float span = Mathf.Max(maxX - minX, maxZ - minZ);
            float width = hasElevation
                ? Mathf.Max(150f, span * 1.35f + maxAbsElev * 2.0f)
                : Mathf.Max(160f, span * 1.55f);

            plan.TargetInfo.m_netAI.GetPlacementInfoMode(out InfoManager.InfoMode mode, out InfoManager.SubInfoMode subMode, minElev);

            return new CameraView
            {
                TargetX = (minX + maxX) * 0.5f,
                TargetZ = (minZ + maxZ) * 0.5f,
                Width = width,
                Rotation = rotation,
                Tilt = tilt,
                InfoMode = mode,
                InfoSubMode = subMode,
            };
        }

        public static string ReverseRoadById(int id, bool wholeLine)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false);
            return CsaiSimulationThread.Run(() => CsaiNetworkUpgrader.ReverseById((ushort)id, wholeLine));
        }

        public static string ReverseRoadAt(Vector2 at, TargetLayer layer)
        {
            return CsaiSimulationThread.Run(() => CsaiNetworkUpgrader.ReverseAt(at, layer));
        }

        public static string MapTiles()
        {
            return CsaiSimulationThread.Run(() => CsaiJson.Ok(
                "tiles_per_side", CsaiMapTiles.TilesPerSide,
                "most_you_can_own", CsaiMapTiles.MostTilesYouCanOwn,
                "states", CsaiMapTiles.States()));
        }

        public static string BuyTile(Vector2 at, bool previewOnly)
        {
            return CsaiSimulationThread.Run(() =>
            {
                TilePurchaseOutcome outcome = CsaiMapTiles.Buy(at, previewOnly);
                return CsaiJson.Ok(
                    "bought", outcome.Bought,
                    "owned", outcome.Owned,
                    "min_x", (double)outcome.MinX,
                    "max_x", (double)outcome.MaxX,
                    "min_z", (double)outcome.MinZ,
                    "max_z", (double)outcome.MaxZ,
                    "price_cents", outcome.PriceCents,
                    "buildable_percent", outcome.BuildablePercent,
                    "has_water", outcome.HasWater,
                    "connections", outcome.Connections,
                    "fertile_percent", outcome.FertilePercent,
                    "forestry_percent", outcome.ForestryPercent,
                    "oil_percent", outcome.OilPercent,
                    "ore_percent", outcome.OrePercent,
                    "owned_count", outcome.OwnedCount,
                    "most_you_can_own", outcome.MostYouCanOwn,
                    "errors", outcome.Errors);
            });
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

        public static string Look(
            CameraView view,
            int pixels,
            string path,
            string overlayName,
            string tabName,
            string targetKind = "",
            string targetA = "",
            string targetB = "")
        {
            if (view.Width <= 0)
                return CsaiJson.Error("width must be greater than 0");
            if (view.Tilt <= 0 || view.Tilt > 90)
                return CsaiJson.Error("tilt must be above 0 and at most 90 degrees");
            bool hasTarget = !string.IsNullOrEmpty(targetKind);
            string viewTitle = "";
            string tabTitle = "";
            RouteTargetPlan targetPlan = default;
            RouteTraceScope traceScope = null;

            if (string.Equals(overlayName, "zones", StringComparison.OrdinalIgnoreCase))
            {
                if (hasTarget)
                    return CsaiJson.Error("route targets can only be used with --view traffic_routes");
                view.RenderZones = true;
            }
            else if (!string.IsNullOrEmpty(overlayName) && !string.Equals(overlayName, "plain", StringComparison.OrdinalIgnoreCase))
            {
                string effectiveTab = tabName;
                if (hasTarget && string.IsNullOrEmpty(effectiveTab))
                    effectiveTab = "routes";
                ResolvedInfoView resolved = CsaiSimulationThread.Run(() => CsaiInfoViews.Resolve(overlayName, effectiveTab));
                if (hasTarget && (resolved.View.Mode != InfoManager.InfoMode.TrafficRoutes || resolved.SubMode != InfoManager.SubInfoMode.Default))
                    return CsaiJson.Error("route targets can only be used with --view traffic_routes (tab 'routes')");
                view.InfoMode = resolved.View.Mode;
                view.InfoSubMode = resolved.SubMode;
                viewTitle = resolved.View.Title();
                tabTitle = resolved.TabTitle;

                if (hasTarget)
                {
                    targetPlan = CsaiSimulationThread.Run(() => CsaiTrafficRoutes.Resolve(targetKind, targetA, targetB));
                    if (!targetPlan.Found)
                        return CsaiJson.Error(targetPlan.Error);
                    traceScope = CsaiSimulationThread.Run(() => CsaiTrafficRoutes.BeginTrace(targetPlan.Instance));
                }
            }
            else if (hasTarget)
            {
                return CsaiJson.Error("route targets can only be used with --view traffic_routes");
            }

            try
            {
                CsaiMainThread.RunOverFrames(CsaiScreenshot.Capture(view, pixels, path));
            }
            finally
            {
                if (traceScope != null)
                {
                    CsaiSimulationThread.Run(() =>
                    {
                        CsaiTrafficRoutes.EndTrace(traceScope);
                        return 0;
                    });
                }
            }

            if (hasTarget)
            {
                RouteTraceCounts c = traceScope.Counts;
                return CsaiJson.Ok(
                    "path", path,
                    "pixels", pixels,
                    "view_title", viewTitle,
                    "tab_title", tabTitle,
                    "target_kind", targetPlan.Kind,
                    "target_id", (int)targetPlan.Id,
                    "target_name", targetPlan.Name,
                    "target_street", targetPlan.Street,
                    "target_x", (double)targetPlan.Position.x,
                    "target_z", (double)targetPlan.Position.z,
                    "route_total", c.Total,
                    "route_capped", c.Capped,
                    "route_pedestrians", c.Pedestrians,
                    "route_private", c.PrivateVehicles,
                    "route_transit", c.PublicTransport,
                    "route_trucks", c.Trucks,
                    "route_services", c.CityServiceVehicles);
            }
            return CsaiJson.Ok("path", path, "pixels", pixels, "view_title", viewTitle, "tab_title", tabTitle);
        }

        public static string Problems()
        {
            return CsaiSimulationThread.Run(() => CsaiJson.Ok("problems", CsaiProblems.All()));
        }

        public static string InfoViews()
        {
            return CsaiSimulationThread.Run(() => CsaiJson.Ok("views", CsaiInfoViews.ListRows()));
        }

        public static string InfoView(string name, bool includeGuide)
        {
            return CsaiSimulationThread.Run(() =>
            {
                ResolvedInfoView resolved = CsaiInfoViews.Resolve(name);
                return CsaiJson.Ok(
                    "slug", resolved.View.Slug,
                    "title", resolved.View.Title(),
                    "has_stats", resolved.View.HasStats,
                    "lines", CsaiInfoViews.PanelLines(resolved),
                    "guide", includeGuide ? CsaiInfoViews.GuideText(resolved.View.Mode) : "");
            });
        }

        public static string InfoViewLegend(string viewName, string tabName)
        {
            return CsaiSimulationThread.Run(() =>
            {
                ResolvedInfoView resolved = CsaiInfoViews.Resolve(viewName, tabName);
                return CsaiJson.Ok(
                    "slug", resolved.View.Slug,
                    "title", resolved.View.Title(),
                    "tab", resolved.TabTitle,
                    "legend", CsaiInfoViews.LegendRows(resolved));
            });
        }

        public static string Demand()
        {
            return CsaiSimulationThread.Run(() => CsaiJson.Ok("bars", CsaiDemand.Bars()));
        }

        public static string Economy(bool includeDetails)
        {
            return CsaiSimulationThread.Run(() => CsaiEconomy.Snapshot(includeDetails));
        }

        public static string SetTax(string zone, int rate)
        {
            return CsaiSimulationThread.Run(() => CsaiEconomy.SetTax(zone, rate));
        }

        public static string SetBudget(string service, int percent)
        {
            return CsaiSimulationThread.Run(() => CsaiEconomy.SetBudget(service, percent));
        }

        public static string Loan(bool take, string bankOrSlot)
        {
            return CsaiSimulationThread.Run(() => take ? CsaiEconomy.TakeLoan(bankOrSlot) : CsaiEconomy.RepayLoan(bankOrSlot));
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

        public static string BuildingTypes()
        {
            return CsaiSimulationThread.Run(() =>
            {
                BuildingTypeRows types = CsaiBuildingTypes.All();
                return CsaiJson.Ok("types", types.Rows, "tooltips", types.Tooltips);
            });
        }

        public static string ListBuildings(bool zoned, bool hasArea, AreaOnGround area, string serviceFilter, string typeFilter)
        {
            if (hasArea && area.Width <= 0)
                return CsaiJson.Error("width must be greater than 0");
            return CsaiSimulationThread.Run(() => CsaiBuildings.List(zoned, hasArea, area, serviceFilter, typeFilter));
        }

        public static string PlaceBuilding(string type, Vector2 at, float? rotation, bool previewOnly)
        {
            return CsaiSimulationThread.Run(() =>
            {
                BuildingInfo info = CsaiBuildingTypes.Find(type);
                bool rotatable = CsaiBuildingTypes.PlayerCanRotate(info);
                if (rotation.HasValue && !rotatable)
                    throw new ArgumentException($"the game sets the direction of '{info.GetLocalizedTitle()}' itself ({info.m_placementMode} placement), so it can't be rotated");
                float rotationDegrees = rotation ?? 0f;
                PlacementOutcome outcome = previewOnly ? CsaiBuildingPlacer.Preview(info, at, rotationDegrees) : CsaiBuildingPlacer.Place(info, at, rotationDegrees);
                return CsaiJson.Ok(
                    "type", info.GetLocalizedTitle(),
                    "placement", info.m_placementMode.ToString(),
                    "rotatable", rotatable,
                    "built", !previewOnly && outcome.Succeeded,
                    "building", (int)outcome.Building,
                    "errors", outcome.Errors,
                    "cost_cents", outcome.CostCents,
                    "estimate", outcome.Estimate ?? "",
                    "x", (double)outcome.Position.x,
                    "z", (double)outcome.Position.z,
                    "angle", (double)outcome.Angle,
                    "collisions", outcome.Collisions);
            });
        }

        public static string BulldozeAt(Vector2 at, TargetLayer layer, bool previewOnly)
        {
            return CsaiSimulationThread.Run(() => FormatBulldoze(CsaiBulldozer.At(at, layer, previewOnly), previewOnly));
        }

        public static string BulldozeSegment(int id, bool previewOnly)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false, "bulldozed", false, "kind", "", "id", 0, "secondary_id", 0, "name", "", "x", 0.0, "z", 0.0, "refund_cents", 0, "errors", new string[0]);
            return CsaiSimulationThread.Run(() => FormatBulldoze(CsaiBulldozer.Segment((ushort)id, previewOnly), previewOnly));
        }

        public static string BulldozeBuilding(int id, bool previewOnly)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false, "bulldozed", false, "kind", "", "id", 0, "secondary_id", 0, "name", "", "x", 0.0, "z", 0.0, "refund_cents", 0, "errors", new string[0]);
            return CsaiSimulationThread.Run(() => FormatBulldoze(CsaiBulldozer.Building((ushort)id, previewOnly), previewOnly));
        }

        public static string InspectAt(Vector2 at, TargetLayer layer)
        {
            return CsaiSimulationThread.Run(() => CsaiInspect.At(at, layer));
        }

        public static string InspectSegment(int id)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false, "kind", "");
            return CsaiSimulationThread.Run(() => CsaiInspect.Segment((ushort)id));
        }

        public static string InspectBuilding(int id)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false, "kind", "");
            return CsaiSimulationThread.Run(() => CsaiInspect.Building((ushort)id));
        }

        public static string InspectJunction(int id)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false, "kind", "");
            return CsaiSimulationThread.Run(() => CsaiJunctions.Inspect((ushort)id));
        }

        public static string TransitLines(string modeFilter)
        {
            return CsaiSimulationThread.Run(() => CsaiTransit.ListLines(modeFilter));
        }

        public static string InspectLine(int id)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false, "kind", "");
            return CsaiSimulationThread.Run(() => CsaiTransit.InspectLine((ushort)id));
        }

        public static string CreateTransitLine(
            string mode,
            string stopsEncoded,
            string name,
            string color,
            int? budgetPct,
            string schedule,
            bool previewOnly)
        {
            return CsaiSimulationThread.Run(() => CsaiTransitBuilder.CreateLine(mode, stopsEncoded, name, color, budgetPct, schedule, previewOnly));
        }

        public static string SetTransitLine(
            int lineId,
            string name,
            string color,
            int? budgetPct,
            string schedule,
            string stopAction,
            int stopIndex,
            Vector2? stopPoint)
        {
            if (lineId <= 0 || lineId > ushort.MaxValue)
                return CsaiJson.Ok("found", false);
            return CsaiSimulationThread.Run(() => CsaiTransitBuilder.EditLine((ushort)lineId, name, color, budgetPct, schedule, stopAction, stopIndex, stopPoint));
        }

        public static string DeleteTransitLine(int lineId)
        {
            if (lineId <= 0 || lineId > ushort.MaxValue)
                return CsaiJson.Ok("found", false);
            return CsaiSimulationThread.Run(() => CsaiTransitBuilder.DeleteLine((ushort)lineId));
        }

        public static string SetJunctionLights(int junctionId, bool turnOn)
        {
            if (junctionId <= 0 || junctionId > ushort.MaxValue)
                return CsaiJson.Ok("found", false);
            return CsaiSimulationThread.Run(() => CsaiJunctions.SetTrafficLights((ushort)junctionId, turnOn));
        }

        public static string SetJunctionStopSign(int junctionId, int segmentId, bool turnOn)
        {
            if (junctionId <= 0 || junctionId > ushort.MaxValue)
                return CsaiJson.Ok("found", false, "missing", "junction");
            if (segmentId <= 0 || segmentId > ushort.MaxValue)
                return CsaiJson.Ok("found", false, "missing", "segment");
            return CsaiSimulationThread.Run(() => CsaiJunctions.SetStopSign((ushort)junctionId, (ushort)segmentId, turnOn));
        }

        public static string PriorityRoadById(int segmentId, bool enable)
        {
            if (segmentId <= 0 || segmentId > ushort.MaxValue)
                return CsaiJson.Ok("found", false);
            return CsaiSimulationThread.Run(() => CsaiJunctions.SetPriorityRoadById((ushort)segmentId, enable));
        }

        public static string PriorityRoadAt(Vector2 at, TargetLayer layer, bool enable)
        {
            return CsaiSimulationThread.Run(() => CsaiJunctions.SetPriorityRoadAt(at, layer, enable));
        }

        public static string SwitchBuildingById(int id, bool turnOn)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false);
            return CsaiSimulationThread.Run(() => CsaiBuildingActions.SwitchById((ushort)id, turnOn));
        }

        public static string SwitchBuildingAt(Vector2 at, bool turnOn)
        {
            return CsaiSimulationThread.Run(() => CsaiBuildingActions.SwitchAt(at, turnOn));
        }

        public static string EmptyBuildingById(int id, bool start)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false);
            return CsaiSimulationThread.Run(() => CsaiBuildingActions.EmptyById((ushort)id, start));
        }

        public static string EmptyBuildingAt(Vector2 at, bool start)
        {
            return CsaiSimulationThread.Run(() => CsaiBuildingActions.EmptyAt(at, start));
        }

        public static string RelocateBuildingById(int id, Vector2 to, float? rotation, bool previewOnly)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false);
            return CsaiSimulationThread.Run(() => CsaiBuildingActions.RelocateById((ushort)id, to, rotation, previewOnly));
        }

        public static string RelocateBuildingFrom(Vector2 from, Vector2 to, float? rotation, bool previewOnly)
        {
            return CsaiSimulationThread.Run(() => CsaiBuildingActions.RelocateFrom(from, to, rotation, previewOnly));
        }

        public static string AllowIntercityTrainsById(int id, bool allow)
        {
            if (id <= 0 || id > ushort.MaxValue)
                return CsaiJson.Ok("found", false);
            return CsaiSimulationThread.Run(() => CsaiBuildingActions.AllowIntercityTrainsById((ushort)id, allow));
        }

        public static string AllowIntercityTrainsAt(Vector2 at, bool allow)
        {
            return CsaiSimulationThread.Run(() => CsaiBuildingActions.AllowIntercityTrainsAt(at, allow));
        }

        public static string Districts()
        {
            return CsaiSimulationThread.Run(() => CsaiDistricts.ListDistricts());
        }

        public static string InspectDistrict(string districtRef)
        {
            return CsaiSimulationThread.Run(() => CsaiDistricts.InspectDistrict(districtRef));
        }

        public static string PaintDistrict(
            string shape,
            Vector2 start,
            Vector2? end,
            float radius,
            string districtRef,
            string customName,
            bool overwrite,
            bool previewOnly)
        {
            return CsaiSimulationThread.Run(() => CsaiDistricts.PaintDistrict(shape, start, end, radius, districtRef, customName, overwrite, previewOnly));
        }

        public static string EraseDistrict(
            string mode,
            string districtRef,
            Vector2? start,
            Vector2? end,
            float radius,
            bool previewOnly)
        {
            return CsaiSimulationThread.Run(() => CsaiDistricts.EraseDistrict(mode, districtRef, start, end, radius, previewOnly));
        }

        public static string RenameDistrict(string districtRef, string newName)
        {
            return CsaiSimulationThread.Run(() => CsaiDistricts.RenameDistrict(districtRef, newName));
        }

        public static string Policies(string districtRef, string categoryFilter)
        {
            return CsaiSimulationThread.Run(() => CsaiPolicies.ListPolicies(districtRef, categoryFilter));
        }

        public static string SetPolicy(string policyName, bool enable, string districtRef)
        {
            return CsaiSimulationThread.Run(() => CsaiPolicies.SetPolicy(policyName, enable, districtRef));
        }

        public static string SetSpecialization(string specName, string districtRef)
        {
            return CsaiSimulationThread.Run(() => CsaiPolicies.SetSpecialization(specName, districtRef));
        }

        public static string InspectTerrain(string mode, Vector2 a, Vector2? b, float width)
        {
            return CsaiSimulationThread.Run(() => CsaiTerrain.InspectTerrain(mode, a, b, width));
        }

        public static string Terraform(
            string mode,
            string shape,
            Vector2? start,
            Vector2? end,
            float radius,
            float? heightOrDelta,
            float? endHeight,
            bool force,
            bool previewOnly)
        {
            return CsaiSimulationThread.Run(() => CsaiTerrain.Terraform(mode, shape, start, end, radius, heightOrDelta, endHeight, force, previewOnly));
        }

        public static string TreeTypes()
        {
            return CsaiSimulationThread.Run(() => CsaiTrees.ListTreeTypes());
        }

        public static string PlantTrees(
            string treeType,
            string shape,
            Vector2 start,
            Vector2? end,
            float radius,
            float spacing,
            bool previewOnly)
        {
            return CsaiSimulationThread.Run(() => CsaiTrees.PlantTrees(treeType, shape, start, end, radius, spacing, previewOnly));
        }

        public static string RemoveTrees(
            string shape,
            Vector2 start,
            Vector2? end,
            float radius,
            string treeTypeFilter,
            bool previewOnly)
        {
            return CsaiSimulationThread.Run(() => CsaiTrees.RemoveTrees(shape, start, end, radius, treeTypeFilter, previewOnly));
        }

        public static string History(string metricsCsv, int points)
        {
            return CsaiSimulationThread.Run(() => CsaiStatistics.History(metricsCsv, points));
        }

        private static string FormatBulldoze(BulldozeOutcome outcome, bool previewOnly)
        {
            return CsaiJson.Ok(
                "found", outcome.Found,
                "bulldozed", !previewOnly && outcome.Succeeded,
                "kind", outcome.Kind,
                "id", (int)outcome.Id,
                "secondary_id", (int)outcome.SecondaryId,
                "name", outcome.Name,
                "x", (double)outcome.Position.x,
                "z", (double)outcome.Position.z,
                "refund_cents", outcome.RefundCents,
                "errors", outcome.Errors);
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
