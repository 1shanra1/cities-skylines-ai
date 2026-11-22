using System;
using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
using ColossalFramework.Globalization;
using ColossalFramework.Math;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiDistricts
    {
        private const int GridSize = 512;
        private const float CellSize = 19.2f;
        private const double CellAreaM2 = 368.64;
        private const int MaxDistricts = 127;
        private const float MinPaintRadius = 36.7f;
        private const float MaxPaintRadius = 500f;
        private const float MinEraseRadius = 19.2f;
        private const float MinRectSide = 40f;
        private const int BrushPadCells = 12;

        private static readonly PositionData<DistrictPolicies.Policies>[] ServicePolicies =
            Utils.GetOrderedEnumData<DistrictPolicies.Policies>("Services");

        private static readonly PositionData<DistrictPolicies.Policies>[] TaxationPolicies =
            Utils.GetOrderedEnumData<DistrictPolicies.Policies>("Taxation");

        private static readonly PositionData<DistrictPolicies.Policies>[] CityPlanningPolicies =
            Utils.GetOrderedEnumData<DistrictPolicies.Policies>("CityPlanning");

        public static string ListDistricts()
        {
            bool unlocked = ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Districts);
            string unlockText = unlocked
                ? ""
                : CsaiEconomy.UnlockText(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Districts));

            DistrictManager dm = Singleton<DistrictManager>.instance;
            List<string> rows = new List<string>();

            for (byte id = 1; id <= MaxDistricts; id++)
            {
                District d = dm.m_districts.m_buffer[id];
                if (!IsActiveDistrict(ref d))
                    continue;

                string name = SanitizeCell(dm.GetDistrictName(id) ?? "");
                double areaM2 = (d.m_totalAlpha / 255.0) * CellAreaM2;
                double areaHa = areaM2 / 10000.0;
                GetDistrictCentre(dm, id, ref d, out double centreX, out double centreZ);

                List<string> policyNames = new List<string>();
                CollectActivePolicyNames(dm, id, policyNames, null);
                bool statsPending = d.m_populationData.m_tempCount == 10000000u && d.m_populationData.m_finalCount == 0;

                rows.Add(Row(
                    id.ToString(CultureInfo.InvariantCulture),
                    name,
                    areaHa.ToString("0.00", CultureInfo.InvariantCulture),
                    centreX.ToString("0.0", CultureInfo.InvariantCulture),
                    centreZ.ToString("0.0", CultureInfo.InvariantCulture),
                    ((int)d.m_populationData.m_finalCount).ToString(CultureInfo.InvariantCulture),
                    ((int)d.m_residentialData.m_finalAliveCount).ToString(CultureInfo.InvariantCulture),
                    d.GetWorkerCount().ToString(CultureInfo.InvariantCulture),
                    d.GetWorkplaceCount().ToString(CultureInfo.InvariantCulture),
                    IndustrySpecializationLabel(ref d),
                    policyNames.Count.ToString(CultureInfo.InvariantCulture),
                    string.Join(", ", policyNames.ToArray()),
                    statsPending ? "1" : "0"));
            }

            return CsaiJson.Ok(
                "unlocked", unlocked,
                "unlock_text", unlockText,
                "count", rows.Count,
                "max_districts", MaxDistricts,
                "districts", rows.ToArray());
        }

        public static string InspectDistrict(string districtRef)
        {
            DistrictManager dm = Singleton<DistrictManager>.instance;
            if (!TryResolveDistrict(dm, districtRef, out byte id, out string reason))
                return CsaiJson.Ok("found", false, "kind", "", "reason", reason);

            District d = dm.m_districts.m_buffer[id];
            string name = dm.GetDistrictName(id) ?? "";
            double areaM2 = (d.m_totalAlpha / 255.0) * CellAreaM2;
            double areaHa = areaM2 / 10000.0;

            dm.GetDistrictArea(id, out int minX, out int minZ, out int maxX, out int maxZ);
            double minWorldX = 0.0;
            double maxWorldX = 0.0;
            double minWorldZ = 0.0;
            double maxWorldZ = 0.0;
            if (minX <= maxX && minZ <= maxZ)
            {
                minWorldX = (minX - 256) * (double)CellSize;
                maxWorldX = (maxX + 1 - 256) * (double)CellSize;
                minWorldZ = (minZ - 256) * (double)CellSize;
                maxWorldZ = (maxZ + 1 - 256) * (double)CellSize;
            }

            double centreX;
            double centreZ;
            if (d.m_nameLocation.x > -4900f && d.m_nameLocation.z > -4900f)
            {
                centreX = d.m_nameLocation.x;
                centreZ = d.m_nameLocation.z;
            }
            else if (minX <= maxX && minZ <= maxZ)
            {
                centreX = (minWorldX + maxWorldX) * 0.5;
                centreZ = (minWorldZ + maxWorldZ) * 0.5;
            }
            else
            {
                centreX = 0.0;
                centreZ = 0.0;
            }

            bool statsPending = d.m_populationData.m_tempCount == 10000000u && d.m_populationData.m_finalCount == 0;
            int touristsWeekly = (int)(d.m_tourist1Data.m_averageVisits + d.m_tourist2Data.m_averageVisits + d.m_tourist3Data.m_averageVisits);

            double avgLevelRes = d.m_residentialData.m_finalHomeOrWorkCount > 0 ? d.m_residentialData.m_finalLevel / 50.0 + 1.0 : 0.0;
            double avgLevelCom = d.m_commercialData.m_finalHomeOrWorkCount > 0 ? d.m_commercialData.m_finalLevel / 50.0 + 1.0 : 0.0;
            double avgLevelInd = d.m_industrialData.m_finalHomeOrWorkCount > 0 ? d.m_industrialData.m_finalLevel / 50.0 + 1.0 : 0.0;
            double avgLevelOff = d.m_officeData.m_finalHomeOrWorkCount > 0 ? d.m_officeData.m_finalLevel / 50.0 + 1.0 : 0.0;

            List<string> policyRows = new List<string>();
            CollectActivePolicyNames(dm, id, null, policyRows);

            return CsaiJson.Ok(
                "found", true,
                "kind", "district",
                "id", (int)id,
                "name", name,
                "area_m2", areaM2,
                "area_ha", areaHa,
                "centre_x", centreX,
                "centre_z", centreZ,
                "min_x", minWorldX,
                "max_x", maxWorldX,
                "min_z", minWorldZ,
                "max_z", maxWorldZ,
                "stats_pending", statsPending,
                "population", (int)d.m_populationData.m_finalCount,
                "population_delta", d.m_populationData.GetWeeklyDelta(),
                "happiness", (int)d.m_finalHappiness,
                "age_counts", new[]
                {
                    (int)d.m_childData.m_finalCount,
                    (int)d.m_teenData.m_finalCount,
                    (int)d.m_youngData.m_finalCount,
                    (int)d.m_adultData.m_finalCount,
                    (int)d.m_seniorData.m_finalCount,
                },
                "households", (int)d.m_residentialData.m_finalAliveCount,
                "household_capacity", (int)d.m_residentialData.m_finalHomeOrWorkCount,
                "workers", d.GetWorkerCount(),
                "workplaces", d.GetWorkplaceCount(),
                "unemployment_pct", d.GetUnemployment(),
                "education_rates", new[]
                {
                    d.GetEducation1Rate(),
                    d.GetEducation2Rate(),
                    d.GetEducation3Rate(),
                },
                "tourists_weekly", touristsWeekly,
                "land_value", d.GetLandValue(),
                "ground_pollution_pct", d.GetGroundPollution(),
                "crime_rate_pct", (int)d.m_finalCrimeRate,
                "avg_level_res", avgLevelRes,
                "avg_level_com", avgLevelCom,
                "avg_level_ind", avgLevelInd,
                "avg_level_off", avgLevelOff,
                "specialization", IndustrySpecializationLabel(ref d),
                "policies", policyRows.ToArray());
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
            RequireDistrictsUnlocked();

            string normShape = (shape ?? "").Trim().ToLowerInvariant();
            if (normShape != "circle" && normShape != "stroke" && normShape != "rect")
                throw new ArgumentException($"unknown district shape '{shape}' (choose circle, stroke, or rect)");

            if (normShape == "circle" || normShape == "stroke")
            {
                if (radius < MinPaintRadius || radius > MaxPaintRadius)
                    throw new ArgumentException($"paint radius must be between {MinPaintRadius.ToString("0.0", CultureInfo.InvariantCulture)} and {MaxPaintRadius.ToString("0", CultureInfo.InvariantCulture)} m");
                if (normShape == "stroke" && !end.HasValue)
                    throw new ArgumentException("stroke shape requires an end position");
            }
            else
            {
                if (!end.HasValue)
                    throw new ArgumentException("rect shape requires an end position");
                if (Mathf.Abs(end.Value.x - start.x) < MinRectSide || Mathf.Abs(end.Value.y - start.y) < MinRectSide)
                    throw new ArgumentException($"rect width and height must each be at least {MinRectSide.ToString("0", CultureInfo.InvariantCulture)} m");
            }

            DistrictManager dm = Singleton<DistrictManager>.instance;
            GameAreaManager areas = Singleton<GameAreaManager>.instance;

            bool extending = !string.IsNullOrEmpty(districtRef);
            byte districtId = 0;
            if (extending)
            {
                if (!TryResolveDistrict(dm, districtRef, out districtId, out string reason))
                    throw new ArgumentException(reason);
            }
            else
            {
                if (!dm.CheckLimits())
                    throw new InvalidOperationException($"maximum number of districts ({MaxDistricts}) reached");
            }

            Vector3 startPos = new Vector3(start.x, 0f, start.y);
            Vector3 endPos = normShape == "stroke" ? new Vector3(end.Value.x, 0f, end.Value.y) : startPos;

            float minWX, maxWX, minWZ, maxWZ;
            int minGX, maxGX, minGZ, maxGZ;
            bool extendsOutsideGrid;

            if (normShape == "rect")
            {
                minWX = Mathf.Min(start.x, end.Value.x);
                maxWX = Mathf.Max(start.x, end.Value.x);
                minWZ = Mathf.Min(start.y, end.Value.y);
                maxWZ = Mathf.Max(start.y, end.Value.y);
                extendsOutsideGrid = minWX < -4915.2f || maxWX > 4915.2f || minWZ < -4915.2f || maxWZ > 4915.2f;
                minGX = Mathf.Clamp(Mathf.FloorToInt(minWX / CellSize + 256f), 0, GridSize - 1);
                maxGX = Mathf.Clamp(Mathf.FloorToInt(maxWX / CellSize + 256f), 0, GridSize - 1);
                minGZ = Mathf.Clamp(Mathf.FloorToInt(minWZ / CellSize + 256f), 0, GridSize - 1);
                maxGZ = Mathf.Clamp(Mathf.FloorToInt(maxWZ / CellSize + 256f), 0, GridSize - 1);
            }
            else
            {
                Vector3 minP = Vector3.Min(startPos, endPos);
                Vector3 maxP = Vector3.Max(startPos, endPos);
                minWX = minP.x - radius;
                maxWX = maxP.x + radius;
                minWZ = minP.z - radius;
                maxWZ = maxP.z + radius;
                extendsOutsideGrid = minWX < -4915.2f || maxWX > 4915.2f || minWZ < -4915.2f || maxWZ > 4915.2f;
                minGX = Mathf.Max((int)((minP.x - radius) / CellSize + GridSize * 0.5f), 0);
                minGZ = Mathf.Max((int)((minP.z - radius) / CellSize + GridSize * 0.5f), 0);
                maxGX = Mathf.Min((int)((maxP.x + radius) / CellSize + GridSize * 0.5f), GridSize - 1);
                maxGZ = Mathf.Min((int)((maxP.z + radius) / CellSize + GridSize * 0.5f), GridSize - 1);
            }

            int ownedCount = 0;
            int outOfAreaCount = 0;
            for (int gz = minGZ; gz <= maxGZ; gz++)
            {
                for (int gx = minGX; gx <= maxGX; gx++)
                {
                    Vector3 cellPos = CellCenter(gx, gz);
                    bool inShape = normShape == "rect"
                        ? (cellPos.x >= minWX && cellPos.x <= maxWX && cellPos.z >= minWZ && cellPos.z <= maxWZ)
                        : (Mathf.Sqrt(Segment3.DistanceSqr(startPos, endPos, cellPos)) < radius);
                    if (!inShape)
                        continue;

                    if (areas.PointOutOfArea(cellPos))
                        outOfAreaCount++;
                    else
                        ownedCount++;
                }
            }

            if (ownedCount == 0)
                throw new InvalidOperationException("requested area is outside your owned map tiles");

            bool clampedToOwned = outOfAreaCount > 0 || extendsOutsideGrid;

            SnapshotDistricts(dm, out uint[] beforeAlpha, out string[] beforeName);

            List<string> errors = new List<string>();
            int cellsChanged = 0;
            int cellsSkipped = 0;
            int cellsOverwritten = 0;

            if (previewOnly)
            {
                uint[] removedAlpha = new uint[128];
                long addedTargetAlpha = 0;
                double sumX = 0.0;
                double sumZ = 0.0;
                double sumWeight = 0.0;

                for (int gz = minGZ; gz <= maxGZ; gz++)
                {
                    for (int gx = minGX; gx <= maxGX; gx++)
                    {
                        Vector3 cellPos = CellCenter(gx, gz);
                        int desiredAlpha;
                        bool inRequestedOwned;

                        if (normShape == "rect")
                        {
                            if (!(cellPos.x >= minWX && cellPos.x <= maxWX && cellPos.z >= minWZ && cellPos.z <= maxWZ))
                                continue;
                            if (areas.PointOutOfArea(cellPos))
                                continue;
                            desiredAlpha = 255;
                            inRequestedOwned = true;
                        }
                        else
                        {
                            Vector3 clamped = cellPos;
                            if (!areas.ClampPoint(ref clamped))
                                continue;
                            float dist = Mathf.Sqrt(Segment3.DistanceSqr(startPos, endPos, cellPos));
                            float a = dist - radius + CellSize * 2f;
                            float clampDist = Vector3.Distance(clamped, cellPos);
                            float combined = Mathf.Max(a, clampDist) - CellSize * 2f;
                            float alpha01 = Mathf.Clamp01(-combined / (CellSize * 2f));
                            if (alpha01 <= 0f)
                                continue;
                            desiredAlpha = Mathf.Clamp((int)(256f * alpha01), 0, 255);
                            inRequestedOwned = dist < radius && clampDist <= 1f;
                        }

                        DistrictManager.Cell oldCell = dm.m_districtGrid[gz * GridSize + gx];
                        DistrictManager.Cell newCell;
                        bool force = normShape != "rect" && areas.PointOutOfArea(cellPos);

                        if (force)
                        {
                            int cur = districtId != 0 ? GetAlpha(ref oldCell, districtId) : 0;
                            int clampedAlpha = Mathf.Clamp(cur, desiredAlpha, 255);
                            newCell = new DistrictManager.Cell
                            {
                                m_district1 = districtId != 0 ? districtId : (byte)255,
                                m_alpha1 = (byte)clampedAlpha,
                                m_district2 = 0,
                                m_alpha2 = (byte)(255 - clampedAlpha),
                            };
                        }
                        else
                        {
                            byte previewTarget = districtId != 0 ? districtId : (byte)255;
                            newCell = ComputePaintedCell(oldCell, previewTarget, desiredAlpha, overwrite);
                        }

                        byte previewId = districtId != 0 ? districtId : (byte)255;
                        int oldTargetAlpha = districtId != 0 ? GetAlpha(ref oldCell, districtId) : 0;
                        int newTargetAlpha = GetAlpha(ref newCell, previewId);

                        if (newTargetAlpha > oldTargetAlpha)
                        {
                            cellsChanged++;
                            int delta = newTargetAlpha - oldTargetAlpha;
                            addedTargetAlpha += delta;
                            sumX += cellPos.x * delta;
                            sumZ += cellPos.z * delta;
                            sumWeight += delta;

                            if (oldCell.m_district1 != 0 && oldCell.m_district1 != districtId)
                            {
                                int oldOther = OtherDistrictAlpha(ref oldCell, districtId);
                                int newOther = OtherDistrictAlpha(ref newCell, previewId);
                                if (newOther < oldOther)
                                    cellsOverwritten++;
                            }

                            AccumulateRemovedAlphas(ref oldCell, ref newCell, districtId, previewId, removedAlpha);
                        }
                        else if (!overwrite && inRequestedOwned && oldCell.m_district1 != 0 && oldCell.m_district1 != districtId)
                        {
                            cellsSkipped++;
                        }
                    }
                }

                if (cellsChanged == 0)
                    errors.Add("no cells would be painted (the area may already belong to another district — pass --overwrite to paint over existing districts)");

                List<string> affectedPreview = new List<string>();
                for (byte i = 1; i <= MaxDistricts; i++)
                {
                    if (i == districtId || beforeAlpha[i] == 0)
                        continue;
                    if (removedAlpha[i] == 0)
                        continue;
                    string status = removedAlpha[i] >= beforeAlpha[i] ? "removed" : "shrunk";
                    affectedPreview.Add(Row(i.ToString(CultureInfo.InvariantCulture), SanitizeCell(beforeName[i]), status));
                }

                long totalAlpha = (extending ? beforeAlpha[districtId] : 0L) + addedTargetAlpha;
                double previewAreaHa = (totalAlpha / 255.0) * CellAreaM2 / 10000.0;
                double previewCentreX;
                double previewCentreZ;
                if (extending && beforeAlpha[districtId] > 0)
                {
                    District existing = dm.m_districts.m_buffer[districtId];
                    GetDistrictCentre(dm, districtId, ref existing, out double ex, out double ez);
                    double totalW = beforeAlpha[districtId] + sumWeight;
                    previewCentreX = totalW > 0 ? (ex * beforeAlpha[districtId] + sumX) / totalW : ex;
                    previewCentreZ = totalW > 0 ? (ez * beforeAlpha[districtId] + sumZ) / totalW : ez;
                }
                else if (sumWeight > 0.0)
                {
                    previewCentreX = sumX / sumWeight;
                    previewCentreZ = sumZ / sumWeight;
                }
                else
                {
                    previewCentreX = (start.x + (end.HasValue ? end.Value.x : start.x)) * 0.5;
                    previewCentreZ = (start.y + (end.HasValue ? end.Value.y : start.y)) * 0.5;
                }

                string previewName = extending
                    ? (dm.GetDistrictName(districtId) ?? "")
                    : (customName ?? "").Trim();

                return CsaiJson.Ok(
                    "preview", true,
                    "created", false,
                    "district_id", (int)districtId,
                    "name", previewName,
                    "cells_changed", cellsChanged,
                    "cells_skipped_existing", cellsSkipped,
                    "cells_overwritten", cellsOverwritten,
                    "clamped_to_owned", clampedToOwned,
                    "area_ha", previewAreaHa,
                    "centre_x", previewCentreX,
                    "centre_z", previewCentreZ,
                    "affected_districts", affectedPreview.ToArray(),
                    "errors", errors.ToArray());
            }

            bool created = false;
            if (!extending)
            {
                if (!dm.CreateDistrict(out districtId))
                    throw new InvalidOperationException($"maximum number of districts ({MaxDistricts}) reached");
                created = true;
            }

            if (normShape == "rect")
            {
                int modMinX = GridSize;
                int modMaxX = -1;
                int modMinZ = GridSize;
                int modMaxZ = -1;

                for (int gz = minGZ; gz <= maxGZ; gz++)
                {
                    for (int gx = minGX; gx <= maxGX; gx++)
                    {
                        Vector3 cellPos = CellCenter(gx, gz);
                        if (!(cellPos.x >= minWX && cellPos.x <= maxWX && cellPos.z >= minWZ && cellPos.z <= maxWZ))
                            continue;
                        if (areas.PointOutOfArea(cellPos))
                            continue;

                        DistrictManager.Cell oldCell = dm.m_districtGrid[gz * GridSize + gx];
                        DistrictManager.Cell newCell = ComputePaintedCell(oldCell, districtId, 255, overwrite);

                        if (GetAlpha(ref newCell, districtId) > GetAlpha(ref oldCell, districtId))
                        {
                            dm.ModifyCell(gx, gz, newCell);
                            cellsChanged++;
                            if (oldCell.m_district1 != 0 && oldCell.m_district1 != districtId)
                            {
                                int oldOther = OtherDistrictAlpha(ref oldCell, districtId);
                                int newOther = OtherDistrictAlpha(ref newCell, districtId);
                                if (newOther < oldOther)
                                    cellsOverwritten++;
                            }
                            if (gx < modMinX) modMinX = gx;
                            if (gx > modMaxX) modMaxX = gx;
                            if (gz < modMinZ) modMinZ = gz;
                            if (gz > modMaxZ) modMaxZ = gz;
                        }
                        else if (!overwrite && oldCell.m_district1 != 0 && oldCell.m_district1 != districtId)
                        {
                            cellsSkipped++;
                        }
                    }
                }

                if (modMinX <= modMaxX)
                {
                    dm.AreaModified(modMinX, modMinZ, modMaxX, modMaxZ, fullUpdate: true);
                    dm.m_districtsNotUsed?.Disable();
                }
            }
            else
            {
                int snapMinX = Mathf.Max(minGX - BrushPadCells, 0);
                int snapMaxX = Mathf.Min(maxGX + BrushPadCells, GridSize - 1);
                int snapMinZ = Mathf.Max(minGZ - BrushPadCells, 0);
                int snapMaxZ = Mathf.Min(maxGZ + BrushPadCells, GridSize - 1);
                int snapW = snapMaxX - snapMinX + 1;
                int snapH = snapMaxZ - snapMinZ + 1;

                DistrictManager.Cell[] snapshot = new DistrictManager.Cell[snapW * snapH];
                for (int gz = snapMinZ; gz <= snapMaxZ; gz++)
                {
                    int rowBase = (gz - snapMinZ) * snapW;
                    int gridBase = gz * GridSize;
                    for (int gx = snapMinX; gx <= snapMaxX; gx++)
                        snapshot[rowBase + (gx - snapMinX)] = dm.m_districtGrid[gridBase + gx];
                }

                DistrictTool.ApplyBrush(DistrictTool.Layer.Districts, districtId, radius, startPos, endPos, !overwrite);

                for (int gz = snapMinZ; gz <= snapMaxZ; gz++)
                {
                    int rowBase = (gz - snapMinZ) * snapW;
                    int gridBase = gz * GridSize;
                    for (int gx = snapMinX; gx <= snapMaxX; gx++)
                    {
                        DistrictManager.Cell oldCell = snapshot[rowBase + (gx - snapMinX)];
                        DistrictManager.Cell newCell = dm.m_districtGrid[gridBase + gx];

                        int oldTarget = GetAlpha(ref oldCell, districtId);
                        int newTarget = GetAlpha(ref newCell, districtId);
                        if (newTarget > oldTarget)
                        {
                            cellsChanged++;
                            if (oldCell.m_district1 != 0 && oldCell.m_district1 != districtId)
                            {
                                int oldOther = OtherDistrictAlpha(ref oldCell, districtId);
                                int newOther = OtherDistrictAlpha(ref newCell, districtId);
                                if (newOther < oldOther)
                                    cellsOverwritten++;
                            }
                        }
                        else if (!overwrite && gx >= minGX && gx <= maxGX && gz >= minGZ && gz <= maxGZ
                            && oldCell.m_district1 != 0 && oldCell.m_district1 != districtId)
                        {
                            Vector3 cellPos = CellCenter(gx, gz);
                            if (Mathf.Sqrt(Segment3.DistanceSqr(startPos, endPos, cellPos)) < radius && !areas.PointOutOfArea(cellPos))
                                cellsSkipped++;
                        }
                    }
                }
            }

            if (created && dm.m_districts.m_buffer[districtId].m_totalAlpha == 0)
            {
                dm.ReleaseDistrict(districtId);
                dm.NamesModified();
                throw new InvalidOperationException("no cells were painted (the area may already belong to another district — pass --overwrite to paint over existing districts)");
            }

            ReleaseEmptyDistricts(dm);

            string trimmedCustomName = (customName ?? "").Trim();
            if (!string.IsNullOrEmpty(trimmedCustomName))
                ApplyDistrictName(dm, districtId, trimmedCustomName);

            dm.NamesModified();

            District finalDistrict = dm.m_districts.m_buffer[districtId];
            string finalName = dm.GetDistrictName(districtId) ?? "";
            double finalAreaHa = (finalDistrict.m_totalAlpha / 255.0) * CellAreaM2 / 10000.0;
            GetDistrictCentre(dm, districtId, ref finalDistrict, out double finalCentreX, out double finalCentreZ);

            List<string> affectedRows = new List<string>();
            for (byte i = 1; i <= MaxDistricts; i++)
            {
                if (i == districtId || beforeAlpha[i] == 0)
                    continue;
                District cur = dm.m_districts.m_buffer[i];
                uint afterAlpha = IsActiveDistrict(ref cur) ? cur.m_totalAlpha : 0u;
                if (afterAlpha == 0)
                    affectedRows.Add(Row(i.ToString(CultureInfo.InvariantCulture), SanitizeCell(beforeName[i]), "removed"));
                else if (afterAlpha < beforeAlpha[i])
                    affectedRows.Add(Row(i.ToString(CultureInfo.InvariantCulture), SanitizeCell(beforeName[i]), "shrunk"));
            }

            return CsaiJson.Ok(
                "preview", false,
                "created", created,
                "district_id", (int)districtId,
                "name", finalName,
                "cells_changed", cellsChanged,
                "cells_skipped_existing", cellsSkipped,
                "cells_overwritten", cellsOverwritten,
                "clamped_to_owned", clampedToOwned,
                "area_ha", finalAreaHa,
                "centre_x", finalCentreX,
                "centre_z", finalCentreZ,
                "affected_districts", affectedRows.ToArray(),
                "errors", errors.ToArray());
        }

        public static string EraseDistrict(
            string mode,
            string districtRef,
            Vector2? start,
            Vector2? end,
            float radius,
            bool previewOnly)
        {
            RequireDistrictsUnlocked();

            string normMode = (mode ?? "").Trim().ToLowerInvariant();
            if (normMode != "all" && normMode != "circle" && normMode != "stroke" && normMode != "rect")
                throw new ArgumentException($"unknown erase mode '{mode}' (choose all, circle, stroke, or rect)");

            DistrictManager dm = Singleton<DistrictManager>.instance;
            GameAreaManager areas = Singleton<GameAreaManager>.instance;

            byte filterId = 0;
            if (normMode == "all")
            {
                if (string.IsNullOrEmpty(districtRef))
                    throw new ArgumentException("erase mode 'all' requires a district name or id");
                if (!TryResolveDistrict(dm, districtRef, out filterId, out string reason))
                    throw new ArgumentException(reason);
            }
            else
            {
                if (!string.IsNullOrEmpty(districtRef))
                {
                    if (!TryResolveDistrict(dm, districtRef, out filterId, out string reason))
                        throw new ArgumentException(reason);
                }

                if (normMode == "circle" || normMode == "stroke")
                {
                    if (!start.HasValue)
                        throw new ArgumentException($"{normMode} erase requires a start position");
                    if (normMode == "stroke" && !end.HasValue)
                        throw new ArgumentException("stroke erase requires an end position");
                    if (radius < MinEraseRadius || radius > MaxPaintRadius)
                        throw new ArgumentException($"erase radius must be between {MinEraseRadius.ToString("0.0", CultureInfo.InvariantCulture)} and {MaxPaintRadius.ToString("0", CultureInfo.InvariantCulture)} m");
                }
                else
                {
                    if (!start.HasValue || !end.HasValue)
                        throw new ArgumentException("rect erase requires both start and end positions");
                    if (Mathf.Approximately(start.Value.x, end.Value.x) || Mathf.Approximately(start.Value.y, end.Value.y))
                        throw new ArgumentException("rect erase must have non-zero width and height");
                }
            }

            SnapshotDistricts(dm, out uint[] beforeAlpha, out string[] beforeName);
            uint[] removedAlphaPreview = new uint[128];
            List<string> errors = new List<string>();
            int cellsErased = 0;

            if (normMode == "all")
            {
                int modMinX = GridSize;
                int modMaxX = -1;
                int modMinZ = GridSize;
                int modMaxZ = -1;

                for (int gz = 0; gz < GridSize; gz++)
                {
                    int row = gz * GridSize;
                    for (int gx = 0; gx < GridSize; gx++)
                    {
                        DistrictManager.Cell oldCell = dm.m_districtGrid[row + gx];
                        int alpha = GetAlpha(ref oldCell, filterId);
                        if (alpha == 0)
                            continue;

                        cellsErased++;
                        if (previewOnly)
                        {
                            removedAlphaPreview[filterId] += (uint)alpha;
                        }
                        else
                        {
                            DistrictManager.Cell newCell = ReduceDistrictAlphaInCell(oldCell, filterId, 0);
                            dm.ModifyCell(gx, gz, newCell);
                            if (gx < modMinX) modMinX = gx;
                            if (gx > modMaxX) modMaxX = gx;
                            if (gz < modMinZ) modMinZ = gz;
                            if (gz > modMaxZ) modMaxZ = gz;
                        }
                    }
                }

                if (!previewOnly)
                {
                    if (modMinX <= modMaxX)
                        dm.AreaModified(modMinX, modMinZ, modMaxX, modMaxZ, fullUpdate: true);
                    if ((dm.m_districts.m_buffer[filterId].m_flags & District.Flags.Created) != 0)
                        dm.ReleaseDistrict(filterId);
                    ReleaseEmptyDistricts(dm);
                    dm.NamesModified();
                }
            }
            else if (normMode == "rect")
            {
                float minWX = Mathf.Min(start.Value.x, end.Value.x);
                float maxWX = Mathf.Max(start.Value.x, end.Value.x);
                float minWZ = Mathf.Min(start.Value.y, end.Value.y);
                float maxWZ = Mathf.Max(start.Value.y, end.Value.y);

                int minGX = Mathf.Clamp(Mathf.CeilToInt(minWX / CellSize + 255.5f), 0, GridSize - 1);
                int maxGX = Mathf.Clamp(Mathf.FloorToInt(maxWX / CellSize + 255.5f), 0, GridSize - 1);
                if (minGX > maxGX)
                {
                    int midX = Mathf.Clamp(Mathf.FloorToInt(((minWX + maxWX) * 0.5f) / CellSize + 256f), 0, GridSize - 1);
                    minGX = maxGX = midX;
                }

                int minGZ = Mathf.Clamp(Mathf.CeilToInt(minWZ / CellSize + 255.5f), 0, GridSize - 1);
                int maxGZ = Mathf.Clamp(Mathf.FloorToInt(maxWZ / CellSize + 255.5f), 0, GridSize - 1);
                if (minGZ > maxGZ)
                {
                    int midZ = Mathf.Clamp(Mathf.FloorToInt(((minWZ + maxWZ) * 0.5f) / CellSize + 256f), 0, GridSize - 1);
                    minGZ = maxGZ = midZ;
                }

                int modMinX = GridSize;
                int modMaxX = -1;
                int modMinZ = GridSize;
                int modMaxZ = -1;

                for (int gz = minGZ; gz <= maxGZ; gz++)
                {
                    int row = gz * GridSize;
                    for (int gx = minGX; gx <= maxGX; gx++)
                    {
                        DistrictManager.Cell oldCell = dm.m_districtGrid[row + gx];
                        if (filterId != 0)
                        {
                            int alpha = GetAlpha(ref oldCell, filterId);
                            if (alpha == 0)
                                continue;
                            cellsErased++;
                            if (previewOnly)
                            {
                                removedAlphaPreview[filterId] += (uint)alpha;
                            }
                            else
                            {
                                DistrictManager.Cell newCell = ReduceDistrictAlphaInCell(oldCell, filterId, 0);
                                dm.ModifyCell(gx, gz, newCell);
                                if (gx < modMinX) modMinX = gx;
                                if (gx > modMaxX) modMaxX = gx;
                                if (gz < modMinZ) modMinZ = gz;
                                if (gz > modMaxZ) modMaxZ = gz;
                            }
                        }
                        else
                        {
                            if (NonZeroDistrictAlpha(ref oldCell) == 0)
                                continue;
                            cellsErased++;
                            if (previewOnly)
                            {
                                AccumulateAllNonZeroAlphas(ref oldCell, removedAlphaPreview);
                            }
                            else
                            {
                                DistrictManager.Cell emptyCell = new DistrictManager.Cell
                                {
                                    m_district1 = 0,
                                    m_alpha1 = 255,
                                };
                                dm.ModifyCell(gx, gz, emptyCell);
                                if (gx < modMinX) modMinX = gx;
                                if (gx > modMaxX) modMaxX = gx;
                                if (gz < modMinZ) modMinZ = gz;
                                if (gz > modMaxZ) modMaxZ = gz;
                            }
                        }
                    }
                }

                if (!previewOnly)
                {
                    if (modMinX <= modMaxX)
                        dm.AreaModified(modMinX, modMinZ, modMaxX, modMaxZ, fullUpdate: true);
                    ReleaseEmptyDistricts(dm);
                    dm.NamesModified();
                }
            }
            else
            {
                Vector3 startPos = new Vector3(start.Value.x, 0f, start.Value.y);
                Vector3 endPos = normMode == "stroke" ? new Vector3(end.Value.x, 0f, end.Value.y) : startPos;
                Vector3 minP = Vector3.Min(startPos, endPos);
                Vector3 maxP = Vector3.Max(startPos, endPos);

                int minGX = Mathf.Max((int)((minP.x - radius) / CellSize + GridSize * 0.5f), 0);
                int minGZ = Mathf.Max((int)((minP.z - radius) / CellSize + GridSize * 0.5f), 0);
                int maxGX = Mathf.Min((int)((maxP.x + radius) / CellSize + GridSize * 0.5f), GridSize - 1);
                int maxGZ = Mathf.Min((int)((maxP.z + radius) / CellSize + GridSize * 0.5f), GridSize - 1);

                if (filterId == 0 && !previewOnly)
                {
                    int snapMinX = Mathf.Max(minGX - BrushPadCells, 0);
                    int snapMaxX = Mathf.Min(maxGX + BrushPadCells, GridSize - 1);
                    int snapMinZ = Mathf.Max(minGZ - BrushPadCells, 0);
                    int snapMaxZ = Mathf.Min(maxGZ + BrushPadCells, GridSize - 1);
                    int snapW = snapMaxX - snapMinX + 1;
                    int snapH = snapMaxZ - snapMinZ + 1;

                    DistrictManager.Cell[] snapshot = new DistrictManager.Cell[snapW * snapH];
                    for (int gz = snapMinZ; gz <= snapMaxZ; gz++)
                    {
                        int rowBase = (gz - snapMinZ) * snapW;
                        int gridBase = gz * GridSize;
                        for (int gx = snapMinX; gx <= snapMaxX; gx++)
                            snapshot[rowBase + (gx - snapMinX)] = dm.m_districtGrid[gridBase + gx];
                    }

                    DistrictTool.ApplyBrush(DistrictTool.Layer.Districts, 0, radius, startPos, endPos, notOverride: false);

                    for (int gz = snapMinZ; gz <= snapMaxZ; gz++)
                    {
                        int rowBase = (gz - snapMinZ) * snapW;
                        int gridBase = gz * GridSize;
                        for (int gx = snapMinX; gx <= snapMaxX; gx++)
                        {
                            DistrictManager.Cell oldCell = snapshot[rowBase + (gx - snapMinX)];
                            DistrictManager.Cell newCell = dm.m_districtGrid[gridBase + gx];
                            if (NonZeroDistrictAlpha(ref newCell) < NonZeroDistrictAlpha(ref oldCell))
                                cellsErased++;
                        }
                    }

                    ReleaseEmptyDistricts(dm);
                    dm.NamesModified();
                }
                else
                {
                    int modMinX = GridSize;
                    int modMaxX = -1;
                    int modMinZ = GridSize;
                    int modMaxZ = -1;

                    for (int gz = minGZ; gz <= maxGZ; gz++)
                    {
                        int row = gz * GridSize;
                        for (int gx = minGX; gx <= maxGX; gx++)
                        {
                            Vector3 cellPos = CellCenter(gx, gz);
                            Vector3 clamped = cellPos;
                            if (!areas.ClampPoint(ref clamped))
                                continue;
                            float a = Mathf.Sqrt(Segment3.DistanceSqr(startPos, endPos, cellPos)) - radius + CellSize * 2f;
                            float clampDist = Vector3.Distance(clamped, cellPos);
                            float combined = Mathf.Max(a, clampDist) - CellSize * 2f;
                            float alpha01 = Mathf.Clamp01(-combined / (CellSize * 2f));
                            if (alpha01 <= 0f)
                                continue;

                            int eraseStrength = Mathf.Clamp((int)(256f * alpha01), 0, 255);
                            DistrictManager.Cell oldCell = dm.m_districtGrid[row + gx];

                            if (filterId != 0)
                            {
                                int oldAlpha = GetAlpha(ref oldCell, filterId);
                                int maxAllowed = 255 - eraseStrength;
                                if (oldAlpha <= maxAllowed)
                                    continue;

                                cellsErased++;
                                if (previewOnly)
                                {
                                    removedAlphaPreview[filterId] += (uint)(oldAlpha - maxAllowed);
                                }
                                else
                                {
                                    DistrictManager.Cell newCell = ReduceDistrictAlphaInCell(oldCell, filterId, maxAllowed);
                                    dm.ModifyCell(gx, gz, newCell);
                                    if (gx < modMinX) modMinX = gx;
                                    if (gx > modMaxX) modMaxX = gx;
                                    if (gz < modMinZ) modMinZ = gz;
                                    if (gz > modMaxZ) modMaxZ = gz;
                                }
                            }
                            else
                            {
                                // previewOnly with filterId == 0
                                DistrictManager.Cell newCell = ComputePaintedCell(oldCell, 0, eraseStrength, overwrite: true);
                                if (NonZeroDistrictAlpha(ref newCell) < NonZeroDistrictAlpha(ref oldCell))
                                {
                                    cellsErased++;
                                    AccumulateRemovedAlphas(ref oldCell, ref newCell, 0, 0, removedAlphaPreview);
                                }
                            }
                        }
                    }

                    if (!previewOnly)
                    {
                        if (modMinX <= modMaxX)
                            dm.AreaModified(modMinX, modMinZ, modMaxX, modMaxZ, fullUpdate: true);
                        ReleaseEmptyDistricts(dm);
                        dm.NamesModified();
                    }
                }
            }

            List<string> removedRows = new List<string>();
            List<string> shrunkRows = new List<string>();
            for (byte i = 1; i <= MaxDistricts; i++)
            {
                if (beforeAlpha[i] == 0)
                    continue;

                uint afterAlpha;
                if (previewOnly)
                {
                    afterAlpha = removedAlphaPreview[i] >= beforeAlpha[i] ? 0u : beforeAlpha[i] - removedAlphaPreview[i];
                }
                else
                {
                    District cur = dm.m_districts.m_buffer[i];
                    afterAlpha = IsActiveDistrict(ref cur) ? cur.m_totalAlpha : 0u;
                }

                if (afterAlpha == 0)
                {
                    removedRows.Add(Row(i.ToString(CultureInfo.InvariantCulture), SanitizeCell(beforeName[i])));
                }
                else if (afterAlpha < beforeAlpha[i])
                {
                    double afterHa = (afterAlpha / 255.0) * CellAreaM2 / 10000.0;
                    shrunkRows.Add(Row(
                        i.ToString(CultureInfo.InvariantCulture),
                        SanitizeCell(beforeName[i]),
                        afterHa.ToString("0.00", CultureInfo.InvariantCulture)));
                }
            }

            return CsaiJson.Ok(
                "preview", previewOnly,
                "erased", !previewOnly && cellsErased > 0,
                "cells_erased", cellsErased,
                "removed_districts", removedRows.ToArray(),
                "shrunk_districts", shrunkRows.ToArray(),
                "errors", errors.ToArray());
        }

        public static string RenameDistrict(string districtRef, string newName)
        {
            RequireDistrictsUnlocked();

            string trimmed = (newName ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed))
                throw new ArgumentException("district name cannot be empty");

            DistrictManager dm = Singleton<DistrictManager>.instance;
            if (!TryResolveDistrict(dm, districtRef, out byte id, out string reason))
                return CsaiJson.Ok("found", false, "reason", reason);

            string oldName = dm.GetDistrictName(id) ?? "";
            ApplyDistrictName(dm, id, trimmed);
            dm.NamesModified();
            string actualName = dm.GetDistrictName(id) ?? "";

            return CsaiJson.Ok(
                "found", true,
                "id", (int)id,
                "old_name", oldName,
                "name", actualName);
        }

        private static void RequireDistrictsUnlocked()
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Districts))
                throw new InvalidOperationException("districts are not unlocked yet" + CsaiEconomy.LockSuffix(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Districts)));
        }

        private static bool IsActiveDistrict(ref District d)
        {
            return (d.m_flags & District.Flags.Created) != 0 && d.m_totalAlpha > 0;
        }

        private static bool TryResolveDistrict(DistrictManager dm, string districtRef, out byte id, out string reason)
        {
            id = 0;
            string trimmed = (districtRef ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                reason = "district reference cannot be empty";
                return false;
            }

            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                if (parsed == 0)
                {
                    reason = "district 0 is the city-wide scope, not a player district";
                    return false;
                }
                if (parsed >= 1 && parsed <= MaxDistricts && IsActiveDistrict(ref dm.m_districts.m_buffer[parsed]))
                {
                    id = (byte)parsed;
                    reason = "";
                    return true;
                }
            }

            List<string> activeNames = new List<string>();
            for (byte i = 1; i <= MaxDistricts; i++)
            {
                if (!IsActiveDistrict(ref dm.m_districts.m_buffer[i]))
                    continue;
                string name = dm.GetDistrictName(i) ?? "";
                if (string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    id = i;
                    reason = "";
                    return true;
                }
                activeNames.Add($"{i} ({name})");
            }

            if (activeNames.Count == 0)
                reason = $"no district '{trimmed}' found (no districts have been painted yet)";
            else
                reason = $"no district '{trimmed}' found. Active districts: {string.Join(", ", activeNames.ToArray())}";
            return false;
        }

        private static void GetDistrictCentre(DistrictManager dm, byte id, ref District d, out double centreX, out double centreZ)
        {
            if (d.m_nameLocation.x > -4900f && d.m_nameLocation.z > -4900f)
            {
                centreX = d.m_nameLocation.x;
                centreZ = d.m_nameLocation.z;
                return;
            }

            dm.GetDistrictArea(id, out int minX, out int minZ, out int maxX, out int maxZ);
            if (minX <= maxX && minZ <= maxZ)
            {
                centreX = (((minX - 256) + (maxX + 1 - 256)) * 0.5) * CellSize;
                centreZ = (((minZ - 256) + (maxZ + 1 - 256)) * 0.5) * CellSize;
                return;
            }

            centreX = 0.0;
            centreZ = 0.0;
        }

        private static string IndustrySpecializationLabel(ref District d)
        {
            DistrictPolicies.Specialization spec = d.m_specializationPolicies;
            if ((spec & DistrictPolicies.Specialization.Farming) != 0)
                return "Farming";
            if ((spec & DistrictPolicies.Specialization.Forest) != 0)
                return "Forestry";
            if ((spec & DistrictPolicies.Specialization.Oil) != 0)
                return "Oil";
            if ((spec & DistrictPolicies.Specialization.Ore) != 0)
                return "Ore";
            return "";
        }

        private static void CollectActivePolicyNames(
            DistrictManager dm,
            byte districtId,
            List<string> namesOut,
            List<string> categorizedOut)
        {
            CollectCategoryPolicies(dm, districtId, "Services", ServicePolicies, namesOut, categorizedOut);
            CollectCategoryPolicies(dm, districtId, "Taxation", TaxationPolicies, namesOut, categorizedOut);
            CollectCategoryPolicies(dm, districtId, "City Planning", CityPlanningPolicies, namesOut, categorizedOut);
        }

        private static void CollectCategoryPolicies(
            DistrictManager dm,
            byte districtId,
            string category,
            PositionData<DistrictPolicies.Policies>[] entries,
            List<string> namesOut,
            List<string> categorizedOut)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                PositionData<DistrictPolicies.Policies> p = entries[i];
                if (!dm.IsPolicyLoaded(p.enumValue) || !dm.IsDistrictPolicySet(p.enumValue, districtId))
                    continue;
                string localized = Locale.Exists("POLICIES", p.enumName) ? Locale.Get("POLICIES", p.enumName) : p.enumName;
                if (dm.IsCityPolicySet(p.enumValue))
                    localized += " (city-wide)";
                if (namesOut != null)
                    namesOut.Add(localized);
                if (categorizedOut != null)
                    categorizedOut.Add(category + CsaiBridgeFormat.Separator + localized);
            }
        }

        private static void ApplyDistrictName(DistrictManager dm, byte id, string name)
        {
            IEnumerator<bool> routine = dm.SetDistrictName(id, name);
            while (routine.MoveNext())
            {
            }
        }

        private static void ReleaseEmptyDistricts(DistrictManager dm)
        {
            District[] buffer = dm.m_districts.m_buffer;
            for (int i = 1; i <= MaxDistricts; i++)
            {
                if (buffer[i].m_flags != District.Flags.None && buffer[i].m_totalAlpha == 0)
                    dm.ReleaseDistrict((byte)i);
            }
        }

        private static void SnapshotDistricts(DistrictManager dm, out uint[] alphas, out string[] names)
        {
            alphas = new uint[128];
            names = new string[128];
            for (byte i = 1; i <= MaxDistricts; i++)
            {
                District d = dm.m_districts.m_buffer[i];
                if (IsActiveDistrict(ref d))
                {
                    alphas[i] = d.m_totalAlpha;
                    names[i] = dm.GetDistrictName(i) ?? "";
                }
            }
        }

        private static Vector3 CellCenter(int gx, int gz)
        {
            return new Vector3((gx - GridSize * 0.5f + 0.5f) * CellSize, 0f, (gz - GridSize * 0.5f + 0.5f) * CellSize);
        }

        private static int GetAlpha(ref DistrictManager.Cell cell, byte districtId)
        {
            int sum = 0;
            if (cell.m_alpha1 != 0 && cell.m_district1 == districtId) sum += cell.m_alpha1;
            if (cell.m_alpha2 != 0 && cell.m_district2 == districtId) sum += cell.m_alpha2;
            if (cell.m_alpha3 != 0 && cell.m_district3 == districtId) sum += cell.m_alpha3;
            if (cell.m_alpha4 != 0 && cell.m_district4 == districtId) sum += cell.m_alpha4;
            return sum;
        }

        private static int OtherDistrictAlpha(ref DistrictManager.Cell cell, byte excludeDistrictId)
        {
            int sum = 0;
            if (cell.m_alpha1 != 0 && cell.m_district1 != 0 && cell.m_district1 != excludeDistrictId) sum += cell.m_alpha1;
            if (cell.m_alpha2 != 0 && cell.m_district2 != 0 && cell.m_district2 != excludeDistrictId) sum += cell.m_alpha2;
            if (cell.m_alpha3 != 0 && cell.m_district3 != 0 && cell.m_district3 != excludeDistrictId) sum += cell.m_alpha3;
            if (cell.m_alpha4 != 0 && cell.m_district4 != 0 && cell.m_district4 != excludeDistrictId) sum += cell.m_alpha4;
            return sum;
        }

        private static int NonZeroDistrictAlpha(ref DistrictManager.Cell cell)
        {
            int sum = 0;
            if (cell.m_alpha1 != 0 && cell.m_district1 != 0) sum += cell.m_alpha1;
            if (cell.m_alpha2 != 0 && cell.m_district2 != 0) sum += cell.m_alpha2;
            if (cell.m_alpha3 != 0 && cell.m_district3 != 0) sum += cell.m_alpha3;
            if (cell.m_alpha4 != 0 && cell.m_district4 != 0) sum += cell.m_alpha4;
            return sum;
        }

        private static DistrictManager.Cell ComputePaintedCell(DistrictManager.Cell cell, byte targetId, int desiredAlpha, bool overwrite)
        {
            int max = 255;
            if (!overwrite)
            {
                max = Mathf.Max(0, 255 - OtherDistrictAlpha(ref cell, targetId));
                desiredAlpha = Math.Min(desiredAlpha, max);
            }

            if (desiredAlpha <= 0)
                return cell;

            int current = GetAlpha(ref cell, targetId);
            int nextAlpha = Mathf.Clamp(current, desiredAlpha, max);
            if (nextAlpha <= current)
                return cell;

            if (nextAlpha >= 255)
            {
                return new DistrictManager.Cell
                {
                    m_district1 = targetId,
                    m_alpha1 = 255,
                };
            }

            if (!overwrite)
            {
                int delta = nextAlpha - current;
                return ReplaceZeroWithTarget(cell, targetId, nextAlpha, delta);
            }

            // Overwrite with partial alpha (0 < nextAlpha < 255): scale remaining slots to (255 - nextAlpha)
            return SetSlotAndNormalize(cell, targetId, nextAlpha);
        }

        private static DistrictManager.Cell ReplaceZeroWithTarget(DistrictManager.Cell cell, byte targetId, int newTargetAlpha, int delta)
        {
            byte[] ids = new byte[5];
            int[] alphas = new int[5];
            int count = ExtractSlots(ref cell, ids, alphas);

            int zeroIdx = FindSlot(ids, count, 0);
            if (zeroIdx >= 0)
                alphas[zeroIdx] = Mathf.Max(0, alphas[zeroIdx] - delta);

            int targetIdx = FindSlot(ids, count, targetId);
            if (targetIdx >= 0)
            {
                alphas[targetIdx] = newTargetAlpha;
            }
            else
            {
                ids[count] = targetId;
                alphas[count] = newTargetAlpha;
                count++;
            }

            return PackSlots(ids, alphas, count);
        }

        private static DistrictManager.Cell SetSlotAndNormalize(DistrictManager.Cell cell, byte targetId, int newTargetAlpha)
        {
            byte[] ids = new byte[5];
            int[] alphas = new int[5];
            int count = ExtractSlots(ref cell, ids, alphas);

            int targetIdx = FindSlot(ids, count, targetId);
            if (targetIdx >= 0)
            {
                alphas[targetIdx] = newTargetAlpha;
            }
            else
            {
                ids[count] = targetId;
                alphas[count] = newTargetAlpha;
                targetIdx = count;
                count++;
            }

            int otherSum = 0;
            for (int i = 0; i < count; i++)
                if (i != targetIdx)
                    otherSum += alphas[i];

            int remaining = 255 - newTargetAlpha;
            if (otherSum > remaining && otherSum > 0)
            {
                for (int i = 0; i < count; i++)
                    if (i != targetIdx)
                        alphas[i] = alphas[i] * remaining / otherSum;
            }

            return PackSlots(ids, alphas, count);
        }

        private static DistrictManager.Cell ReduceDistrictAlphaInCell(DistrictManager.Cell cell, byte targetId, int newAlpha)
        {
            byte[] ids = new byte[5];
            int[] alphas = new int[5];
            int count = ExtractSlots(ref cell, ids, alphas);

            int targetIdx = FindSlot(ids, count, targetId);
            if (targetIdx < 0 || alphas[targetIdx] <= newAlpha)
                return cell;

            int freed = alphas[targetIdx] - newAlpha;
            alphas[targetIdx] = newAlpha;

            int zeroIdx = FindSlot(ids, count, 0);
            if (zeroIdx >= 0)
            {
                alphas[zeroIdx] += freed;
            }
            else
            {
                ids[count] = 0;
                alphas[count] = freed;
                count++;
            }

            return PackSlots(ids, alphas, count);
        }

        private static int ExtractSlots(ref DistrictManager.Cell cell, byte[] ids, int[] alphas)
        {
            int count = 0;
            AddSlot(ids, alphas, ref count, cell.m_district1, cell.m_alpha1);
            AddSlot(ids, alphas, ref count, cell.m_district2, cell.m_alpha2);
            AddSlot(ids, alphas, ref count, cell.m_district3, cell.m_alpha3);
            AddSlot(ids, alphas, ref count, cell.m_district4, cell.m_alpha4);
            return count;
        }

        private static void AddSlot(byte[] ids, int[] alphas, ref int count, byte id, byte alpha)
        {
            if (alpha == 0)
                return;
            int existing = FindSlot(ids, count, id);
            if (existing >= 0)
            {
                alphas[existing] += alpha;
                return;
            }
            ids[count] = id;
            alphas[count] = alpha;
            count++;
        }

        private static int FindSlot(byte[] ids, int count, byte id)
        {
            for (int i = 0; i < count; i++)
                if (ids[i] == id)
                    return i;
            return -1;
        }

        private static DistrictManager.Cell PackSlots(byte[] ids, int[] alphas, int count)
        {
            // Filter non-zero slots and sort descending by alpha
            byte[] outIds = new byte[5];
            int[] outAlphas = new int[5];
            int n = 0;
            for (int i = 0; i < count; i++)
            {
                if (alphas[i] <= 0)
                    continue;
                outIds[n] = ids[i];
                outAlphas[n] = alphas[i];
                n++;
            }

            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    if (outAlphas[j] > outAlphas[i])
                    {
                        byte tmpId = outIds[i];
                        outIds[i] = outIds[j];
                        outIds[j] = tmpId;
                        int tmpA = outAlphas[i];
                        outAlphas[i] = outAlphas[j];
                        outAlphas[j] = tmpA;
                    }
                }
            }

            if (n > 4)
                n = 4;

            if (n == 0)
            {
                return new DistrictManager.Cell
                {
                    m_district1 = 0,
                    m_alpha1 = 255,
                };
            }

            int total = 0;
            for (int i = 0; i < n; i++)
                total += outAlphas[i];
            if (total != 255)
                outAlphas[0] = Mathf.Clamp(outAlphas[0] + (255 - total), 0, 255);

            DistrictManager.Cell result = default;
            if (n > 0) { result.m_district1 = outIds[0]; result.m_alpha1 = (byte)outAlphas[0]; }
            if (n > 1) { result.m_district2 = outIds[1]; result.m_alpha2 = (byte)outAlphas[1]; }
            if (n > 2) { result.m_district3 = outIds[2]; result.m_alpha3 = (byte)outAlphas[2]; }
            if (n > 3) { result.m_district4 = outIds[3]; result.m_alpha4 = (byte)outAlphas[3]; }
            return result;
        }

        private static void AccumulateRemovedAlphas(
            ref DistrictManager.Cell oldCell,
            ref DistrictManager.Cell newCell,
            byte ignoreOldId,
            byte ignoreNewId,
            uint[] removedAlpha)
        {
            AccumulateRemovedSlot(oldCell.m_district1, oldCell.m_alpha1, ref newCell, ignoreOldId, ignoreNewId, removedAlpha);
            AccumulateRemovedSlot(oldCell.m_district2, oldCell.m_alpha2, ref newCell, ignoreOldId, ignoreNewId, removedAlpha);
            AccumulateRemovedSlot(oldCell.m_district3, oldCell.m_alpha3, ref newCell, ignoreOldId, ignoreNewId, removedAlpha);
            AccumulateRemovedSlot(oldCell.m_district4, oldCell.m_alpha4, ref newCell, ignoreOldId, ignoreNewId, removedAlpha);
        }

        private static void AccumulateRemovedSlot(
            byte oldId,
            byte oldAlpha,
            ref DistrictManager.Cell newCell,
            byte ignoreOldId,
            byte ignoreNewId,
            uint[] removedAlpha)
        {
            if (oldAlpha == 0 || oldId == 0 || oldId > MaxDistricts || oldId == ignoreOldId || oldId == ignoreNewId)
                return;
            int newAlpha = GetAlpha(ref newCell, oldId);
            if (oldAlpha > newAlpha)
                removedAlpha[oldId] += (uint)(oldAlpha - newAlpha);
        }

        private static void AccumulateAllNonZeroAlphas(ref DistrictManager.Cell cell, uint[] removedAlpha)
        {
            if (cell.m_alpha1 != 0 && cell.m_district1 != 0 && cell.m_district1 <= MaxDistricts) removedAlpha[cell.m_district1] += cell.m_alpha1;
            if (cell.m_alpha2 != 0 && cell.m_district2 != 0 && cell.m_district2 <= MaxDistricts) removedAlpha[cell.m_district2] += cell.m_alpha2;
            if (cell.m_alpha3 != 0 && cell.m_district3 != 0 && cell.m_district3 <= MaxDistricts) removedAlpha[cell.m_district3] += cell.m_alpha3;
            if (cell.m_alpha4 != 0 && cell.m_district4 != 0 && cell.m_district4 <= MaxDistricts) removedAlpha[cell.m_district4] += cell.m_alpha4;
        }

        private static string SanitizeCell(string text)
        {
            return string.IsNullOrEmpty(text) ? "" : text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        private static string Row(params string[] fields)
        {
            return string.Join(CsaiBridgeFormat.Separator.ToString(), fields);
        }
    }
}
