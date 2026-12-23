using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Applies an installed country (setup) pack to the company of the command context: the chart of
/// accounts, tax categories, posting groups, number series and other setup the pack ships. The pack
/// is a list of ordinary commands; this command records the application and a same-transaction
/// reactor adds the pack's commands as further steps of the same plan, so simulating it shows every
/// record it will create, step by step, and executing it commits all of them or none.
/// <para>
/// Pack data merges with the tenant's own setup: a record that already exists (created by hand or
/// by an earlier version of the pack) is skipped, never overwritten. Applying a newer version of a
/// pack therefore adds only what the new version brings.
/// </para>
/// <para>
/// The additive part of a newer version is applied automatically by the system (<see cref="ApplyCountryPackAdditions"/>,
/// docs/specs/auto-pack-updates.md); this command applies what waits for a person, and on a new company the whole pack.
/// </para>
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PackCode">The pack code, e.g. the ISO 3166-1 alpha-2 code of the company's country.</param>
[ContractName("countrypack.apply")]
[Label("en", "Apply country pack")]
[Label("et", "Rakenda riigipakett")]
public sealed record ApplyCountryPack(
    Guid CommandId,
    [Label("en", "Pack"), Label("et", "Pakett")] string PackCode) : Command(CommandId);

/// <summary>A setup pack was applied to the company; the pack's steps follow in the same plan.</summary>
/// <param name="PackCode">The pack code.</param>
/// <param name="Version">The pack version applied.</param>
/// <param name="Country">The country the pack is for, or null for a regional pack.</param>
[ContractName("countrypack.applied")]
[Label("et", "Riigipakett rakendatud")]
public sealed record CountryPackApplied(
    [Label("en", "Pack"), Label("et", "Pakett")] string PackCode,
    [Label("en", "Version"), Label("et", "Versioon")] int Version,
    [Label("en", "Country"), Label("et", "Riik")] string? Country) : Event;

/// <summary>The state of a pack applied to a company.</summary>
/// <param name="PackCode">The pack code.</param>
/// <param name="Version">The latest version applied in full (an automatic run that left steps for a person does not move it).</param>
public sealed record AppliedSetupPackState(string PackCode, int Version)
{
    /// <summary>
    /// The automatic updates of this pack since an admin last read the notice, merged (docs/specs/auto-pack-updates.md
    /// section 3); the last one once read; null when the system never updated the pack.
    /// </summary>
    public PackAutoUpdate? Auto { get; init; }
}

/// <summary>One record a pack sets up.</summary>
/// <param name="Key">Unique within the pack and stable across versions, e.g. <c>account:1200</c>; the step's command id is derived from it.</param>
/// <param name="Kind">
/// What the step does to the company's data, which decides whether the system may apply it without a person
/// (docs/specs/auto-pack-updates.md section 1). Required; the builder sets it for its own methods.
/// </param>
/// <param name="Create">Makes the command, given the command id the reactor derived.</param>
/// <param name="Exists">True when the record already exists in the company; the step is then skipped. Must be pure.</param>
public sealed record SetupStep(string Key, PackStepKind Kind, Func<Guid, Command> Create, Func<CompanyId, IReadContext, bool> Exists)
{
    /// <summary>Keys of steps of the same pack this step relies on. While one of them waits for a person, so does this step.</summary>
    public IReadOnlyList<string> Requires { get; init; } = [];

    /// <summary>
    /// The key of the step that creates the record this step finishes (e.g. a default on a group the pack creates). The
    /// step runs automatically only in the same run as that step; otherwise it changes an existing record and waits.
    /// </summary>
    public string? Completes { get; init; }
}

/// <summary>The content of a setup pack: what it creates, in order. Built with <see cref="SetupPackBuilder"/>.</summary>
public sealed class SetupPack
{
    /// <summary>Creates a pack.</summary>
    /// <param name="code">The pack code.</param>
    /// <param name="version">The pack version, from 1; increase it whenever the content changes.</param>
    /// <param name="country">The country the pack is for (it may only be applied to a company of that country), or null for a regional pack.</param>
    /// <param name="steps">The steps, in the order they run; keys unique.</param>
    /// <exception cref="ArgumentException">
    /// The code is empty, the version is below 1, two steps share a key, or a step's declaration cannot be planned: a kind
    /// that is not defined, a <c>Requires</c> or <c>Completes</c> key that is not a step of the pack, a step that requires or
    /// completes itself, a cycle of <c>Requires</c>, or a <c>Completes</c> on a step that is not additive.
    /// </exception>
    public SetupPack(string code, int version, string? country, IReadOnlyList<SetupStep> steps)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Any(s => s is null))
        {
            throw new ArgumentException("A pack step must not be null.", nameof(steps));
        }

        var duplicate = steps.GroupBy(s => s.Key, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"Two steps of pack {code} share the key '{duplicate.Key}'.", nameof(steps));
        }

        CheckDeclarations(code, steps);
        Code = code;
        Version = version;
        Country = country;
        Steps = steps.ToArray();
    }

    /// <summary>The pack code.</summary>
    public string Code { get; }

    /// <summary>The pack version.</summary>
    public int Version { get; }

    /// <summary>The country the pack is for, or null.</summary>
    public string? Country { get; }

    /// <summary>The steps, in order.</summary>
    public IReadOnlyList<SetupStep> Steps { get; }

    /// <summary>Refuses a kind, <c>Requires</c> or <c>Completes</c> the planner cannot work with (spec auto-pack-updates AP1).</summary>
    private static void CheckDeclarations(string code, IReadOnlyList<SetupStep> steps)
    {
        var byKey = steps.ToDictionary(s => s.Key, StringComparer.Ordinal);
        foreach (var step in steps)
        {
            if (!Enum.IsDefined(step.Kind))
            {
                throw new ArgumentException($"Step '{step.Key}' of pack {code} has no defined kind ({(int)step.Kind}).", nameof(steps));
            }

            foreach (var required in step.Requires ?? [])
            {
                if (string.Equals(required, step.Key, StringComparison.Ordinal))
                {
                    throw new ArgumentException($"Step '{step.Key}' of pack {code} requires itself.", nameof(steps));
                }

                if (required is null || !byKey.ContainsKey(required))
                {
                    throw new ArgumentException($"Step '{step.Key}' of pack {code} requires '{required}', which is not a step of the pack.", nameof(steps));
                }
            }

            if (step.Completes is { } completed)
            {
                if (string.Equals(completed, step.Key, StringComparison.Ordinal))
                {
                    throw new ArgumentException($"Step '{step.Key}' of pack {code} completes itself.", nameof(steps));
                }

                if (!byKey.ContainsKey(completed))
                {
                    throw new ArgumentException($"Step '{step.Key}' of pack {code} completes '{completed}', which is not a step of the pack.", nameof(steps));
                }

                if (step.Kind != PackStepKind.Additive)
                {
                    throw new ArgumentException($"Step '{step.Key}' of pack {code} completes '{completed}' but is {step.Kind}; only an additive step may complete another.", nameof(steps));
                }
            }
        }

        // A cycle of Requires: depth-first, each step visited once.
        var state = new Dictionary<string, bool>(StringComparer.Ordinal); // false: on the path; true: done
        foreach (var step in steps)
        {
            Visit(step.Key);
        }

        void Visit(string key)
        {
            if (state.TryGetValue(key, out var done))
            {
                if (!done)
                {
                    throw new ArgumentException($"The steps of pack {code} require each other in a cycle through '{key}'.", nameof(steps));
                }

                return;
            }

            state[key] = false;
            foreach (var required in byKey[key].Requires)
            {
                Visit(required);
            }

            state[key] = true;
        }
    }
}

/// <summary>
/// Builds a <see cref="SetupPack"/> from setup records. Each method adds one step whose command is
/// the matching finance command and whose existence check reads the record's stream.
/// <code>
/// var pack = new SetupPackBuilder("XX", 1, "XX")
///     .Account("1200", "Receivables", AccountCategory.Asset)
///     .TaxCategory("STANDARD", "Standard rate", TaxTreatment.Normal, [new TaxRate(new(2024, 1, 1), 20m)],
///         new TaxPointRule(TaxPointBasis.SupplyDate), payableAccount: "2410")
///     .CustomerPostingGroup("DOMESTIC", "Domestic customers", "1200")
///     .Build();
/// </code>
/// </summary>
public sealed class SetupPackBuilder
{
    private readonly string _code;
    private readonly int _version;
    private readonly string? _country;
    private readonly List<SetupStep> _steps = [];

    /// <summary>Starts a pack.</summary>
    /// <param name="code">The pack code.</param>
    /// <param name="version">The pack version, from 1.</param>
    /// <param name="country">The country the pack is for, or null for a regional pack.</param>
    public SetupPackBuilder(string code, int version, string? country)
    {
        _code = code;
        _version = version;
        _country = country;
    }

    /// <summary>Adds a G/L account (<c>account.create</c>); key <c>account:{no}</c>.</summary>
    /// <param name="no">The account number.</param>
    /// <param name="name">The name.</param>
    /// <param name="category">The category.</param>
    /// <param name="directPosting">Whether manual journals may post to it.</param>
    public SetupPackBuilder Account(string no, string name, AccountCategory category, bool directPosting = true) =>
        Add(
            $"account:{no}",
            id => new CreateAccount(id, no, name, category, directPosting),
            (company, reads) => Rules.AccountExists(company, no, reads));

    /// <summary>Adds a dimension (<c>dimension.create</c>); key <c>dimension:{code}</c>.</summary>
    /// <param name="code">The dimension code.</param>
    /// <param name="name">The name.</param>
    public SetupPackBuilder Dimension(string code, string name) =>
        Add(
            $"dimension:{code}",
            id => new CreateDimension(id, code, name),
            (company, reads) => DimensionHandlers.DimensionExists(company, code, reads));

    /// <summary>Adds a dimension value (<c>dimension.create-value</c>); key <c>dimension-value:{dimension}:{code}</c>.</summary>
    /// <param name="dimension">The dimension code.</param>
    /// <param name="code">The value code.</param>
    /// <param name="name">The name.</param>
    public SetupPackBuilder DimensionValue(string dimension, string code, string name) =>
        Add(
            $"dimension-value:{dimension}:{code}",
            id => new CreateDimensionValue(id, dimension, code, name),
            (company, reads) => Rules.IsCode(dimension) && DimensionHandlers.ValueExists(company, dimension, code, reads));

    /// <summary>Adds a customer posting group (<c>posting.create-customer-group</c>); key <c>customer-posting-group:{code}</c>.</summary>
    /// <param name="code">The group code.</param>
    /// <param name="description">The description.</param>
    /// <param name="receivablesAccount">The receivables account, or null.</param>
    public SetupPackBuilder CustomerPostingGroup(string code, string description, string? receivablesAccount = null) =>
        Add(
            $"customer-posting-group:{code}",
            id => new CreateCustomerPostingGroup(id, code, description, receivablesAccount),
            (company, reads) => Rules.IsCode(code) &&
                reads.Use<CustomerPostingGroupState, bool>(FinanceStreams.CustomerPostingGroup(company, code), s => s is not null));

    /// <summary>Adds a vendor posting group (<c>posting.create-vendor-group</c>); key <c>vendor-posting-group:{code}</c>; skipped when the company already has the group.</summary>
    /// <param name="code">The group code.</param>
    /// <param name="description">The description.</param>
    /// <param name="payablesAccount">The payables account, or null.</param>
    public SetupPackBuilder VendorPostingGroup(string code, string description, string? payablesAccount = null) =>
        Add(
            $"vendor-posting-group:{code}",
            id => new CreateVendorPostingGroup(id, code, description, payablesAccount),
            (company, reads) => Rules.IsCode(code) &&
                reads.Use<VendorPostingGroupState, bool>(FinanceStreams.VendorPostingGroup(company, code), s => s is not null));

    /// <summary>Adds a product posting group (<c>posting.create-product-group</c>); key <c>product-posting-group:{code}</c>; skipped when the company already has the group.</summary>
    /// <param name="code">The group code.</param>
    /// <param name="description">The description, in the company's language.</param>
    public SetupPackBuilder ProductPostingGroup(string code, string description) =>
        Add(
            $"product-posting-group:{code}",
            id => new CreateProductPostingGroup(id, code, description),
            (company, reads) => Rules.IsCode(code) &&
                reads.Use<ProductPostingGroupState, bool>(FinanceStreams.ProductPostingGroup(company, code), s => s is not null));

    /// <summary>Adds a resource posting group (<c>posting.create-resource-group</c>); key <c>resource-posting-group:{code}</c>; skipped when the company already has the group.</summary>
    /// <param name="code">The group code.</param>
    /// <param name="description">The description, in the company's language.</param>
    /// <param name="productGroup">The optional product posting group code.</param>
    /// <param name="costAccount">The optional direct cost account number.</param>
    public SetupPackBuilder ResourcePostingGroup(string code, string description, string? productGroup = null, string? costAccount = null) =>
        Add(
            $"resource-posting-group:{code}",
            id => new CreateResourcePostingGroup(id, code, description, productGroup, costAccount),
            (company, reads) => Rules.IsCode(code) &&
                reads.Use<ResourcePostingGroupState, bool>(FinanceStreams.ResourcePostingGroup(company, code), s => s is not null));

    /// <summary>
    /// Sets the default tax category of a product posting group (<c>posting.update-product-group</c>); key
    /// <c>product-group-tax-default:{code}</c>; skipped when the group already has a default, so a company's own choice
    /// is never overwritten (spec vat-from-item T28).
    /// </summary>
    /// <param name="code">The product posting group code.</param>
    /// <param name="category">The default tax category.</param>
    public SetupPackBuilder ProductGroupTaxDefault(string code, string category) =>
        Step(new SetupStep(
            $"product-group-tax-default:{code}",
            PackStepKind.Additive,
            id => new UpdateProductPostingGroup(id, code, DefaultTaxCategory: Optional.Of(category)),
            (company, reads) => Rules.IsCode(code) &&
                reads.Use<ProductPostingGroupState, bool>(FinanceStreams.ProductPostingGroup(company, code), s => s?.DefaultTaxCategory is not null))
        {
            // The default finishes the group the pack creates: automatic only in the same run as the group (spec
            // auto-pack-updates section 1); on a group that existed before, it changes that group and waits.
            Completes = $"product-posting-group:{code}",
        });

    /// <summary>
    /// Sets the mapping of a party VAT treatment (<c>tax.set-treatment-mapping</c>); key <c>tax-treatment-mapping:{treatment}</c>
    /// with the treatment in kebab case (e.g. <c>tax-treatment-mapping:non-eu</c>); skipped when the company has a mapping
    /// for the treatment (spec vat-from-item T28).
    /// </summary>
    /// <param name="treatment">The treatment.</param>
    /// <param name="rows">The rows.</param>
    public SetupPackBuilder TaxTreatmentMapping(PartyVatTreatment treatment, IReadOnlyList<TaxTreatmentMappingRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var table = rows.ToArray();
        return Add(
            $"tax-treatment-mapping:{TaxCategoryDefaults.Code(treatment)}",
            id => new SetTaxTreatmentMapping(id, treatment, table),
            (company, reads) => reads.Use<TaxTreatmentMappingState, bool>(FinanceStreams.TaxTreatmentMapping(company, treatment), s => s is not null));
    }

    /// <summary>Adds a general posting setup row (<c>posting.set-general-setup</c>); key <c>general-posting-setup:{business}:{product}</c>.</summary>
    /// <param name="businessGroup">The business posting group code.</param>
    /// <param name="productGroup">The product posting group code.</param>
    /// <param name="salesAccount">The sales account, or null.</param>
    /// <param name="purchaseAccount">The purchase account, or null.</param>
    public SetupPackBuilder GeneralPostingSetup(string businessGroup, string productGroup, string? salesAccount = null, string? purchaseAccount = null) =>
        Add(
            $"general-posting-setup:{businessGroup}:{productGroup}",
            id => new SetGeneralPostingSetup(id, businessGroup, productGroup, salesAccount, purchaseAccount),
            (company, reads) => Rules.IsCode(businessGroup) && Rules.IsCode(productGroup) &&
                reads.Use<GeneralPostingSetupState, bool>(FinanceStreams.GeneralPostingSetup(company, businessGroup, productGroup), s => s is not null));

    /// <summary>
    /// Adds a tax category with its rate table (<c>tax.create-category</c>, key <c>tax-category:{code}</c>),
    /// followed by one <see cref="TaxRate"/> step per rate row. A company that already has the category
    /// (made by hand, or by an earlier pack version) skips the category step but still receives every
    /// rate row it lacks, so a new rate added to the table here reaches existing companies. Rows the
    /// company already has, on the same dates, are never overwritten.
    /// </summary>
    /// <param name="code">The category code.</param>
    /// <param name="name">The name.</param>
    /// <param name="treatment">The treatment.</param>
    /// <param name="rates">The dated rate table.</param>
    /// <param name="taxPoint">The tax point rule.</param>
    /// <param name="payableAccount">The payable account, or null.</param>
    /// <param name="deductibleAccount">The deductible account, or null.</param>
    /// <param name="reverseChargePayableAccount">The reverse-charge payable account, or null.</param>
    /// <param name="reportCode">The report code, or null.</param>
    /// <param name="invoiceNote">The invoice note, or null.</param>
    public SetupPackBuilder TaxCategory(
        string code,
        string name,
        TaxTreatment treatment,
        IReadOnlyList<TaxRate> rates,
        TaxPointRule taxPoint,
        string? payableAccount = null,
        string? deductibleAccount = null,
        string? reverseChargePayableAccount = null,
        string? reportCode = null,
        string? invoiceNote = null)
    {
        ArgumentNullException.ThrowIfNull(rates);
        var table = rates.ToArray();
        Add(
            $"tax-category:{code}",
            id => new CreateTaxCategory(id, code, name, treatment, table, taxPoint, payableAccount, deductibleAccount, reverseChargePayableAccount, reportCode, invoiceNote),
            (company, reads) => Rules.IsCode(code) &&
                reads.Use<TaxCategoryState, bool>(FinanceStreams.TaxCategory(company, code), s => s is not null));
        foreach (var rate in table.Where(r => r is not null).OrderBy(r => r.ValidFrom))
        {
            // A company without the category gets the row from the category step above, so the
            // rate step only runs for a company that already has the category but not this row.
            var validFrom = rate.ValidFrom;
            var percent = rate.Percent;
            Add(
                PackStepKind.Modifying,
                RateKey(code, validFrom),
                id => new SetTaxRate(id, code, validFrom, percent),
                (company, reads) => !Rules.IsCode(code) ||
                    reads.Use<TaxCategoryState, bool>(FinanceStreams.TaxCategory(company, code), s => s is null || s.Rates.Any(r => r.ValidFrom == validFrom)));
        }

        return this;
    }

    /// <summary>
    /// Adds a rate row to a category (<c>tax.set-rate</c>); key <c>tax-rate:{category}:{yyyy-MM-dd}</c>. Use it in a
    /// later pack version to bring a new rate to companies that already have the category; the step is
    /// skipped when the category already has a row valid from that date.
    /// </summary>
    /// <param name="category">The category code.</param>
    /// <param name="validFrom">First day the rate applies.</param>
    /// <param name="percent">The rate in percent.</param>
    public SetupPackBuilder TaxRate(string category, DateOnly validFrom, decimal percent) =>
        Add(
            PackStepKind.Modifying,
            RateKey(category, validFrom),
            id => new SetTaxRate(id, category, validFrom, percent),
            (company, reads) => Rules.IsCode(category) &&
                reads.Use<TaxCategoryState, bool>(FinanceStreams.TaxCategory(company, category), s => s is not null && s.Rates.Any(r => r.ValidFrom == validFrom)));

    /// <summary>
    /// Adds a number series (the kernel's <c>number-series.define</c>); key <c>number-series:{code}</c>.
    /// A series defined by a plan can be drawn from by later plans, not by later steps of the same plan.
    /// </summary>
    /// <param name="code">The series code.</param>
    /// <param name="prefix">Text before the sequence.</param>
    /// <param name="width">Zero-padding width, 0 to 18.</param>
    public SetupPackBuilder NumberSeries(string code, string prefix, int width = 0) =>
        Add(
            $"number-series:{code}",
            id => new DefineNumberSeries(id, code, prefix, width),
            (company, reads) => Kernel.NumberSeries.IsValidCode(code) &&
                reads.Use<NumberSeriesState, bool>(Kernel.NumberSeries.Definition(company, code), s => s is not null));

    /// <summary>
    /// Adds a guarded change of an account the pack created (<c>account.update</c>) that turns direct posting off, only
    /// while the account is still the pack's own: it exists, still allows direct posting, still has the pack's name and
    /// category, and no module lists a use of it in <see cref="FinanceSlots.AccountUses"/>. A tenant's changed account is
    /// left alone (docs/specs/inventory.md, "The pack upgrade"). Key <c>account-update:{no}:no-direct-posting</c>.
    /// </summary>
    /// <param name="no">The account number.</param>
    /// <param name="expectedName">The name the pack gave the account.</param>
    /// <param name="expectedCategory">The category the pack gave the account.</param>
    /// <param name="directPosting">The new direct-posting setting; release 1 only turns it off, so it must be false.</param>
    /// <param name="alsoRequires">
    /// A further pure condition the update needs, e.g. that the setup it prepares for can be made; null for none. When it
    /// is false the step is skipped.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="directPosting"/> is true.</exception>
    public SetupPackBuilder AccountUpdate(string no, string expectedName, AccountCategory expectedCategory, bool directPosting, Func<CompanyId, IReadContext, bool>? alsoRequires = null)
    {
        if (directPosting)
        {
            throw new ArgumentException("A pack's guarded account update only turns direct posting off.", nameof(directPosting));
        }

        return Add(
            PackStepKind.Modifying,
            $"account-update:{no}:no-direct-posting",
            id => new UpdateAccount(id, no, DirectPosting: false),
            (company, reads) => !(IsUnchangedPackAccount(company, no, expectedName, expectedCategory, reads) && (alsoRequires?.Invoke(company, reads) ?? true)));
    }

    /// <summary>
    /// True when the account is still as the pack made it: it exists, is not blocked, allows direct posting, has the
    /// pack's name and category, and no module lists a use of it. Pure; a localization module uses it to skip the steps that
    /// depend on the update when the tenant changed the account.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="no">The account number.</param>
    /// <param name="expectedName">The name the pack gave the account.</param>
    /// <param name="expectedCategory">The category the pack gave the account.</param>
    /// <param name="reads">The reads.</param>
    public static bool IsUnchangedPackAccount(CompanyId company, string no, string expectedName, AccountCategory expectedCategory, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        if (!Rules.IsCode(no)
            || reads.Use<AccountState, AccountState?>(FinanceStreams.Account(company, no), a => a) is not { DirectPosting: true, Blocked: false } account
            || account.Name != expectedName
            || account.Category != expectedCategory)
        {
            return false;
        }

        return !reads.Provide(FinanceSlots.AccountUses, company).Any(u => u.Account == no);
    }

    /// <summary>Adds any other step, e.g. a command of another module, with the kind, <c>Requires</c> and <c>Completes</c> it declares.</summary>
    /// <param name="step">The step.</param>
    public SetupPackBuilder Step(SetupStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        _steps.Add(step);
        return this;
    }

    /// <summary>Creates the pack.</summary>
    /// <exception cref="ArgumentException">Two steps share a key, or a declaration cannot be planned (see <see cref="SetupPack"/>).</exception>
    public SetupPack Build() => new(_code, _version, _country, _steps);

    private static string RateKey(string category, DateOnly validFrom) => FormattableString.Invariant($"tax-rate:{category}:{validFrom:yyyy-MM-dd}");

    private SetupPackBuilder Add(string key, Func<Guid, Command> create, Func<CompanyId, IReadContext, bool> exists) =>
        Add(PackStepKind.Additive, key, create, exists);

    private SetupPackBuilder Add(PackStepKind kind, string key, Func<Guid, Command> create, Func<CompanyId, IReadContext, bool> exists) =>
        Step(new SetupStep(key, kind, create, exists));
}

/// <summary>Which pack the setup pack slot is asked for.</summary>
/// <param name="PackCode">The pack code.</param>
public sealed record SetupPackRequest(string PackCode);

/// <summary>
/// The setup pack extension point. A localization module adds a chained provider to
/// <see cref="Content"/> that returns its pack when asked for its code and passes the previous
/// answer through otherwise.
/// </summary>
public static class SetupPacks
{
    /// <summary>
    /// The actor of the automatic pack updates (docs/specs/auto-pack-updates.md section 4): the system, acting for nobody.
    /// </summary>
    public static Actor UpdateActor { get; } = new("country-packs", ActorKind.System);

    /// <summary>
    /// The synchronous reactors of <see cref="CountryPackApplied"/> and <see cref="CountryPackAdditionsApplied"/> outside
    /// finance: the ledger and payment setups, which create a setup only when the company has none, so they are additive
    /// (spec auto-pack-updates section 1). Finance cannot reference their modules, so they are found by name; a reactor of
    /// either event that is not listed here fails an architecture test (AP8).
    /// </summary>
    public static IReadOnlyList<Type> AdditiveFollowUps { get; } =
    [
        .. new[] { "NewDay.Modules.Ledger.LedgerPackSetup, NewDay.Modules.Ledger", "NewDay.Modules.Payments.PaymentPackSetup, NewDay.Modules.Payments" }
            .Select(name => Type.GetType(name, throwOnError: false))
            .OfType<Type>(),
    ];

    /// <summary>
    /// The command id of a pack step on the automatic path: <c>DerivedIds.For(tenant, "setup-pack-step-auto", company,
    /// packCode, version, stepKey)</c>, a reserved UUID version 8 that differs from <see cref="StepCommandId"/> of the same
    /// step (spec auto-pack-updates decision 11), so a step the tenant undid after an automatic run can run again by hand.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="packCode">The pack code.</param>
    /// <param name="version">The pack version.</param>
    /// <param name="stepKey">The step key.</param>
    public static Guid AutoStepCommandId(TenantId tenant, CompanyId company, string packCode, int version, string stepKey)
    {
        ArgumentNullException.ThrowIfNull(packCode);
        ArgumentNullException.ThrowIfNull(stepKey);
        return DerivedIds.For(
            tenant,
            "setup-pack-step-auto",
            company.Value.ToString("D", CultureInfo.InvariantCulture),
            packCode,
            version.ToString(CultureInfo.InvariantCulture),
            stepKey);
    }

    /// <summary>
    /// The version readers treat the pack as being at (spec auto-pack-updates section 3): the version of its automatic
    /// update when that was not refused and the planner, run now on the installed pack, holds nothing; otherwise the
    /// version applied in full. Null when the pack was never applied to the company. Pure.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="packCode">The pack code.</param>
    /// <param name="reads">The reads.</param>
    public static int? EffectiveVersion(CompanyId company, string packCode, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(packCode);
        ArgumentNullException.ThrowIfNull(reads);
        if (!Rules.IsCode(packCode) || reads.Get<AppliedSetupPackState>(FinanceStreams.SetupPack(company, packCode)) is not { } applied)
        {
            return null;
        }

        if (applied.Auto is not { Refused.Count: 0 } auto
            || auto.Version <= applied.Version
            || reads.Provide(Content, new SetupPackRequest(packCode)) is not { } pack
            || pack.Code != packCode
            || SetupPackPlanner.Plan(pack, company, reads).Any(p => !p.Auto))
        {
            return applied.Version;
        }

        return auto.Version;
    }

    /// <summary>
    /// The most steps one application of a pack may run: the kernel runs a plan of at most
    /// <see cref="CommandPlan.DefaultMaxSteps"/> steps, and the apply
    /// command is one of them. Only the steps for records the company does not have yet run (a step for a record it has
    /// is skipped), so a pack may hold more steps than this as long as a company never misses more of them; a pack that
    /// would add more must be split into packs applied one after another.
    /// </summary>
    public const int MaxSteps = CommandPlan.DefaultMaxSteps - 1;

    /// <summary>The content of the pack with the requested code; null when no installed module supplies it.</summary>
    public static readonly ProviderSlot<SetupPackRequest, SetupPack?> Content =
        ProviderSlot.Chained<SetupPackRequest, SetupPack?>("finance.setup-pack", _ => null);

    /// <summary>
    /// The command id of a pack step in <paramref name="tenant"/>: <c>DerivedIds.For(tenant, "setup-pack-step",
    /// company, packCode, version, stepKey)</c>, a reserved UUID version 8 (spec kernel-ids-audit K3), so a retry of
    /// the same application issues the same ids and no other tenant can hold them.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="packCode">The pack code.</param>
    /// <param name="version">The pack version.</param>
    /// <param name="stepKey">The step key.</param>
    public static Guid StepCommandId(TenantId tenant, CompanyId company, string packCode, int version, string stepKey)
    {
        ArgumentNullException.ThrowIfNull(packCode);
        ArgumentNullException.ThrowIfNull(stepKey);
        return DerivedIds.For(
            tenant,
            "setup-pack-step",
            company.Value.ToString("D", CultureInfo.InvariantCulture),
            packCode,
            version.ToString(CultureInfo.InvariantCulture),
            stepKey);
    }
}
