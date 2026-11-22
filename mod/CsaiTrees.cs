using System;
using System.Collections.Generic;
using System.Globalization;
using ColossalFramework;
using ColossalFramework.Globalization;
using ColossalFramework.Math;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiTrees
    {
        private const int MaxGameTrees = 262139;
        private const int MaxTreesPerCommand = 1000;

        private const float DefaultRadius = 40f;
        private const float MinPlantRadius = 8f;
        private const float MaxPlantRadius = 300f;
        private const float MinRemoveRadius = 4f;
        private const float MaxRemoveRadius = 300f;

        private const float DefaultSpacing = 14f;
        private const float MinSpacing = 6f;
        private const float MaxSpacing = 50f;

        private const float MinRectSide = 4f;
        private const float MaxRectSide = 500f;

        private const float TrunkHalfExtent = 0.3f;
        private const float MinTreeSpacingHalfExtent = 0.6f;
        private const float HexRowRatio = 0.8660254f;
        private const float JitterFraction = 0.15f;

        private const string ModderPackTreesCategory = "LandscapingModderPackTrees";

        private static readonly string[] DefaultTreeKeywords =
        {
            "Pine",
            "Alder",
            "Oak",
            "Beech",
            "Conifer",
            "Tree",
        };

        private static readonly string[] SmallFoliageKeywords =
        {
            "Bush",
            "Fern",
            "Shrub",
            "Hedge",
            "Grass",
            "Dead",
        };

        public static string ListTreeTypes()
        {
            bool unlocked = ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Landscaping);
            string unlockText = unlocked
                ? ""
                : CsaiEconomy.UnlockText(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Landscaping));

            List<TreeInfo> trees = BaseGameTrees();
            TreeInfo defaultTree = PickDefaultTree(trees);
            string defaultTitle = defaultTree != null ? TreeTitle(defaultTree) : "";

            string[] rows = new string[trees.Count];
            for (int i = 0; i < trees.Count; i++)
            {
                TreeInfo info = trees[i];
                rows[i] = Row(
                    SanitizeCell(TreeTitle(info)),
                    info.GetConstructionCost().ToString(CultureInfo.InvariantCulture),
                    SanitizeCell(info.name ?? ""));
            }

            TreeManager tm = Singleton<TreeManager>.instance;
            return CsaiJson.Ok(
                "unlocked", unlocked,
                "unlock_text", unlockText,
                "tree_count", tm.m_treeCount,
                "max_trees", MaxGameTrees,
                "default_tree", defaultTitle,
                "trees", rows);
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
            RequireLandscapingUnlocked();
            ValidatePoint(start, "start");
            if (end.HasValue)
                ValidatePoint(end.Value, "end");

            string normShape = (shape ?? "").Trim().ToLowerInvariant();
            if (normShape != "single" && normShape != "circle" && normShape != "stroke" && normShape != "rect")
                throw new ArgumentException($"unknown tree planting shape '{shape}' (choose single, circle, stroke, or rect)");

            float resolvedRadius = DefaultRadius;
            float resolvedSpacing = DefaultSpacing;
            if (normShape != "single")
            {
                if (!float.IsNaN(spacing) && spacing != 0f)
                {
                    if (float.IsInfinity(spacing) || spacing < MinSpacing || spacing > MaxSpacing)
                        throw new ArgumentException($"spacing must be between {MinSpacing.ToString("0", CultureInfo.InvariantCulture)} and {MaxSpacing.ToString("0", CultureInfo.InvariantCulture)} m");
                    resolvedSpacing = spacing;
                }
            }

            if (normShape == "circle" || normShape == "stroke")
            {
                if (!float.IsNaN(radius) && radius != 0f)
                {
                    if (float.IsInfinity(radius) || radius < MinPlantRadius || radius > MaxPlantRadius)
                        throw new ArgumentException($"planting radius must be between {MinPlantRadius.ToString("0", CultureInfo.InvariantCulture)} and {MaxPlantRadius.ToString("0", CultureInfo.InvariantCulture)} m");
                    resolvedRadius = radius;
                }
                if (normShape == "stroke" && !end.HasValue)
                    throw new ArgumentException("stroke shape requires an end position");
            }
            else if (normShape == "rect")
            {
                if (!end.HasValue)
                    throw new ArgumentException("rect shape requires an end position");
                float width = Mathf.Abs(end.Value.x - start.x);
                float height = Mathf.Abs(end.Value.y - start.y);
                if (width < MinRectSide || height < MinRectSide || width > MaxRectSide || height > MaxRectSide)
                    throw new ArgumentException($"rect width and height must each be between {MinRectSide.ToString("0", CultureInfo.InvariantCulture)} and {MaxRectSide.ToString("0", CultureInfo.InvariantCulture)} m");
            }

            List<TreeInfo> baseTrees = BaseGameTrees();
            TreeInfo info = ResolvePlantTreeType(treeType, baseTrees);
            string localizedTitle = TreeTitle(info);

            List<Vector2> candidates = GenerateCandidatePositions(normShape, start, end, resolvedRadius, resolvedSpacing);

            GameAreaManager areas = Singleton<GameAreaManager>.instance;
            TerrainManager terrain = Singleton<TerrainManager>.instance;
            TreeManager tm = Singleton<TreeManager>.instance;
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            NetManager nets = Singleton<NetManager>.instance;
            PropManager props = Singleton<PropManager>.instance;
            NaturalResourceManager resources = Singleton<NaturalResourceManager>.instance;
            EconomyManager economy = Singleton<EconomyManager>.instance;

            float treeHeight = (info.m_generatedInfo != null ? info.m_generatedInfo.m_size.y : 10f) * info.m_maxScale;
            ItemClass.Layer layer = info.m_class != null ? info.m_class.m_layer : ItemClass.Layer.Default;
            float treeHalfExtent = normShape == "single"
                ? MinTreeSpacingHalfExtent
                : Mathf.Max(MinTreeSpacingHalfExtent, resolvedSpacing * 0.45f);

            int skippedOutOfArea = 0;
            int skippedWater = 0;
            int skippedBlocked = 0;
            List<Vector3> validPositions = new List<Vector3>(candidates.Count);
            HashSet<int> fertileCells = new HashSet<int>();

            NaturalResourceManager.ResourceCell[] resourceGrid = resources.m_naturalResources;

            for (int i = 0; i < candidates.Count; i++)
            {
                Vector2 pt = candidates[i];
                Vector3 pos = new Vector3(pt.x, 0f, pt.y);

                if (areas.PointOutOfArea(pos, 0f))
                {
                    skippedOutOfArea++;
                    continue;
                }

                if (terrain.HasWater(pt))
                {
                    skippedWater++;
                    continue;
                }

                pos.y = terrain.SampleDetailHeight(pos);
                float minY = pos.y;
                float maxY = pos.y + treeHeight;

                Quad2 trunkQuad = MakeSquareQuad(pt, TrunkHalfExtent);
                Quad2 treeQuad = MakeSquareQuad(pt, treeHalfExtent);

                bool blocked =
                    props.OverlapQuad(trunkQuad, minY, maxY, ItemClass.CollisionType.Terrain, 0, 0)
                    || nets.OverlapQuad(trunkQuad, minY, maxY, ItemClass.CollisionType.Terrain, layer, 0, 0, 0)
                    || buildings.OverlapQuad(trunkQuad, minY, maxY, ItemClass.CollisionType.Terrain, layer, 0, 0, 0)
                    || tm.OverlapQuad(treeQuad, minY, maxY, ItemClass.CollisionType.Terrain, 0, 0u);

                if (blocked)
                {
                    skippedBlocked++;
                    continue;
                }

                validPositions.Add(pos);

                int rx = Mathf.Clamp(
                    (int)(pos.x / NaturalResourceManager.RESOURCEGRID_CELL_SIZE + 256f),
                    0,
                    NaturalResourceManager.RESOURCEGRID_RESOLUTION - 1);
                int rz = Mathf.Clamp(
                    (int)(pos.z / NaturalResourceManager.RESOURCEGRID_CELL_SIZE + 256f),
                    0,
                    NaturalResourceManager.RESOURCEGRID_RESOLUTION - 1);
                int cellIndex = rz * NaturalResourceManager.RESOURCEGRID_RESOLUTION + rx;
                if (resourceGrid[cellIndex].m_fertility > 0)
                    fertileCells.Add(cellIndex);
            }

            int unitCostCents = info.GetConstructionCost();
            int count = validPositions.Count;
            long totalCostLong = (long)unitCostCents * count;
            int totalCostCents = totalCostLong > int.MaxValue ? int.MaxValue : (int)totalCostLong;

            List<string> errors = new List<string>();
            if (count == 0)
            {
                if (skippedOutOfArea > 0 && skippedWater == 0 && skippedBlocked == 0)
                    errors.Add("Target area is outside your owned map tiles.");
                else if (skippedWater > 0 && skippedOutOfArea == 0 && skippedBlocked == 0)
                    errors.Add("Cannot plant trees on water.");
                else if (skippedBlocked > 0 && skippedOutOfArea == 0 && skippedWater == 0)
                    errors.Add("All candidate positions are blocked by buildings, roads, props, or existing trees.");
                else
                    errors.Add("No valid positions available to plant trees in the requested area.");
            }
            else
            {
                if (!tm.CheckLimits() || tm.m_treeCount >= MaxGameTrees)
                {
                    errors.Add($"Tree limit reached ({tm.m_treeCount} / {MaxGameTrees}).");
                }
                else if (tm.m_treeCount + count > MaxGameTrees)
                {
                    int remaining = MaxGameTrees - tm.m_treeCount;
                    errors.Add($"Planting {count} trees would exceed the game tree limit ({tm.m_treeCount} / {MaxGameTrees}, {remaining} remaining).");
                }

                if (totalCostCents > 0 && economy.PeekResource(EconomyManager.Resource.Construction, totalCostCents) != totalCostCents)
                {
                    errors.Add(Locale.Exists("TOOL_ERROR", "NotEnoughMoney")
                        ? Locale.Get("TOOL_ERROR", "NotEnoughMoney")
                        : "Not enough money!");
                }
            }

            if (!previewOnly && count > 0 && errors.Count == 0)
            {
                uint seed = Hash2D(Mathf.RoundToInt(start.x), Mathf.RoundToInt(start.y), 0x51A7u) ^ (uint)tm.m_treeCount;
                Randomizer rand = new Randomizer(unchecked((int)seed));
                int plantedCount = 0;

                for (int i = 0; i < validPositions.Count; i++)
                {
                    Vector3 pos = validPositions[i];
                    TreeInfo variation = info.GetVariation(ref rand) ?? info;
                    if (tm.CreateTree(out uint treeId, ref rand, variation, pos, single: true))
                    {
                        tm.m_trees.m_buffer[treeId].CalculateTree(treeId);
                        tm.m_trees.m_buffer[treeId].UpdateTree(treeId);
                        tm.UpdateTreeRenderer(treeId, updateGroup: true);
                        plantedCount++;
                    }
                }

                count = plantedCount;
                totalCostLong = (long)unitCostCents * plantedCount;
                totalCostCents = totalCostLong > int.MaxValue ? int.MaxValue : (int)totalCostLong;

                if (plantedCount > 0)
                {
                    if (totalCostCents > 0)
                        economy.FetchResource(EconomyManager.Resource.Construction, totalCostCents, info.m_class);
                }
                else
                {
                    errors.Add("Failed to create trees (tree buffer limit reached).");
                }
            }

            return CsaiJson.Ok(
                "preview", previewOnly,
                "planted", !previewOnly && count > 0 && errors.Count == 0,
                "tree_type", localizedTitle,
                "count", count,
                "cost_cents", totalCostCents,
                "unit_cost_cents", unitCostCents,
                "skipped_out_of_area", skippedOutOfArea,
                "skipped_water", skippedWater,
                "skipped_blocked", skippedBlocked,
                "fertile_cells_affected", fertileCells.Count,
                "tree_count_total", tm.m_treeCount,
                "max_trees", MaxGameTrees,
                "errors", errors.ToArray());
        }

        public static string RemoveTrees(
            string shape,
            Vector2 start,
            Vector2? end,
            float radius,
            string treeTypeFilter,
            bool previewOnly)
        {
            RequireLandscapingUnlocked();
            ValidatePoint(start, "start");
            if (end.HasValue)
                ValidatePoint(end.Value, "end");

            string normShape = (shape ?? "").Trim().ToLowerInvariant();
            if (normShape != "circle" && normShape != "stroke" && normShape != "rect")
                throw new ArgumentException($"unknown tree removal shape '{shape}' (choose circle, stroke, or rect)");

            float resolvedRadius = DefaultRadius;
            if (normShape == "circle" || normShape == "stroke")
            {
                if (!float.IsNaN(radius) && radius != 0f)
                {
                    if (float.IsInfinity(radius) || radius < MinRemoveRadius || radius > MaxRemoveRadius)
                        throw new ArgumentException($"removal radius must be between {MinRemoveRadius.ToString("0", CultureInfo.InvariantCulture)} and {MaxRemoveRadius.ToString("0", CultureInfo.InvariantCulture)} m");
                    resolvedRadius = radius;
                }
                if (normShape == "stroke" && !end.HasValue)
                    throw new ArgumentException("stroke shape requires an end position");
            }
            else
            {
                if (!end.HasValue)
                    throw new ArgumentException("rect shape requires an end position");
                float width = Mathf.Abs(end.Value.x - start.x);
                float height = Mathf.Abs(end.Value.y - start.y);
                if (width < MinRectSide || height < MinRectSide || width > MaxRectSide || height > MaxRectSide)
                    throw new ArgumentException($"rect width and height must each be between {MinRectSide.ToString("0", CultureInfo.InvariantCulture)} and {MaxRectSide.ToString("0", CultureInfo.InvariantCulture)} m");
            }

            string matchedFilterTitle = "";
            string matchedFilterPrefab = "";
            HashSet<TreeInfo> filterPrefabs = null;
            if (!IsBlank(treeTypeFilter))
            {
                TreeInfo filterInfo = ResolveRemoveFilterTreeType(treeTypeFilter);
                matchedFilterTitle = TreeTitle(filterInfo);
                matchedFilterPrefab = filterInfo.name ?? "";
                filterPrefabs = new HashSet<TreeInfo>();
                CollectVariationClosure(filterInfo, filterPrefabs);
            }

            TreeManager tm = Singleton<TreeManager>.instance;
            GameAreaManager areas = Singleton<GameAreaManager>.instance;
            TreeInstance[] buffer = tm.m_trees.m_buffer;
            uint[] treeGrid = tm.m_treeGrid;

            float minX, maxX, minZ, maxZ;
            if (normShape == "rect")
            {
                minX = Mathf.Min(start.x, end.Value.x);
                maxX = Mathf.Max(start.x, end.Value.x);
                minZ = Mathf.Min(start.y, end.Value.y);
                maxZ = Mathf.Max(start.y, end.Value.y);
            }
            else if (normShape == "circle")
            {
                minX = start.x - resolvedRadius;
                maxX = start.x + resolvedRadius;
                minZ = start.y - resolvedRadius;
                maxZ = start.y + resolvedRadius;
            }
            else
            {
                minX = Mathf.Min(start.x, end.Value.x) - resolvedRadius;
                maxX = Mathf.Max(start.x, end.Value.x) + resolvedRadius;
                minZ = Mathf.Min(start.y, end.Value.y) - resolvedRadius;
                maxZ = Mathf.Max(start.y, end.Value.y) + resolvedRadius;
            }

            float radiusSqr = resolvedRadius * resolvedRadius;
            int gzMin = WorldToTreeGrid(minZ - 1f);
            int gzMax = WorldToTreeGrid(maxZ + 1f);
            int gxMinAll = WorldToTreeGrid(minX - 1f);
            int gxMaxAll = WorldToTreeGrid(maxX + 1f);

            int skippedOutOfArea = 0;
            int skippedBurning = 0;
            List<uint> matchingIds = new List<uint>();

            for (int gz = gzMin; gz <= gzMax; gz++)
            {
                int gxMin = gxMinAll;
                int gxMax = gxMaxAll;
                if (normShape == "stroke")
                {
                    float cellZCenter = (gz - TreeManager.TREEGRID_RESOLUTION * 0.5f + 0.5f) * TreeManager.TREEGRID_CELL_SIZE;
                    StrokeRowXBounds(start, end.Value, resolvedRadius + TreeManager.TREEGRID_CELL_SIZE * 0.5f + 1f, cellZCenter, out float rowMinX, out float rowMaxX);
                    gxMin = Mathf.Max(gxMinAll, WorldToTreeGrid(rowMinX));
                    gxMax = Mathf.Min(gxMaxAll, WorldToTreeGrid(rowMaxX));
                }

                int rowOffset = gz * TreeManager.TREEGRID_RESOLUTION;
                for (int gx = gxMin; gx <= gxMax; gx++)
                {
                    uint treeId = treeGrid[rowOffset + gx];
                    int safety = 0;
                    while (treeId != 0u)
                    {
                        TreeInstance tree = buffer[treeId];
                        uint nextId = tree.m_nextGridTree;

                        if ((tree.m_flags & 3) == 1)
                        {
                            Vector3 pos = tree.Position;
                            Vector2 pt = new Vector2(pos.x, pos.z);
                            if (PointInShape(normShape, pt, start, end, minX, maxX, minZ, maxZ, radiusSqr))
                            {
                                bool matchesFilter = filterPrefabs == null
                                    || MatchesTreeFilter(tree.Info, filterPrefabs, matchedFilterTitle, matchedFilterPrefab);

                                if (matchesFilter)
                                {
                                    if (areas.PointOutOfArea(pos, 0f))
                                    {
                                        skippedOutOfArea++;
                                    }
                                    else if ((tree.m_flags & (ushort)TreeInstance.Flags.Burning) != 0)
                                    {
                                        skippedBurning++;
                                    }
                                    else
                                    {
                                        matchingIds.Add(treeId);
                                    }
                                }
                            }
                        }

                        treeId = nextId;
                        if (++safety >= TreeManager.MAX_TREE_COUNT)
                            break;
                    }
                }
            }

            List<string> errors = new List<string>();
            if (matchingIds.Count == 0)
            {
                if (skippedOutOfArea > 0 && skippedBurning == 0)
                    errors.Add("Matching trees are outside your owned map tiles.");
                else if (skippedBurning > 0 && skippedOutOfArea == 0)
                    errors.Add("Matching trees are currently burning and cannot be removed.");
            }

            int count = matchingIds.Count;
            if (!previewOnly && count > 0 && errors.Count == 0)
            {
                for (int i = 0; i < matchingIds.Count; i++)
                    tm.ReleaseTree(matchingIds[i]);
            }

            return CsaiJson.Ok(
                "preview", previewOnly,
                "removed", !previewOnly && count > 0 && errors.Count == 0,
                "count", count,
                "skipped_out_of_area", skippedOutOfArea,
                "skipped_burning", skippedBurning,
                "tree_type_filter", matchedFilterTitle,
                "tree_count_total", tm.m_treeCount,
                "errors", errors.ToArray());
        }

        private static void RequireLandscapingUnlocked()
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Landscaping))
                throw new InvalidOperationException(
                    "landscaping is not unlocked yet"
                    + CsaiEconomy.LockSuffix(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Landscaping)));
        }

        private static List<TreeInfo> BaseGameTrees()
        {
            List<TreeInfo> candidates = new List<TreeInfo>();
            int loadedCount = PrefabCollection<TreeInfo>.LoadedCount();
            for (int i = 0; i < loadedCount; i++)
            {
                TreeInfo info = PrefabCollection<TreeInfo>.GetLoaded((uint)i);
                if (!IsBaseGameTree(info))
                    continue;
                candidates.Add(info);
            }

            candidates.Sort((a, b) =>
            {
                int prio = a.m_UIPriority.CompareTo(b.m_UIPriority);
                if (prio != 0)
                    return prio;
                int titleCmp = string.Compare(TreeTitle(a), TreeTitle(b), StringComparison.OrdinalIgnoreCase);
                if (titleCmp != 0)
                    return titleCmp;
                return string.Compare(a.name ?? "", b.name ?? "", StringComparison.OrdinalIgnoreCase);
            });

            List<TreeInfo> unique = new List<TreeInfo>(candidates.Count);
            HashSet<string> seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                TreeInfo info = candidates[i];
                string title = TreeTitle(info);
                if (seenTitles.Add(title))
                    unique.Add(info);
            }
            return unique;
        }

        private static bool IsBaseGameTree(TreeInfo info)
        {
            return info != null
                && info.m_placementStyle == ItemClass.Placement.Manual
                && (info.m_availableIn & ItemClass.Availability.Game) != 0
                && info.GetService() == ItemClass.Service.Beautification
                && !info.m_isCustomContent
                && info.m_requiredExpansion == SteamHelper.ExpansionBitMask.None
                && info.m_requiredModderPack == SteamHelper.ModderPackBitMask.None
                && !string.Equals(info.category, ModderPackTreesCategory, StringComparison.Ordinal);
        }

        private static TreeInfo PickDefaultTree(List<TreeInfo> trees)
        {
            if (trees.Count == 0)
                return null;

            for (int k = 0; k < DefaultTreeKeywords.Length; k++)
            {
                string keyword = DefaultTreeKeywords[k];
                for (int i = 0; i < trees.Count; i++)
                {
                    TreeInfo info = trees[i];
                    string title = TreeTitle(info);
                    string name = info.name ?? "";
                    if (ContainsIgnoreCase(title, keyword) || ContainsIgnoreCase(name, keyword))
                    {
                        if (!IsSmallFoliage(title, name))
                            return info;
                    }
                }
            }

            for (int i = 0; i < trees.Count; i++)
            {
                TreeInfo info = trees[i];
                string title = TreeTitle(info);
                string name = info.name ?? "";
                if (!IsSmallFoliage(title, name) && info.m_generatedInfo != null && info.m_generatedInfo.m_size.y >= 5f)
                    return info;
            }

            for (int i = 0; i < trees.Count; i++)
            {
                TreeInfo info = trees[i];
                if (!IsSmallFoliage(TreeTitle(info), info.name ?? ""))
                    return info;
            }

            return trees[0];
        }

        private static bool IsSmallFoliage(string title, string prefabName)
        {
            for (int i = 0; i < SmallFoliageKeywords.Length; i++)
            {
                string kw = SmallFoliageKeywords[i];
                if (ContainsIgnoreCase(title, kw) || ContainsIgnoreCase(prefabName, kw))
                    return true;
            }
            return false;
        }

        private static TreeInfo ResolvePlantTreeType(string treeType, List<TreeInfo> baseTrees)
        {
            if (IsBlank(treeType))
            {
                TreeInfo def = PickDefaultTree(baseTrees);
                if (def == null)
                    throw new InvalidOperationException("no base-game tree types are loaded");
                return def;
            }

            string query = treeType.Trim();
            for (int i = 0; i < baseTrees.Count; i++)
            {
                if (string.Equals(TreeTitle(baseTrees[i]), query, StringComparison.OrdinalIgnoreCase))
                    return baseTrees[i];
            }
            for (int i = 0; i < baseTrees.Count; i++)
            {
                if (string.Equals(baseTrees[i].name, query, StringComparison.OrdinalIgnoreCase))
                    return baseTrees[i];
            }

            string[] names = new string[baseTrees.Count];
            for (int i = 0; i < baseTrees.Count; i++)
                names[i] = TreeTitle(baseTrees[i]);
            throw new ArgumentException($"no base-game tree called '{query}'. Available: {string.Join(", ", names)}");
        }

        private static TreeInfo ResolveRemoveFilterTreeType(string treeTypeFilter)
        {
            string query = treeTypeFilter.Trim();
            List<TreeInfo> baseTrees = BaseGameTrees();

            for (int i = 0; i < baseTrees.Count; i++)
            {
                if (string.Equals(TreeTitle(baseTrees[i]), query, StringComparison.OrdinalIgnoreCase))
                    return baseTrees[i];
            }
            for (int i = 0; i < baseTrees.Count; i++)
            {
                if (string.Equals(baseTrees[i].name, query, StringComparison.OrdinalIgnoreCase))
                    return baseTrees[i];
            }

            int loadedCount = PrefabCollection<TreeInfo>.LoadedCount();
            for (int i = 0; i < loadedCount; i++)
            {
                TreeInfo info = PrefabCollection<TreeInfo>.GetLoaded((uint)i);
                if (info == null)
                    continue;
                if (string.Equals(TreeTitle(info), query, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(info.name, query, StringComparison.OrdinalIgnoreCase))
                    return info;
            }

            string[] names = new string[baseTrees.Count];
            for (int i = 0; i < baseTrees.Count; i++)
                names[i] = TreeTitle(baseTrees[i]);
            throw new ArgumentException($"no tree type called '{query}'. Base-game trees: {string.Join(", ", names)}");
        }

        private static void CollectVariationClosure(TreeInfo root, HashSet<TreeInfo> visited)
        {
            if (root == null || !visited.Add(root))
                return;
            if (root.m_variations == null)
                return;
            for (int i = 0; i < root.m_variations.Length; i++)
            {
                TreeInfo.Variation v = root.m_variations[i];
                if (v == null)
                    continue;
                if (v.m_finalTree != null)
                    CollectVariationClosure(v.m_finalTree, visited);
                if (v.m_tree != null)
                    CollectVariationClosure(v.m_tree, visited);
            }
        }

        private static bool MatchesTreeFilter(TreeInfo info, HashSet<TreeInfo> prefabs, string title, string prefabName)
        {
            if (info == null)
                return false;
            if (prefabs.Contains(info))
                return true;
            if (!string.IsNullOrEmpty(title) && string.Equals(TreeTitle(info), title, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(prefabName) && string.Equals(info.name, prefabName, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static List<Vector2> GenerateCandidatePositions(
            string normShape,
            Vector2 start,
            Vector2? end,
            float radius,
            float spacing)
        {
            List<Vector2> positions = new List<Vector2>();
            if (normShape == "single")
            {
                positions.Add(start);
                return positions;
            }

            float minX, maxX, minZ, maxZ;
            Vector2 origin;
            if (normShape == "rect")
            {
                minX = Mathf.Min(start.x, end.Value.x);
                maxX = Mathf.Max(start.x, end.Value.x);
                minZ = Mathf.Min(start.y, end.Value.y);
                maxZ = Mathf.Max(start.y, end.Value.y);
                origin = new Vector2((minX + maxX) * 0.5f, (minZ + maxZ) * 0.5f);
            }
            else if (normShape == "circle")
            {
                minX = start.x - radius;
                maxX = start.x + radius;
                minZ = start.y - radius;
                maxZ = start.y + radius;
                origin = start;
            }
            else
            {
                minX = Mathf.Min(start.x, end.Value.x) - radius;
                maxX = Mathf.Max(start.x, end.Value.x) + radius;
                minZ = Mathf.Min(start.y, end.Value.y) - radius;
                maxZ = Mathf.Max(start.y, end.Value.y) + radius;
                origin = start;
            }

            float hexCellArea = spacing * spacing * HexRowRatio;
            float shapeArea;
            if (normShape == "rect")
                shapeArea = (maxX - minX) * (maxZ - minZ);
            else if (normShape == "circle")
                shapeArea = Mathf.PI * radius * radius;
            else
                shapeArea = Mathf.PI * radius * radius + 2f * radius * Vector2.Distance(start, end.Value);

            if (shapeArea / hexCellArea > MaxTreesPerCommand * 1.5f)
                throw ExceedsMaxTreesException(spacing);

            float dx = spacing;
            float dz = spacing * HexRowRatio;
            float jitterMax = spacing * JitterFraction;
            float radiusSqr = radius * radius;

            int izMin = Mathf.FloorToInt((minZ - origin.y - jitterMax) / dz) - 1;
            int izMax = Mathf.CeilToInt((maxZ - origin.y + jitterMax) / dz) + 1;
            int originSeedX = Mathf.RoundToInt(origin.x * 10f);
            int originSeedZ = Mathf.RoundToInt(origin.y * 10f);

            for (int iz = izMin; iz <= izMax; iz++)
            {
                float baseZ = origin.y + iz * dz;
                float rowOffsetX = (iz & 1) != 0 ? dx * 0.5f : 0f;

                float rowMinX = minX - jitterMax;
                float rowMaxX = maxX + jitterMax;
                if (normShape == "stroke")
                {
                    StrokeRowXBounds(start, end.Value, radius + jitterMax * 1.42f + 0.01f, baseZ, out float sMinX, out float sMaxX);
                    rowMinX = Mathf.Max(rowMinX, sMinX);
                    rowMaxX = Mathf.Min(rowMaxX, sMaxX);
                }

                int ixMin = Mathf.FloorToInt((rowMinX - origin.x - rowOffsetX) / dx) - 1;
                int ixMax = Mathf.CeilToInt((rowMaxX - origin.x - rowOffsetX) / dx) + 1;

                for (int ix = ixMin; ix <= ixMax; ix++)
                {
                    float baseX = origin.x + ix * dx + rowOffsetX;
                    float jx = HashSignedUnit(ix + originSeedX, iz + originSeedZ, 1u) * jitterMax;
                    float jz = HashSignedUnit(ix + originSeedX, iz + originSeedZ, 2u) * jitterMax;
                    Vector2 candidate = new Vector2(baseX + jx, baseZ + jz);

                    if (!PointInShape(normShape, candidate, start, end, minX, maxX, minZ, maxZ, radiusSqr))
                        continue;

                    if (positions.Count >= MaxTreesPerCommand)
                        throw ExceedsMaxTreesException(spacing);

                    positions.Add(candidate);
                }
            }

            if (positions.Count == 0)
                positions.Add(origin);

            return positions;
        }

        private static ArgumentException ExceedsMaxTreesException(float spacing)
        {
            return new ArgumentException(
                $"requested area with spacing {spacing.ToString("0.#", CultureInfo.InvariantCulture)} m exceeds the per-command limit of {MaxTreesPerCommand} trees; use a smaller area or a larger --spacing");
        }

        private static bool PointInShape(
            string normShape,
            Vector2 pt,
            Vector2 start,
            Vector2? end,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            float radiusSqr)
        {
            if (normShape == "rect")
                return pt.x >= minX && pt.x <= maxX && pt.y >= minZ && pt.y <= maxZ;
            if (normShape == "circle")
            {
                float dx = pt.x - start.x;
                float dz = pt.y - start.y;
                return dx * dx + dz * dz <= radiusSqr;
            }
            return PointToSegmentDistSqr(pt, start, end.Value) <= radiusSqr;
        }

        private static float PointToSegmentDistSqr(Vector2 p, Vector2 a, Vector2 b)
        {
            float abx = b.x - a.x;
            float abz = b.y - a.y;
            float lenSqr = abx * abx + abz * abz;
            if (lenSqr < 1e-6f)
            {
                float dx0 = p.x - a.x;
                float dz0 = p.y - a.y;
                return dx0 * dx0 + dz0 * dz0;
            }
            float t = Mathf.Clamp01(((p.x - a.x) * abx + (p.y - a.y) * abz) / lenSqr);
            float dx = p.x - (a.x + t * abx);
            float dz = p.y - (a.y + t * abz);
            return dx * dx + dz * dz;
        }

        private static void StrokeRowXBounds(Vector2 a, Vector2 b, float padRadius, float z, out float rowMinX, out float rowMaxX)
        {
            float dz = b.y - a.y;
            if (Mathf.Abs(dz) < 1e-4f)
            {
                rowMinX = Mathf.Min(a.x, b.x) - padRadius;
                rowMaxX = Mathf.Max(a.x, b.x) + padRadius;
                return;
            }
            float t1 = (z - padRadius - a.y) / dz;
            float t2 = (z + padRadius - a.y) / dz;
            float tLo = Mathf.Clamp01(Mathf.Min(t1, t2));
            float tHi = Mathf.Clamp01(Mathf.Max(t1, t2));
            float xLo = a.x + tLo * (b.x - a.x);
            float xHi = a.x + tHi * (b.x - a.x);
            rowMinX = Mathf.Min(xLo, xHi) - padRadius;
            rowMaxX = Mathf.Max(xLo, xHi) + padRadius;
        }

        private static int WorldToTreeGrid(float worldCoord)
        {
            return Mathf.Clamp(
                Mathf.FloorToInt(worldCoord / TreeManager.TREEGRID_CELL_SIZE + TreeManager.TREEGRID_RESOLUTION * 0.5f),
                0,
                TreeManager.TREEGRID_RESOLUTION - 1);
        }

        private static Quad2 MakeSquareQuad(Vector2 center, float halfExtent)
        {
            return new Quad2
            {
                a = center + new Vector2(-halfExtent, -halfExtent),
                b = center + new Vector2(-halfExtent, halfExtent),
                c = center + new Vector2(halfExtent, halfExtent),
                d = center + new Vector2(halfExtent, -halfExtent),
            };
        }

        private static uint Hash2D(int x, int z, uint salt)
        {
            unchecked
            {
                uint h = (uint)x * 374761393u + (uint)z * 668265263u + salt * 1442695041u;
                h = (h ^ (h >> 13)) * 1274126177u;
                return h ^ (h >> 16);
            }
        }

        private static float HashSignedUnit(int x, int z, uint salt)
        {
            return (Hash2D(x, z, salt) & 0xFFFFu) / 32767.5f - 1f;
        }

        private static void ValidatePoint(Vector2 pt, string name)
        {
            if (float.IsNaN(pt.x) || float.IsInfinity(pt.x) || float.IsNaN(pt.y) || float.IsInfinity(pt.y))
                throw new ArgumentException($"{name} coordinates must be finite numbers");
        }

        private static string TreeTitle(TreeInfo info)
        {
            if (info == null)
                return "";
            string title = info.GetUncheckedLocalizedTitle();
            if (string.IsNullOrEmpty(title))
                title = info.name ?? "";
            return title.Trim();
        }

        private static bool ContainsIgnoreCase(string haystack, string needle)
        {
            if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(needle))
                return false;
            return haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsBlank(string text)
        {
            return string.IsNullOrEmpty(text) || text.Trim().Length == 0;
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
    }
}
