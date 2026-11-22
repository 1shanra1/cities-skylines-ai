using System;
using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiStatistics
    {
        private const int BufferSize = 256;
        private const int DefaultPoints = 16;
        private const int MaxPoints = 256;

        private sealed class MetricSpec
        {
            public readonly string Slug;
            public readonly string Name;
            public readonly string Category;
            public readonly string Unit; // "money", "count", "pct", "edu", "cells", "goods"
            public readonly Func<StatisticsManager, SeriesData> Extract;

            public MetricSpec(string slug, string name, string category, string unit, Func<StatisticsManager, SeriesData> extract)
            {
                Slug = slug;
                Name = name;
                Category = category;
                Unit = unit;
                Extract = extract;
            }
        }

        private struct SeriesData
        {
            public double[] Values;
            public int Count;
            public DateTime StartTime;
            public DateTime EndTime;
        }

        private static readonly int[] BudgetExpenseIndices = { 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 23 };
        private static readonly int[] TaxIncomeIndices = { 0, 1, 2, 7 };

        private static readonly MetricSpec[] Metrics =
        {
            new MetricSpec("treasury", "Treasury", "Economy", "money", ExtractTreasury),
            new MetricSpec("budget", "City Expenses", "Economy", "money", ExtractBudget),
            new MetricSpec("value", "City Value", "Economy", "money", ExtractCityValue),
            new MetricSpec("taxation", "Tax Income", "Economy", "money", ExtractTaxation),
            new MetricSpec("population", "Population", "Demographics", "count", sm => ExtractSingle(sm.Get(StatisticType.EducatedCount))),
            new MetricSpec("moving", "Citizens Moving In", "Demographics", "count", sm => ExtractSingle(sm.Get(StatisticType.MoveRate))),
            new MetricSpec("birth", "Birth Rate", "Demographics", "count", sm => ExtractSingle(sm.Get(StatisticType.BirthRate))),
            new MetricSpec("death", "Death Rate", "Demographics", "count", sm => ExtractSingle(sm.Get(StatisticType.DeathRate))),
            new MetricSpec("employment", "Employment", "Jobs & Education", "pct", ExtractEmployment),
            new MetricSpec("jobs", "Jobs Available", "Jobs & Education", "count", sm => ExtractSingle(sm.Get(StatisticType.WorkplaceCount))),
            new MetricSpec("education", "Education Level", "Jobs & Education", "edu", ExtractEducation),
            new MetricSpec("students", "Students", "Jobs & Education", "count", sm => ExtractSingle(sm.Get(StatisticType.StudentCount))),
            new MetricSpec("tourist", "Tourists", "Tourism & Happiness", "count", sm => ExtractSingle(sm.Get(StatisticType.TouristVisits))),
            new MetricSpec("tourist_income", "Tourist Income", "Tourism & Happiness", "money", ExtractTouristIncome),
            new MetricSpec("happiness", "City Happiness", "Tourism & Happiness", "pct", sm => ExtractSingle(sm.Get(StatisticType.CityHappiness))),
            new MetricSpec("residential", "Residential Zone", "Zoning", "cells", sm => ExtractSub(sm, StatisticType.BuildingArea, 0)),
            new MetricSpec("commercial", "Commercial Zone", "Zoning", "cells", sm => ExtractSub(sm, StatisticType.BuildingArea, 1)),
            new MetricSpec("industry", "Industrial Zone", "Zoning", "cells", sm => ExtractSub(sm, StatisticType.BuildingArea, 2)),
            new MetricSpec("office", "Office Zone", "Zoning", "cells", sm => ExtractSub(sm, StatisticType.BuildingArea, 3)),
            new MetricSpec("imported_goods", "Imported Goods", "Trade", "goods", sm => ExtractSingle(sm.Get(StatisticType.ImportedGoods))),
            new MetricSpec("exported_goods", "Exported Goods", "Trade", "goods", sm => ExtractSingle(sm.Get(StatisticType.ExportedGoods))),
            new MetricSpec("prisoners", "Prisoners", "Public Safety", "count", sm => ExtractSingle(sm.Get(StatisticType.PrisonerAmount))),
        };

        public static string History(string metricsCsv, int points)
        {
            StatisticsManager sm = Singleton<StatisticsManager>.instance;
            if (sm == null)
                throw new InvalidOperationException("statistics manager is not available");

            if (points <= 0)
                points = DefaultPoints;
            if (points > MaxPoints)
                throw new ArgumentException($"points must be between 1 and {MaxPoints}");

            List<MetricSpec> selected = ResolveMetrics(metricsCsv);
            bool overview = string.IsNullOrEmpty((metricsCsv ?? "").Trim());

            SeriesData refSeries = ExtractSingle(sm.Get(StatisticType.PlayerMoney));
            int refCount = refSeries.Count;
            DateTime refStart = refSeries.StartTime;
            DateTime refEnd = refSeries.EndTime;

            if (overview)
            {
                List<string> summaryRows = new List<string>(Metrics.Length);
                foreach (MetricSpec spec in Metrics)
                {
                    SeriesData data = spec.Extract(sm);
                    if (refCount == 0 && data.Count > 0)
                    {
                        refCount = data.Count;
                        refStart = data.StartTime;
                        refEnd = data.EndTime;
                    }
                    summaryRows.Add(FormatSummaryRow(spec, data));
                }

                return CsaiJson.Ok(
                    "mode", "overview",
                    "sample_count", refCount,
                    "start_date", refCount > 0 ? FormatDate(refStart) : "",
                    "end_date", refCount > 0 ? FormatDate(refEnd) : "",
                    "metrics", summaryRows.ToArray());
            }

            List<SeriesData> seriesList = new List<SeriesData>(selected.Count);
            List<string> metaRows = new List<string>(selected.Count);
            foreach (MetricSpec spec in selected)
            {
                SeriesData data = spec.Extract(sm);
                if (refCount == 0 && data.Count > 0)
                {
                    refCount = data.Count;
                    refStart = data.StartTime;
                    refEnd = data.EndTime;
                }
                seriesList.Add(data);
                metaRows.Add(FormatSummaryRow(spec, data));
            }

            if (refCount == 0)
            {
                return CsaiJson.Ok(
                    "mode", "series",
                    "sample_count", 0,
                    "points_returned", 0,
                    "start_date", "",
                    "end_date", "",
                    "metrics", metaRows.ToArray(),
                    "rows", new string[0]);
            }

            // Align each series onto the reference timeline (matching StatisticsPanel.cs:519-551)
            List<double[]> aligned = new List<double[]>(seriesList.Count);
            foreach (SeriesData data in seriesList)
                aligned.Add(AlignToReference(data, refCount, refStart, refEnd));

            int outPoints = Math.Min(points, refCount);
            List<string> tableRows = new List<string>(outPoints);
            long spanTicks = Math.Max(0L, refEnd.Ticks - refStart.Ticks);

            for (int p = 0; p < outPoints; p++)
            {
                int idx = outPoints == 1
                    ? refCount - 1
                    : Mathf.RoundToInt((float)p * (refCount - 1) / (outPoints - 1));
                idx = Mathf.Clamp(idx, 0, refCount - 1);

                double frac = refCount > 1 ? (double)idx / (refCount - 1) : 1.0;
                DateTime sampleDate = new DateTime(refStart.Ticks + (long)(spanTicks * frac));

                string[] cols = new string[selected.Count + 1];
                cols[0] = FormatDate(sampleDate);
                for (int s = 0; s < selected.Count; s++)
                    cols[s + 1] = aligned[s][idx].ToString("0.##", CultureInfo.InvariantCulture);
                tableRows.Add(string.Join(CsaiBridgeFormat.Separator.ToString(), cols));
            }

            return CsaiJson.Ok(
                "mode", "series",
                "sample_count", refCount,
                "points_returned", outPoints,
                "start_date", FormatDate(refStart),
                "end_date", FormatDate(refEnd),
                "metrics", metaRows.ToArray(),
                "rows", tableRows.ToArray());
        }

        private static List<MetricSpec> ResolveMetrics(string metricsCsv)
        {
            List<MetricSpec> result = new List<MetricSpec>();
            if (string.IsNullOrEmpty((metricsCsv ?? "").Trim()))
                return result;

            string[] tokens = metricsCsv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string rawToken in tokens)
            {
                string norm = NormalizeKey(rawToken);
                if (norm.Length == 0)
                    continue;
                MetricSpec match = FindMetric(norm);
                if (match == null)
                {
                    string known = string.Join(", ", Array.ConvertAll(Metrics, m => m.Slug));
                    throw new ArgumentException($"unknown statistic '{rawToken.Trim()}'. Available metrics: {known}");
                }
                if (seen.Add(match.Slug))
                    result.Add(match);
            }
            return result;
        }

        private static MetricSpec FindMetric(string norm)
        {
            foreach (MetricSpec spec in Metrics)
            {
                if (NormalizeKey(spec.Slug) == norm || NormalizeKey(spec.Name) == norm)
                    return spec;
            }
            // Helpful common aliases
            switch (norm)
            {
                case "pop": return FindBySlug("population");
                case "births": case "birthrate": return FindBySlug("birth");
                case "deaths": case "deathrate": return FindBySlug("death");
                case "money": case "cash": return FindBySlug("treasury");
                case "expenses": case "cityexpenses": return FindBySlug("budget");
                case "taxes": case "tax": case "taxincome": return FindBySlug("taxation");
                case "cityvalue": return FindBySlug("value");
                case "tourists": return FindBySlug("tourist");
                case "imports": return FindBySlug("imported_goods");
                case "exports": return FindBySlug("exported_goods");
                case "industrial": return FindBySlug("industry");
                case "offices": return FindBySlug("office");
                case "movein": case "movingin": return FindBySlug("moving");
                default: return null;
            }
        }

        private static MetricSpec FindBySlug(string slug)
        {
            foreach (MetricSpec spec in Metrics)
                if (spec.Slug == slug)
                    return spec;
            return null;
        }

        private static string FormatSummaryRow(MetricSpec spec, SeriesData data)
        {
            if (data.Count <= 0)
            {
                return Row(spec.Slug, spec.Name, spec.Category, spec.Unit, "0", "", "", "", "");
            }

            double first = data.Values[0];
            double last = data.Values[data.Count - 1];
            double min = first;
            double max = first;
            for (int i = 1; i < data.Count; i++)
            {
                double v = data.Values[i];
                if (v < min) min = v;
                if (v > max) max = v;
            }

            return Row(
                spec.Slug,
                spec.Name,
                spec.Category,
                spec.Unit,
                data.Count.ToString(CultureInfo.InvariantCulture),
                first.ToString("0.##", CultureInfo.InvariantCulture),
                min.ToString("0.##", CultureInfo.InvariantCulture),
                max.ToString("0.##", CultureInfo.InvariantCulture),
                last.ToString("0.##", CultureInfo.InvariantCulture));
        }

        private static double[] AlignToReference(SeriesData data, int refCount, DateTime refStart, DateTime refEnd)
        {
            double[] aligned = new double[refCount];
            if (data.Count <= 0)
                return aligned;

            if (data.StartTime == refStart && data.EndTime == refEnd && data.Count == refCount)
            {
                Array.Copy(data.Values, aligned, refCount);
                return aligned;
            }

            double refSpan = Math.Max(1.0, refEnd.Ticks - refStart.Ticks);
            double dataSpan = Math.Max(1.0, data.EndTime.Ticks - data.StartTime.Ticks);
            double offset = (refStart.Ticks - data.StartTime.Ticks) / dataSpan;
            double scale = refSpan / dataSpan;

            for (int i = 0; i < refCount; i++)
            {
                double pos = ((double)i / refCount * scale + offset) * data.Count;
                int idx = (int)Math.Floor(pos);
                if (idx < 0)
                {
                    aligned[i] = 0.0;
                }
                else if (idx >= data.Count - 1)
                {
                    aligned[i] = data.Values[data.Count - 1];
                }
                else
                {
                    double t = Math.Max(0.0, Math.Min(1.0, pos - idx));
                    aligned[i] = data.Values[idx] + (data.Values[idx + 1] - data.Values[idx]) * t;
                }
            }
            return aligned;
        }

        private static SeriesData ExtractSingle(StatisticBase stat, double scale = 1.0)
        {
            if (stat == null)
                return new SeriesData { Values = new double[0], Count = 0 };
            double[] buffer = new double[BufferSize];
            stat.GetValues(buffer, out int count, out DateTime start, out DateTime end);
            if (scale != 1.0)
            {
                for (int i = 0; i < count; i++)
                    buffer[i] *= scale;
            }
            return new SeriesData { Values = buffer, Count = count, StartTime = start, EndTime = end };
        }

        private static SeriesData ExtractSub(StatisticsManager sm, StatisticType type, int index, double scale = 1.0)
        {
            StatisticBase root = sm.Get(type);
            if (root == null)
                return new SeriesData { Values = new double[0], Count = 0 };
            return ExtractSingle(root.Get(index), scale);
        }

        private static SeriesData ExtractTreasury(StatisticsManager sm)
        {
            return ExtractSingle(sm.Get(StatisticType.PlayerMoney), 0.01);
        }

        private static SeriesData ExtractTouristIncome(StatisticsManager sm)
        {
            return ExtractSub(sm, StatisticType.ServiceIncome, 6, 0.01);
        }

        private static SeriesData ExtractBudget(StatisticsManager sm)
        {
            return ExtractSummedSub(sm.Get(StatisticType.ServiceExpenses), BudgetExpenseIndices, 0.01);
        }

        private static SeriesData ExtractTaxation(StatisticsManager sm)
        {
            return ExtractSummedSub(sm.Get(StatisticType.ServiceIncome), TaxIncomeIndices, 0.01);
        }

        private static SeriesData ExtractSummedSub(StatisticBase root, int[] indices, double scale)
        {
            if (root == null || indices.Length == 0)
                return new SeriesData { Values = new double[0], Count = 0 };

            double[] acc = new double[BufferSize];
            double[] tmp = new double[BufferSize];
            StatisticBase first = root.Get(indices[0]);
            if (first == null)
                return new SeriesData { Values = new double[0], Count = 0 };

            first.GetValues(acc, out int count, out DateTime start, out DateTime end);
            for (int k = 1; k < indices.Length; k++)
            {
                StatisticBase sub = root.Get(indices[k]);
                if (sub == null)
                    return new SeriesData { Values = new double[0], Count = 0 };
                sub.GetValues(tmp, out int subCount, out start, out end);
                ScaleBuffers(acc, tmp, ref count, ref subCount);
                for (int i = 0; i < count; i++)
                    acc[i] += tmp[i];
            }

            if (scale != 1.0)
            {
                for (int i = 0; i < count; i++)
                    acc[i] *= scale;
            }
            return new SeriesData { Values = acc, Count = count, StartTime = start, EndTime = end };
        }

        private static SeriesData ExtractCityValue(StatisticsManager sm)
        {
            StatisticBase money = sm.Get(StatisticType.PlayerMoney);
            StatisticBase debt = sm.Get(StatisticType.PlayerDebt);
            StatisticBase cityVal = sm.Get(StatisticType.CityValue);
            if (money == null || debt == null || cityVal == null)
                return new SeriesData { Values = new double[0], Count = 0 };

            double[] acc = new double[BufferSize];
            double[] tmp = new double[BufferSize];
            money.GetValues(acc, out int count, out DateTime start, out DateTime end);
            debt.GetValues(tmp, out int c2, out start, out end);
            ScaleBuffers(acc, tmp, ref count, ref c2);
            for (int i = 0; i < count; i++)
                acc[i] -= tmp[i];

            cityVal.GetValues(tmp, out c2, out start, out end);
            ScaleBuffers(acc, tmp, ref count, ref c2);
            for (int i = 0; i < count; i++)
                acc[i] = (acc[i] + tmp[i]) * 0.01;

            return new SeriesData { Values = acc, Count = count, StartTime = start, EndTime = end };
        }

        private static SeriesData ExtractEmployment(StatisticsManager sm)
        {
            StatisticBase unemployed = sm.Get(StatisticType.Unemployed);
            StatisticBase eligible = sm.Get(StatisticType.EligibleWorkers);
            if (unemployed == null || eligible == null)
                return new SeriesData { Values = new double[0], Count = 0 };

            double[] unempBuf = new double[BufferSize];
            double[] eligBuf = new double[BufferSize];
            unemployed.GetValues(unempBuf, out int c1, out DateTime start, out DateTime end);
            eligible.GetValues(eligBuf, out int c2, out start, out end);
            ScaleBuffers(unempBuf, eligBuf, ref c1, ref c2);

            for (int i = 0; i < c1; i++)
            {
                if (eligBuf[i] != 0.0)
                {
                    double pct = (1.0 - unempBuf[i] / eligBuf[i]) * 100.0;
                    unempBuf[i] = Math.Max(0.0, Math.Min(100.0, pct));
                }
                else
                {
                    unempBuf[i] = 0.0;
                }
            }
            return new SeriesData { Values = unempBuf, Count = c1, StartTime = start, EndTime = end };
        }

        private static SeriesData ExtractEducation(StatisticsManager sm)
        {
            StatisticBase root = sm.Get(StatisticType.EducatedCount);
            if (root == null)
                return new SeriesData { Values = new double[0], Count = 0 };
            StatisticBase s0 = root.Get(0);
            StatisticBase s1 = root.Get(1);
            StatisticBase s2 = root.Get(2);
            StatisticBase s3 = root.Get(3);
            if (s0 == null || s1 == null || s2 == null || s3 == null)
                return new SeriesData { Values = new double[0], Count = 0 };

            double[] b0 = new double[BufferSize];
            double[] b1 = new double[BufferSize];
            double[] b2 = new double[BufferSize];
            double[] b3 = new double[BufferSize];
            s0.GetValues(b0, out int c0, out DateTime start, out DateTime end);
            s1.GetValues(b1, out int c1, out start, out end);
            s2.GetValues(b2, out int c2, out start, out end);
            s3.GetValues(b3, out int c3, out start, out end);

            ScaleBuffers(b0, b1, ref c0, ref c1);
            ScaleBuffers(b2, b3, ref c2, ref c3);
            ScaleBuffers(b0, b2, ref c0, ref c2);
            ScaleBuffers(b1, b3, ref c1, ref c3);

            for (int i = 0; i < c0; i++)
            {
                double weighted = b1[i] + b2[i] * 2.0 + b3[i] * 3.0;
                double total = b0[i] + b1[i] + b2[i] + b3[i];
                b0[i] = total != 0.0 ? weighted / total : 0.0;
            }
            return new SeriesData { Values = b0, Count = c0, StartTime = start, EndTime = end };
        }

        private static void ScaleBuffers(double[] buffer1, double[] buffer2, ref int count1, ref int count2)
        {
            int target = Math.Min(count1, count2);
            if (target != 0)
            {
                if (target != count1)
                    ResampleInPlace(buffer1, count1, target);
                if (target != count2)
                    ResampleInPlace(buffer2, count2, target);
            }
            count1 = target;
            count2 = target;
        }

        private static void ResampleInPlace(double[] buffer, int fromCount, int toCount)
        {
            double[] copy = new double[fromCount];
            Array.Copy(buffer, copy, fromCount);
            for (int i = 0; i < toCount; i++)
            {
                double pos = (double)i * fromCount / toCount;
                int idx = (int)Math.Floor(pos);
                double frac = Math.Max(0.0, Math.Min(1.0, pos - idx));
                if (idx >= fromCount - 1)
                    buffer[i] = copy[fromCount - 1];
                else
                    buffer[i] = copy[idx] + (copy[idx + 1] - copy[idx]) * frac;
            }
        }

        private static string FormatDate(DateTime dt)
        {
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static string NormalizeKey(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static string Row(params string[] fields)
        {
            return string.Join(CsaiBridgeFormat.Separator.ToString(), fields);
        }
    }
}
