using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Globalization;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiEconomy
    {
        private const int MinTaxRate = 1;
        private const int MaxTaxRate = 29;
        private const int MinBudgetPercent = 50;
        private const int MaxBudgetPercent = 150;

        private static readonly PositionData<ItemClass.Zone>[] TaxZones = Utils.GetOrderedEnumData<ItemClass.Zone>("Taxes");
        private static readonly PositionData<ItemClass.Service>[] BudgetServices = Utils.GetOrderedEnumData<ItemClass.Service>("Budget");
        private static readonly PositionData<ItemClass.SubService>[] BudgetSubServices = Utils.GetOrderedEnumData<ItemClass.SubService>("Budget");

        private static readonly UnlockManager.Feature[] LoanFeatures =
        {
            UnlockManager.Feature.Loans,
            UnlockManager.Feature.SecondLoan,
            UnlockManager.Feature.ThirdLoan,
        };

        public static string SetTax(string zoneName, int rate)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Economy))
                throw new InvalidOperationException("economy is not unlocked yet" + LockSuffix(FeatureMilestone(UnlockManager.Feature.Economy)));
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Taxes))
                throw new InvalidOperationException("taxes are not unlocked yet" + LockSuffix(FeatureMilestone(UnlockManager.Feature.Taxes)));
            if (rate < MinTaxRate || rate > MaxTaxRate)
                throw new ArgumentException($"tax rate must be between {MinTaxRate} and {MaxTaxRate}");

            PositionData<ItemClass.Zone>? match = FindTaxZone(zoneName);
            if (!match.HasValue)
            {
                string known = string.Join(", ", Array.ConvertAll(TaxZones, z => z.GetLocalizedName()));
                throw new ArgumentException($"no tax zone called '{zoneName}'. Tax zones: {known}");
            }

            PositionData<ItemClass.Zone> zone = match.Value;
            string title = zone.GetLocalizedName();
            if (!ToolsModifierControl.IsUnlocked(zone.enumValue))
                throw new InvalidOperationException($"'{title}' is not unlocked yet" + LockSuffix(ZoneMilestone(zone.enumValue)));

            EconomyManager economy = Singleton<EconomyManager>.instance;
            TaxTarget(zone.enumValue, out ItemClass.Service service, out ItemClass.SubService subService);
            int before = economy.GetTaxRate(service, subService, ItemClass.Level.None);
            ApplyTaxRate(economy, service, subService, rate);
            int after = economy.GetTaxRate(service, subService, ItemClass.Level.None);

            return CsaiJson.Ok("zone", title, "previous_rate", before, "rate", after);
        }

        public static string SetBudget(string serviceName, int percent)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Economy))
                throw new InvalidOperationException("economy is not unlocked yet" + LockSuffix(FeatureMilestone(UnlockManager.Feature.Economy)));
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Budget))
                throw new InvalidOperationException("budgets are not unlocked yet" + LockSuffix(FeatureMilestone(UnlockManager.Feature.Budget)));
            if (percent < MinBudgetPercent || percent > MaxBudgetPercent)
                throw new ArgumentException($"budget must be between {MinBudgetPercent} and {MaxBudgetPercent}");

            EconomyManager economy = Singleton<EconomyManager>.instance;
            foreach (PositionData<ItemClass.Service> service in BudgetServices)
            {
                if (!IsBaseBudgetService(service.enumValue))
                    continue;
                string title = service.GetLocalizedNameBudget();
                if (!string.Equals(title, serviceName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!ToolsModifierControl.IsUnlocked(service.enumValue))
                    throw new InvalidOperationException($"'{title}' is not unlocked yet" + LockSuffix(ServiceMilestone(service.enumValue)));
                int before = economy.GetBudget(service.enumValue, ItemClass.SubService.None, night: false);
                economy.SetBudget(service.enumValue, ItemClass.SubService.None, percent, night: false);
                economy.SetBudget(service.enumValue, ItemClass.SubService.None, percent, night: true);
                if (service.enumValue == ItemClass.Service.FireDepartment)
                {
                    economy.SetBudget(ItemClass.Service.Disaster, ItemClass.SubService.None, percent, night: false);
                    economy.SetBudget(ItemClass.Service.Disaster, ItemClass.SubService.None, percent, night: true);
                }
                int after = economy.GetBudget(service.enumValue, ItemClass.SubService.None, night: false);
                return CsaiJson.Ok("service", title, "previous_percent", before, "percent", after);
            }

            foreach (PositionData<ItemClass.SubService> subService in BudgetSubServices)
            {
                if (!IsBaseBudgetSubService(subService.enumValue))
                    continue;
                string title = subService.GetLocalizedNameBudget();
                if (!string.Equals(title, serviceName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!ToolsModifierControl.IsUnlocked(subService.enumValue))
                    throw new InvalidOperationException($"'{title}' is not unlocked yet" + LockSuffix(SubServiceMilestone(subService.enumValue)));
                int before = economy.GetBudget(ItemClass.Service.PublicTransport, subService.enumValue, night: false);
                economy.SetBudget(ItemClass.Service.PublicTransport, subService.enumValue, percent, night: false);
                economy.SetBudget(ItemClass.Service.PublicTransport, subService.enumValue, percent, night: true);
                int after = economy.GetBudget(ItemClass.Service.PublicTransport, subService.enumValue, night: false);
                return CsaiJson.Ok("service", title, "previous_percent", before, "percent", after);
            }

            throw new ArgumentException($"no budget service called '{serviceName}'. Services: {string.Join(", ", AllBaseBudgetNames().ToArray())}");
        }

        public static string TakeLoan(string bankOrSlot)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Economy))
                throw new InvalidOperationException("economy is not unlocked yet" + LockSuffix(FeatureMilestone(UnlockManager.Feature.Economy)));
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Loans))
                throw new InvalidOperationException("loans are not unlocked yet" + LockSuffix(FeatureMilestone(UnlockManager.Feature.Loans)));

            EconomyManager economy = Singleton<EconomyManager>.instance;
            int index = FindLoanIndex(economy, bankOrSlot, out string bank);
            if (!IsLoanUnlocked(index))
                throw new InvalidOperationException($"'{bank}' (slot {index + 1}) is not unlocked yet" + LockSuffix(FeatureMilestone(LoanFeatures[index])));
            if (economy.GetLoan(index, out EconomyManager.Loan _))
                throw new InvalidOperationException($"you already have an active loan from {bank} (slot {index + 1})");
            if (!economy.GetLoanInfo(index, out EconomyManager.LoanInfo[] offers) || offers == null || offers.Length == 0)
                throw new InvalidOperationException($"no loan offer available from {bank} (slot {index + 1})");

            EconomyManager.LoanInfo offer = offers[0];
            bool took = RunBooleanCoroutine(economy.TakeNewLoan(index, offer.m_amount * 100, offer.m_interest * 100, offer.m_length));
            if (!took)
                throw new InvalidOperationException($"the game refused the loan from {bank} (slot {index + 1})");

            long amountCents = (long)offer.m_amount * 100L;
            long totalCents = amountCents + (long)offer.m_amount * offer.m_interest;
            long weeklyCents = offer.m_length > 0 ? totalCents / offer.m_length : 0;
            return CsaiJson.Ok(
                "action", "take",
                "slot", index + 1,
                "bank", bank,
                "amount_cents", amountCents,
                "interest_pct", offer.m_interest,
                "length_weeks", offer.m_length,
                "weekly_cents", weeklyCents,
                "total_cents", totalCents,
                "money_cents", economy.LastCashAmount);
        }

        public static string RepayLoan(string bankOrSlot)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Economy))
                throw new InvalidOperationException("economy is not unlocked yet" + LockSuffix(FeatureMilestone(UnlockManager.Feature.Economy)));
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Loans))
                throw new InvalidOperationException("loans are not unlocked yet" + LockSuffix(FeatureMilestone(UnlockManager.Feature.Loans)));

            EconomyManager economy = Singleton<EconomyManager>.instance;
            int index = FindLoanIndex(economy, bankOrSlot, out string bank);
            if (!IsLoanUnlocked(index))
                throw new InvalidOperationException($"'{bank}' (slot {index + 1}) is not unlocked yet" + LockSuffix(FeatureMilestone(LoanFeatures[index])));
            if (!economy.GetLoan(index, out EconomyManager.Loan active))
                throw new InvalidOperationException($"you do not have an active loan from {bank} (slot {index + 1})");

            int amountLeft = active.m_amountLeft;
            if (amountLeft > 0 && economy.PeekResource(EconomyManager.Resource.LoanAmount, amountLeft) != amountLeft)
                throw new InvalidOperationException(Locale.Exists("TOOL_ERROR", "NotEnoughMoney") ? Locale.Get("TOOL_ERROR", "NotEnoughMoney") : "Not enough money!");

            bool repaid = RunBooleanCoroutine(economy.PayLoanNow(index));
            if (!repaid)
                throw new InvalidOperationException($"the game did not repay the loan from {bank} (slot {index + 1})");

            return CsaiJson.Ok(
                "action", "repay",
                "slot", index + 1,
                "bank", bank,
                "paid_cents", amountLeft,
                "money_cents", economy.LastCashAmount);
        }

        private static PositionData<ItemClass.Zone>? FindTaxZone(string name)
        {
            foreach (PositionData<ItemClass.Zone> zone in TaxZones)
                if (string.Equals(zone.GetLocalizedName(), name, StringComparison.OrdinalIgnoreCase))
                    return zone;
            return null;
        }

        private static void ApplyTaxRate(EconomyManager economy, ItemClass.Service service, ItemClass.SubService subService, int rate)
        {
            switch (subService)
            {
                case ItemClass.SubService.ResidentialLow:
                    economy.SetTaxRate(service, ItemClass.SubService.ResidentialLow, ItemClass.Level.None, rate);
                    economy.SetTaxRate(service, ItemClass.SubService.ResidentialLowEco, ItemClass.Level.None, rate);
                    break;
                case ItemClass.SubService.ResidentialHigh:
                    economy.SetTaxRate(service, ItemClass.SubService.ResidentialHigh, ItemClass.Level.None, rate);
                    economy.SetTaxRate(service, ItemClass.SubService.ResidentialHighEco, ItemClass.Level.None, rate);
                    economy.SetTaxRate(service, ItemClass.SubService.ResidentialWallToWall, ItemClass.Level.None, rate);
                    break;
                case ItemClass.SubService.CommercialHigh:
                    economy.SetTaxRate(service, ItemClass.SubService.CommercialHigh, ItemClass.Level.None, rate);
                    economy.SetTaxRate(service, ItemClass.SubService.CommercialWallToWall, ItemClass.Level.None, rate);
                    break;
                default:
                    economy.SetTaxRate(service, subService, ItemClass.Level.None, rate);
                    break;
            }
        }

        private static List<string> AllBaseBudgetNames()
        {
            List<string> names = new List<string>();
            foreach (PositionData<ItemClass.Service> service in BudgetServices)
                if (IsBaseBudgetService(service.enumValue))
                    names.Add(service.GetLocalizedNameBudget());
            foreach (PositionData<ItemClass.SubService> subService in BudgetSubServices)
                if (IsBaseBudgetSubService(subService.enumValue))
                    names.Add(subService.GetLocalizedNameBudget());
            return names;
        }

        private static int FindLoanIndex(EconomyManager economy, string bankOrSlot, out string bankName)
        {
            List<string> known = new List<string>();
            for (int index = 0; index < LoanFeatures.Length; index++)
            {
                string raw = economy.GetBankName(index);
                if (string.IsNullOrEmpty(raw))
                    continue;
                string localized = (Locale.Exists("BANKNAME", raw) ? Locale.Get("BANKNAME", raw) : raw).Trim();
                known.Add($"{index + 1} ({localized})");
                if (string.Equals(bankOrSlot, (index + 1).ToString(), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(bankOrSlot, localized, StringComparison.OrdinalIgnoreCase))
                {
                    bankName = localized;
                    return index;
                }
            }
            throw new ArgumentException($"no bank or loan slot called '{bankOrSlot}'. Banks: {string.Join(", ", known.ToArray())}");
        }

        private static bool RunBooleanCoroutine(IEnumerator<bool> routine)
        {
            bool result = false;
            while (routine.MoveNext())
                result = routine.Current;
            return result;
        }

        public static string Snapshot(bool includeDetails)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Economy))
                throw new InvalidOperationException("economy is not unlocked yet" + LockSuffix(FeatureMilestone(UnlockManager.Feature.Economy)));

            EconomyManager economy = Singleton<EconomyManager>.instance;
            economy.GetIncomeAndExpenses(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Level.None, out long totalIncome, out long totalExpenses);

            bool taxesUnlocked = ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Taxes);
            bool budgetUnlocked = ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Budget);
            bool loansUnlocked = ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Loans);

            return CsaiJson.Ok(
                "money_cents", economy.LastCashAmount,
                "cash_delta_cents", economy.LastCashDelta,
                "total_income_cents", totalIncome,
                "total_expenses_cents", totalExpenses,
                "income_rows", OverviewIncome(economy),
                "expense_rows", OverviewExpenses(economy),
                "taxes_unlocked", taxesUnlocked,
                "taxes_lock", taxesUnlocked ? "" : UnlockText(FeatureMilestone(UnlockManager.Feature.Taxes)),
                "tax_rows", TaxRows(economy),
                "budget_unlocked", budgetUnlocked,
                "budget_lock", budgetUnlocked ? "" : UnlockText(FeatureMilestone(UnlockManager.Feature.Budget)),
                "budget_rows", BudgetRows(economy),
                "loans_unlocked", loansUnlocked,
                "loans_lock", loansUnlocked ? "" : UnlockText(FeatureMilestone(UnlockManager.Feature.Loans)),
                "loan_rows", LoanRows(economy),
                "detail_rows", includeDetails ? DetailRows(economy) : new string[0]);
        }

        private static string[] OverviewIncome(EconomyManager economy)
        {
            return new[]
            {
                MoneyRow("Residential", IncomeOf(economy, ItemClass.Service.Residential)),
                MoneyRow("Commercial", IncomeOf(economy, ItemClass.Service.Commercial)),
                MoneyRow("Industrial", IncomeOf(economy, ItemClass.Service.Industrial)),
                MoneyRow("Office", IncomeOf(economy, ItemClass.Service.Office)),
                MoneyRow("Public Transport", IncomeOf(economy, ItemClass.Service.PublicTransport)),
                MoneyRow("Road Tolls", IncomeOf(economy, ItemClass.Service.Vehicles)),
            };
        }

        private static string[] OverviewExpenses(EconomyManager economy)
        {
            long fireExpenses = ExpenseOf(economy, ItemClass.Service.FireDepartment) + ExpenseOf(economy, ItemClass.Service.Disaster);
            return new[]
            {
                MoneyRow("Roads", ExpenseOf(economy, ItemClass.Service.Road)),
                MoneyRow("Electricity", ExpenseOf(economy, ItemClass.Service.Electricity)),
                MoneyRow("Water & Sewage", ExpenseOf(economy, ItemClass.Service.Water)),
                MoneyRow("Garbage", ExpenseOf(economy, ItemClass.Service.Garbage)),
                MoneyRow("Healthcare", ExpenseOf(economy, ItemClass.Service.HealthCare)),
                MoneyRow("Fire Department", fireExpenses),
                MoneyRow("Police", ExpenseOf(economy, ItemClass.Service.PoliceDepartment)),
                MoneyRow("Education", ExpenseOf(economy, ItemClass.Service.Education)),
                MoneyRow("Monuments", ExpenseOf(economy, ItemClass.Service.Monument)),
                MoneyRow("Parks & Plazas", ExpenseOf(economy, ItemClass.Service.Beautification)),
                MoneyRow("Public Transport", ExpenseOf(economy, ItemClass.Service.PublicTransport)),
                MoneyRow("Loans", economy.GetLoanExpenses()),
                MoneyRow("Policies", economy.GetPolicyExpenses()),
            };
        }

        private static string[] TaxRows(EconomyManager economy)
        {
            List<string> rows = new List<string>();
            foreach (PositionData<ItemClass.Zone> zone in TaxZones)
            {
                TaxTarget(zone.enumValue, out ItemClass.Service service, out ItemClass.SubService subService);
                int rate = economy.GetTaxRate(service, subService, ItemClass.Level.None);
                bool unlocked = ToolsModifierControl.IsUnlocked(zone.enumValue);
                string lockText = unlocked ? "" : UnlockText(ZoneMilestone(zone.enumValue));
                rows.Add(Row(zone.GetLocalizedName(), rate, unlocked ? "1" : "0", lockText));
            }
            return rows.ToArray();
        }

        private static string[] BudgetRows(EconomyManager economy)
        {
            List<string> rows = new List<string>();
            foreach (PositionData<ItemClass.Service> service in BudgetServices)
            {
                if (!IsBaseBudgetService(service.enumValue))
                    continue;
                int day = economy.GetBudget(service.enumValue, ItemClass.SubService.None, night: false);
                int night = economy.GetBudget(service.enumValue, ItemClass.SubService.None, night: true);
                long expense = ExpenseOf(economy, service.enumValue);
                if (service.enumValue == ItemClass.Service.FireDepartment)
                    expense += ExpenseOf(economy, ItemClass.Service.Disaster);
                bool unlocked = ToolsModifierControl.IsUnlocked(service.enumValue);
                string lockText = unlocked ? "" : UnlockText(ServiceMilestone(service.enumValue));
                rows.Add(Row(service.GetLocalizedNameBudget(), day, night, expense, unlocked ? "1" : "0", lockText));
            }
            foreach (PositionData<ItemClass.SubService> subService in BudgetSubServices)
            {
                if (!IsBaseBudgetSubService(subService.enumValue))
                    continue;
                int day = economy.GetBudget(ItemClass.Service.PublicTransport, subService.enumValue, night: false);
                int night = economy.GetBudget(ItemClass.Service.PublicTransport, subService.enumValue, night: true);
                long expense = ExpenseOf(economy, ItemClass.Service.PublicTransport, subService.enumValue);
                bool unlocked = ToolsModifierControl.IsUnlocked(subService.enumValue);
                string lockText = unlocked ? "" : UnlockText(SubServiceMilestone(subService.enumValue));
                rows.Add(Row(subService.GetLocalizedNameBudget(), day, night, expense, unlocked ? "1" : "0", lockText));
            }
            return rows.ToArray();
        }

        private static string[] LoanRows(EconomyManager economy)
        {
            List<string> rows = new List<string>();
            for (int index = 0; index < LoanFeatures.Length; index++)
            {
                string rawBank = economy.GetBankName(index);
                if (string.IsNullOrEmpty(rawBank))
                    continue;
                string bank = (Locale.Exists("BANKNAME", rawBank) ? Locale.Get("BANKNAME", rawBank) : rawBank).Trim();
                bool unlocked = IsLoanUnlocked(index);
                if (!unlocked)
                {
                    string lockText = UnlockText(FeatureMilestone(LoanFeatures[index]));
                    rows.Add(Row(index + 1, bank, "locked", 0, 0, 0, 0, 0, 0, "0", lockText));
                    continue;
                }
                if (economy.GetLoan(index, out EconomyManager.Loan active))
                {
                    int weeksLeft = active.m_amountTaken > 0
                        ? Mathf.CeilToInt((float)active.m_amountLeft / active.m_amountTaken * active.m_length)
                        : 0;
                    long totalRepay = active.m_amountTaken + (long)active.m_amountTaken * active.m_interestRate / 10000L;
                    long weekly = active.m_length > 0 ? totalRepay / active.m_length : 0;
                    bool canRepay = economy.PeekResource(EconomyManager.Resource.LoanAmount, active.m_amountLeft) == active.m_amountLeft;
                    rows.Add(Row(index + 1, bank, "active", active.m_amountTaken, active.m_interestRate / 100, active.m_length, weekly, active.m_amountLeft, weeksLeft, canRepay ? "1" : "0", ""));
                }
                else if (economy.GetLoanInfo(index, out EconomyManager.LoanInfo[] offers) && offers != null && offers.Length > 0)
                {
                    EconomyManager.LoanInfo offer = offers[0];
                    long amountCents = (long)offer.m_amount * 100L;
                    long totalCents = amountCents + (long)offer.m_amount * offer.m_interest;
                    long weeklyCents = offer.m_length > 0 ? totalCents / offer.m_length : 0;
                    rows.Add(Row(index + 1, bank, "available", amountCents, offer.m_interest, offer.m_length, weeklyCents, totalCents, offer.m_length, "0", ""));
                }
            }
            return rows.ToArray();
        }

        private static string[] DetailRows(EconomyManager economy)
        {
            List<string> rows = new List<string>();
            ItemClass.Level[] fiveLevels = { ItemClass.Level.Level1, ItemClass.Level.Level2, ItemClass.Level.Level3, ItemClass.Level.Level4, ItemClass.Level.Level5 };
            ItemClass.Level[] threeLevels = { ItemClass.Level.Level1, ItemClass.Level.Level2, ItemClass.Level.Level3 };

            for (int i = 0; i < fiveLevels.Length; i++)
                rows.Add(DetailRow("Residential", $"Low Density Level {i + 1}", IncomeOf(economy, ItemClass.Service.Residential, ItemClass.SubService.ResidentialLow, fiveLevels[i]), 0));
            for (int i = 0; i < fiveLevels.Length; i++)
                rows.Add(DetailRow("Residential", $"High Density Level {i + 1}", IncomeOf(economy, ItemClass.Service.Residential, ItemClass.SubService.ResidentialHigh, fiveLevels[i]), 0));

            for (int i = 0; i < threeLevels.Length; i++)
                rows.Add(DetailRow("Commercial", $"Low Density Level {i + 1}", IncomeOf(economy, ItemClass.Service.Commercial, ItemClass.SubService.CommercialLow, threeLevels[i]), 0));
            for (int i = 0; i < threeLevels.Length; i++)
                rows.Add(DetailRow("Commercial", $"High Density Level {i + 1}", IncomeOf(economy, ItemClass.Service.Commercial, ItemClass.SubService.CommercialHigh, threeLevels[i]), 0));
            rows.Add(DetailRow("Commercial", "From citizens (share of commercial)", IncomeOf(economy, ItemClass.Service.Citizen), 0));
            rows.Add(DetailRow("Commercial", "From tourists (share of commercial)", IncomeOf(economy, ItemClass.Service.Tourism), 0));

            for (int i = 0; i < threeLevels.Length; i++)
                rows.Add(DetailRow("Industrial & Office", $"Generic Industrial Level {i + 1}", IncomeOf(economy, ItemClass.Service.Industrial, ItemClass.SubService.IndustrialGeneric, threeLevels[i]), 0));
            rows.Add(DetailRow("Industrial & Office", "Farming", IncomeOf(economy, ItemClass.Service.Industrial, ItemClass.SubService.IndustrialFarming), 0));
            rows.Add(DetailRow("Industrial & Office", "Forestry", IncomeOf(economy, ItemClass.Service.Industrial, ItemClass.SubService.IndustrialForestry), 0));
            rows.Add(DetailRow("Industrial & Office", "Oil", IncomeOf(economy, ItemClass.Service.Industrial, ItemClass.SubService.IndustrialOil), 0));
            rows.Add(DetailRow("Industrial & Office", "Ore", IncomeOf(economy, ItemClass.Service.Industrial, ItemClass.SubService.IndustrialOre), 0));
            for (int i = 0; i < threeLevels.Length; i++)
                rows.Add(DetailRow("Industrial & Office", $"Office Level {i + 1}", IncomeOf(economy, ItemClass.Service.Office, ItemClass.SubService.OfficeGeneric, threeLevels[i]), 0));

            foreach (PositionData<ItemClass.SubService> subService in BudgetSubServices)
            {
                if (!IsBaseBudgetSubService(subService.enumValue))
                    continue;
                economy.GetIncomeAndExpenses(ItemClass.Service.PublicTransport, subService.enumValue, ItemClass.Level.None, out long inc, out long exp);
                rows.Add(DetailRow("Public Transport", subService.GetLocalizedNameBudget(), inc, exp));
            }

            rows.Add(DetailRow("Tourism", "Commercial tourist spending", IncomeOf(economy, ItemClass.Service.Tourism), 0));
            rows.Add(DetailRow("Tourism", "Public Transport tourist fares", IncomeOf(economy, ItemClass.Service.PublicTransport, ItemClass.SubService.CommercialTourist), 0));

            rows.Add(DetailRow("Road Tolls", "Small Toll Booths", IncomeOf(economy, ItemClass.Service.Vehicles, ItemClass.SubService.None, ItemClass.Level.Level1), 0));
            rows.Add(DetailRow("Road Tolls", "Large Toll Booths", IncomeOf(economy, ItemClass.Service.Vehicles, ItemClass.SubService.None, ItemClass.Level.Level2), 0));

            return rows.ToArray();
        }

        internal static void TaxTarget(ItemClass.Zone zone, out ItemClass.Service service, out ItemClass.SubService subService)
        {
            switch (zone)
            {
                case ItemClass.Zone.ResidentialLow:
                    service = ItemClass.Service.Residential;
                    subService = ItemClass.SubService.ResidentialLow;
                    return;
                case ItemClass.Zone.ResidentialHigh:
                    service = ItemClass.Service.Residential;
                    subService = ItemClass.SubService.ResidentialHigh;
                    return;
                case ItemClass.Zone.CommercialLow:
                    service = ItemClass.Service.Commercial;
                    subService = ItemClass.SubService.CommercialLow;
                    return;
                case ItemClass.Zone.CommercialHigh:
                    service = ItemClass.Service.Commercial;
                    subService = ItemClass.SubService.CommercialHigh;
                    return;
                case ItemClass.Zone.Industrial:
                    service = ItemClass.Service.Industrial;
                    subService = ItemClass.SubService.None;
                    return;
                case ItemClass.Zone.Office:
                    service = ItemClass.Service.Office;
                    subService = ItemClass.SubService.None;
                    return;
                default:
                    throw new ArgumentException($"unsupported tax zone '{zone}'");
            }
        }

        internal static bool IsBaseBudgetService(ItemClass.Service service)
        {
            if (service == ItemClass.Service.Road || service == ItemClass.Service.PlayerIndustry)
                return false;
            return true;
        }

        internal static bool IsBaseBudgetSubService(ItemClass.SubService subService)
        {
            if (!Singleton<TransportManager>.instance.TransportServiceLoaded(subService))
                return false;
            switch (subService)
            {
                case ItemClass.SubService.PublicTransportBus:
                case ItemClass.SubService.PublicTransportMetro:
                case ItemClass.SubService.PublicTransportTrain:
                case ItemClass.SubService.PublicTransportShip:
                case ItemClass.SubService.PublicTransportPlane:
                    return true;
                default:
                    return false;
            }
        }

        internal static bool IsLoanUnlocked(int index)
        {
            if (!ToolsModifierControl.IsUnlocked(UnlockManager.Feature.Loans))
                return false;
            return index == 0 || ToolsModifierControl.IsUnlocked(LoanFeatures[index]);
        }

        private static long IncomeOf(EconomyManager economy, ItemClass.Service service, ItemClass.SubService subService = ItemClass.SubService.None, ItemClass.Level level = ItemClass.Level.None)
        {
            economy.GetIncomeAndExpenses(service, subService, level, out long income, out long _);
            return income;
        }

        private static long ExpenseOf(EconomyManager economy, ItemClass.Service service, ItemClass.SubService subService = ItemClass.SubService.None, ItemClass.Level level = ItemClass.Level.None)
        {
            economy.GetIncomeAndExpenses(service, subService, level, out long _, out long expenses);
            return expenses;
        }

        internal static MilestoneInfo FeatureMilestone(UnlockManager.Feature feature)
        {
            return Singleton<UnlockManager>.instance.m_properties?.m_FeatureMilestones[(int)feature];
        }

        internal static MilestoneInfo ZoneMilestone(ItemClass.Zone zone)
        {
            return Singleton<UnlockManager>.instance.m_properties?.m_ZoneMilestones[(int)zone];
        }

        internal static MilestoneInfo ServiceMilestone(ItemClass.Service service)
        {
            return Singleton<UnlockManager>.instance.m_properties?.m_ServiceMilestones[(int)service];
        }

        internal static MilestoneInfo SubServiceMilestone(ItemClass.SubService subService)
        {
            return Singleton<UnlockManager>.instance.m_properties?.m_SubServiceMilestones[(int)subService];
        }

        internal static string UnlockText(MilestoneInfo milestone)
        {
            if (milestone == null)
                return "";
            ToolsModifierControl.GetUnlockingInfo(milestone, out string description, out string current, out string target, out string _, out string _);
            if (string.IsNullOrEmpty(description))
                return "";
            if (!string.IsNullOrEmpty(current) && !string.IsNullOrEmpty(target))
                return $"{description} ({current} / {target})";
            return description;
        }

        internal static string LockSuffix(MilestoneInfo milestone)
        {
            string text = UnlockText(milestone);
            return string.IsNullOrEmpty(text) ? "" : $" ({text})";
        }

        private static string MoneyRow(string label, long cents)
        {
            return Row(label, cents);
        }

        private static string DetailRow(string section, string label, long incomeCents, long expenseCents)
        {
            return Row(section, label, incomeCents, expenseCents);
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
