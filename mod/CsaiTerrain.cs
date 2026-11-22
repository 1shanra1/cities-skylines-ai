using System;
using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
using ColossalFramework.Globalization;
using ColossalFramework.Math;
using ColossalFramework.Plugins;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiTerrain
    {
        private const float RawCellSize = TerrainManager.RAW_CELL_SIZE;
        private const int RawResolution = TerrainManager.RAW_RESOLUTION;
        private const int RawStride = RawResolution + 1;
        private const float HalfRaw = RawResolution * 0.5f;
        private const float MapHalfExtent = HalfRaw * RawCellSize;
        private const float HeightScale = 64f;
        private const float InvHeightScale = 1f / 64f;

        private const int DirtCapacity = TerrainManager.DIRT_BUFFER_SIZE;
        private const int DirtBuyTarget = 996075;
        private const int DirtDisposeTarget = 52425;
        private const int DirtBuySellPrice = 5;
        private const int DefaultDirtPrice = 10;

        private const float MinBrushRadius = 16f;
        private const float MaxBrushRadius = 250f;
        private const float DefaultBrushRadius = 50f;
        private const float MinRectSide = 16f;
        private const float MaxRectSide = 500f;
        private const float RectSkirt = 16f;
        private const float MinDelta = 0.25f;
        private const float MaxDelta = 100f;
        private const float DefaultDelta = 5f;
        private const int SoftenKernelRadius = 3;

        private const float CollisionMargin = 8f;
        private const int MaxCollisions = 10;
        private const int UpdateChunkCells = 120;

        public static string InspectTerrain(string mode, Vector2 a, Vector2? b, float width)
        {
            string normMode = (mode ?? "").Trim().ToLowerInvariant();
            if (normMode != "point" && normMode != "line" && normMode != "area")
                throw new ArgumentException($"unknown terrain inspect mode '{mode}' (choose point, line, or area)");

            TerrainManager tm = Singleton<TerrainManager>.instance;
            GameAreaManager areas = Singleton<GameAreaManager>.instance;
            NaturalResourceManager nrm = Singleton<NaturalResourceManager>.instance;

            bool unlocked = ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Landscaping);
            string unlockText = unlocked
                ? ""
                : CsaiEconomy.UnlockText(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Landscaping));

            double seaLevel = GetSeaLevel(tm);
            bool unlimitedSoil = IsUnlimitedSoilActive();
            int dirtBuffer = tm.DirtBuffer;
            double dirtPct = DirtPct(dirtBuffer);
            int buySoilCost = (!unlimitedSoil && dirtBuffer < DirtBuyTarget)
                ? (DirtBuyTarget - dirtBuffer) * DirtBuySellPrice
                : 0;
            int disposeSoilCost = (!unlimitedSoil && dirtBuffer > DirtDisposeTarget)
                ? (dirtBuffer - DirtDisposeTarget) * DirtBuySellPrice
                : 0;

            if (normMode == "point")
            {
                Vector3 pos = new Vector3(a.x, 0f, a.y);
                double rawY = tm.SampleRawHeightSmooth(pos);
                double finalY = tm.SampleDetailHeight(pos, out float sx, out float sz);
                double slopePct = Math.Sqrt((double)sx * sx + (double)sz * sz) * 100.0;
                bool hasWater = tm.HasWater(a);
                double waterLevel = hasWater ? (double)tm.WaterLevel(a) : 0.0;
                double waterDepth = hasWater ? Math.Max(0.0, waterLevel - finalY) : 0.0;
                bool owned = !areas.PointOutOfArea(pos);

                SampleNaturalResource(nrm, a.x, a.y, out bool fertile, out double forestPct);

                return CsaiJson.Ok(
                    "mode", "point",
                    "landscaping_unlocked", unlocked,
                    "landscaping_unlock_text", unlockText,
                    "sea_level", seaLevel,
                    "dirt_buffer", dirtBuffer,
                    "dirt_capacity", DirtCapacity,
                    "dirt_pct", dirtPct,
                    "unlimited_soil", unlimitedSoil,
                    "buy_soil_cost_cents", buySoilCost,
                    "dispose_soil_cost_cents", disposeSoilCost,
                    "x", (double)a.x,
                    "z", (double)a.y,
                    "raw_y", rawY,
                    "final_y", finalY,
                    "slope_pct", slopePct,
                    "has_water", hasWater,
                    "water_level", waterLevel,
                    "water_depth", waterDepth,
                    "owned", owned,
                    "fertile", fertile,
                    "forest_pct", forestPct);
            }

            if (normMode == "line")
            {
                if (!b.HasValue)
                    throw new ArgumentException("line mode requires an end position");

                Vector2 p1 = a;
                Vector2 p2 = b.Value;
                float lengthM = Vector2.Distance(p1, p2);
                int sampleCount = Mathf.Clamp(Mathf.CeilToInt(lengthM / 8f) + 1, 2, 200);

                double[] sampleDist = new double[sampleCount];
                double[] sampleX = new double[sampleCount];
                double[] sampleZ = new double[sampleCount];
                double[] sampleY = new double[sampleCount];
                double[] sampleWaterDepth = new double[sampleCount];
                double[] sampleSlope = new double[sampleCount];

                double minY = double.MaxValue;
                double maxY = double.MinValue;
                double sumY = 0.0;
                double maxSlope = 0.0;
                int waterSamples = 0;
                int outOfAreaSamples = 0;

                for (int i = 0; i < sampleCount; i++)
                {
                    float t = (float)i / (sampleCount - 1);
                    float wx = Mathf.Lerp(p1.x, p2.x, t);
                    float wz = Mathf.Lerp(p1.y, p2.y, t);
                    Vector3 pos = new Vector3(wx, 0f, wz);
                    Vector2 xz = new Vector2(wx, wz);

                    double y = tm.SampleDetailHeight(pos, out float sx, out float sz);
                    double slopePct = Math.Sqrt((double)sx * sx + (double)sz * sz) * 100.0;
                    bool hasWater = tm.HasWater(xz);
                    double waterDepth = hasWater ? Math.Max(0.0, (double)tm.WaterLevel(xz) - y) : 0.0;

                    if (hasWater)
                        waterSamples++;
                    if (areas.PointOutOfArea(pos))
                        outOfAreaSamples++;

                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    sumY += y;
                    if (slopePct > maxSlope) maxSlope = slopePct;

                    sampleDist[i] = lengthM * (double)t;
                    sampleX[i] = wx;
                    sampleZ[i] = wz;
                    sampleY[i] = y;
                    sampleWaterDepth[i] = waterDepth;
                    sampleSlope[i] = slopePct;
                }

                double startY = sampleY[0];
                double endY = sampleY[sampleCount - 1];
                double meanY = sumY / sampleCount;
                double netGradePct = lengthM > 1e-3f ? ((endY - startY) / lengthM) * 100.0 : 0.0;

                int rowCount = Math.Min(9, sampleCount);
                string[] profile = new string[rowCount];
                for (int r = 0; r < rowCount; r++)
                {
                    int idx = rowCount == 1
                        ? 0
                        : (int)Math.Round((double)r * (sampleCount - 1) / (rowCount - 1));
                    profile[r] = Row(
                        sampleDist[idx].ToString("0.0", CultureInfo.InvariantCulture),
                        sampleX[idx].ToString("0.0", CultureInfo.InvariantCulture),
                        sampleZ[idx].ToString("0.0", CultureInfo.InvariantCulture),
                        sampleY[idx].ToString("0.00", CultureInfo.InvariantCulture),
                        sampleWaterDepth[idx].ToString("0.00", CultureInfo.InvariantCulture),
                        sampleSlope[idx].ToString("0.0", CultureInfo.InvariantCulture));
                }

                return CsaiJson.Ok(
                    "mode", "line",
                    "landscaping_unlocked", unlocked,
                    "landscaping_unlock_text", unlockText,
                    "sea_level", seaLevel,
                    "dirt_buffer", dirtBuffer,
                    "dirt_capacity", DirtCapacity,
                    "dirt_pct", dirtPct,
                    "unlimited_soil", unlimitedSoil,
                    "buy_soil_cost_cents", buySoilCost,
                    "dispose_soil_cost_cents", disposeSoilCost,
                    "x1", (double)p1.x,
                    "z1", (double)p1.y,
                    "x2", (double)p2.x,
                    "z2", (double)p2.y,
                    "length_m", (double)lengthM,
                    "start_y", startY,
                    "end_y", endY,
                    "min_y", minY,
                    "max_y", maxY,
                    "mean_y", meanY,
                    "net_grade_pct", netGradePct,
                    "max_slope_pct", maxSlope,
                    "water_samples", waterSamples,
                    "out_of_area_samples", outOfAreaSamples,
                    "sample_count", sampleCount,
                    "profile", profile);
            }

            float effWidth = width <= 0f ? 200f : Mathf.Clamp(width, 16f, 1920f);
            float half = effWidth * 0.5f;
            float step = Mathf.Max(8f, effWidth / 40f);
            int steps = Mathf.Max(1, Mathf.RoundToInt(effWidth / step));

            double areaMinY = double.MaxValue;
            double areaMaxY = double.MinValue;
            double areaSumY = 0.0;
            double areaMaxSlope = 0.0;
            int areaWaterCount = 0;
            int areaOwnedCount = 0;
            int areaFertileCount = 0;
            double areaSumForest = 0.0;
            int totalSamples = 0;

            for (int iz = 0; iz <= steps; iz++)
            {
                float wz = (a.y - half) + effWidth * ((float)iz / steps);
                for (int ix = 0; ix <= steps; ix++)
                {
                    float wx = (a.x - half) + effWidth * ((float)ix / steps);
                    Vector3 pos = new Vector3(wx, 0f, wz);
                    Vector2 xz = new Vector2(wx, wz);

                    double y = tm.SampleDetailHeight(pos, out float sx, out float sz);
                    double slopePct = Math.Sqrt((double)sx * sx + (double)sz * sz) * 100.0;

                    if (y < areaMinY) areaMinY = y;
                    if (y > areaMaxY) areaMaxY = y;
                    areaSumY += y;
                    if (slopePct > areaMaxSlope) areaMaxSlope = slopePct;
                    if (tm.HasWater(xz)) areaWaterCount++;
                    if (!areas.PointOutOfArea(pos)) areaOwnedCount++;

                    SampleNaturalResource(nrm, wx, wz, out bool fertile, out double forestPct);
                    if (fertile) areaFertileCount++;
                    areaSumForest += forestPct;
                    totalSamples++;
                }
            }

            double areaMeanY = totalSamples > 0 ? areaSumY / totalSamples : 0.0;
            if (totalSamples == 0)
            {
                areaMinY = 0.0;
                areaMaxY = 0.0;
            }
            double reliefM = areaMaxY - areaMinY;
            double waterPct = totalSamples > 0 ? (double)areaWaterCount / totalSamples * 100.0 : 0.0;
            double ownedPct = totalSamples > 0 ? (double)areaOwnedCount / totalSamples * 100.0 : 0.0;
            double fertilePct = totalSamples > 0 ? (double)areaFertileCount / totalSamples * 100.0 : 0.0;
            double meanForestPct = totalSamples > 0 ? areaSumForest / totalSamples : 0.0;

            return CsaiJson.Ok(
                "mode", "area",
                "landscaping_unlocked", unlocked,
                "landscaping_unlock_text", unlockText,
                "sea_level", seaLevel,
                "dirt_buffer", dirtBuffer,
                "dirt_capacity", DirtCapacity,
                "dirt_pct", dirtPct,
                "unlimited_soil", unlimitedSoil,
                "buy_soil_cost_cents", buySoilCost,
                "dispose_soil_cost_cents", disposeSoilCost,
                "centre_x", (double)a.x,
                "centre_z", (double)a.y,
                "width", (double)effWidth,
                "min_y", areaMinY,
                "max_y", areaMaxY,
                "mean_y", areaMeanY,
                "relief_m", reliefM,
                "max_slope_pct", areaMaxSlope,
                "water_pct", waterPct,
                "owned_pct", ownedPct,
                "fertile_pct", fertilePct,
                "forest_pct", meanForestPct);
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
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Landscaping))
                throw new InvalidOperationException("landscaping is not unlocked yet" + CsaiEconomy.LockSuffix(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Landscaping)));

            string normMode = (mode ?? "").Trim().ToLowerInvariant();
            if (normMode != "level" && normMode != "raise" && normMode != "lower"
                && normMode != "soften" && normMode != "slope"
                && normMode != "buy_soil" && normMode != "dispose_soil")
            {
                throw new ArgumentException($"unknown terraform mode '{mode}' (choose level, raise, lower, soften, slope, buy_soil, or dispose_soil)");
            }

            TerrainManager tm = Singleton<TerrainManager>.instance;
            EconomyManager economy = Singleton<EconomyManager>.instance;
            double seaLevel = GetSeaLevel(tm);
            bool unlimitedSoil = IsUnlimitedSoilActive();
            int dirtBefore = tm.DirtBuffer;

            if (normMode == "buy_soil" || normMode == "dispose_soil")
                return HandleSoilTankAction(tm, economy, normMode, previewOnly, seaLevel, unlimitedSoil, dirtBefore);

            string normShape = (shape ?? "").Trim().ToLowerInvariant();
            if (normShape != "circle" && normShape != "stroke" && normShape != "rect")
                throw new ArgumentException($"unknown terraform shape '{shape}' (choose circle, stroke, or rect)");

            if (!start.HasValue)
                throw new ArgumentException("terraform requires a start position");

            Vector2 startPt = start.Value;
            Vector2 endPt = end ?? startPt;
            float effRadius = radius <= 0f ? DefaultBrushRadius : radius;

            if (normMode == "slope")
            {
                if (normShape == "circle" || !end.HasValue)
                    throw new ArgumentException("slope mode requires a stroke or rect shape with both start and end positions");
                if ((end.Value - startPt).sqrMagnitude < 1e-4f)
                    throw new ArgumentException("slope start and end positions must be different");
            }

            if (normShape == "circle" || normShape == "stroke")
            {
                if (normShape == "stroke" && !end.HasValue)
                    throw new ArgumentException("stroke shape requires an end position");
                if (effRadius < MinBrushRadius || effRadius > MaxBrushRadius)
                    throw new ArgumentException($"brush radius must be between {MinBrushRadius.ToString("0", CultureInfo.InvariantCulture)} and {MaxBrushRadius.ToString("0", CultureInfo.InvariantCulture)} m");
            }
            else
            {
                if (!end.HasValue)
                    throw new ArgumentException("rect shape requires an end position");
                float rectW = Mathf.Abs(end.Value.x - startPt.x);
                float rectH = Mathf.Abs(end.Value.y - startPt.y);
                if (rectW < MinRectSide || rectW > MaxRectSide || rectH < MinRectSide || rectH > MaxRectSide)
                    throw new ArgumentException($"rect width and height must each be between {MinRectSide.ToString("0", CultureInfo.InvariantCulture)} and {MaxRectSide.ToString("0", CultureInfo.InvariantCulture)} m");
            }

            float deltaM = DefaultDelta;
            float levelTargetY = 0f;
            int softenPasses = 2;
            float slopeY1 = 0f;
            float slopeY2 = 0f;

            if (normMode == "raise" || normMode == "lower")
            {
                deltaM = heightOrDelta ?? DefaultDelta;
                if (deltaM < MinDelta || deltaM > MaxDelta)
                    throw new ArgumentException($"height delta must be between {MinDelta.ToString("0.##", CultureInfo.InvariantCulture)} and {MaxDelta.ToString("0", CultureInfo.InvariantCulture)} m");
            }
            else if (normMode == "level")
            {
                Vector3 start3 = new Vector3(startPt.x, 0f, startPt.y);
                levelTargetY = heightOrDelta ?? tm.SampleRawHeightSmooth(start3);
                if (levelTargetY < 0f || levelTargetY > TerrainManager.TERRAIN_HEIGHT)
                    throw new ArgumentException("target height must be between 0 and 1024 m");
            }
            else if (normMode == "soften")
            {
                softenPasses = Mathf.Clamp(Mathf.RoundToInt(heightOrDelta ?? 2f), 1, 5);
            }
            else if (normMode == "slope")
            {
                Vector3 start3 = new Vector3(startPt.x, 0f, startPt.y);
                Vector3 end3 = new Vector3(endPt.x, 0f, endPt.y);
                slopeY1 = heightOrDelta ?? tm.SampleRawHeightSmooth(start3);
                slopeY2 = endHeight ?? tm.SampleRawHeightSmooth(end3);
                if (slopeY1 < 0f || slopeY1 > TerrainManager.TERRAIN_HEIGHT || slopeY2 < 0f || slopeY2 > TerrainManager.TERRAIN_HEIGHT)
                    throw new ArgumentException("slope heights must be between 0 and 1024 m");
            }

            BrushFootprint brush = BrushFootprint.Create(normShape, startPt, endPt, effRadius);
            bool extendsOutsideGrid = brush.BoxMinX < -MapHalfExtent || brush.BoxMaxX > MapHalfExtent
                || brush.BoxMinZ < -MapHalfExtent || brush.BoxMaxZ > MapHalfExtent;

            int minGx = Mathf.Clamp(Mathf.FloorToInt(brush.BoxMinX / RawCellSize + HalfRaw), 0, RawResolution);
            int maxGx = Mathf.Clamp(Mathf.CeilToInt(brush.BoxMaxX / RawCellSize + HalfRaw), 0, RawResolution);
            int minGz = Mathf.Clamp(Mathf.FloorToInt(brush.BoxMinZ / RawCellSize + HalfRaw), 0, RawResolution);
            int maxGz = Mathf.Clamp(Mathf.CeilToInt(brush.BoxMaxZ / RawCellSize + HalfRaw), 0, RawResolution);

            int boxW = maxGx - minGx + 1;
            int boxH = maxGz - minGz + 1;
            float[] weights = new float[boxW * boxH];
            ushort[] rawHeights = tm.RawHeights;
            GameAreaManager areas = Singleton<GameAreaManager>.instance;

            bool raisedCosine = normMode == "raise" || normMode == "lower";
            int ownedVertices = 0;
            int outOfAreaVertices = 0;

            for (int gz = minGz; gz <= maxGz; gz++)
            {
                float vz = (gz - HalfRaw) * RawCellSize;
                int rowOffset = (gz - minGz) * boxW;
                for (int gx = minGx; gx <= maxGx; gx++)
                {
                    float vx = (gx - HalfRaw) * RawCellSize;
                    float w = brush.WeightAt(vx, vz, raisedCosine);
                    if (w <= 0f)
                        continue;

                    Vector3 vPos = new Vector3(vx, 0f, vz);
                    if (areas.PointOutOfArea(vPos, RawCellSize * 0.5f))
                    {
                        outOfAreaVertices++;
                        continue;
                    }

                    weights[rowOffset + (gx - minGx)] = w;
                    ownedVertices++;
                }
            }

            bool clampedToOwned = outOfAreaVertices > 0 || extendsOutsideGrid;
            List<string> collisions = new List<string>();
            List<string> errors = new List<string>();

            if (ownedVertices == 0)
            {
                errors.Add("Requested area is outside your owned map tiles.");
                return BuildTerraformResponse(
                    normMode, previewOnly, applied: false, verticesChanged: 0, costCents: 0, soilDelta: 0,
                    dirtBefore, dirtBefore, unlimitedSoil,
                    0.0, 0.0, 0.0, 0.0, 0.0,
                    clampedToOwned: true, floodRiskVertices: 0, seaLevel,
                    collisions, errors, note: "");
            }

            if (!force)
            {
                ScanStructureCollisions(ref brush, collisions);
                if (collisions.Count > 0)
                    errors.Add("Brush overlaps existing buildings or roads (pass --force to terraform anyway).");
            }

            ushort[] plannedHeights = ComputePlannedHeights(
                normMode, rawHeights, weights, minGx, maxGx, minGz, maxGz,
                levelTargetY, deltaM, softenPasses, startPt, endPt, slopeY1, slopeY2);

            double minYBefore = double.MaxValue;
            double maxYBefore = double.MinValue;
            double minYAfter = double.MaxValue;
            double maxYAfter = double.MinValue;
            double maxDeltaM = 0.0;
            int verticesChanged = 0;
            long fillUnits = 0;
            long digUnits = 0;
            int floodRiskVertices = 0;

            int modMinGx = RawResolution;
            int modMaxGx = 0;
            int modMinGz = RawResolution;
            int modMaxGz = 0;

            for (int gz = minGz; gz <= maxGz; gz++)
            {
                float vz = (gz - HalfRaw) * RawCellSize;
                int localRow = (gz - minGz) * boxW;
                int rawRow = gz * RawStride;
                for (int gx = minGx; gx <= maxGx; gx++)
                {
                    int localIdx = localRow + (gx - minGx);
                    if (weights[localIdx] <= 0f)
                        continue;

                    ushort oldRaw = rawHeights[rawRow + gx];
                    ushort newRaw = plannedHeights[localIdx];
                    double oldY = oldRaw * (double)InvHeightScale;
                    double newY = newRaw * (double)InvHeightScale;

                    if (oldY < minYBefore) minYBefore = oldY;
                    if (oldY > maxYBefore) maxYBefore = oldY;
                    if (newY < minYAfter) minYAfter = newY;
                    if (newY > maxYAfter) maxYAfter = newY;

                    if (newRaw == oldRaw)
                        continue;

                    verticesChanged++;
                    if (gx < modMinGx) modMinGx = gx;
                    if (gx > modMaxGx) modMaxGx = gx;
                    if (gz < modMinGz) modMinGz = gz;
                    if (gz > modMaxGz) modMaxGz = gz;

                    int diff = (int)newRaw - (int)oldRaw;
                    if (diff > 0)
                        fillUnits += diff;
                    else
                        digUnits += -diff;

                    double absDeltaM = Math.Abs(diff) * (double)InvHeightScale;
                    if (absDeltaM > maxDeltaM)
                        maxDeltaM = absDeltaM;

                    if (newRaw < oldRaw)
                    {
                        Vector2 vxz = new Vector2((gx - HalfRaw) * RawCellSize, vz);
                        double floodThreshold = seaLevel;
                        if (tm.HasWater(vxz))
                        {
                            double localWater = tm.WaterLevel(vxz);
                            if (localWater > floodThreshold)
                                floodThreshold = localWater;
                        }
                        if (newY < floodThreshold)
                            floodRiskVertices++;
                    }
                }
            }

            int dirtPrice = tm.m_properties != null ? tm.m_properties.m_dirtPrice : DefaultDirtPrice;
            long rawCost = (fillUnits + digUnits) * (long)dirtPrice;
            int costCents = rawCost > int.MaxValue ? int.MaxValue : (int)rawCost;

            long netSoilDeltaLong = digUnits - fillUnits;
            int soilDelta = unlimitedSoil ? 0 : (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, netSoilDeltaLong));
            long projectedDirt = (long)dirtBefore + netSoilDeltaLong;

            if (!unlimitedSoil && verticesChanged > 0)
            {
                if (projectedDirt < 0)
                {
                    long shortage = -projectedDirt;
                    errors.Add($"Not enough soil in tank (need {fillUnits - digUnits} units, have {dirtBefore}; short by {shortage} units — use buy_soil or lower terrain first).");
                }
                else if (projectedDirt > DirtCapacity)
                {
                    long excess = projectedDirt - DirtCapacity;
                    errors.Add($"Soil tank would overflow (digging adds {digUnits - fillUnits} units, free space is {DirtCapacity - dirtBefore}; over by {excess} units — use dispose_soil or raise terrain first).");
                }
            }

            if (costCents > 0)
            {
                if (rawCost > int.MaxValue || economy.PeekResource(EconomyManager.Resource.Landscaping, costCents) != costCents)
                    errors.Add(NotEnoughMoneyText());
            }

            bool applied = false;
            int dirtAfter;
            string note = "";

            if (verticesChanged == 0 && errors.Count == 0)
                note = "Terrain already matches the requested shape; no vertices changed.";

            if (!previewOnly && errors.Count == 0 && verticesChanged > 0)
            {
                if (costCents > 0)
                    economy.FetchResource(EconomyManager.Resource.Landscaping, costCents, ItemClass.Service.Beautification, ItemClass.SubService.None, ItemClass.Level.None);

                if (!unlimitedSoil)
                {
                    tm.DirtBuffer = (int)projectedDirt;
                    if (netSoilDeltaLong > 0)
                        tm.m_notEnoughDirt?.Deactivate();
                    else if (netSoilDeltaLong < 0)
                        tm.m_tooMuchDirt?.Deactivate();
                }

                for (int gz = modMinGz; gz <= modMaxGz; gz++)
                {
                    int localRow = (gz - minGz) * boxW;
                    int rawRow = gz * RawStride;
                    for (int gx = modMinGx; gx <= modMaxGx; gx++)
                    {
                        int localIdx = localRow + (gx - minGx);
                        if (weights[localIdx] > 0f)
                            rawHeights[rawRow + gx] = plannedHeights[localIdx];
                    }
                }

                GenericGuide guide = tm.m_terrainToolNotUsed;
                if (guide != null && !guide.m_disabled)
                    guide.Disable();

                FlushTerrainHeights(modMinGx, modMinGz, modMaxGx, modMaxGz);

                applied = true;
                dirtAfter = tm.DirtBuffer;
            }
            else if (previewOnly)
            {
                dirtAfter = unlimitedSoil
                    ? dirtBefore
                    : (int)Math.Max(0L, Math.Min((long)DirtCapacity, projectedDirt));
            }
            else
            {
                dirtAfter = dirtBefore;
            }

            return BuildTerraformResponse(
                normMode, previewOnly, applied, verticesChanged, costCents, soilDelta,
                dirtBefore, dirtAfter, unlimitedSoil,
                minYBefore, maxYBefore, minYAfter, maxYAfter, maxDeltaM,
                clampedToOwned, floodRiskVertices, seaLevel,
                collisions, errors, note);
        }

        private static string HandleSoilTankAction(
            TerrainManager tm,
            EconomyManager economy,
            string normMode,
            bool previewOnly,
            double seaLevel,
            bool unlimitedSoil,
            int dirtBefore)
        {
            List<string> emptyCollisions = new List<string>();
            List<string> errors = new List<string>();

            if (unlimitedSoil)
            {
                return BuildTerraformResponse(
                    normMode, previewOnly, applied: false, verticesChanged: 0, costCents: 0, soilDelta: 0,
                    dirtBefore, dirtBefore, unlimitedSoil: true,
                    0.0, 0.0, 0.0, 0.0, 0.0,
                    clampedToOwned: false, floodRiskVertices: 0, seaLevel,
                    emptyCollisions, errors,
                    note: "Unlimited Soil is active; buying or disposing soil is not needed.");
            }

            bool isBuy = normMode == "buy_soil";
            int target = isBuy ? DirtBuyTarget : DirtDisposeTarget;

            if (isBuy && dirtBefore >= target)
            {
                return BuildTerraformResponse(
                    normMode, previewOnly, applied: false, verticesChanged: 0, costCents: 0, soilDelta: 0,
                    dirtBefore, dirtBefore, unlimitedSoil: false,
                    0.0, 0.0, 0.0, 0.0, 0.0,
                    clampedToOwned: false, floodRiskVertices: 0, seaLevel,
                    emptyCollisions, errors,
                    note: "Soil tank is already at or above 95% capacity; no soil purchase needed.");
            }

            if (!isBuy && dirtBefore <= target)
            {
                return BuildTerraformResponse(
                    normMode, previewOnly, applied: false, verticesChanged: 0, costCents: 0, soilDelta: 0,
                    dirtBefore, dirtBefore, unlimitedSoil: false,
                    0.0, 0.0, 0.0, 0.0, 0.0,
                    clampedToOwned: false, floodRiskVertices: 0, seaLevel,
                    emptyCollisions, errors,
                    note: "Soil tank is already at or below 5% capacity; no soil disposal needed.");
            }

            int soilDelta = target - dirtBefore;
            int movedUnits = Math.Abs(soilDelta);
            int costCents = movedUnits * DirtBuySellPrice;

            if (costCents > 0 && economy.PeekResource(EconomyManager.Resource.Landscaping, costCents) != costCents)
                errors.Add(NotEnoughMoneyText());

            bool applied = false;
            int dirtAfter;
            if (!previewOnly && errors.Count == 0)
            {
                if (costCents > 0)
                    economy.FetchResource(EconomyManager.Resource.Landscaping, costCents, ItemClass.Service.Beautification, ItemClass.SubService.None, ItemClass.Level.None);
                tm.DirtBuffer = target;
                if (isBuy)
                    tm.m_notEnoughDirt?.Deactivate();
                else
                    tm.m_tooMuchDirt?.Deactivate();
                applied = true;
                dirtAfter = tm.DirtBuffer;
            }
            else if (previewOnly)
            {
                dirtAfter = target;
            }
            else
            {
                dirtAfter = dirtBefore;
            }

            return BuildTerraformResponse(
                normMode, previewOnly, applied, verticesChanged: 0, costCents, soilDelta,
                dirtBefore, dirtAfter, unlimitedSoil: false,
                0.0, 0.0, 0.0, 0.0, 0.0,
                clampedToOwned: false, floodRiskVertices: 0, seaLevel,
                emptyCollisions, errors, note: "");
        }

        private static ushort[] ComputePlannedHeights(
            string normMode,
            ushort[] rawHeights,
            float[] weights,
            int minGx,
            int maxGx,
            int minGz,
            int maxGz,
            float levelTargetY,
            float deltaM,
            int softenPasses,
            Vector2 startPt,
            Vector2 endPt,
            float slopeY1,
            float slopeY2)
        {
            int boxW = maxGx - minGx + 1;
            int boxH = maxGz - minGz + 1;
            ushort[] result = new ushort[boxW * boxH];

            if (normMode == "soften")
            {
                int bufMinGx = Mathf.Max(0, minGx - SoftenKernelRadius);
                int bufMaxGx = Mathf.Min(RawResolution, maxGx + SoftenKernelRadius);
                int bufMinGz = Mathf.Max(0, minGz - SoftenKernelRadius);
                int bufMaxGz = Mathf.Min(RawResolution, maxGz + SoftenKernelRadius);
                int bufW = bufMaxGx - bufMinGx + 1;
                int bufH = bufMaxGz - bufMinGz + 1;

                float[] cur = new float[bufW * bufH];
                float[] next = new float[bufW * bufH];

                for (int gz = bufMinGz; gz <= bufMaxGz; gz++)
                {
                    int bufRow = (gz - bufMinGz) * bufW;
                    int rawRow = gz * RawStride;
                    for (int gx = bufMinGx; gx <= bufMaxGx; gx++)
                    {
                        float h = rawHeights[rawRow + gx] * InvHeightScale;
                        cur[bufRow + (gx - bufMinGx)] = h;
                        next[bufRow + (gx - bufMinGx)] = h;
                    }
                }

                float invKernelSq = 1f / (SoftenKernelRadius * SoftenKernelRadius);
                for (int pass = 0; pass < softenPasses; pass++)
                {
                    for (int gz = minGz; gz <= maxGz; gz++)
                    {
                        int localRow = (gz - minGz) * boxW;
                        int bufRow = (gz - bufMinGz) * bufW;
                        int kMinZ = Mathf.Max(bufMinGz, gz - SoftenKernelRadius);
                        int kMaxZ = Mathf.Min(bufMaxGz, gz + SoftenKernelRadius);

                        for (int gx = minGx; gx <= maxGx; gx++)
                        {
                            float w = weights[localRow + (gx - minGx)];
                            int centerIdx = bufRow + (gx - bufMinGx);
                            if (w <= 0f)
                            {
                                next[centerIdx] = cur[centerIdx];
                                continue;
                            }

                            int kMinX = Mathf.Max(bufMinGx, gx - SoftenKernelRadius);
                            int kMaxX = Mathf.Min(bufMaxGx, gx + SoftenKernelRadius);
                            float sum = 0f;
                            float sumW = 0f;

                            for (int kz = kMinZ; kz <= kMaxZ; kz++)
                            {
                                int dz = kz - gz;
                                int dzSq = dz * dz;
                                int kBufRow = (kz - bufMinGz) * bufW;
                                for (int kx = kMinX; kx <= kMaxX; kx++)
                                {
                                    int dx = kx - gx;
                                    float kw = 1f - (dx * dx + dzSq) * invKernelSq;
                                    if (kw > 0f)
                                    {
                                        sum += cur[kBufRow + (kx - bufMinGx)] * kw;
                                        sumW += kw;
                                    }
                                }
                            }

                            float avg = sumW > 0.001f ? sum / sumW : cur[centerIdx];
                            next[centerIdx] = Mathf.Lerp(cur[centerIdx], avg, w);
                        }
                    }

                    float[] swap = cur;
                    cur = next;
                    next = swap;
                }

                for (int gz = minGz; gz <= maxGz; gz++)
                {
                    int localRow = (gz - minGz) * boxW;
                    int bufRow = (gz - bufMinGz) * bufW;
                    int rawRow = gz * RawStride;
                    for (int gx = minGx; gx <= maxGx; gx++)
                    {
                        int localIdx = localRow + (gx - minGx);
                        if (weights[localIdx] <= 0f)
                        {
                            result[localIdx] = rawHeights[rawRow + gx];
                            continue;
                        }
                        float h = cur[bufRow + (gx - bufMinGx)];
                        result[localIdx] = (ushort)Mathf.Clamp(Mathf.RoundToInt(h * HeightScale), 0, 65535);
                    }
                }

                return result;
            }

            Vector2 ab = endPt - startPt;
            float invLenSq = ab.sqrMagnitude > 1e-6f ? 1f / ab.sqrMagnitude : 0f;
            float shiftSign = normMode == "raise" ? 1f : -1f;

            for (int gz = minGz; gz <= maxGz; gz++)
            {
                float vz = (gz - HalfRaw) * RawCellSize;
                int localRow = (gz - minGz) * boxW;
                int rawRow = gz * RawStride;
                for (int gx = minGx; gx <= maxGx; gx++)
                {
                    int localIdx = localRow + (gx - minGx);
                    ushort oldRaw = rawHeights[rawRow + gx];
                    float w = weights[localIdx];
                    if (w <= 0f)
                    {
                        result[localIdx] = oldRaw;
                        continue;
                    }

                    float oldY = oldRaw * InvHeightScale;
                    float newY;
                    if (normMode == "level")
                    {
                        newY = Mathf.Lerp(oldY, levelTargetY, w);
                    }
                    else if (normMode == "raise" || normMode == "lower")
                    {
                        newY = oldY + shiftSign * deltaM * w;
                    }
                    else
                    {
                        float vx = (gx - HalfRaw) * RawCellSize;
                        float t = Mathf.Clamp01(((vx - startPt.x) * ab.x + (vz - startPt.y) * ab.y) * invLenSq);
                        float targetY = Mathf.Lerp(slopeY1, slopeY2, t);
                        newY = Mathf.Lerp(oldY, targetY, w);
                    }

                    result[localIdx] = (ushort)Mathf.Clamp(Mathf.RoundToInt(newY * HeightScale), 0, 65535);
                }
            }

            return result;
        }

        private static void FlushTerrainHeights(int modMinGx, int modMinGz, int modMaxGx, int modMaxGz)
        {
            int uMinX = Mathf.Max(0, modMinGx - 2);
            int uMinZ = Mathf.Max(0, modMinGz - 2);
            int uMaxX = Mathf.Min(RawResolution, modMaxGx + 2);
            int uMaxZ = Mathf.Min(RawResolution, modMaxGz + 2);

            if (uMaxX - uMinX <= UpdateChunkCells && uMaxZ - uMinZ <= UpdateChunkCells)
            {
                TerrainModify.UpdateArea(uMinX, uMinZ, uMaxX, uMaxZ, heights: true, surface: false, zones: false);
                return;
            }

            for (int cz = uMinZ; cz <= uMaxZ; cz += UpdateChunkCells)
            {
                int czEnd = Mathf.Min(uMaxZ, cz + UpdateChunkCells);
                for (int cx = uMinX; cx <= uMaxX; cx += UpdateChunkCells)
                {
                    int cxEnd = Mathf.Min(uMaxX, cx + UpdateChunkCells);
                    TerrainModify.UpdateArea(cx, cz, cxEnd, czEnd, heights: true, surface: false, zones: false);
                }
            }
        }

        private static void ScanStructureCollisions(ref BrushFootprint brush, List<string> collisions)
        {
            const float gridPad = CollisionMargin + 64f;

            BuildingManager bm = Singleton<BuildingManager>.instance;
            if (bm != null && bm.m_buildingGrid != null && collisions.Count < MaxCollisions)
            {
                int minBX = Mathf.Clamp(Mathf.FloorToInt((brush.BoxMinX - gridPad) / BuildingManager.BUILDINGGRID_CELL_SIZE + BuildingManager.BUILDINGGRID_RESOLUTION * 0.5f), 0, BuildingManager.BUILDINGGRID_RESOLUTION - 1);
                int maxBX = Mathf.Clamp(Mathf.FloorToInt((brush.BoxMaxX + gridPad) / BuildingManager.BUILDINGGRID_CELL_SIZE + BuildingManager.BUILDINGGRID_RESOLUTION * 0.5f), 0, BuildingManager.BUILDINGGRID_RESOLUTION - 1);
                int minBZ = Mathf.Clamp(Mathf.FloorToInt((brush.BoxMinZ - gridPad) / BuildingManager.BUILDINGGRID_CELL_SIZE + BuildingManager.BUILDINGGRID_RESOLUTION * 0.5f), 0, BuildingManager.BUILDINGGRID_RESOLUTION - 1);
                int maxBZ = Mathf.Clamp(Mathf.FloorToInt((brush.BoxMaxZ + gridPad) / BuildingManager.BUILDINGGRID_CELL_SIZE + BuildingManager.BUILDINGGRID_RESOLUTION * 0.5f), 0, BuildingManager.BUILDINGGRID_RESOLUTION - 1);

                HashSet<ushort> seenBuildings = new HashSet<ushort>();
                for (int bz = minBZ; bz <= maxBZ && collisions.Count < MaxCollisions; bz++)
                {
                    int rowBase = bz * BuildingManager.BUILDINGGRID_RESOLUTION;
                    for (int bx = minBX; bx <= maxBX && collisions.Count < MaxCollisions; bx++)
                    {
                        ushort id = bm.m_buildingGrid[rowBase + bx];
                        int guard = 0;
                        while (id != 0 && ++guard < 49152 && collisions.Count < MaxCollisions)
                        {
                            Building b = bm.m_buildings.m_buffer[id];
                            ushort next = b.m_nextGridBuilding;
                            if (seenBuildings.Add(id) && BuildingCollidesWithBrush(ref b, ref brush))
                            {
                                string rawName = bm.GetBuildingName(id, InstanceID.Empty);
                                if (string.IsNullOrEmpty(rawName) || rawName.StartsWith("BUILDING_TITLE[", StringComparison.Ordinal))
                                    rawName = b.Info != null ? b.Info.name : "Building";
                                string name = SanitizeCell(rawName ?? "");
                                collisions.Add(Row("building", id.ToString(CultureInfo.InvariantCulture), name));
                            }
                            id = next;
                        }
                    }
                }
            }

            NetManager nm = Singleton<NetManager>.instance;
            if (nm != null && nm.m_segmentGrid != null && collisions.Count < MaxCollisions)
            {
                int minSX = Mathf.Clamp(Mathf.FloorToInt((brush.BoxMinX - gridPad) / NetManager.NODEGRID_CELL_SIZE + NetManager.NODEGRID_RESOLUTION * 0.5f), 0, NetManager.NODEGRID_RESOLUTION - 1);
                int maxSX = Mathf.Clamp(Mathf.FloorToInt((brush.BoxMaxX + gridPad) / NetManager.NODEGRID_CELL_SIZE + NetManager.NODEGRID_RESOLUTION * 0.5f), 0, NetManager.NODEGRID_RESOLUTION - 1);
                int minSZ = Mathf.Clamp(Mathf.FloorToInt((brush.BoxMinZ - gridPad) / NetManager.NODEGRID_CELL_SIZE + NetManager.NODEGRID_RESOLUTION * 0.5f), 0, NetManager.NODEGRID_RESOLUTION - 1);
                int maxSZ = Mathf.Clamp(Mathf.FloorToInt((brush.BoxMaxZ + gridPad) / NetManager.NODEGRID_CELL_SIZE + NetManager.NODEGRID_RESOLUTION * 0.5f), 0, NetManager.NODEGRID_RESOLUTION - 1);

                HashSet<ushort> seenSegments = new HashSet<ushort>();
                for (int sz = minSZ; sz <= maxSZ && collisions.Count < MaxCollisions; sz++)
                {
                    int rowBase = sz * NetManager.NODEGRID_RESOLUTION;
                    for (int sx = minSX; sx <= maxSX && collisions.Count < MaxCollisions; sx++)
                    {
                        ushort id = nm.m_segmentGrid[rowBase + sx];
                        int guard = 0;
                        while (id != 0 && ++guard < 36864 && collisions.Count < MaxCollisions)
                        {
                            NetSegment seg = nm.m_segments.m_buffer[id];
                            ushort next = seg.m_nextGridSegment;
                            if (seenSegments.Add(id) && SegmentCollidesWithBrush(nm, ref seg, ref brush))
                            {
                                NetInfo info = seg.Info;
                                string netType = SanitizeCell(CsaiNetworkNames.Of(info));
                                string segName = SanitizeCell(nm.GetSegmentName(id) ?? "");
                                string desc = string.IsNullOrEmpty(segName) || string.Equals(segName, netType, StringComparison.OrdinalIgnoreCase)
                                    ? netType
                                    : $"{segName} ({netType})";
                                collisions.Add(Row("segment", id.ToString(CultureInfo.InvariantCulture), desc));
                            }
                            id = next;
                        }
                    }
                }
            }
        }

        private static bool BuildingCollidesWithBrush(ref Building b, ref BrushFootprint brush)
        {
            if ((b.m_flags & Building.Flags.Created) == 0 || (b.m_flags & (Building.Flags.Deleted | Building.Flags.Hidden)) != 0)
                return false;

            BuildingInfo info = b.Info;
            if (info == null)
                return false;
            if ((info.m_class.m_layer & (ItemClass.Layer.Default | ItemClass.Layer.WaterStructures)) == 0)
                return false;

            Vector2 centre = new Vector2(b.m_position.x, b.m_position.z);
            float halfW = Mathf.Max(4f, b.Width * 4f);
            float halfL = Mathf.Max(4f, b.Length * 4f);
            float boundRadius = Mathf.Sqrt(halfW * halfW + halfL * halfL);

            if (brush.DistanceOutsideFootprint(centre) > CollisionMargin + boundRadius)
                return false;

            if (brush.DistanceOutsideFootprint(centre) <= CollisionMargin)
                return true;

            float cos = Mathf.Cos(b.m_angle);
            float sin = Mathf.Sin(b.m_angle);
            Vector2 right = new Vector2(cos, sin);
            Vector2 forward = new Vector2(sin, -cos);

            Vector2 rx = right * halfW;
            Vector2 fz = forward * halfL;
            Vector2[] probes =
            {
                centre - rx - fz,
                centre + rx - fz,
                centre + rx + fz,
                centre - rx + fz,
                centre - rx,
                centre + rx,
                centre - fz,
                centre + fz,
            };

            for (int i = 0; i < probes.Length; i++)
            {
                if (brush.DistanceOutsideFootprint(probes[i]) <= CollisionMargin)
                    return true;
            }

            Vector2 refPt = brush.ReferenceCentre;
            Vector2 rel = refPt - centre;
            float projR = Mathf.Abs(Vector2.Dot(rel, right));
            float projF = Mathf.Abs(Vector2.Dot(rel, forward));
            return projR <= halfW + CollisionMargin && projF <= halfL + CollisionMargin;
        }

        private static bool SegmentCollidesWithBrush(NetManager nm, ref NetSegment seg, ref BrushFootprint brush)
        {
            if ((seg.m_flags & NetSegment.Flags.Created) == 0 || (seg.m_flags & NetSegment.Flags.Deleted) != 0)
                return false;

            NetInfo info = seg.Info;
            if (info == null || info.m_netAI == null)
                return false;

            if (info.m_netAI is WaterPipeAI || info.m_netAI is TransportLineAI || info.m_netAI is FlightPathAI || info.m_netAI is ShipPathAI)
                return false;
            if ((info.m_class.m_layer & (ItemClass.Layer.Default | ItemClass.Layer.WaterStructures)) == 0)
                return false;
            if (info.m_netAI.IsUnderground())
                return false;

            NetNode startNode = nm.m_nodes.m_buffer[seg.m_startNode];
            NetNode endNode = nm.m_nodes.m_buffer[seg.m_endNode];
            if ((startNode.m_flags & NetNode.Flags.Underground) != 0 && (endNode.m_flags & NetNode.Flags.Underground) != 0)
                return false;

            float reach = CollisionMargin + Mathf.Max(2f, info.m_halfWidth);
            Bounds bounds = seg.m_bounds;
            if (bounds.max.x + reach < brush.BoxMinX || bounds.min.x - reach > brush.BoxMaxX
                || bounds.max.z + reach < brush.BoxMinZ || bounds.min.z - reach > brush.BoxMaxZ)
            {
                return false;
            }

            Bezier3 bezier = new Bezier3
            {
                a = startNode.m_position,
                d = endNode.m_position,
            };
            bool smoothStart = (startNode.m_flags & NetNode.Flags.Middle) != 0;
            bool smoothEnd = (endNode.m_flags & NetNode.Flags.Middle) != 0;
            NetSegment.CalculateMiddlePoints(bezier.a, seg.m_startDirection, bezier.d, seg.m_endDirection, smoothStart, smoothEnd, out bezier.b, out bezier.c);

            const int samples = 16;
            for (int i = 0; i <= samples; i++)
            {
                Vector3 pt = bezier.Position((float)i / samples);
                if (brush.DistanceOutsideFootprint(new Vector2(pt.x, pt.z)) <= reach)
                    return true;
            }

            return false;
        }

        private static string BuildTerraformResponse(
            string mode,
            bool preview,
            bool applied,
            int verticesChanged,
            int costCents,
            int soilDelta,
            int dirtBefore,
            int dirtAfter,
            bool unlimitedSoil,
            double minYBefore,
            double maxYBefore,
            double minYAfter,
            double maxYAfter,
            double maxDeltaM,
            bool clampedToOwned,
            int floodRiskVertices,
            double seaLevel,
            List<string> collisions,
            List<string> errors,
            string note)
        {
            return CsaiJson.Ok(
                "mode", mode,
                "preview", preview,
                "applied", applied,
                "vertices_changed", verticesChanged,
                "cost_cents", costCents,
                "soil_delta", soilDelta,
                "dirt_buffer_before", dirtBefore,
                "dirt_buffer_after", dirtAfter,
                "dirt_pct_before", DirtPct(dirtBefore),
                "dirt_pct_after", DirtPct(dirtAfter),
                "unlimited_soil", unlimitedSoil,
                "min_y_before", minYBefore,
                "max_y_before", maxYBefore,
                "min_y_after", minYAfter,
                "max_y_after", maxYAfter,
                "max_delta_m", maxDeltaM,
                "clamped_to_owned", clampedToOwned,
                "flood_risk_vertices", floodRiskVertices,
                "sea_level", seaLevel,
                "collisions", collisions.ToArray(),
                "errors", errors.ToArray(),
                "note", note ?? "");
        }

        private static bool IsUnlimitedSoilActive()
        {
            if (!Singleton<PluginManager>.exists)
                return false;
            foreach (PluginManager.PluginInfo item in Singleton<PluginManager>.instance.GetPluginsInfo())
            {
                if (item.isBuiltin && item.isEnabled && item.name == "UnlimitedSoil")
                    return true;
            }
            return false;
        }

        private static double GetSeaLevel(TerrainManager tm)
        {
            return tm.WaterSimulation != null
                ? (double)tm.WaterSimulation.m_nextSeaLevel
                : (double)WaterSimulation.DEFAULT_SEA_LEVEL;
        }

        private static double DirtPct(int dirtBuffer)
        {
            return Math.Max(0.0, Math.Min(100.0, (double)dirtBuffer / DirtCapacity * 100.0));
        }

        private static void SampleNaturalResource(NaturalResourceManager nrm, float x, float z, out bool fertile, out double forestPct)
        {
            int rx = Mathf.Clamp(Mathf.FloorToInt(x / NaturalResourceManager.RESOURCEGRID_CELL_SIZE + 256f), 0, NaturalResourceManager.RESOURCEGRID_RESOLUTION - 1);
            int rz = Mathf.Clamp(Mathf.FloorToInt(z / NaturalResourceManager.RESOURCEGRID_CELL_SIZE + 256f), 0, NaturalResourceManager.RESOURCEGRID_RESOLUTION - 1);
            NaturalResourceManager.ResourceCell cell = nrm.m_naturalResources[rz * NaturalResourceManager.RESOURCEGRID_RESOLUTION + rx];
            fertile = cell.m_fertility > 0;
            forestPct = cell.m_forest / 255.0 * 100.0;
        }

        private static string NotEnoughMoneyText()
        {
            return Locale.Exists("TOOL_ERROR", "NotEnoughMoney")
                ? Locale.Get("TOOL_ERROR", "NotEnoughMoney")
                : "Not enough money!";
        }

        private static float DistanceToSegment2D(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq <= 1e-6f)
                return Vector2.Distance(p, a);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            return Vector2.Distance(p, a + ab * t);
        }

        private static float DistanceToRect2D(Vector2 p, float minX, float maxX, float minZ, float maxZ)
        {
            float dx = p.x < minX ? (minX - p.x) : (p.x > maxX ? (p.x - maxX) : 0f);
            float dz = p.y < minZ ? (minZ - p.y) : (p.y > maxZ ? (p.y - maxZ) : 0f);
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static string SanitizeCell(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "";
            return value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        private static string Row(params string[] fields)
        {
            return string.Join(CsaiBridgeFormat.Separator.ToString(), fields);
        }

        private struct BrushFootprint
        {
            public string Shape;
            public Vector2 Start;
            public Vector2 End;
            public float Radius;
            public float RectMinX;
            public float RectMaxX;
            public float RectMinZ;
            public float RectMaxZ;
            public float BoxMinX;
            public float BoxMaxX;
            public float BoxMinZ;
            public float BoxMaxZ;
            public Vector2 ReferenceCentre;

            public static BrushFootprint Create(string shape, Vector2 start, Vector2 end, float radius)
            {
                BrushFootprint b = new BrushFootprint
                {
                    Shape = shape,
                    Start = start,
                    End = end,
                    Radius = radius,
                };

                if (shape == "circle")
                {
                    b.BoxMinX = start.x - radius;
                    b.BoxMaxX = start.x + radius;
                    b.BoxMinZ = start.y - radius;
                    b.BoxMaxZ = start.y + radius;
                    b.ReferenceCentre = start;
                }
                else if (shape == "stroke")
                {
                    b.BoxMinX = Mathf.Min(start.x, end.x) - radius;
                    b.BoxMaxX = Mathf.Max(start.x, end.x) + radius;
                    b.BoxMinZ = Mathf.Min(start.y, end.y) - radius;
                    b.BoxMaxZ = Mathf.Max(start.y, end.y) + radius;
                    b.ReferenceCentre = (start + end) * 0.5f;
                }
                else
                {
                    b.RectMinX = Mathf.Min(start.x, end.x);
                    b.RectMaxX = Mathf.Max(start.x, end.x);
                    b.RectMinZ = Mathf.Min(start.y, end.y);
                    b.RectMaxZ = Mathf.Max(start.y, end.y);
                    b.BoxMinX = b.RectMinX - RectSkirt;
                    b.BoxMaxX = b.RectMaxX + RectSkirt;
                    b.BoxMinZ = b.RectMinZ - RectSkirt;
                    b.BoxMaxZ = b.RectMaxZ + RectSkirt;
                    b.ReferenceCentre = new Vector2((b.RectMinX + b.RectMaxX) * 0.5f, (b.RectMinZ + b.RectMaxZ) * 0.5f);
                }

                return b;
            }

            public float WeightAt(float vx, float vz, bool raisedCosine)
            {
                Vector2 p = new Vector2(vx, vz);
                if (Shape == "rect")
                {
                    float d = DistanceToRect2D(p, RectMinX, RectMaxX, RectMinZ, RectMaxZ);
                    if (d <= 0f)
                        return 1f;
                    if (d >= RectSkirt)
                        return 0f;
                    return 0.5f * (1f + Mathf.Cos(Mathf.PI * d / RectSkirt));
                }

                float dist = Shape == "circle"
                    ? Vector2.Distance(p, Start)
                    : DistanceToSegment2D(p, Start, End);
                if (dist >= Radius)
                    return 0f;

                if (raisedCosine)
                    return 0.5f * (1f + Mathf.Cos(Mathf.PI * dist / Radius));

                float inner = 0.6f * Radius;
                if (dist <= inner)
                    return 1f;
                float u = (dist - inner) / (Radius - inner);
                return 0.5f * (1f + Mathf.Cos(Mathf.PI * u));
            }

            public float DistanceOutsideFootprint(Vector2 p)
            {
                if (Shape == "circle")
                    return Mathf.Max(0f, Vector2.Distance(p, Start) - Radius);
                if (Shape == "stroke")
                    return Mathf.Max(0f, DistanceToSegment2D(p, Start, End) - Radius);
                return Mathf.Max(0f, DistanceToRect2D(p, RectMinX, RectMaxX, RectMinZ, RectMaxZ) - RectSkirt);
            }
        }
    }
}
