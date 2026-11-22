using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiTelemetry
    {
        private const int MaxBufferedSamples = 256;
        private const double WeeklyIntervalDays = 7.0;
        private const double TailCaptureThresholdDays = 1.0;

        private static readonly object s_lock = new object();
        private static readonly Queue<string> s_samples = new Queue<string>();
        private static uint s_lastSampleFrame;
        private static bool s_hasLastSampleFrame;

        private static readonly PositionData<Notification.Problem1>[] Problems1 = Utils.GetOrderedEnumData<Notification.Problem1>("Text");
        private static readonly PositionData<Notification.Problem2>[] Problems2 = Utils.GetOrderedEnumData<Notification.Problem2>("Text");
        private static readonly DistrictPolicies.Policies[] AllTrackedPolicies = BuildTrackedPolicies();

        private static DistrictPolicies.Policies[] BuildTrackedPolicies()
        {
            List<DistrictPolicies.Policies> list = new List<DistrictPolicies.Policies>();
            foreach (string group in new[] { "Services", "Taxation", "CityPlanning" })
            {
                foreach (PositionData<DistrictPolicies.Policies> entry in Utils.GetOrderedEnumData<DistrictPolicies.Policies>(group))
                    list.Add(entry.enumValue);
            }
            return list.ToArray();
        }

        public static void Reset()
        {
            lock (s_lock)
            {
                s_samples.Clear();
                s_lastSampleFrame = 0;
                s_hasLastSampleFrame = false;
            }
        }

        private static bool UpdatesWeeklyClock(string trigger)
        {
            return trigger == "start" || trigger == "resume" || trigger == "weekly"
                || trigger == "advance_end" || trigger == "end";
        }

        public static void SampleIfWeeklyDue()
        {
            uint frame = CsaiClock.CurrentFrame;
            uint weekFrames = CsaiClock.FramesIn(WeeklyIntervalDays);
            if (weekFrames == 0)
                return;

            lock (s_lock)
            {
                if (s_hasLastSampleFrame && frame >= s_lastSampleFrame && frame - s_lastSampleFrame < weekFrames)
                    return;
            }

            string json;
            try
            {
                json = CaptureSnapshotCore("weekly");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return;
            }

            lock (s_lock)
            {
                s_lastSampleFrame = frame;
                s_hasLastSampleFrame = true;
                while (s_samples.Count >= MaxBufferedSamples)
                    s_samples.Dequeue();
                s_samples.Enqueue(json);
            }
        }

        public static string SnapshotJson(string trigger)
        {
            string label = string.IsNullOrEmpty(trigger) ? "manual" : trigger;
            return CsaiSimulationThread.Run(() =>
            {
                uint frame = CsaiClock.CurrentFrame;
                string json = CaptureSnapshotCore(label);
                if (UpdatesWeeklyClock(label))
                {
                    lock (s_lock)
                    {
                        s_lastSampleFrame = frame;
                        s_hasLastSampleFrame = true;
                    }
                }
                return json;
            });
        }

        public static string DrainSamplesJson()
        {
            return CsaiSimulationThread.Run(() =>
            {
                uint frame = CsaiClock.CurrentFrame;
                uint tailFrames = CsaiClock.FramesIn(TailCaptureThresholdDays);
                bool needTail;

                lock (s_lock)
                {
                    needTail = s_samples.Count == 0
                        || !s_hasLastSampleFrame
                        || frame < s_lastSampleFrame
                        || (frame - s_lastSampleFrame) >= tailFrames;
                }

                string tail = needTail ? CaptureSnapshotCore("advance_end") : null;

                List<string> drained = new List<string>();
                lock (s_lock)
                {
                    while (s_samples.Count > 0)
                        drained.Add(s_samples.Dequeue());
                    if (tail != null)
                    {
                        drained.Add(tail);
                        s_lastSampleFrame = frame;
                        s_hasLastSampleFrame = true;
                    }
                }

                StringBuilder sb = new StringBuilder();
                sb.Append("{\"ok\":true,\"samples\":[");
                for (int i = 0; i < drained.Count; i++)
                {
                    if (i > 0)
                        sb.Append(',');
                    sb.Append(drained[i]);
                }
                sb.Append("]}");
                return sb.ToString();
            });
        }

        private static string CaptureSnapshotCore(string trigger)
        {
            uint frame = CsaiClock.CurrentFrame;
            string gameDate = CsaiClock.DateAt(frame).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

            SimulationManager sim = Singleton<SimulationManager>.instance;
            SimulationMetaData meta = sim?.m_metaData;
            string mapName = meta?.m_MapName ?? "";
            string environment = meta?.m_environment ?? "";
            string cityName = meta?.m_CityName ?? "";

            DistrictManager dm = Singleton<DistrictManager>.instance;
            District city = dm.m_districts.m_buffer[0];
            EconomyManager econ = Singleton<EconomyManager>.instance;
            ZoneManager zm = Singleton<ZoneManager>.instance;
            VehicleManager vm = Singleton<VehicleManager>.instance;
            TransportManager tm = Singleton<TransportManager>.instance;
            StatisticsManager sm = Singleton<StatisticsManager>.instance;
            ImmaterialResourceManager irm = Singleton<ImmaterialResourceManager>.instance;
            NaturalResourceManager nrm = Singleton<NaturalResourceManager>.instance;
            GameAreaManager areas = Singleton<GameAreaManager>.instance;
            BuildingManager bm = Singleton<BuildingManager>.instance;
            NetManager nm = Singleton<NetManager>.instance;
            UnlockManager um = Singleton<UnlockManager>.instance;

            // Milestones
            int milestonesPassed = 0;
            string latestMilestone = "";
            MilestoneInfo[] progMilestones = um?.m_properties?.m_progressionMilestones;
            if (progMilestones != null)
            {
                for (int i = 0; i < progMilestones.Length; i++)
                {
                    MilestoneInfo m = progMilestones[i];
                    if (m != null && m.IsPassed())
                    {
                        milestonesPassed++;
                        latestMilestone = m.GetLocalizedName() ?? "";
                    }
                }
            }

            // Owned tiles
            int ownedTiles = 0;
            for (int row = 0; row < CsaiMapTiles.TilesPerSide; row++)
            {
                for (int col = 0; col < CsaiMapTiles.TilesPerSide; col++)
                {
                    if (areas.IsUnlocked(col, row))
                        ownedTiles++;
                }
            }

            // Economy
            econ.GetIncomeAndExpenses(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Level.None, out long incomeTotal, out long expenseTotal);
            long incRes = IncomeOf(econ, ItemClass.Service.Residential);
            long incCom = IncomeOf(econ, ItemClass.Service.Commercial);
            long incInd = IncomeOf(econ, ItemClass.Service.Industrial);
            long incOff = IncomeOf(econ, ItemClass.Service.Office);
            long incTransit = IncomeOf(econ, ItemClass.Service.PublicTransport);
            long incTolls = IncomeOf(econ, ItemClass.Service.Vehicles);

            long expRoads = ExpenseOf(econ, ItemClass.Service.Road);
            long expElec = ExpenseOf(econ, ItemClass.Service.Electricity);
            long expWater = ExpenseOf(econ, ItemClass.Service.Water);
            long expGarbage = ExpenseOf(econ, ItemClass.Service.Garbage);
            long expHealth = ExpenseOf(econ, ItemClass.Service.HealthCare);
            long expFire = ExpenseOf(econ, ItemClass.Service.FireDepartment) + ExpenseOf(econ, ItemClass.Service.Disaster);
            long expPolice = ExpenseOf(econ, ItemClass.Service.PoliceDepartment);
            long expEdu = ExpenseOf(econ, ItemClass.Service.Education);
            long expMonuments = ExpenseOf(econ, ItemClass.Service.Monument);
            long expParks = ExpenseOf(econ, ItemClass.Service.Beautification);
            long expTransit = ExpenseOf(econ, ItemClass.Service.PublicTransport);
            long expLoans = econ.GetLoanExpenses();
            long expPolicies = econ.GetPolicyExpenses();

            long loanDebtCents = 0;
            int activeLoansCount = 0;
            for (int idx = 0; idx < 3; idx++)
            {
                if (econ.GetLoan(idx, out EconomyManager.Loan loan))
                {
                    loanDebtCents += loan.m_amountLeft;
                    activeLoansCount++;
                }
            }

            long cityAssetValueCents = 0;
            StatisticBase cityValStat = sm?.Get(StatisticType.CityValue);
            if (cityValStat != null)
                cityAssetValueCents = cityValStat.GetLatestInt64();
            long cityValueCents = econ.LastCashAmount - loanDebtCents + cityAssetValueCents;

            int taxResLow = econ.GetTaxRate(ItemClass.Service.Residential, ItemClass.SubService.ResidentialLow, ItemClass.Level.None);
            int taxResHigh = econ.GetTaxRate(ItemClass.Service.Residential, ItemClass.SubService.ResidentialHigh, ItemClass.Level.None);
            int taxComLow = econ.GetTaxRate(ItemClass.Service.Commercial, ItemClass.SubService.CommercialLow, ItemClass.Level.None);
            int taxComHigh = econ.GetTaxRate(ItemClass.Service.Commercial, ItemClass.SubService.CommercialHigh, ItemClass.Level.None);
            int taxInd = econ.GetTaxRate(ItemClass.Service.Industrial, ItemClass.SubService.None, ItemClass.Level.None);
            int taxOff = econ.GetTaxRate(ItemClass.Service.Office, ItemClass.SubService.None, ItemClass.Level.None);

            // Service day budgets (%)
            int budElec = econ.GetBudget(ItemClass.Service.Electricity, ItemClass.SubService.None, false);
            int budWater = econ.GetBudget(ItemClass.Service.Water, ItemClass.SubService.None, false);
            int budGarbage = econ.GetBudget(ItemClass.Service.Garbage, ItemClass.SubService.None, false);
            int budHealth = econ.GetBudget(ItemClass.Service.HealthCare, ItemClass.SubService.None, false);
            int budFire = econ.GetBudget(ItemClass.Service.FireDepartment, ItemClass.SubService.None, false);
            int budPolice = econ.GetBudget(ItemClass.Service.PoliceDepartment, ItemClass.SubService.None, false);
            int budEdu = econ.GetBudget(ItemClass.Service.Education, ItemClass.SubService.None, false);
            int budParks = econ.GetBudget(ItemClass.Service.Beautification, ItemClass.SubService.None, false);
            int budBus = econ.GetBudget(ItemClass.Service.PublicTransport, ItemClass.SubService.PublicTransportBus, false);
            int budMetro = econ.GetBudget(ItemClass.Service.PublicTransport, ItemClass.SubService.PublicTransportMetro, false);
            int budTrain = econ.GetBudget(ItemClass.Service.PublicTransport, ItemClass.SubService.PublicTransportTrain, false);

            // Vacancies & unemployment by education tier
            StatisticBase workplaceStat = sm?.Get(StatisticType.WorkplaceCount);
            StatisticBase vacancyStat = sm?.Get(StatisticType.JobVacancyCount);
            double vacComPct = VacancyPct(vacancyStat, workplaceStat, 0);
            double vacIndPct = VacancyPct(vacancyStat, workplaceStat, 1);
            double vacOffPct = VacancyPct(vacancyStat, workplaceStat, 2);

            StatisticBase unempStat = sm?.Get(StatisticType.Unemployed);
            StatisticBase eligStat = sm?.Get(StatisticType.EligibleWorkers);
            double unempTier0 = TierUnemploymentPct(unempStat, eligStat, 0);
            double unempTier1 = TierUnemploymentPct(unempStat, eligStat, 1);
            double unempTier2 = TierUnemploymentPct(unempStat, eligStat, 2);
            double unempTier3 = TierUnemploymentPct(unempStat, eligStat, 3);

            // Natural resources
            nrm.CalculateUnlockedResources(out uint resOreAvail, out uint resOilAvail, out uint resForestRaw, out uint resFertileRaw, out uint _);
            nrm.CalculateUsedResources(out uint resOreUsed, out uint resOilUsed, out uint resForestUsedRaw, out uint resFertileUsedRaw);
            uint resForestAvail = (uint)Mathf.CeilToInt(resForestRaw * 0.1116728f);
            uint resForestUsed = Math.Min(resForestAvail, resForestUsedRaw);
            uint resFertileAvail = (uint)Mathf.CeilToInt(resFertileRaw * 0.00044669118f);
            uint resFertileUsed = Math.Min(resFertileAvail, (uint)Mathf.CeilToInt(resFertileUsedRaw * 0.0039999997f));

            // Trade
            int impOil = (int)(city.m_importData.m_averageOil + 99) / 100;
            int impOre = (int)(city.m_importData.m_averageOre + 99) / 100;
            int impForest = (int)(city.m_importData.m_averageForestry + 99) / 100;
            int impGoods = (int)(city.m_importData.m_averageGoods + 99) / 100;
            int impAgri = (int)(city.m_importData.m_averageAgricultural + 99) / 100;
            int impTotal = impOil + impOre + impForest + impGoods + impAgri;

            int expOil = (int)(city.m_exportData.m_averageOil + 99) / 100;
            int expOre = (int)(city.m_exportData.m_averageOre + 99) / 100;
            int expForest = (int)(city.m_exportData.m_averageForestry + 99) / 100;
            int expGoods = (int)(city.m_exportData.m_averageGoods + 99) / 100;
            int expAgri = (int)(city.m_exportData.m_averageAgricultural + 99) / 100;
            int expTotal = expOil + expOre + expForest + expGoods + expAgri;

            int touristsWeekly = (int)(city.m_tourist1Data.m_averageVisits + city.m_tourist2Data.m_averageVisits + city.m_tourist3Data.m_averageVisits);
            int tourismAttractiveness = irm.CheckActualTourismResource();

            // Immaterial totals
            irm.CheckTotalResource(ImmaterialResourceManager.Resource.NoisePollution, out int noisePct);
            irm.CheckTotalResource(ImmaterialResourceManager.Resource.FireHazard, out int fireHazardPct);
            fireHazardPct = Mathf.Clamp(fireHazardPct, 0, 100);

            // Transit riders & rider-weighted trips saved
            int busRes = (int)tm.m_passengers[0].m_residentPassengers.m_averageCount;
            int busTour = (int)tm.m_passengers[0].m_touristPassengers.m_averageCount;
            int metroRes = (int)tm.m_passengers[1].m_residentPassengers.m_averageCount;
            int metroTour = (int)tm.m_passengers[1].m_touristPassengers.m_averageCount;
            int trainRes = (int)tm.m_passengers[2].m_residentPassengers.m_averageCount;
            int trainTour = (int)tm.m_passengers[2].m_touristPassengers.m_averageCount;
            int shipRes = (int)tm.m_passengers[3].m_residentPassengers.m_averageCount;
            int shipTour = (int)tm.m_passengers[3].m_touristPassengers.m_averageCount;
            int planeRes = (int)(tm.m_passengers[4].m_residentPassengers.m_averageCount + tm.m_passengers[16].m_residentPassengers.m_averageCount);
            int planeTour = (int)(tm.m_passengers[4].m_touristPassengers.m_averageCount + tm.m_passengers[16].m_touristPassengers.m_averageCount);
            int ridersRes = busRes + metroRes + trainRes + shipRes + planeRes;
            int ridersTour = busTour + metroTour + trainTour + shipTour + planeTour;

            int linesTotal = 0, linesBus = 0, linesMetro = 0, linesTrain = 0, linesActive = 0;
            long tripsSavedWeighted = 0, tripsSavedRiders = 0;
            for (ushort lid = 1; lid < tm.m_lines.m_size; lid++)
            {
                TransportLine line = tm.m_lines.m_buffer[lid];
                if (!CsaiTransit.IsPlayerLine(ref line))
                    continue;
                linesTotal++;
                TransportInfo.TransportType ttype = line.Info.m_transportType;
                if (ttype == TransportInfo.TransportType.Bus) linesBus++;
                else if (ttype == TransportInfo.TransportType.Metro) linesMetro++;
                else if (ttype == TransportInfo.TransportType.Train) linesTrain++;
                line.GetActive(out bool isDay, out bool isNight);
                if (line.Complete && (isDay || isNight))
                    linesActive++;
                int riders = (int)(line.m_passengers.m_residentPassengers.m_averageCount + line.m_passengers.m_touristPassengers.m_averageCount);
                if (riders > 0)
                {
                    tripsSavedWeighted += (long)CsaiTransit.CalculateTripsSavedPct(ref line) * riders;
                    tripsSavedRiders += riders;
                }
            }
            int tripsSavedAvg = tripsSavedRiders > 0 ? Mathf.RoundToInt((float)tripsSavedWeighted / tripsSavedRiders) : 0;

            // Networks & congestion (within owned area)
            int roadSegments = 0, congestedSegments = 0, severeSegments = 0;
            double roadLen = 0, highwayLen = 0, bridgeLen = 0, elevatedRoadLen = 0, tunnelLen = 0;
            double pedLen = 0, railLen = 0, metroLen = 0, pipeLen = 0, powerLen = 0;
            int problemsNormal = 0, problemsMajor = 0, problemsFatal = 0;
            Dictionary<string, int> problemCounts = new Dictionary<string, int>(StringComparer.Ordinal);

            NetSegment[] segments = nm.m_segments.m_buffer;
            for (int sid = 1; sid < nm.m_segments.m_size; sid++)
            {
                NetSegment seg = segments[sid];
                if ((seg.m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) != NetSegment.Flags.Created || seg.Info == null)
                    continue;
                CountProblems(seg.m_problems, ref problemsNormal, ref problemsMajor, ref problemsFatal, problemCounts);
                if (areas.PointOutOfArea(seg.m_middlePosition))
                    continue;

                NetInfo info = seg.Info;
                NetAI netAi = info.m_netAI;
                double len = seg.m_averageLength > 0f ? seg.m_averageLength : CsaiNetworkLookup.LengthAlong(seg, nm);
                if (netAi is RoadBaseAI roadBase)
                {
                    if (info.m_class != null && info.m_class.m_service == ItemClass.Service.Road)
                    {
                        if (roadBase.m_highwayRules)
                            highwayLen += len;
                        else
                            roadLen += len;
                        if (netAi.IsBridge())
                            bridgeLen += len;
                        else if (netAi.IsOverground())
                            elevatedRoadLen += len;
                        else if (netAi.IsUnderground())
                            tunnelLen += len;

                        int lanes = info.m_forwardVehicleLaneCount + info.m_backwardVehicleLaneCount;
                        if (lanes > 0)
                        {
                            roadSegments++;
                            if (seg.m_trafficDensity >= 50) congestedSegments++;
                            if (seg.m_trafficDensity >= 75) severeSegments++;
                        }
                    }
                }
                else if (netAi is PedestrianPathAI || netAi is PedestrianBridgeAI || netAi is PedestrianTunnelAI)
                {
                    pedLen += len;
                }
                else if (netAi is TrainTrackBaseAI)
                {
                    railLen += len;
                }
                else if (netAi is MetroTrackBaseAI)
                {
                    metroLen += len;
                }
                else if (netAi is WaterPipeAI)
                {
                    pipeLen += len;
                }
                else if (netAi is PowerLineAI)
                {
                    powerLen += len;
                }
            }

            NetNode[] nodes = nm.m_nodes.m_buffer;
            for (int nid = 1; nid < nm.m_nodes.m_size; nid++)
            {
                NetNode node = nodes[nid];
                if ((node.m_flags & (NetNode.Flags.Created | NetNode.Flags.Deleted)) != NetNode.Flags.Created || node.Info == null)
                    continue;
                CountProblems(node.m_problems, ref problemsNormal, ref problemsMajor, ref problemsFatal, problemCounts);
            }

            // Buildings, renewable/clean power, sewage treatment, density, specialization, residential pollution exposure
            int zonedTotal = 0, bRes = 0, bResLow = 0, bResHigh = 0, bCom = 0, bComLow = 0, bComHigh = 0, bInd = 0, bOff = 0;
            int bIndGeneric = 0, bIndFarming = 0, bIndForestry = 0, bIndOil = 0, bIndOre = 0;
            int bService = 0, bParks = 0, bUnique = 0;
            int bAbandoned = 0, bBurned = 0, bCollapsed = 0;
            int resGroundPolluted = 0, resNoisePolluted = 0;
            long renewableElectricityUnits = 0, cleanElectricityUnits = 0;
            long sewageTreatedCap = 0, sewageRawCap = 0;

            Building[] buildings = bm.m_buildings.m_buffer;
            for (int bid = 1; bid < bm.m_buildings.m_size; bid++)
            {
                Building b = buildings[bid];
                if ((b.m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created)
                    continue;
                if (b.Info == null || b.Info.m_buildingAI == null)
                    continue;

                Notification.ProblemStruct bProb = b.m_problems;
                if ((b.m_flags & Building.Flags.Abandoned) != 0)
                    bProb |= Notification.Problem1.FatalProblem;
                CountProblems(bProb, ref problemsNormal, ref problemsMajor, ref problemsFatal, problemCounts);

                if ((b.m_flags & Building.Flags.Untouchable) != 0)
                    continue;

                BuildingAI ai = b.Info.m_buildingAI;
                if (ai is PrivateBuildingAI)
                {
                    zonedTotal++;
                    bool abandoned = (b.m_flags & Building.Flags.Abandoned) != 0;
                    bool burned = (b.m_flags & Building.Flags.BurnedDown) != 0;
                    bool collapsed = (b.m_flags & Building.Flags.Collapsed) != 0;
                    if (abandoned) bAbandoned++;
                    if (burned) bBurned++;
                    if (collapsed) bCollapsed++;

                    ItemClass.Zone z = b.Info.m_class.GetZone();
                    if (z == ItemClass.Zone.ResidentialLow || z == ItemClass.Zone.ResidentialHigh)
                    {
                        bRes++;
                        if (z == ItemClass.Zone.ResidentialHigh) bResHigh++; else bResLow++;
                        if (!abandoned && !burned && !collapsed)
                        {
                            nrm.CheckPollution(b.m_position, out byte gPol);
                            if (gPol > 25)
                                resGroundPolluted++;
                            irm.CheckLocalResource(ImmaterialResourceManager.Resource.NoisePollution, b.m_position, out int locNoise);
                            if (locNoise >= 50)
                                resNoisePolluted++;
                        }
                    }
                    else if (z == ItemClass.Zone.CommercialLow || z == ItemClass.Zone.CommercialHigh)
                    {
                        bCom++;
                        if (z == ItemClass.Zone.CommercialHigh) bComHigh++; else bComLow++;
                    }
                    else if (z == ItemClass.Zone.Industrial)
                    {
                        bInd++;
                        switch (b.Info.GetSubService())
                        {
                            case ItemClass.SubService.IndustrialFarming: bIndFarming++; break;
                            case ItemClass.SubService.IndustrialForestry: bIndForestry++; break;
                            case ItemClass.SubService.IndustrialOil: bIndOil++; break;
                            case ItemClass.SubService.IndustrialOre: bIndOre++; break;
                            default: bIndGeneric++; break;
                        }
                    }
                    else if (z == ItemClass.Zone.Office)
                    {
                        bOff++;
                    }
                }
                else if (ai is PlayerBuildingAI)
                {
                    bService++;
                    if ((b.m_flags & Building.Flags.BurnedDown) != 0) bBurned++;
                    if ((b.m_flags & Building.Flags.Collapsed) != 0) bCollapsed++;
                    if (ai is ParkAI)
                        bParks++;
                    else if (ai is MonumentAI)
                        bUnique++;

                    bool active = b.m_productionRate > 0 && (b.m_flags & (Building.Flags.Collapsed | Building.Flags.BurnedDown)) == 0;
                    if (active && ai is PowerPlantAI pp)
                    {
                        int rate = pp.GetElectricityRate((ushort)bid, ref buildings[bid]);
                        if (ai is WindTurbineAI || ai is SolarPowerPlantAI || ai is DamPowerHouseAI || ai is FusionPowerPlantAI)
                            renewableElectricityUnits += rate;
                        if (pp.m_pollutionAccumulation == 0)
                            cleanElectricityUnits += rate;
                    }
                    if (active && ai is WaterFacilityAI wf && wf.m_sewageOutlet > 0)
                    {
                        int effCap = (int)((long)wf.m_sewageOutlet * b.m_productionRate / 100L);
                        // Water Drain Pipe has m_outletPollution == 100; Sewage Treatment Plant has <= 15
                        if (wf.m_outletPollution <= 25)
                            sewageTreatedCap += effCap;
                        else
                            sewageRawCap += effCap;
                    }
                }
            }
            int renewableMw = (int)((renewableElectricityUnits * 16L) / 1000L);
            int cleanMw = (int)((cleanElectricityUnits * 16L) / 1000L);
            long sewageTotalCap = sewageTreatedCap + sewageRawCap;
            int sewageTreatmentPct = sewageTotalCap > 0 ? Mathf.RoundToInt(100f * sewageTreatedCap / sewageTotalCap) : 0;

            // Zoned cells
            int cellsTotal = 0, cellsOccupied = 0, cellsRes = 0, cellsResLow = 0, cellsResHigh = 0;
            int cellsCom = 0, cellsComLow = 0, cellsComHigh = 0, cellsInd = 0, cellsOff = 0;
            ZoneBlock[] blocks = zm.m_blocks.m_buffer;
            for (int zid = 1; zid < zm.m_blocks.m_size; zid++)
            {
                ZoneBlock block = blocks[zid];
                if (!CsaiZoneLookup.Exists(block))
                    continue;
                int rows = block.RowCount;
                for (int along = 0; along < rows; along++)
                {
                    for (int deep = 0; deep < (int)ZoneBlock.COLUMN_COUNT; deep++)
                    {
                        if (!CsaiZoneLookup.IsUsableCell(block, deep, along))
                            continue;
                        ItemClass.Zone cellZone = block.GetZone(deep, along);
                        if (cellZone == ItemClass.Zone.Unzoned || cellZone == ItemClass.Zone.None)
                            continue;
                        cellsTotal++;
                        ulong bit = 1UL << ((along << 3) | deep);
                        if (((block.m_occupied1 | block.m_occupied2) & bit) != 0)
                            cellsOccupied++;
                        switch (cellZone)
                        {
                            case ItemClass.Zone.ResidentialLow:
                                cellsRes++; cellsResLow++;
                                break;
                            case ItemClass.Zone.ResidentialHigh:
                                cellsRes++; cellsResHigh++;
                                break;
                            case ItemClass.Zone.CommercialLow:
                                cellsCom++; cellsComLow++;
                                break;
                            case ItemClass.Zone.CommercialHigh:
                                cellsCom++; cellsComHigh++;
                                break;
                            case ItemClass.Zone.Industrial:
                                cellsInd++;
                                break;
                            case ItemClass.Zone.Office:
                                cellsOff++;
                                break;
                        }
                    }
                }
            }

            // Districts & Policies
            int districtsCount = 0, specializedDistricts = 0, cityPolicies = 0, districtPolicies = 0;
            for (int p = 0; p < AllTrackedPolicies.Length; p++)
            {
                if (dm.IsCityPolicySet(AllTrackedPolicies[p]))
                    cityPolicies++;
            }
            for (byte did = 1; did <= 127; did++)
            {
                District d = dm.m_districts.m_buffer[did];
                if ((d.m_flags & District.Flags.Created) == 0 || d.m_totalAlpha == 0)
                    continue;
                districtsCount++;
                if (dm.IsDistrictPolicySet(DistrictPolicies.Policies.Farming, did)
                    || dm.IsDistrictPolicySet(DistrictPolicies.Policies.Forest, did)
                    || dm.IsDistrictPolicySet(DistrictPolicies.Policies.Oil, did)
                    || dm.IsDistrictPolicySet(DistrictPolicies.Policies.Ore, did))
                {
                    specializedDistricts++;
                }
                for (int p = 0; p < AllTrackedPolicies.Length; p++)
                {
                    if (dm.IsDistrictPolicySet(AllTrackedPolicies[p], did))
                        districtPolicies++;
                }
            }

            // Zone happiness, health & average levels — emit null when zone has 0 buildings so SQL AVG isn't poisoned by 0s
            object hapRes = city.m_residentialData.m_finalHomeOrWorkCount > 0 ? (object)(int)city.m_residentialData.m_finalHappiness : null;
            object hapCom = city.m_commercialData.m_finalHomeOrWorkCount > 0 ? (object)(int)city.m_commercialData.m_finalHappiness : null;
            object hapInd = city.m_industrialData.m_finalHomeOrWorkCount > 0 ? (object)(int)city.m_industrialData.m_finalHappiness : null;
            object hapOff = city.m_officeData.m_finalHomeOrWorkCount > 0 ? (object)(int)city.m_officeData.m_finalHappiness : null;
            object healthAvg = city.m_residentialData.m_finalHomeOrWorkCount > 0 ? (object)(int)city.m_residentialData.m_finalHealth : null;

            object avgLevelRes = city.m_residentialData.m_finalHomeOrWorkCount > 0 ? (object)Math.Round(city.m_residentialData.m_finalLevel / 50.0 + 1.0, 2) : null;
            object avgLevelCom = city.m_commercialData.m_finalHomeOrWorkCount > 0 ? (object)Math.Round(city.m_commercialData.m_finalLevel / 50.0 + 1.0, 2) : null;
            object avgLevelInd = city.m_industrialData.m_finalHomeOrWorkCount > 0 ? (object)Math.Round(city.m_industrialData.m_finalLevel / 50.0 + 1.0, 2) : null;
            object avgLevelOff = city.m_officeData.m_finalHomeOrWorkCount > 0 ? (object)Math.Round(city.m_officeData.m_finalLevel / 50.0 + 1.0, 2) : null;

            int[] resLevels = new int[5];
            int[] comLevels = new int[3];
            int[] indLevels = new int[3];
            int[] offLevels = new int[3];
            city.m_residentialData.GetLevelPercentages(resLevels);
            city.m_commercialData.GetLevelPercentages(comLevels);
            city.m_industrialData.GetLevelPercentages(indLevels);
            city.m_officeData.GetLevelPercentages(offLevels);

            List<KeyValuePair<string, int>> sortedProblems = new List<KeyValuePair<string, int>>(problemCounts);
            sortedProblems.Sort((a, b) =>
            {
                int cmp = b.Value.CompareTo(a.Value);
                return cmp != 0 ? cmp : string.Compare(a.Key, b.Key, StringComparison.Ordinal);
            });
            string[] problemSummary = new string[sortedProblems.Count];
            for (int i = 0; i < sortedProblems.Count; i++)
                problemSummary[i] = sortedProblems[i].Key + ":" + sortedProblems[i].Value.ToString(CultureInfo.InvariantCulture);

            int treesCount = Singleton<TreeManager>.exists ? Singleton<TreeManager>.instance.m_treeCount : 0;

            return CsaiJson.Ok(
                "trigger", trigger,
                "game_frame", frame,
                "game_date", gameDate,
                "map_name", mapName,
                "environment", environment,
                "city_name", cityName,
                "milestones_passed", milestonesPassed,
                "latest_milestone", latestMilestone,
                "owned_tiles", ownedTiles,
                "bailout_offered", CsaiPopUps.IsBailoutOffered(),

                "population", (int)city.m_populationData.m_finalCount,
                "population_delta", city.m_populationData.GetWeeklyDelta(),
                "households", (int)city.m_residentialData.m_finalAliveCount,
                "household_capacity", (int)city.m_residentialData.m_finalHomeOrWorkCount,
                "births", (int)city.m_birthData.m_finalCount,
                "deaths", (int)city.m_deathData.m_finalCount,
                "age_child", (int)city.m_childData.m_finalCount,
                "age_teen", (int)city.m_teenData.m_finalCount,
                "age_young", (int)city.m_youngData.m_finalCount,
                "age_adult", (int)city.m_adultData.m_finalCount,
                "age_senior", (int)city.m_seniorData.m_finalCount,
                "avg_lifespan", city.GetAverageLifespan(),

                "demand_res", zm.m_residentialDemand,
                "demand_com", zm.m_commercialDemand,
                "demand_ind", zm.m_workplaceDemand,

                "money_cents", econ.LastCashAmount,
                "cash_delta_cents", econ.LastCashDelta,
                "income_total_cents", incomeTotal,
                "expense_total_cents", expenseTotal,
                "income_res_cents", incRes,
                "income_com_cents", incCom,
                "income_ind_cents", incInd,
                "income_off_cents", incOff,
                "income_transit_cents", incTransit,
                "income_tolls_cents", incTolls,
                "expense_roads_cents", expRoads,
                "expense_electricity_cents", expElec,
                "expense_water_cents", expWater,
                "expense_garbage_cents", expGarbage,
                "expense_healthcare_cents", expHealth,
                "expense_fire_cents", expFire,
                "expense_police_cents", expPolice,
                "expense_education_cents", expEdu,
                "expense_monuments_cents", expMonuments,
                "expense_parks_cents", expParks,
                "expense_transit_cents", expTransit,
                "expense_loans_cents", expLoans,
                "expense_policies_cents", expPolicies,
                "loan_debt_cents", loanDebtCents,
                "active_loans_count", activeLoansCount,
                "land_value_avg", city.GetLandValue(),
                "city_asset_value_cents", cityAssetValueCents,
                "city_value_cents", cityValueCents,
                "tax_res_low", taxResLow,
                "tax_res_high", taxResHigh,
                "tax_com_low", taxComLow,
                "tax_com_high", taxComHigh,
                "tax_ind", taxInd,
                "tax_off", taxOff,
                "budget_electricity", budElec,
                "budget_water", budWater,
                "budget_garbage", budGarbage,
                "budget_healthcare", budHealth,
                "budget_fire", budFire,
                "budget_police", budPolice,
                "budget_education", budEdu,
                "budget_parks", budParks,
                "budget_bus", budBus,
                "budget_metro", budMetro,
                "budget_train", budTrain,

                "workers", city.GetWorkerCount(),
                "workplaces", city.GetWorkplaceCount(),
                "unemployment_pct", city.GetUnemployment(),
                "unemp_uneducated_pct", unempTier0,
                "unemp_educated_pct", unempTier1,
                "unemp_well_educated_pct", unempTier2,
                "unemp_highly_educated_pct", unempTier3,
                "vacancy_com_pct", vacComPct,
                "vacancy_ind_pct", vacIndPct,
                "vacancy_off_pct", vacOffPct,
                "import_total", impTotal,
                "import_goods", impGoods,
                "import_oil", impOil,
                "import_ore", impOre,
                "import_forestry", impForest,
                "import_agri", impAgri,
                "export_total", expTotal,
                "export_goods", expGoods,
                "export_oil", expOil,
                "export_ore", expOre,
                "export_forestry", expForest,
                "export_agri", expAgri,
                "tourists_weekly", touristsWeekly,
                "tourism_attractiveness", tourismAttractiveness,

                "traffic_flow_pct", Mathf.RoundToInt(vm.m_lastTrafficFlow),
                "road_segments", roadSegments,
                "road_congested_segments", congestedSegments,
                "road_severe_segments", severeSegments,
                "road_length_m", Math.Round(roadLen, 1),
                "highway_length_m", Math.Round(highwayLen, 1),
                "bridge_length_m", Math.Round(bridgeLen, 1),
                "elevated_road_length_m", Math.Round(elevatedRoadLen, 1),
                "tunnel_length_m", Math.Round(tunnelLen, 1),
                "pedestrian_path_length_m", Math.Round(pedLen, 1),
                "rail_length_m", Math.Round(railLen, 1),
                "metro_length_m", Math.Round(metroLen, 1),
                "pipe_length_m", Math.Round(pipeLen, 1),
                "powerline_length_m", Math.Round(powerLen, 1),
                "active_vehicles", vm.m_vehicleCount,
                "parked_vehicles", vm.m_parkedCount,

                "transit_riders_total", ridersRes + ridersTour,
                "transit_riders_res", ridersRes,
                "transit_riders_tour", ridersTour,
                "transit_bus_riders", busRes + busTour,
                "transit_metro_riders", metroRes + metroTour,
                "transit_train_riders", trainRes + trainTour,
                "transit_ship_riders", shipRes + shipTour,
                "transit_plane_riders", planeRes + planeTour,
                "transit_lines_total", linesTotal,
                "transit_lines_bus", linesBus,
                "transit_lines_metro", linesMetro,
                "transit_lines_train", linesTrain,
                "transit_lines_active", linesActive,
                "transit_trips_saved_avg_pct", tripsSavedAvg,

                "happiness_overall", (int)city.m_finalHappiness,
                "happiness_res", hapRes,
                "happiness_com", hapCom,
                "happiness_ind", hapInd,
                "happiness_off", hapOff,
                "health_avg", healthAvg,
                "sick_count", city.GetSickCount(),
                "heal_capacity", city.GetHealCapacity(),
                "dead_waiting", city.GetDeadCount(),
                "dead_stored", city.GetDeadAmount(),
                "cemetery_capacity", city.GetDeadCapacity(),
                "cremation_capacity", city.GetCremateCapacity(),
                "crime_rate", (int)city.m_finalCrimeRate,
                "criminals", city.GetCriminalAmount(),
                "jail_capacity", city.GetCriminalCapacity(),
                "fire_hazard", fireHazardPct,
                "ground_pollution_pct", city.GetGroundPollution(),
                "drinking_water_pollution_pct", city.GetWaterPollution(),
                "noise_pollution_pct", noisePct,
                "sewage_treated_capacity", (int)sewageTreatedCap,
                "sewage_raw_capacity", (int)sewageRawCap,
                "sewage_treatment_pct", sewageTreatmentPct,
                "res_buildings_ground_polluted", resGroundPolluted,
                "res_buildings_noise_polluted", resNoisePolluted,

                "electricity_capacity_mw", city.GetElectricityCapacity() / 1000,
                "electricity_consumption_mw", city.GetElectricityConsumption() / 1000,
                "electricity_renewable_mw", renewableMw,
                "electricity_clean_mw", cleanMw,
                "water_capacity", city.GetWaterCapacity(),
                "water_consumption", city.GetWaterConsumption(),
                "sewage_capacity", city.GetSewageCapacity(),
                "sewage_accumulation", city.GetSewageAccumulation(),
                "garbage_production", city.GetGarbageAccumulation(),
                "incineration_capacity", city.GetIncinerationCapacity(),
                "landfill_stored", city.GetGarbageAmount(),
                "landfill_capacity", city.GetGarbageCapacity(),

                "edu_uneducated", (int)city.m_educated0Data.m_finalCount,
                "edu_educated", (int)city.m_educated1Data.m_finalCount,
                "edu_well_educated", (int)city.m_educated2Data.m_finalCount,
                "edu_highly_educated", (int)city.m_educated3Data.m_finalCount,
                "edu_elem_rate", city.GetEducation1Rate(),
                "edu_elem_need", city.GetEducation1Need(),
                "edu_elem_cap", city.GetEducation1Capacity(),
                "edu_high_rate", city.GetEducation2Rate(),
                "edu_high_need", city.GetEducation2Need(),
                "edu_high_cap", city.GetEducation2Capacity(),
                "edu_uni_rate", city.GetEducation3Rate(),
                "edu_uni_need", city.GetEducation3Need(),
                "edu_uni_cap", city.GetEducation3Capacity(),
                "edu_library_visitors", city.GetLibraryVisitorCount(),
                "edu_library_cap", city.GetLibraryCapacity(),
                "avg_level_res", avgLevelRes,
                "avg_level_com", avgLevelCom,
                "avg_level_ind", avgLevelInd,
                "avg_level_off", avgLevelOff,
                "res_l1_pct", resLevels[0],
                "res_l2_pct", resLevels[1],
                "res_l3_pct", resLevels[2],
                "res_l4_pct", resLevels[3],
                "res_l5_pct", resLevels[4],
                "com_l1_pct", comLevels[0],
                "com_l2_pct", comLevels[1],
                "com_l3_pct", comLevels[2],
                "ind_l1_pct", indLevels[0],
                "ind_l2_pct", indLevels[1],
                "ind_l3_pct", indLevels[2],
                "off_l1_pct", offLevels[0],
                "off_l2_pct", offLevels[1],
                "off_l3_pct", offLevels[2],

                "buildings_zoned_total", zonedTotal,
                "buildings_res", bRes,
                "buildings_res_low", bResLow,
                "buildings_res_high", bResHigh,
                "buildings_com", bCom,
                "buildings_com_low", bComLow,
                "buildings_com_high", bComHigh,
                "buildings_ind", bInd,
                "buildings_ind_generic", bIndGeneric,
                "buildings_ind_farming", bIndFarming,
                "buildings_ind_forestry", bIndForestry,
                "buildings_ind_oil", bIndOil,
                "buildings_ind_ore", bIndOre,
                "buildings_off", bOff,
                "buildings_service", bService,
                "buildings_parks", bParks,
                "buildings_unique", bUnique,
                "buildings_abandoned", bAbandoned,
                "buildings_burned", bBurned,
                "buildings_collapsed", bCollapsed,
                "zoned_cells_total", cellsTotal,
                "zoned_cells_occupied", cellsOccupied,
                "zoned_cells_res", cellsRes,
                "zoned_cells_res_low", cellsResLow,
                "zoned_cells_res_high", cellsResHigh,
                "zoned_cells_com", cellsCom,
                "zoned_cells_com_low", cellsComLow,
                "zoned_cells_com_high", cellsComHigh,
                "zoned_cells_ind", cellsInd,
                "zoned_cells_off", cellsOff,
                "districts_count", districtsCount,
                "specialized_districts_count", specializedDistricts,
                "city_policies_count", cityPolicies,
                "district_policies_count", districtPolicies,
                "trees_count", treesCount,
                "res_oil_avail", (int)resOilAvail,
                "res_oil_used", (int)resOilUsed,
                "res_ore_avail", (int)resOreAvail,
                "res_ore_used", (int)resOreUsed,
                "res_forest_avail", (int)resForestAvail,
                "res_forest_used", (int)resForestUsed,
                "res_fertile_avail", (int)resFertileAvail,
                "res_fertile_used", (int)resFertileUsed,
                "problems_total", problemsNormal + problemsMajor + problemsFatal,
                "problems_normal", problemsNormal,
                "problems_major", problemsMajor,
                "problems_fatal", problemsFatal,
                "problems_summary", problemSummary);
        }

        private static long IncomeOf(EconomyManager econ, ItemClass.Service service)
        {
            econ.GetIncomeAndExpenses(service, ItemClass.SubService.None, ItemClass.Level.None, out long income, out long _);
            return income;
        }

        private static long ExpenseOf(EconomyManager econ, ItemClass.Service service)
        {
            econ.GetIncomeAndExpenses(service, ItemClass.SubService.None, ItemClass.Level.None, out long _, out long expense);
            return expense;
        }

        private static double VacancyPct(StatisticBase vacancyStat, StatisticBase workplaceStat, int index)
        {
            int workplaces = workplaceStat != null ? workplaceStat.Get(index).GetLatestInt32() : 0;
            int vacancies = vacancyStat != null ? vacancyStat.Get(index).GetLatestInt32() : 0;
            if (workplaces <= 0)
                return 0.0;
            return Math.Round(100.0 * vacancies / workplaces, 1);
        }

        private static double TierUnemploymentPct(StatisticBase unempStat, StatisticBase eligStat, int index)
        {
            int elig = eligStat != null ? eligStat.Get(index).GetLatestInt32() : 0;
            int unemp = unempStat != null ? unempStat.Get(index).GetLatestInt32() : 0;
            if (elig <= 0)
                return 0.0;
            return Math.Round(100.0 * unemp / elig, 1);
        }

        private static void CountProblems(
            Notification.ProblemStruct problems,
            ref int normal,
            ref int major,
            ref int fatal,
            Dictionary<string, int> counts)
        {
            if (problems.IsNone)
                return;
            bool isFatal = (problems & Notification.Problem1.FatalProblem).IsNotNone;
            bool isMajor = !isFatal && (problems & Notification.Problem1.MajorProblem).IsNotNone;
            foreach (PositionData<Notification.Problem1> p in Problems1)
            {
                if ((problems & p.enumValue).IsNotNone)
                {
                    if (isFatal) fatal++;
                    else if (isMajor) major++;
                    else normal++;
                    Increment(counts, p.enumName);
                }
            }
            foreach (PositionData<Notification.Problem2> p in Problems2)
            {
                if ((problems & p.enumValue).IsNotNone)
                {
                    if (isFatal) fatal++;
                    else if (isMajor) major++;
                    else normal++;
                    Increment(counts, p.enumName);
                }
            }
        }

        private static void Increment(Dictionary<string, int> counts, string key)
        {
            if (counts.TryGetValue(key, out int existing))
                counts[key] = existing + 1;
            else
                counts[key] = 1;
        }
    }
}
