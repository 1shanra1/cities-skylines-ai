using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ColossalFramework;
using ColossalFramework.Globalization;

namespace CitiesSkylinesAI
{
    public static class CsaiPolicies
    {
        private struct PolicyGroup
        {
            public readonly string CategoryKey;
            public readonly string CategoryLabel;
            public readonly DistrictPolicies.Types PolicyType;
            public readonly PositionData<DistrictPolicies.Policies>[] Entries;

            public PolicyGroup(string categoryKey, string categoryLabel, DistrictPolicies.Types policyType, string enumGroup)
            {
                CategoryKey = categoryKey;
                CategoryLabel = categoryLabel;
                PolicyType = policyType;
                Entries = Utils.GetOrderedEnumData<DistrictPolicies.Policies>(enumGroup);
            }
        }

        private struct IndustrialSpec
        {
            public readonly string Slug;
            public readonly string Name;
            public readonly DistrictPolicies.Policies Policy;
            public readonly string EnumName;

            public IndustrialSpec(string slug, string name, DistrictPolicies.Policies policy, string enumName)
            {
                Slug = slug;
                Name = name;
                Policy = policy;
                EnumName = enumName;
            }
        }

        private static readonly PolicyGroup[] PolicyGroups =
        {
            new PolicyGroup("services", "Services", DistrictPolicies.Types.Services, "Services"),
            new PolicyGroup("taxation", "Taxation", DistrictPolicies.Types.Taxation, "Taxation"),
            new PolicyGroup("city_planning", "City Planning", DistrictPolicies.Types.CityPlanning, "CityPlanning"),
        };

        private static readonly IndustrialSpec[] BaseIndustrialSpecs =
        {
            new IndustrialSpec("farming", "Farming", DistrictPolicies.Policies.Farming, "Farming"),
            new IndustrialSpec("forestry", "Forestry", DistrictPolicies.Policies.Forest, "Forest"),
            new IndustrialSpec("oil", "Oil", DistrictPolicies.Policies.Oil, "Oil"),
            new IndustrialSpec("ore", "Ore", DistrictPolicies.Policies.Ore, "Ore"),
        };

        public static string ListPolicies(string districtRef, string categoryFilter)
        {
            DistrictManager dm = Singleton<DistrictManager>.instance;
            byte districtId;
            string scope;
            string districtName;

            if (IsCityScopeRef(districtRef))
            {
                districtId = 0;
                scope = "city";
                districtName = "City-wide";
            }
            else
            {
                if (!TryResolveDistrict(districtRef, out districtId, out string error))
                    throw new ArgumentException(error);
                scope = "district";
                districtName = CleanSingleLine(dm.GetDistrictName(districtId));
            }

            string normalizedCategory = ParseCategoryFilter(categoryFilter);
            bool includeSpecializations = normalizedCategory.Length == 0 || normalizedCategory == "specialization";
            bool includePolicyGroups = normalizedCategory != "specialization";

            bool policiesUnlocked = ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Policies);
            string policiesUnlockText = policiesUnlocked
                ? ""
                : CleanSingleLine(CsaiEconomy.UnlockText(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Policies)));

            bool specsUnlocked = ToolsModifierControl.IsUnlocked(UnlockManager.Feature.IndustrySpecializations);
            string specsUnlockText = specsUnlocked
                ? ""
                : CleanSingleLine(CsaiEconomy.UnlockText(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.IndustrySpecializations)));

            List<string> policyRows = new List<string>();
            if (includePolicyGroups)
            {
                foreach (PolicyGroup group in PolicyGroups)
                {
                    if (normalizedCategory.Length > 0 && group.CategoryKey != normalizedCategory)
                        continue;

                    foreach (PositionData<DistrictPolicies.Policies> entry in group.Entries)
                    {
                        DistrictPolicies.Policies policy = entry.enumValue;
                        if (!dm.IsPolicyLoaded(policy))
                            continue;
                        if (districtId != 0 && policy == DistrictPolicies.Policies.TouristTravelCard)
                            continue;

                        bool active = districtId == 0
                            ? dm.IsCityPolicySet(policy)
                            : dm.IsDistrictPolicySet(policy, districtId);
                        bool unlocked = IsPolicyUnlocked(group.PolicyType, policy, out MilestoneInfo blocking);
                        string unlockText = unlocked ? "" : CleanSingleLine(CsaiEconomy.UnlockText(blocking));

                        policyRows.Add(Row(
                            group.CategoryLabel,
                            ToSlug(entry.enumName),
                            LocalizedPolicyName(entry.enumName),
                            active ? "1" : "0",
                            unlocked ? "1" : "0",
                            unlockText,
                            LocalizedPolicyDescription(entry.enumName)));
                    }
                }
            }

            List<string> specRows = new List<string>();
            if (includeSpecializations)
            {
                foreach (IndustrialSpec spec in BaseIndustrialSpecs)
                {
                    if (!dm.IsPolicyLoaded(spec.Policy))
                        continue;

                    bool active = districtId > 0 && dm.IsDistrictPolicySet(spec.Policy, districtId);
                    bool unlocked = IsSpecializationUnlocked(spec.Policy, out MilestoneInfo blocking);
                    string unlockText = unlocked ? "" : CleanSingleLine(CsaiEconomy.UnlockText(blocking));

                    specRows.Add(Row(
                        spec.Slug,
                        spec.Name,
                        active ? "1" : "0",
                        unlocked ? "1" : "0",
                        unlockText,
                        LocalizedSpecializationDescription(spec.EnumName)));
                }
            }

            string activeSpec = districtId > 0 ? ActiveIndustrialSpecializationName(dm, districtId) : "";

            return CsaiJson.Ok(
                "policies_unlocked", policiesUnlocked,
                "policies_unlock_text", policiesUnlockText,
                "specializations_unlocked", specsUnlocked,
                "specializations_unlock_text", specsUnlockText,
                "scope", scope,
                "district_id", (int)districtId,
                "district_name", districtName,
                "active_specialization", activeSpec,
                "policies", policyRows.ToArray(),
                "specializations", specRows.ToArray());
        }

        public static string SetPolicy(string policyName, bool enable, string districtRef)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Policies))
                throw new InvalidOperationException("policies are not unlocked yet" + CsaiEconomy.LockSuffix(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Policies)));

            string trimmedName = (policyName ?? "").Trim();
            if (trimmedName.Length == 0)
                throw new ArgumentException("policy name is required");

            if (IsIndustrialSpecializationInput(trimmedName))
                throw new ArgumentException("industrial specializations must be set per-district with 'csai set_specialization'");

            DistrictManager dm = Singleton<DistrictManager>.instance;
            if (!TryFindLoadedPolicy(dm, trimmedName, out PolicyGroup matchedGroup, out PositionData<DistrictPolicies.Policies> matchedEntry))
            {
                List<string> validSlugs = CollectLoadedPolicySlugs(dm);
                throw new ArgumentException($"unknown policy '{trimmedName}'. Run 'csai policies' to inspect policies. Available: {string.Join(", ", validSlugs.ToArray())}");
            }

            DistrictPolicies.Policies policy = matchedEntry.enumValue;
            string localizedName = LocalizedPolicyName(matchedEntry.enumName);
            string slug = ToSlug(matchedEntry.enumName);

            if (!ToolsModifierControl.IsUnlocked(matchedGroup.PolicyType))
                throw new InvalidOperationException($"policy category '{matchedGroup.CategoryLabel}' is not unlocked yet" + CsaiEconomy.LockSuffix(PolicyTypeMilestone(matchedGroup.PolicyType)));

            if (!ToolsModifierControl.IsUnlocked(policy))
                throw new InvalidOperationException($"policy '{localizedName}' is not unlocked yet" + CsaiEconomy.LockSuffix(PolicyMilestone(policy)));

            byte districtId;
            string scope;
            string districtName;

            if (IsCityScopeRef(districtRef))
            {
                districtId = 0;
                scope = "city";
                districtName = "City-wide";
            }
            else
            {
                if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Districts))
                    throw new InvalidOperationException("districts are not unlocked yet" + CsaiEconomy.LockSuffix(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Districts)));

                if (!TryResolveDistrict(districtRef, out districtId, out string error))
                    throw new ArgumentException(error);

                if (policy == DistrictPolicies.Policies.TouristTravelCard)
                    throw new ArgumentException($"policy '{localizedName}' can only be set city-wide");

                scope = "district";
                districtName = CleanSingleLine(dm.GetDistrictName(districtId));
            }

            bool wasActive = districtId == 0
                ? dm.IsCityPolicySet(policy)
                : dm.IsDistrictPolicySet(policy, districtId);

            string clearedOpposite = "";

            if (enable)
            {
                if (TryGetOppositeTaxPolicy(policy, out DistrictPolicies.Policies opposite))
                {
                    if (districtId == 0)
                    {
                        if (dm.IsCityPolicySet(opposite))
                        {
                            dm.UnsetCityPolicy(opposite);
                            clearedOpposite = LocalizedPolicyName(opposite.ToString());
                        }
                        else
                        {
                            // Also clear opposing tax flag on any individual districts so SetCityPolicy never leaves both bits set.
                            District[] buffer = dm.m_districts.m_buffer;
                            for (int i = 1; i < 128; i++)
                            {
                                if ((buffer[i].m_flags & District.Flags.Created) != 0 && dm.IsDistrictPolicySet(opposite, (byte)i))
                                    dm.UnsetDistrictPolicy(opposite, (byte)i);
                            }
                        }
                    }
                    else if (dm.IsDistrictPolicySet(opposite, districtId))
                    {
                        dm.UnsetDistrictPolicy(opposite, districtId);
                        clearedOpposite = LocalizedPolicyName(opposite.ToString());
                    }
                }

                if (districtId == 0)
                    dm.SetCityPolicy(policy);
                else
                    dm.SetDistrictPolicy(policy, districtId);
            }
            else
            {
                if (districtId == 0)
                    dm.UnsetCityPolicy(policy);
                else
                    dm.UnsetDistrictPolicy(policy, districtId);
            }

            dm.NamesModified();

            bool nowActive = districtId == 0
                ? dm.IsCityPolicySet(policy)
                : dm.IsDistrictPolicySet(policy, districtId);

            return CsaiJson.Ok(
                "scope", scope,
                "district_id", (int)districtId,
                "district_name", districtName,
                "category", matchedGroup.CategoryLabel,
                "policy", localizedName,
                "slug", slug,
                "was_active", wasActive,
                "active", nowActive,
                "cleared_opposite", clearedOpposite,
                "districts_affected", districtId == 0 ? dm.m_districtCount : 1);
        }

        public static string SetSpecialization(string specName, string districtRef)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Districts))
                throw new InvalidOperationException("districts are not unlocked yet" + CsaiEconomy.LockSuffix(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Districts)));

            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.IndustrySpecializations))
                throw new InvalidOperationException("industrial specializations are not unlocked yet" + CsaiEconomy.LockSuffix(CsaiEconomy.FeatureMilestone(UnlockManager.Feature.IndustrySpecializations)));

            if (!ToolsModifierControl.IsUnlocked(DistrictPolicies.Types.Specialization))
                throw new InvalidOperationException("industrial specializations are not unlocked yet" + CsaiEconomy.LockSuffix(PolicyTypeMilestone(DistrictPolicies.Types.Specialization)));

            if (IsCityScopeRef(districtRef))
                throw new ArgumentException("industrial specializations can only be set on a district, not city-wide");

            if (!TryResolveDistrict(districtRef, out byte districtId, out string error))
                throw new ArgumentException(error);

            if (!TryParseIndustrialSpec(specName, out bool clear, out IndustrialSpec targetSpec))
                throw new ArgumentException($"unknown industrial specialization '{specName}'. Valid specializations: farming, forestry, oil, ore, none");

            DistrictManager dm = Singleton<DistrictManager>.instance;
            string districtName = CleanSingleLine(dm.GetDistrictName(districtId));
            string previous = ActiveIndustrialSpecializationName(dm, districtId);

            if (clear)
            {
                foreach (IndustrialSpec spec in BaseIndustrialSpecs)
                {
                    if (dm.IsDistrictPolicySet(spec.Policy, districtId))
                        dm.UnsetDistrictPolicy(spec.Policy, districtId);
                }
            }
            else
            {
                if (!dm.IsPolicyLoaded(targetSpec.Policy))
                    throw new InvalidOperationException($"industrial specialization '{targetSpec.Name}' is not loaded");

                if (!ToolsModifierControl.IsUnlocked(targetSpec.Policy))
                    throw new InvalidOperationException($"industrial specialization '{targetSpec.Name}' is not unlocked yet" + CsaiEconomy.LockSuffix(PolicyMilestone(targetSpec.Policy)));

                dm.SetDistrictPolicy(targetSpec.Policy, districtId);
            }

            dm.NamesModified();

            string current = ActiveIndustrialSpecializationName(dm, districtId);

            return CsaiJson.Ok(
                "district_id", (int)districtId,
                "district_name", districtName,
                "previous", previous,
                "specialization", current,
                "changed", !string.Equals(previous, current, StringComparison.Ordinal));
        }

        private static bool TryResolveDistrict(string districtRef, out byte id, out string error)
        {
            id = 0;
            error = "";

            string trimmed = (districtRef ?? "").Trim();
            if (trimmed.Length == 0)
            {
                error = "district id or name is required";
                return false;
            }

            DistrictManager dm = Singleton<DistrictManager>.instance;
            District[] buffer = dm.m_districts.m_buffer;

            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                if (parsed < 1 || parsed >= 128)
                {
                    error = $"district id {parsed} is out of range (must be 1..127)";
                    return false;
                }
                if (!IsActiveDistrict(ref buffer[parsed]))
                {
                    error = $"no active district with id {parsed}";
                    return false;
                }
                id = (byte)parsed;
                return true;
            }

            List<string> activeNames = new List<string>();
            for (int i = 1; i < 128; i++)
            {
                if (!IsActiveDistrict(ref buffer[i]))
                    continue;
                string name = CleanSingleLine(dm.GetDistrictName(i));
                if (name.Length > 0)
                    activeNames.Add($"{i} ({name})");
                if (string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    id = (byte)i;
                    return true;
                }
            }

            error = activeNames.Count == 0
                ? $"no district called '{trimmed}' (no districts exist yet)"
                : $"no district called '{trimmed}'. Districts: {string.Join(", ", activeNames.ToArray())}";
            return false;
        }

        private static bool IsActiveDistrict(ref District district)
        {
            return (district.m_flags & District.Flags.Created) != 0 && district.m_totalAlpha > 0;
        }

        private static bool IsCityScopeRef(string districtRef)
        {
            string trimmed = (districtRef ?? "").Trim();
            return trimmed.Length == 0
                || string.Equals(trimmed, "0", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "city", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "city-wide", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "citywide", StringComparison.OrdinalIgnoreCase);
        }

        private static string ParseCategoryFilter(string categoryFilter)
        {
            string trimmed = (categoryFilter ?? "").Trim().ToLowerInvariant();
            if (trimmed.Length == 0 || trimmed == "all")
                return "";
            if (trimmed == "services" || trimmed == "service")
                return "services";
            if (trimmed == "taxation" || trimmed == "tax")
                return "taxation";
            if (trimmed == "city_planning" || trimmed == "cityplanning" || trimmed == "city planning" || trimmed == "city-planning")
                return "city_planning";
            if (trimmed == "specialization" || trimmed == "specializations" || trimmed == "industry" || trimmed == "industrial")
                return "specialization";
            throw new ArgumentException($"unknown policy category '{categoryFilter}'. Valid categories: services, taxation, city_planning, specialization");
        }

        private static bool IsPolicyUnlocked(DistrictPolicies.Types policyType, DistrictPolicies.Policies policy, out MilestoneInfo blocking)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Policies))
            {
                blocking = CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Policies);
                return false;
            }
            if (!ToolsModifierControl.IsUnlocked(policyType))
            {
                blocking = PolicyTypeMilestone(policyType);
                return false;
            }
            if (!ToolsModifierControl.IsUnlocked(policy))
            {
                blocking = PolicyMilestone(policy);
                return false;
            }
            blocking = null;
            return true;
        }

        private static bool IsSpecializationUnlocked(DistrictPolicies.Policies policy, out MilestoneInfo blocking)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Districts))
            {
                blocking = CsaiEconomy.FeatureMilestone(UnlockManager.Feature.Districts);
                return false;
            }
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.IndustrySpecializations))
            {
                blocking = CsaiEconomy.FeatureMilestone(UnlockManager.Feature.IndustrySpecializations);
                return false;
            }
            if (!ToolsModifierControl.IsUnlocked(DistrictPolicies.Types.Specialization))
            {
                blocking = PolicyTypeMilestone(DistrictPolicies.Types.Specialization);
                return false;
            }
            if (!ToolsModifierControl.IsUnlocked(policy))
            {
                blocking = PolicyMilestone(policy);
                return false;
            }
            blocking = null;
            return true;
        }

        private static MilestoneInfo PolicyTypeMilestone(DistrictPolicies.Types policyType)
        {
            UnlockController properties = Singleton<UnlockManager>.exists ? Singleton<UnlockManager>.instance.m_properties : null;
            if (properties == null || properties.m_PolicyTypeMilestones == null)
                return null;
            int index = (int)policyType;
            return index >= 0 && index < properties.m_PolicyTypeMilestones.Length
                ? properties.m_PolicyTypeMilestones[index]
                : null;
        }

        private static MilestoneInfo PolicyMilestone(DistrictPolicies.Policies policy)
        {
            return Singleton<UnlockManager>.exists ? Singleton<UnlockManager>.instance.GetMilestone(policy) : null;
        }

        private static bool TryFindLoadedPolicy(
            DistrictManager dm,
            string query,
            out PolicyGroup matchedGroup,
            out PositionData<DistrictPolicies.Policies> matchedEntry)
        {
            // Pass 1: exact case-insensitive match on localized name, snake_case slug, or enum name.
            foreach (PolicyGroup group in PolicyGroups)
            {
                foreach (PositionData<DistrictPolicies.Policies> entry in group.Entries)
                {
                    if (!dm.IsPolicyLoaded(entry.enumValue))
                        continue;

                    string localized = LocalizedPolicyName(entry.enumName);
                    string slug = ToSlug(entry.enumName);
                    if (string.Equals(query, localized, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(query, slug, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(query, entry.enumName, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedGroup = group;
                        matchedEntry = entry;
                        return true;
                    }
                }
            }

            // Pass 2: normalized alphanumeric fallback (ignores underscores, spaces, hyphens, punctuation).
            string normalizedQuery = NormalizeKey(query);
            if (normalizedQuery.Length > 0)
            {
                foreach (PolicyGroup group in PolicyGroups)
                {
                    foreach (PositionData<DistrictPolicies.Policies> entry in group.Entries)
                    {
                        if (!dm.IsPolicyLoaded(entry.enumValue))
                            continue;

                        string localized = LocalizedPolicyName(entry.enumName);
                        string slug = ToSlug(entry.enumName);
                        if (NormalizeKey(localized) == normalizedQuery
                            || NormalizeKey(slug) == normalizedQuery
                            || NormalizeKey(entry.enumName) == normalizedQuery)
                        {
                            matchedGroup = group;
                            matchedEntry = entry;
                            return true;
                        }
                    }
                }
            }

            matchedGroup = default;
            matchedEntry = default;
            return false;
        }

        private static List<string> CollectLoadedPolicySlugs(DistrictManager dm)
        {
            List<string> slugs = new List<string>();
            foreach (PolicyGroup group in PolicyGroups)
            {
                foreach (PositionData<DistrictPolicies.Policies> entry in group.Entries)
                {
                    if (dm.IsPolicyLoaded(entry.enumValue))
                        slugs.Add(ToSlug(entry.enumName));
                }
            }
            return slugs;
        }

        private static bool IsIndustrialSpecializationInput(string value)
        {
            string normalized = NormalizeKey(value);
            return normalized == "farming"
                || normalized == "farmingspecialization"
                || normalized == "farmingindustry"
                || normalized == "forestry"
                || normalized == "forest"
                || normalized == "forestryspecialization"
                || normalized == "forestryindustry"
                || normalized == "oil"
                || normalized == "oilindustry"
                || normalized == "oilspecialization"
                || normalized == "ore"
                || normalized == "oreindustry"
                || normalized == "orespecialization";
        }

        private static bool TryParseIndustrialSpec(string specName, out bool clear, out IndustrialSpec spec)
        {
            clear = false;
            spec = default;

            string normalized = NormalizeKey(specName);
            if (normalized.Length == 0)
                return false;

            if (normalized == "none" || normalized == "generic" || normalized == "clear" || normalized == "genericindustry")
            {
                clear = true;
                return true;
            }

            if (normalized == "farming" || normalized == "farmingspecialization" || normalized == "farmingindustry")
            {
                spec = BaseIndustrialSpecs[0];
                return true;
            }
            if (normalized == "forestry" || normalized == "forest" || normalized == "forestryspecialization" || normalized == "forestryindustry")
            {
                spec = BaseIndustrialSpecs[1];
                return true;
            }
            if (normalized == "oil" || normalized == "oilindustry" || normalized == "oilspecialization")
            {
                spec = BaseIndustrialSpecs[2];
                return true;
            }
            if (normalized == "ore" || normalized == "oreindustry" || normalized == "orespecialization")
            {
                spec = BaseIndustrialSpecs[3];
                return true;
            }

            return false;
        }

        private static string ActiveIndustrialSpecializationName(DistrictManager dm, byte districtId)
        {
            foreach (IndustrialSpec spec in BaseIndustrialSpecs)
            {
                if (dm.IsDistrictPolicySet(spec.Policy, districtId))
                    return spec.Name;
            }
            return "";
        }

        private static bool TryGetOppositeTaxPolicy(DistrictPolicies.Policies policy, out DistrictPolicies.Policies opposite)
        {
            switch (policy)
            {
                case DistrictPolicies.Policies.TaxRaiseResLow:
                    opposite = DistrictPolicies.Policies.TaxLowerResLow;
                    return true;
                case DistrictPolicies.Policies.TaxLowerResLow:
                    opposite = DistrictPolicies.Policies.TaxRaiseResLow;
                    return true;
                case DistrictPolicies.Policies.TaxRaiseResHigh:
                    opposite = DistrictPolicies.Policies.TaxLowerResHigh;
                    return true;
                case DistrictPolicies.Policies.TaxLowerResHigh:
                    opposite = DistrictPolicies.Policies.TaxRaiseResHigh;
                    return true;
                case DistrictPolicies.Policies.TaxRaiseComLow:
                    opposite = DistrictPolicies.Policies.TaxLowerComLow;
                    return true;
                case DistrictPolicies.Policies.TaxLowerComLow:
                    opposite = DistrictPolicies.Policies.TaxRaiseComLow;
                    return true;
                case DistrictPolicies.Policies.TaxRaiseComHigh:
                    opposite = DistrictPolicies.Policies.TaxLowerComHigh;
                    return true;
                case DistrictPolicies.Policies.TaxLowerComHigh:
                    opposite = DistrictPolicies.Policies.TaxRaiseComHigh;
                    return true;
                case DistrictPolicies.Policies.TaxRaiseOffice:
                    opposite = DistrictPolicies.Policies.TaxLowerOffice;
                    return true;
                case DistrictPolicies.Policies.TaxLowerOffice:
                    opposite = DistrictPolicies.Policies.TaxRaiseOffice;
                    return true;
                default:
                    opposite = DistrictPolicies.Policies.None;
                    return false;
            }
        }

        private static string LocalizedPolicyName(string enumName)
        {
            if (Locale.Exists("POLICIES", enumName))
                return CleanSingleLine(Locale.Get("POLICIES", enumName));
            return enumName;
        }

        private static string LocalizedPolicyDescription(string enumName)
        {
            if (Locale.Exists("POLICIES_DETAIL", enumName))
                return CleanSingleLine(Locale.Get("POLICIES_DETAIL", enumName));
            return "";
        }

        private static string LocalizedSpecializationDescription(string enumName)
        {
            if (Locale.Exists("POLICIES_DETAIL", enumName))
                return CleanSingleLine(Locale.Get("POLICIES_DETAIL", enumName));
            string districtKey = "Specialization" + enumName;
            if (Locale.Exists("DISTRICT_DESC", districtKey))
                return CleanSingleLine(Locale.Get("DISTRICT_DESC", districtKey));
            return "";
        }

        private static string ToSlug(string enumName)
        {
            if (string.IsNullOrEmpty(enumName))
                return "";
            if (enumName == "Industry4point0")
                return "industry_4_0";

            StringBuilder sb = new StringBuilder(enumName.Length + 6);
            for (int i = 0; i < enumName.Length; i++)
            {
                char c = enumName[i];
                if (i > 0)
                {
                    char prev = enumName[i - 1];
                    bool upperBoundary = char.IsUpper(c) && (char.IsLower(prev) || char.IsDigit(prev)
                        || (char.IsUpper(prev) && i + 1 < enumName.Length && char.IsLower(enumName[i + 1])));
                    bool digitBoundary = char.IsDigit(c) && char.IsLetter(prev);
                    if (upperBoundary || digitBoundary)
                        sb.Append('_');
                }
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static string NormalizeKey(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            StringBuilder sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static string CleanSingleLine(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            StringBuilder sb = new StringBuilder(text.Length);
            bool lastWasSpace = true;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r' || c == '\n' || c == '\t' || char.IsWhiteSpace(c))
                {
                    if (!lastWasSpace)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    lastWasSpace = false;
                }
            }
            if (sb.Length > 0 && sb[sb.Length - 1] == ' ')
                sb.Length--;
            return sb.ToString();
        }

        private static string Row(params object[] fields)
        {
            string[] parts = new string[fields.Length];
            for (int i = 0; i < fields.Length; i++)
                parts[i] = fields[i]?.ToString() ?? "";
            return string.Join(CsaiBridgeFormat.Separator.ToString(), parts);
        }
    }
}
