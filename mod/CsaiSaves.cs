using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ColossalFramework;
using ColossalFramework.IO;
using ColossalFramework.Packaging;
using ColossalFramework.PlatformServices;
using ColossalFramework.Plugins;
using ColossalFramework.UI;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiSaves
    {
        private const int SaveTimeoutMs = 90000;
        private const int LoadDelayFrames = 8;

        public static string ListBuiltinMods()
        {
            List<string> rows = new List<string>();
            CsaiMainThread.RunOverFrames(ListBuiltinModsRoutine(rows));
            return CsaiJson.Ok("mods", rows.ToArray());
        }

        public static string SetBuiltinMod(string modName, bool enabled)
        {
            string query = (modName ?? "").Trim();
            if (string.IsNullOrEmpty(query))
                return CsaiJson.Error("mod name is required");

            string error = null;
            string matchedName = null;
            bool previous = false;
            bool current = false;
            CsaiMainThread.RunOverFrames(SetBuiltinModRoutine(query, enabled, (n, prev, cur, err) =>
            {
                matchedName = n;
                previous = prev;
                current = cur;
                error = err;
            }));
            if (!string.IsNullOrEmpty(error))
                return CsaiJson.Error(error);
            return CsaiJson.Ok("mod", matchedName, "previous", previous, "enabled", current);
        }

        private static IEnumerator ListBuiltinModsRoutine(List<string> rows)
        {
            PluginManager pm = Singleton<PluginManager>.instance;
            foreach (PluginManager.PluginInfo plugin in pm.GetPluginsInfo())
            {
                if (plugin == null || !plugin.isBuiltin)
                    continue;
                rows.Add($"{plugin.name}\t{(plugin.isEnabled ? "on" : "off")}");
            }
            yield break;
        }

        private static IEnumerator SetBuiltinModRoutine(string query, bool enabled, Action<string, bool, bool, string> onDone)
        {
            PluginManager pm = Singleton<PluginManager>.instance;
            PluginManager.PluginInfo match = null;
            List<string> available = new List<string>();
            foreach (PluginManager.PluginInfo plugin in pm.GetPluginsInfo())
            {
                if (plugin == null || !plugin.isBuiltin)
                    continue;
                available.Add(plugin.name);
                if (string.Equals(plugin.name, query, StringComparison.OrdinalIgnoreCase))
                {
                    match = plugin;
                    break;
                }
            }
            if (match == null)
            {
                onDone(null, false, false, $"built-in mod '{query}' not found (available: {string.Join(", ", available.ToArray())})");
                yield break;
            }
            bool prev = match.isEnabled;
            match.isEnabled = enabled;
            onDone(match.name, prev, match.isEnabled, null);
            yield break;
        }

        public static string ListSaves()
        {
            List<string> rows = new List<string>();
            string savesDir = DataLocation.saveLocation;
            CsaiMainThread.RunOverFrames(CollectSavesRoutine(rows));
            return CsaiJson.Ok("saves_dir", savesDir, "saves", rows.ToArray());
        }

        public static string SaveCity(string rawName, bool overwrite)
        {
            string saveName = SanitizeSaveName(rawName);
            if (string.IsNullOrEmpty(saveName))
                return CsaiJson.Error("save name is required and cannot contain path separators");

            string expectedPath = LocalSavePath(saveName);
            if (File.Exists(expectedPath))
            {
                if (!overwrite)
                    return CsaiJson.Error($"save '{saveName}' already exists (will not overwrite without overwrite flag)");
                if (saveName.StartsWith("benchmark-", StringComparison.OrdinalIgnoreCase))
                    return CsaiJson.Error($"refusing to overwrite protected benchmark save '{saveName}'");
            }

            string error = null;
            CsaiMainThread.RunOverFrames(SaveCityRoutine(saveName, expectedPath, msg => error = msg), timeoutMs: SaveTimeoutMs);
            if (!string.IsNullOrEmpty(error))
                return CsaiJson.Error(error);

            long sizeBytes = File.Exists(expectedPath) ? new FileInfo(expectedPath).Length : 0L;
            return CsaiJson.Ok(
                "save_name", saveName,
                "path", expectedPath,
                "size_bytes", sizeBytes);
        }

        public static string LoadSave(string rawName)
        {
            string query = (rawName ?? "").Trim();
            if (query.EndsWith(".crp", StringComparison.OrdinalIgnoreCase))
                query = query.Substring(0, query.Length - 4);
            if (string.IsNullOrEmpty(query))
                return CsaiJson.Error("save name is required");

            string error = null;
            string matchedName = null;
            string cityName = "";
            Package.Asset targetAsset = null;
            SimulationMetaData metaData = null;

            CsaiMainThread.RunOverFrames(ResolveSaveRoutine(
                query,
                (name, city, asset, ngs) =>
                {
                    matchedName = name;
                    cityName = city;
                    targetAsset = asset;
                    metaData = ngs;
                },
                msg => error = msg));

            if (!string.IsNullOrEmpty(error))
                return CsaiJson.Error(error);

            // Delay LoadLevel by a few frames so CsaiBridge flushes the JSON reply over TCP
            // before OnLevelUnloading stops the bridge.
            CsaiMainThread.Post(TriggerLoadRoutine(targetAsset, metaData));
            return CsaiJson.Ok("loading", matchedName, "city_name", cityName);
        }

        public static string ListMaps()
        {
            List<string> rows = new List<string>();
            CsaiMainThread.RunOverFrames(CollectMapsRoutine(rows));
            return CsaiJson.Ok("maps", rows.ToArray());
        }

        public static string NewGame(string rawMapName, string rawCityName)
        {
            string query = (rawMapName ?? "").Trim();
            if (query.EndsWith(".crp", StringComparison.OrdinalIgnoreCase))
                query = query.Substring(0, query.Length - 4);
            if (string.IsNullOrEmpty(query))
                return CsaiJson.Error("map name is required");

            string cityName = string.IsNullOrEmpty((rawCityName ?? "").Trim()) ? query : rawCityName.Trim();
            string error = null;
            string matchedMap = null;
            Package.Asset targetAsset = null;
            SimulationMetaData metaData = null;

            CsaiMainThread.RunOverFrames(ResolveMapRoutine(
                query,
                cityName,
                (name, asset, ngs) =>
                {
                    matchedMap = name;
                    targetAsset = asset;
                    metaData = ngs;
                },
                msg => error = msg));

            if (!string.IsNullOrEmpty(error))
                return CsaiJson.Error(error);

            CsaiMainThread.Post(TriggerLoadRoutine(targetAsset, metaData));
            return CsaiJson.Ok("loading", matchedMap, "city_name", cityName);
        }

        private static string SanitizeSaveName(string raw)
        {
            string name = (raw ?? "").Trim();
            if (name.EndsWith(".crp", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4).Trim();
            if (string.IsNullOrEmpty(name))
                return "";
            if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0 || name.Contains("..") || name.IndexOf('\0') >= 0)
                return "";
            return name;
        }

        private static string LocalSavePath(string saveName)
        {
            string file = PathUtils.AddExtension(PathEscaper.Escape(saveName), PackageManager.packageExtension);
            return Path.Combine(DataLocation.saveLocation, file);
        }

        private static IEnumerator CollectSavesRoutine(List<string> rows)
        {
            char sep = CsaiBridgeFormat.Separator;
            foreach (Package.Asset item in PackageManager.FilterAssets(UserAssetType.SaveGameMetaData))
            {
                if (item == null || !item.isEnabled || PackageHelper.IsDemoModeSave(item))
                    continue;
                SaveGameMetaData meta;
                try
                {
                    meta = item.Instantiate<SaveGameMetaData>();
                }
                catch
                {
                    continue;
                }
                if (meta == null)
                    continue;
                string path = item.package != null ? (item.package.packagePath ?? "") : "";
                string ts = meta.timeStamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                rows.Add(string.Join(sep.ToString(), new[]
                {
                    item.name ?? "",
                    meta.cityName ?? "",
                    meta.population ?? "",
                    meta.cash ?? "",
                    ts,
                    path,
                }));
            }
            yield break;
        }

        private static IEnumerator SaveCityRoutine(string saveName, string expectedPath, Action<string> onError)
        {
            if (!Singleton<LoadingManager>.exists || Singleton<LoadingManager>.instance.m_currentlyLoading)
            {
                onError("cannot save while a level is loading");
                yield break;
            }
            if (SavePanel.isSaving)
            {
                onError("another save is already in progress");
                yield break;
            }

            SavePanel panel = UIView.library?.Get<SavePanel>("SavePanel");
            if (panel == null)
            {
                onError("SavePanel UI component is not available");
                yield break;
            }

            bool started = panel.SaveGame(saveName);
            if (!started)
            {
                onError("the game declined to start saving");
                yield break;
            }

            // Wait for SavePanel.SaveGame coroutine + packaging task to finish.
            yield return null;
            while (SavePanel.isSaving)
                yield return null;

            // Brief extra settle for filesystem flush.
            for (int i = 0; i < 10 && !File.Exists(expectedPath); i++)
                yield return null;

            if (!File.Exists(expectedPath))
                onError($"save finished but '{expectedPath}' was not found on disk");
        }

        private static IEnumerator ResolveSaveRoutine(
            string query,
            Action<string, string, Package.Asset, SimulationMetaData> onResolved,
            Action<string> onError)
        {
            if (!Singleton<LoadingManager>.exists || Singleton<LoadingManager>.instance.m_currentlyLoading)
            {
                onError("another level load is already in progress");
                yield break;
            }
            if (SavePanel.isSaving)
            {
                onError("cannot load while a save is in progress");
                yield break;
            }

            Package.Asset matched = null;
            List<string> available = new List<string>();
            foreach (Package.Asset item in PackageManager.FilterAssets(UserAssetType.SaveGameMetaData))
            {
                if (item == null || !item.isEnabled || PackageHelper.IsDemoModeSave(item))
                    continue;
                string candidate = item.name ?? "";
                available.Add(candidate);
                if (string.Equals(candidate, query, StringComparison.OrdinalIgnoreCase))
                {
                    matched = item;
                    break;
                }
            }

            if (matched == null)
            {
                available.Sort(StringComparer.OrdinalIgnoreCase);
                string listing = available.Count > 0 ? string.Join(", ", available.ToArray()) : "(none)";
                onError($"save '{query}' not found. Available saves: {listing}");
                yield break;
            }

            SaveGameMetaData meta = matched.Instantiate<SaveGameMetaData>();
            if (meta == null || meta.assetRef == null)
            {
                onError($"save '{matched.name}' metadata or data asset is missing");
                yield break;
            }

            SimulationMetaData ngs = new SimulationMetaData
            {
                m_CityName = meta.cityName,
                m_updateMode = SimulationManager.UpdateMode.LoadGame,
            };
            if (matched.package != null && matched.package.GetPublishedFileID() != PublishedFileId.invalid)
                ngs.m_disableAchievements = SimulationMetaData.MetaBool.True;
            if (!string.IsNullOrEmpty(meta.mapThemeRef))
            {
                Package.Asset themeAsset = PackageManager.FindAssetByName(meta.mapThemeRef, UserAssetType.MapThemeMetaData);
                if (themeAsset != null)
                {
                    ngs.m_MapThemeMetaData = themeAsset.Instantiate<MapThemeMetaData>();
                    ngs.m_MapThemeMetaData.SetSelfRef(themeAsset);
                }
            }

            onResolved(matched.name, meta.cityName ?? "", meta.assetRef, ngs);
        }

        private static IEnumerator CollectMapsRoutine(List<string> rows)
        {
            char sep = CsaiBridgeFormat.Separator;
            foreach (Package.Asset item in PackageManager.FilterAssets(UserAssetType.MapMetaData))
            {
                if (item == null || !item.isEnabled)
                    continue;
                MapMetaData meta;
                try
                {
                    meta = item.Instantiate<MapMetaData>();
                }
                catch
                {
                    continue;
                }
                if (meta == null || !meta.isPublished)
                    continue;
                string path = item.package != null ? (item.package.packagePath ?? "") : "";
                rows.Add(string.Join(sep.ToString(), new[]
                {
                    meta.mapName ?? "",
                    item.name ?? "",
                    meta.environment ?? "",
                    path,
                }));
            }
            yield break;
        }

        private static IEnumerator ResolveMapRoutine(
            string query,
            string cityName,
            Action<string, Package.Asset, SimulationMetaData> onResolved,
            Action<string> onError)
        {
            if (!Singleton<LoadingManager>.exists || Singleton<LoadingManager>.instance.m_currentlyLoading)
            {
                onError("another level load is already in progress");
                yield break;
            }
            if (SavePanel.isSaving)
            {
                onError("cannot load while a save is in progress");
                yield break;
            }

            Package.Asset matched = null;
            MapMetaData matchedMeta = null;
            List<string> available = new List<string>();
            foreach (Package.Asset item in PackageManager.FilterAssets(UserAssetType.MapMetaData))
            {
                if (item == null || !item.isEnabled)
                    continue;
                MapMetaData meta;
                try
                {
                    meta = item.Instantiate<MapMetaData>();
                }
                catch
                {
                    continue;
                }
                if (meta == null || !meta.isPublished)
                    continue;
                string mapName = meta.mapName ?? "";
                string assetName = item.name ?? "";
                available.Add(string.IsNullOrEmpty(mapName) ? assetName : mapName);
                if (string.Equals(mapName, query, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(assetName, query, StringComparison.OrdinalIgnoreCase))
                {
                    matched = item;
                    matchedMeta = meta;
                    break;
                }
            }

            if (matched == null || matchedMeta == null || matchedMeta.assetRef == null)
            {
                available.Sort(StringComparer.OrdinalIgnoreCase);
                string listing = available.Count > 0 ? string.Join(", ", available.ToArray()) : "(none)";
                onError($"map '{query}' not found. Available maps: {listing}");
                yield break;
            }

            SimulationMetaData ngs = new SimulationMetaData
            {
                m_CityName = cityName,
                m_gameInstanceIdentifier = Guid.NewGuid().ToString(),
                m_invertTraffic = SimulationMetaData.MetaBool.False,
                m_disableAchievements = SimulationMetaData.MetaBool.False,
                m_updateMode = SimulationManager.UpdateMode.NewGameFromMap,
                m_environment = matchedMeta.environment,
            };
            if (!string.IsNullOrEmpty(matchedMeta.mapThemeRef))
            {
                Package.Asset themeAsset = PackageManager.FindAssetByName(matchedMeta.mapThemeRef, UserAssetType.MapThemeMetaData);
                if (themeAsset != null)
                {
                    ngs.m_MapThemeMetaData = themeAsset.Instantiate<MapThemeMetaData>();
                    ngs.m_MapThemeMetaData.SetSelfRef(themeAsset);
                }
            }

            string resolvedName = string.IsNullOrEmpty(matchedMeta.mapName) ? matched.name : matchedMeta.mapName;
            onResolved(resolvedName, matchedMeta.assetRef, ngs);
        }

        private static IEnumerator TriggerLoadRoutine(Package.Asset assetRef, SimulationMetaData ngs)
        {
            for (int i = 0; i < LoadDelayFrames; i++)
                yield return null;
            if (SavePanel.isSaving || !Singleton<LoadingManager>.exists || Singleton<LoadingManager>.instance.m_currentlyLoading)
                yield break;
            Singleton<LoadingManager>.instance.LoadLevel(assetRef, "Game", "InGame", ngs);
        }
    }
}
