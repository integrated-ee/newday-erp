using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// Work centers, overhead rules, the manufacturing posting setup and the settings (docs/specs/manufacturing.md §1, MF1–MF6):
/// versioned records, saved by their commands, no events. Pure.
/// </summary>
internal static class MasterDataHandlers
{
    /// <summary>The use Manufacturing reports for a WIP account in <c>account.uses</c>.</summary>
    public const string WipUse = "wip";

    private const int MaxName = 100;

    // --- work centers --------------------------------------------------------------------------------------------------

    public static Decision CreateWorkCenter(CreateWorkCenter c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (!ManufacturingRules.IsCode(c.Code))
        {
            errors.Add(new TypedError(ManufacturingErrors.WorkCenterCodeInvalid, $"'{c.Code}' is not a valid work center code.", "code", "work-center-code-format"));
        }

        CheckName(c.Name, errors);
        if (c.Kind == WorkCenterKind.Subcontract)
        {
            CheckVendor(company, c.VendorId, reads, errors);
            if (c.Rates is { Count: > 0 })
            {
                errors.Add(new TypedError(ManufacturingErrors.WorkCenterRatesNotUsed, "A subcontract work center has no rates.", "rates", "subcontract-no-rates"));
            }
        }
        else if (!Enum.IsDefined(c.Kind))
        {
            errors.Add(new TypedError(ManufacturingErrors.WorkCenterRatesNotUsed, "The work center kind is internal or subcontract.", "kind", "work-center-kind"));
        }
        else
        {
            if (c.VendorId is not null)
            {
                errors.Add(new TypedError(ManufacturingErrors.WorkCenterVendorRequired, "Only a subcontract work center names a vendor.", "vendorId", "vendor-on-subcontract-only"));
            }

            CheckRates(c.Rates ?? [], [], errors);
        }

        var dimensions = DimensionSets.Resolve(company, c.Dimensions ?? [], "dimensions", reads);
        errors.AddRange(dimensions.Errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = ManufacturingStreams.WorkCenter(company, c.Code);
        if (reads.Get<WorkCenterState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(ManufacturingErrors.WorkCenterCodeInvalid, $"Work center {c.Code} already exists.", "code", "work-center-code-unique", args: ErrorArgs.Of(("workCenter", c.Code))));
        }

        var state = new WorkCenterState(c.Code, c.Name.Trim(), c.Kind, c.Kind == WorkCenterKind.Subcontract ? c.VendorId : null, [.. c.Rates ?? []], [.. c.Dimensions ?? []], c.Blocked);
        return Register(Decision.Save(stream, state), dimensions);
    }

    public static Decision UpdateWorkCenter(UpdateWorkCenter c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = ManufacturingRules.IsCode(c.Code) ? ManufacturingStreams.WorkCenter(company, c.Code) : (StreamId?)null;
        if (stream is null || reads.Get<WorkCenterState>(stream.Value) is not { } state)
        {
            return Decision.Refuse(NotFound(c.Code, "code"));
        }

        var errors = new List<TypedError>();
        if (c.Name is not null)
        {
            CheckName(c.Name, errors);
        }

        if (c.Rates is not null)
        {
            if (state.Kind == WorkCenterKind.Subcontract)
            {
                if (c.Rates.Count > 0)
                {
                    errors.Add(new TypedError(ManufacturingErrors.WorkCenterRatesNotUsed, "A subcontract work center has no rates.", "rates", "subcontract-no-rates"));
                }
            }
            else
            {
                CheckRates(c.Rates, state.Rates, errors);
            }
        }

        var dimensions = DimensionSets.Resolve(company, c.Dimensions ?? state.Dimensions, "dimensions", reads);
        errors.AddRange(dimensions.Errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var updated = state with
        {
            Name = c.Name?.Trim() ?? state.Name,
            Rates = c.Rates is null ? state.Rates : [.. c.Rates],
            Dimensions = c.Dimensions is null ? state.Dimensions : [.. c.Dimensions],
            Blocked = c.Blocked ?? state.Blocked,
        };
        return Register(Decision.Save(stream.Value, updated), dimensions);
    }

    public static TypedError NotFound(string? code, string field) => new(
        ManufacturingErrors.WorkCenterNotFound, $"There is no work center '{code}'.", field, "work-center-exists", args: ErrorArgs.Of(("workCenter", code)));

    private static Decision Register(Decision decision, DimensionResolution dimensions) =>
        dimensions.Registration is { } registration ? decision.AndEmit(registration.Stream, registration.Event) : decision;

    private static void CheckName(string? name, List<TypedError> errors)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxName)
        {
            errors.Add(new TypedError(ManufacturingErrors.WorkCenterNameRequired, "The work center needs a name of at most 100 characters.", "name", "work-center-name-required"));
        }
    }

    private static void CheckVendor(CompanyId company, Guid? vendorId, IReadContext reads, List<TypedError> errors)
    {
        var vendor = vendorId is { } id ? reads.Use<VendorState, bool?>(PurchaseStreams.Vendor(company, id), v => v is null ? null : v.Blocked) : null;
        if (vendor is not false)
        {
            errors.Add(new TypedError(
                ManufacturingErrors.WorkCenterVendorRequired, "A subcontract work center needs an existing vendor that is not blocked.", "vendorId", "subcontract-vendor"));
        }
    }

    /// <summary>
    /// The whole list of rate versions: every stored version repeated unchanged, in order, then new ones each after the
    /// last (<c>work-center.rate-version-past</c> on the first entry that breaks it); every rate ≥ 0 with 6 decimals.
    /// </summary>
    private static void CheckRates(IReadOnlyList<WorkCenterRate> rates, IReadOnlyList<WorkCenterRate> stored, List<TypedError> errors)
    {
        for (var i = 0; i < rates.Count; i++)
        {
            var rate = rates[i];
            if (!ManufacturingRules.NonNegative6(rate.LabourRate))
            {
                errors.Add(new TypedError(ManufacturingErrors.WorkCenterRateInvalid, "A rate must be at least 0 with at most 6 decimals.", ManufacturingRules.At("rates", i, "labourRate"), "rate-format"));
            }

            if (!ManufacturingRules.NonNegative6(rate.MachineRate))
            {
                errors.Add(new TypedError(ManufacturingErrors.WorkCenterRateInvalid, "A rate must be at least 0 with at most 6 decimals.", ManufacturingRules.At("rates", i, "machineRate"), "rate-format"));
            }
        }

        for (var i = 0; i < rates.Count; i++)
        {
            var keeps = i < stored.Count ? rates[i] == stored[i] : i == 0 || rates[i].ValidFrom > rates[i - 1].ValidFrom;
            if (!keeps || (i >= stored.Count && stored.Count > 0 && rates[i].ValidFrom <= stored[^1].ValidFrom))
            {
                var last = i > 0 ? rates[i - 1].ValidFrom : (stored.Count > 0 ? stored[^1].ValidFrom : rates[i].ValidFrom);
                errors.Add(new TypedError(
                    ManufacturingErrors.WorkCenterRateVersionPast,
                    "Stored rate versions cannot change, and a new one starts after the last.",
                    ManufacturingRules.At("rates", i, "validFrom"),
                    "rate-versions-append-only",
                    args: ErrorArgs.Of(("lastValidFrom", ManufacturingRules.Day(last)))));
                return;
            }
        }

        if (rates.Count < stored.Count)
        {
            errors.Add(new TypedError(
                ManufacturingErrors.WorkCenterRateVersionPast,
                "Stored rate versions cannot be dropped.",
                ManufacturingRules.At("rates", Math.Max(rates.Count - 1, 0), "validFrom"),
                "rate-versions-append-only",
                args: ErrorArgs.Of(("lastValidFrom", ManufacturingRules.Day(stored[^1].ValidFrom)))));
        }
    }

    // --- overhead rules ------------------------------------------------------------------------------------------------

    public static Decision SetOverheadRule(SetOverheadRule c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;

        // Versions are append-only like a work center's rates (review rulings R8, R8b): a stored version sent again
        // unchanged is nothing to do, before any master-data check, so a retry is a no-op even after the work center or
        // the absorption account was blocked.
        var stream = ManufacturingRules.IsCode(c.Code) ? ManufacturingStreams.OverheadRule(company, c.Code) : (StreamId?)null;
        var stored = (stream is { } id ? reads.Get<OverheadRuleState>(id)?.Versions : null) ?? [];
        var resent = new OverheadRuleVersion(
            c.ValidFrom,
            c.Basis,
            c.Rate,
            c.AbsorptionAccount,
            c.Basis == OverheadBasis.WorkCenterHour ? c.WorkCenterCode : null,
            c.Basis is OverheadBasis.MaterialPercent or OverheadBasis.PerUnit ? c.Scope : null,
            c.Behaviour,
            c.Behaviour == OverheadBehaviour.Fixed ? c.NormalCapacityHours : null,
            c.Behaviour == OverheadBehaviour.Fixed ? c.ExpenseAccounts : null,
            c.Behaviour == OverheadBehaviour.Fixed ? c.ExpenseFilter : null);
        if (stored.Any(v => SameVersion(v, resent)))
        {
            return Decision.None;
        }

        var errors = new List<TypedError>();
        if (!ManufacturingRules.IsCode(c.Code))
        {
            errors.Add(new TypedError(ManufacturingErrors.OverheadRuleCodeInvalid, $"'{c.Code}' is not a valid overhead rule code.", "code", "overhead-rule-code-format"));
        }

        if (!ManufacturingRules.NonNegative6(c.Rate))
        {
            errors.Add(new TypedError(ManufacturingErrors.OverheadRuleRateInvalid, "The rate must be at least 0 with at most 6 decimals.", "rate", "overhead-rate-format"));
        }

        string? workCenter = null;
        OverheadRuleScope? scope = null;
        switch (c.Basis)
        {
            case OverheadBasis.WorkCenterHour:
                if (c.WorkCenterCode is null)
                {
                    errors.Add(new TypedError(ManufacturingErrors.OverheadRuleWorkCenterRequired, "A work-center-hour rule names a work center.", "workCenterCode", "overhead-work-center"));
                }
                else if (!ManufacturingRules.IsCode(c.WorkCenterCode) || reads.Use<WorkCenterState, bool?>(ManufacturingStreams.WorkCenter(company, c.WorkCenterCode), w => w?.Blocked) is not { } blocked)
                {
                    errors.Add(NotFound(c.WorkCenterCode, "workCenterCode"));
                }
                else if (blocked)
                {
                    errors.Add(new TypedError(ManufacturingErrors.WorkCenterBlocked, $"Work center {c.WorkCenterCode} is blocked.", "workCenterCode", "work-center-not-blocked", args: ErrorArgs.Of(("workCenter", c.WorkCenterCode))));
                }
                else
                {
                    workCenter = c.WorkCenterCode;
                }

                break;

            case OverheadBasis.MaterialPercent:
            case OverheadBasis.PerUnit:
                if (c.Scope is not { } given || (given.ItemNo is null) == (given.ProductGroup is null))
                {
                    errors.Add(new TypedError(ManufacturingErrors.OverheadRuleScopeRequired, "The rule names an item or a product group.", "scope", "overhead-scope"));
                }
                else if (given.ItemNo is { } item && ManufacturingRules.Item(company, item, reads) is null)
                {
                    errors.Add(ManufacturingRules.ItemNotFound(item, "scope.itemNo"));
                }
                else if (given.ProductGroup is { } group && !(FinanceCodes.IsValid(group) && reads.Use<ProductPostingGroupState, bool>(FinanceStreams.ProductPostingGroup(company, group), s => s is not null)))
                {
                    errors.Add(new TypedError(FinanceErrors.PostingGroupNotFound, $"Product posting group '{group}' does not exist.", "scope.productGroup", "product-group-exists", args: ErrorArgs.Of(("group", group))));
                }
                else
                {
                    scope = given;
                }

                break;

            default:
                errors.Add(new TypedError(ManufacturingErrors.OverheadRuleScopeRequired, "The basis is work-center-hour, material-percent or per-unit.", "basis", "overhead-basis"));
                break;
        }

        CheckAbsorption(company, c.AbsorptionAccount, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        if (c.Behaviour == OverheadBehaviour.Fixed)
        {
            if (c.Basis != OverheadBasis.WorkCenterHour)
            {
                errors.Add(new TypedError(ManufacturingErrors.OverheadRuleScopeRequired, "Only a work-center-hour rule can be fixed.", "behaviour", "fixed-work-center-hour"));
            }

            if (c.NormalCapacityHours is not { } normal || normal <= 0m || !ManufacturingRules.NonNegative6(normal))
            {
                errors.Add(new TypedError(ManufacturingErrors.OverheadRuleRateInvalid, "A fixed rule gives its normal capacity hours, above 0 with at most 6 decimals.", "normalCapacityHours", "normal-capacity-positive"));
            }

            if (c.ExpenseAccounts is not { Count: > 0 and <= 20 } accounts)
            {
                errors.Add(new TypedError(ManufacturingErrors.OverheadRuleExpenseAccountsInvalid, "A fixed rule names 1 to 20 expense accounts.", "expenseAccounts", "fixed-expense-accounts"));
            }
            else
            {
                for (var i = 0; i < accounts.Count; i++)
                {
                    ManufacturingRules.DirectPostingAccount(company, accounts[i], ManufacturingRules.At("expenseAccounts", i, null), reads, errors);
                }
            }

            if (errors.Count > 0)
            {
                return Decision.Refuse(errors);
            }
        }

        var version = resent with { WorkCenterCode = workCenter, Scope = scope };
        if (c.Behaviour == OverheadBehaviour.Fixed && Overlap(company, c.Code, version, reads) is { } other)
        {
            return Decision.Refuse(new TypedError(
                ManufacturingErrors.OverheadRuleExpenseAccountsInvalid,
                $"Fixed overhead rule {other} already names one of these expense accounts with an overlapping filter.",
                "expenseAccounts",
                "fixed-expense-no-overlap",
                args: ErrorArgs.Of(("rule", other))));
        }

        // The latest version's fixed-overhead settings (behaviour, normal capacity, expense accounts and filter) may be
        // set on it again: they change what a settlement caps, never what a posting absorbed (decision recorded in #151).
        if (stored.Count > 0 && c.ValidFrom == stored[^1].ValidFrom && SameAbsorption(stored[^1], version))
        {
            return Decision.Save(stream!.Value, new OverheadRuleState(c.Code, [.. stored.Take(stored.Count - 1), version]));
        }

        if (stored.Count > 0 && c.ValidFrom <= stored[^1].ValidFrom)
        {
            var last = ManufacturingRules.Day(stored[^1].ValidFrom);
            return Decision.Refuse(new TypedError(
                ManufacturingErrors.OverheadRuleVersionPast,
                $"Stored overhead rule versions cannot change; a new version starts after {last}.",
                "validFrom",
                "overhead-rule-versions-append-only",
                args: ErrorArgs.Of(("lastValidFrom", last))));
        }

        return Decision.Save(stream!.Value, new OverheadRuleState(c.Code, [.. stored, version]));
    }

    /// <summary>An absorption account: no use of another kind (a WIP or inventory account is refused), exists, not blocked, direct posting.</summary>
    private static void CheckAbsorption(CompanyId company, string account, IReadContext reads, List<TypedError> errors)
    {
        const string field = "absorptionAccount";
        if (ManufacturingRules.IsCode(account) && ManufacturingRules.OtherUse(company, account, _ => false, reads) is { } use)
        {
            errors.Add(ManufacturingRules.InUse(use, field));
            return;
        }

        ManufacturingRules.DirectPostingAccount(company, account, field, reads, errors);
    }

    // --- the posting setup and the settings ----------------------------------------------------------------------------

    public static Decision SetPostingSetup(SetManufacturingPostingSetup c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        var groupExists = FinanceCodes.IsValid(c.ProductGroup) && reads.Use<ProductPostingGroupState, bool>(FinanceStreams.ProductPostingGroup(company, c.ProductGroup), s => s is not null);
        if (!groupExists)
        {
            errors.Add(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Product posting group '{c.ProductGroup}' does not exist.",
                "productGroup",
                "product-group-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateProductPostingGroup))!, "Create the product posting group first."),
                ErrorArgs.Of(("group", c.ProductGroup))));
        }

        var stream = groupExists ? ManufacturingStreams.PostingSetup(company, c.ProductGroup) : (StreamId?)null;
        var existing = stream is { } s ? reads.Get<ManufacturingPostingSetupState>(s) : null;
        CheckWip(company, c.WipAccount, existing, reads, errors);
        foreach (var (account, field) in new[]
        {
            (c.MaterialUsageVarianceAccount, "materialUsageVarianceAccount"), (c.MaterialCostVarianceAccount, "materialCostVarianceAccount"),
            (c.LabourRateVarianceAccount, "labourRateVarianceAccount"), (c.LabourEfficiencyVarianceAccount, "labourEfficiencyVarianceAccount"),
            (c.MachineRateVarianceAccount, "machineRateVarianceAccount"), (c.MachineEfficiencyVarianceAccount, "machineEfficiencyVarianceAccount"),
            (c.OverheadVarianceAccount, "overheadVarianceAccount"), (c.SubcontractingVarianceAccount, "subcontractingVarianceAccount"),
            (c.CostDifferenceAccount, "costDifferenceAccount"), (c.AbnormalLossAccount, "abnormalLossAccount"),
        })
        {
            ManufacturingRules.DirectPostingAccount(company, account, field, reads, errors);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Save(stream!.Value, new ManufacturingPostingSetupState(
            c.ProductGroup, c.WipAccount, c.MaterialUsageVarianceAccount, c.MaterialCostVarianceAccount, c.LabourRateVarianceAccount,
            c.LabourEfficiencyVarianceAccount, c.MachineRateVarianceAccount, c.MachineEfficiencyVarianceAccount, c.OverheadVarianceAccount,
            c.SubcontractingVarianceAccount, c.CostDifferenceAccount, c.AbnormalLossAccount));
    }

    private static void CheckWip(CompanyId company, string account, ManufacturingPostingSetupState? existing, IReadContext reads, List<TypedError> errors)
    {
        const string field = "wipAccount";
        if (existing is not null && existing.WipAccount != account)
        {
            errors.Add(new TypedError(
                ManufacturingErrors.AccountLocked,
                $"The WIP account of {existing.ProductGroup} is {existing.WipAccount} and cannot change.",
                field,
                "wip-account-fixed",
                args: ErrorArgs.Of(("productGroup", existing.ProductGroup), ("account", existing.WipAccount))));
            return;
        }

        var state = ManufacturingRules.IsCode(account) ? reads.Use<AccountState, AccountState?>(FinanceStreams.Account(company, account), a => a) : null;
        if (state is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.AccountNotFound,
                $"Account '{account}' does not exist.",
                field,
                "account-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateAccount))!, "Create the account first."),
                ErrorArgs.Of(("account", account))));
            return;
        }

        if (state.Blocked)
        {
            errors.Add(new TypedError(FinanceErrors.AccountBlocked, $"Account {account} is blocked.", field, "account-not-blocked", args: ErrorArgs.Of(("account", account))));
            return;
        }

        if (state.DirectPosting)
        {
            errors.Add(new TypedError(
                ManufacturingErrors.AccountAllowsDirectPosting,
                $"WIP account {account} allows direct posting; only production postings may post to it.",
                field,
                "wip-account-no-direct-posting",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdateAccount))!, $"Turn direct posting off on account {account}."),
                ErrorArgs.Of(("account", account))));
            return;
        }

        // Any other use refuses; a WIP account may serve several product groups, so a repeated wip use is allowed.
        if (ManufacturingRules.OtherUse(company, account, u => u.Owner == ManufacturingModule.ModuleName && u.Use == WipUse, reads) is { } use)
        {
            errors.Add(ManufacturingRules.InUse(use, field));
        }
    }

    /// <summary>Two versions that absorb alike: everything but the fixed-overhead settings is the same.</summary>
    private static bool SameAbsorption(OverheadRuleVersion a, OverheadRuleVersion b) =>
        a with { Behaviour = default, NormalCapacityHours = null, ExpenseAccounts = null, ExpenseFilter = null }
        == b with { Behaviour = default, NormalCapacityHours = null, ExpenseAccounts = null, ExpenseFilter = null };

    /// <summary>
    /// Another fixed rule whose (expense account, filter) pairs overlap <paramref name="version"/>'s: a shared account,
    /// unless both filter on the same dimension with different values (decision 89).
    /// </summary>
    private static string? Overlap(CompanyId company, string code, OverheadRuleVersion version, IReadContext reads)
    {
        var keys = reads.Get<RecordKeys>(ManufacturingStreams.OverheadRuleDirectory(company))?.Keys ?? [];
        foreach (var key in keys)
        {
            var rule = reads.Get<OverheadRuleState>(StreamId.For(ManufacturingStreams.OverheadRuleCategory, key));
            if (rule is null || rule.Code == code || rule.Versions.Count == 0 || rule.Versions[^1] is not { Behaviour: OverheadBehaviour.Fixed } other)
            {
                continue;
            }

            var shared = (other.ExpenseAccounts ?? []).Intersect(version.ExpenseAccounts ?? [], StringComparer.Ordinal).Any();
            var apart = other.ExpenseFilter is { } a && version.ExpenseFilter is { } b && a.Dimension == b.Dimension && a.Value != b.Value;
            if (shared && !apart)
            {
                return rule.Code;
            }
        }

        return null;
    }

    private static bool SameVersion(OverheadRuleVersion a, OverheadRuleVersion b) =>
        a with { ExpenseAccounts = null } == b with { ExpenseAccounts = null }
        && (a.ExpenseAccounts ?? []).SequenceEqual(b.ExpenseAccounts ?? [], StringComparer.Ordinal);

    public static Decision SetSettings(SetManufacturingSettings c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        ManufacturingRules.DirectPostingAccount(company, c.AppliedLabourAccount, "appliedLabourAccount", reads, errors);
        ManufacturingRules.DirectPostingAccount(company, c.AppliedMachineAccount, "appliedMachineAccount", reads, errors);
        if (c.CapitalisationAccount is { } capitalisation)
        {
            ManufacturingRules.DirectPostingAccount(company, capitalisation, "capitalisationAccount", reads, errors);
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Save(ManufacturingStreams.Settings(company), new ManufacturingSettingsState(c.AppliedLabourAccount, c.AppliedMachineAccount, c.CapitalisationAccount));
    }

    // --- account uses --------------------------------------------------------------------------------------------------

    /// <summary>The fold of the row <c>manufacturing-account-uses/{company}</c>: every WIP account a setup named, in the order first named.</summary>
    public static IReadOnlyList<string> UsesKeys(StreamId record, ManufacturingPostingSetupState? before, ManufacturingPostingSetupState after) =>
        [CompanyPart(record)];

    public static ManufacturingAccountUsesRow? ApplyUses(string key, ManufacturingAccountUsesRow? row, StreamId record, ManufacturingPostingSetupState? before, ManufacturingPostingSetupState after)
    {
        var accounts = row?.WipAccounts ?? [];
        return accounts.Contains(after.WipAccount, StringComparer.Ordinal)
            ? row ?? new ManufacturingAccountUsesRow(accounts)
            : new ManufacturingAccountUsesRow([.. accounts, after.WipAccount]);
    }

    internal static string CompanyPart(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? stream.Key : stream.Key[..colon];
    }

    /// <summary>Lists every account a setup has named as WIP: use <c>wip</c>, no direct posting.</summary>
    internal sealed class AccountUsesProvider : IChainedProvider<CompanyId, IReadOnlyList<AccountUse>>
    {
        public IReadOnlyList<AccountUse> Provide(CompanyId request, IReadOnlyList<AccountUse> previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(previous);
            ArgumentNullException.ThrowIfNull(reads);
            var accounts = reads.Get<ManufacturingAccountUsesRow>(ManufacturingStreams.AccountUses(request))?.WipAccounts ?? [];
            return accounts.Count == 0
                ? previous
                : [.. previous, .. accounts.Select(a => new AccountUse(a, WipUse, ManufacturingModule.ModuleName, NoDirectPosting: true))];
        }
    }
}

/// <summary>Every account a manufacturing posting setup of the company has named as WIP; append-only.</summary>
/// <param name="WipAccounts">The accounts, in the order first named.</param>
public sealed record ManufacturingAccountUsesRow(IReadOnlyList<string> WipAccounts);
