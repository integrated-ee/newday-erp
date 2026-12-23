using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Creates a customer posting group, e.g. <c>DOMESTIC</c>: the receivables account of the customers
/// in it. The group code is also the business group of the general posting setup, so a customer's
/// one posting group decides both its receivables account and (with the line's product group) the
/// revenue account. The receivables account may be left empty and filled in later; posting then
/// refuses with <see cref="FinanceErrors.SetupMissingAccount"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique per company.</param>
/// <param name="Description">What the group is for; required.</param>
/// <param name="ReceivablesAccount">The receivables account; must exist when given.</param>
[ContractName("posting.create-customer-group")]
[Label("en", "Create customer posting group")]
[Label("et", "Loo kliendi konteerimisgrupp")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateCustomerPostingGroup(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Receivables account"), Label("et", "Nõuete konto"), Reference(FinanceReadNames.PostingAccount)] string? ReceivablesAccount = null) : Command(CommandId);

/// <summary>Changes a customer posting group. Fields left null stay as they are; every change makes a new version.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The group code.</param>
/// <param name="Description">The new description, or null to keep it; must not be empty.</param>
/// <param name="ReceivablesAccount">The new receivables account, or null to keep it; must exist.</param>
[ContractName("posting.update-customer-group")]
[Label("en", "Change customer posting group")]
[Label("et", "Muuda kliendi konteerimisgruppi")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateCustomerPostingGroup(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood"), Reference(FinanceReadNames.CustomerPostingGroup)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Receivables account"), Label("et", "Nõuete konto"), Reference(FinanceReadNames.PostingAccount)] string? ReceivablesAccount = null) : Command(CommandId);

/// <summary>
/// Sets one row of the general posting setup: for documents of a business group (the customer's or
/// vendor's posting group) and lines of a product group (from the item or resource, or given on
/// the line), which account takes sales and which takes purchases. Creates the row or replaces it;
/// every change makes a new version. Accounts left null are not set up, so posting refuses with
/// <see cref="FinanceErrors.SetupMissingAccount"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="BusinessGroup">The business posting group code, e.g. <c>DOMESTIC</c>.</param>
/// <param name="ProductGroup">The product posting group code, e.g. <c>SERVICES</c>.</param>
/// <param name="SalesAccount">The revenue account for sales; must exist when given.</param>
/// <param name="PurchaseAccount">The expense account for purchases; must exist when given.</param>
[ContractName("posting.set-general-setup")]
[RequiresReason]
[Label("en", "Set general posting setup")]
[Label("et", "Määra üldine konteerimisseadistus")]
public sealed record SetGeneralPostingSetup(
    Guid CommandId,
    [Label("en", "Business posting group"), Label("et", "Äripartneri konteerimisgrupp"), Reference(FinanceReadNames.BusinessPostingGroup)] string BusinessGroup,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string ProductGroup,
    [Label("en", "Sales account"), Label("et", "Müügikonto"), Reference(FinanceReadNames.PostingAccount)] string? SalesAccount = null,
    [Label("en", "Purchase account"), Label("et", "Ostukonto"), Reference(FinanceReadNames.PostingAccount)] string? PurchaseAccount = null) : Command(CommandId);

/// <summary>
/// Creates a product posting group, e.g. <c>SERVICES</c>: the product side of the general posting setup,
/// with a description in the company's language that names revenue lines (e.g. "Teenused").
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique per company.</param>
/// <param name="Description">What the group is; required. Journal lines are named by it.</param>
/// <param name="DefaultTaxCategory">
/// The tax category a document line of this group gets when it names none (spec vat-from-item T1); must exist when
/// given. A party's VAT treatment may map it to another category (<see cref="TaxCategoryDefaults"/>).
/// </param>
[ContractName("posting.create-product-group")]
[Label("en", "Create product posting group")]
[Label("et", "Loo toote konteerimisgrupp")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateProductPostingGroup(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Default tax category"), Label("et", "Vaikimisi maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string? DefaultTaxCategory = null) : Command(CommandId);

/// <summary>Changes a product posting group. A null description keeps it; every change makes a new version.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The group code.</param>
/// <param name="Description">The new description, or null to keep it; must not be empty.</param>
/// <param name="DefaultTaxCategory">
/// The new default tax category (must exist): left out keeps it, an explicit null clears it (spec vat-from-item T2).
/// </param>
[ContractName("posting.update-product-group")]
[Label("en", "Change product posting group")]
[Label("et", "Muuda toote konteerimisgruppi")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateProductPostingGroup(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood"), Reference(FinanceReadNames.ProductGroup)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Default tax category"), Label("et", "Vaikimisi maksukategooria"), Reference(FinanceReadNames.TaxCategory)] Optional<string?>? DefaultTaxCategory = null) : Command(CommandId);

/// <summary>A product posting group was created (version 1).</summary>
/// <param name="Code">The group code.</param>
/// <param name="Description">The description.</param>
/// <param name="DefaultTaxCategory">The default tax category, or null (also on events stored before it existed).</param>
[ContractName("posting.product-group-created")]
[Label("et", "Toote konteerimisgrupp loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProductPostingGroupCreated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Default tax category"), Label("et", "Vaikimisi maksukategooria")] string? DefaultTaxCategory = null) : Event;

/// <summary>A product posting group changed; carries the whole new version.</summary>
/// <param name="Code">The group code.</param>
/// <param name="Version">The new version.</param>
/// <param name="Description">The description.</param>
/// <param name="DefaultTaxCategory">The default tax category, or null (also on events stored before it existed).</param>
[ContractName("posting.product-group-updated")]
[Label("et", "Toote konteerimisgrupp muudetud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProductPostingGroupUpdated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Default tax category"), Label("et", "Vaikimisi maksukategooria")] string? DefaultTaxCategory = null) : Event;

/// <summary>The state of a product posting group.</summary>
/// <param name="Code">The group code.</param>
/// <param name="Description">The description.</param>
/// <param name="Version">The version.</param>
/// <param name="DefaultTaxCategory">The default tax category of the group's lines, or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProductPostingGroupState(string Code, string Description, long Version, string? DefaultTaxCategory = null);

/// <summary>A customer posting group was created (version 1).</summary>
/// <param name="Code">The group code.</param>
/// <param name="Description">The description.</param>
/// <param name="ReceivablesAccount">The receivables account, or null.</param>
[ContractName("posting.customer-group-created")]
[Label("et", "Kliendi konteerimisgrupp loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CustomerPostingGroupCreated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Receivables account"), Label("et", "Nõuete konto")] string? ReceivablesAccount) : Event;

/// <summary>A customer posting group changed; carries the whole new version.</summary>
/// <param name="Code">The group code.</param>
/// <param name="Version">The new version.</param>
/// <param name="Description">The description.</param>
/// <param name="ReceivablesAccount">The receivables account, or null.</param>
[ContractName("posting.customer-group-updated")]
[Label("et", "Kliendi konteerimisgrupp muudetud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CustomerPostingGroupUpdated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Receivables account"), Label("et", "Nõuete konto")] string? ReceivablesAccount) : Event;

/// <summary>A general posting setup row was set; carries the whole new version.</summary>
/// <param name="BusinessGroup">The business posting group code.</param>
/// <param name="ProductGroup">The product posting group code.</param>
/// <param name="Version">1 for a new row, then one more per change.</param>
/// <param name="SalesAccount">The sales account, or null.</param>
/// <param name="PurchaseAccount">The purchase account, or null.</param>
[ContractName("posting.general-setup-set")]
[Label("et", "Üldine konteerimise seadistus määratud")]
public sealed record GeneralPostingSetupSet(
    [Label("en", "Business posting group"), Label("et", "Äripartneri konteerimisgrupp")] string BusinessGroup,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Sales account"), Label("et", "Müügikonto")] string? SalesAccount,
    [Label("en", "Purchase account"), Label("et", "Ostukonto")] string? PurchaseAccount) : Event;

/// <summary>The state of a customer posting group.</summary>
/// <param name="Code">The group code.</param>
/// <param name="Description">The description.</param>
/// <param name="ReceivablesAccount">The receivables account, or null when not set up.</param>
/// <param name="Version">The version.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CustomerPostingGroupState(string Code, string Description, string? ReceivablesAccount, long Version);

/// <summary>The state of a general posting setup row.</summary>
/// <param name="BusinessGroup">The business posting group code.</param>
/// <param name="ProductGroup">The product posting group code.</param>
/// <param name="SalesAccount">The sales account, or null when not set up.</param>
/// <param name="PurchaseAccount">The purchase account, or null when not set up.</param>
/// <param name="Version">The version.</param>
public sealed record GeneralPostingSetupState(string BusinessGroup, string ProductGroup, string? SalesAccount, string? PurchaseAccount, long Version);

/// <summary>The account a posting rule should use, or why it cannot be determined.</summary>
/// <param name="Account">The account number; null when <see cref="Error"/> is set.</param>
/// <param name="Error">The missing-setup error, with the command that fixes it; null when found.</param>
public sealed record AccountLookup(string? Account, TypedError? Error)
{
    /// <summary>True when an account was found.</summary>
    public bool Found => Error is null;
}

/// <summary>The product posting group a resource posting group maps to, or why the resource group could not be resolved.</summary>
/// <param name="ProductGroup">The product posting group code; null when the resource group has none or when <see cref="Error"/> is set.</param>
/// <param name="Error">The missing-setup error, with the command that fixes it; null when the resource group exists.</param>
public sealed record ProductGroupLookup(string? ProductGroup, TypedError? Error)
{
    /// <summary>True when the resource posting group exists (its <see cref="ProductGroup"/> may still be null).</summary>
    public bool Found => Error is null;
}

/// <summary>
/// The lookups posting handlers (sales, purchase) use to find accounts from setup. Each returns the
/// account, or a typed error that names what is missing and suggests the command that sets it up:
/// <list type="bullet">
/// <item><see cref="FinanceErrors.SetupMissingPostingGroup"/>, suggesting <c>posting.create-customer-group</c>;</item>
/// <item><see cref="FinanceErrors.SetupMissingPostingSetup"/>, suggesting <c>posting.set-general-setup</c>;</item>
/// <item><see cref="FinanceErrors.SetupMissingAccount"/>, suggesting the update command of the setup record;</item>
/// <item><see cref="FinanceErrors.AccountBlocked"/>, suggesting <c>account.update</c>.</item>
/// </list>
/// Pure; reads through the context.
/// </summary>
public static class PostingSetup
{
    /// <summary>The receivables account of a customer posting group.</summary>
    /// <param name="company">The company.</param>
    /// <param name="customerGroup">The customer's posting group code.</param>
    /// <param name="field">JSON path of the field the error should point at (e.g. <c>customerId</c>), or null.</param>
    /// <param name="reads">The read context.</param>
    public static AccountLookup ReceivablesAccount(CompanyId company, string customerGroup, string? field, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var group = Rules.IsCode(customerGroup) ? reads.Get<CustomerPostingGroupState>(FinanceStreams.CustomerPostingGroup(company, customerGroup)) : null;
        if (group is null)
        {
            return Missing(new TypedError(
                FinanceErrors.SetupMissingPostingGroup,
                $"Customer posting group '{customerGroup}' does not exist.",
                field,
                "customer-posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateCustomerPostingGroup>(), $"Create customer posting group {customerGroup} with a receivables account.")));
        }

        if (group.ReceivablesAccount is null)
        {
            return Missing(new TypedError(
                FinanceErrors.SetupMissingAccount,
                $"Customer posting group {group.Code} has no receivables account.",
                field,
                "receivables-account-set",
                new SuggestedCommand(Rules.Name<UpdateCustomerPostingGroup>(), $"Set the receivables account of customer posting group {group.Code}."),
                ErrorArgs.Of(("setup", group.Code))));
        }

        return Postable(company, group.ReceivablesAccount, field, reads);
    }

    /// <summary>
    /// The payables account of a vendor posting group: <see cref="FinanceErrors.SetupMissingPostingGroup"/>
    /// (suggesting <c>posting.create-vendor-group</c>) when the group does not exist,
    /// <see cref="FinanceErrors.SetupMissingAccount"/> (suggesting <c>posting.update-vendor-group</c>) when it
    /// has no payables account, and the account checks of a posting rule (<c>account.not-found</c>,
    /// <c>account.blocked</c>).
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="vendorGroup">The vendor's posting group code.</param>
    /// <param name="field">JSON path of the field the error should point at (e.g. <c>vendorId</c>), or null.</param>
    /// <param name="reads">The read context.</param>
    public static AccountLookup PayablesAccount(CompanyId company, string vendorGroup, string? field, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var group = Rules.IsCode(vendorGroup) ? reads.Get<VendorPostingGroupState>(FinanceStreams.VendorPostingGroup(company, vendorGroup)) : null;
        if (group is null)
        {
            return Missing(new TypedError(
                FinanceErrors.SetupMissingPostingGroup,
                $"Vendor posting group '{vendorGroup}' does not exist.",
                field,
                "vendor-posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateVendorPostingGroup>(), $"Create vendor posting group {vendorGroup} with a payables account.")));
        }

        if (group.PayablesAccount is null)
        {
            return Missing(new TypedError(
                FinanceErrors.SetupMissingAccount,
                $"Vendor posting group {group.Code} has no payables account.",
                field,
                "payables-account-set",
                new SuggestedCommand(Rules.Name<UpdateVendorPostingGroup>(), $"Set the payables account of vendor posting group {group.Code}."),
                ErrorArgs.Of(("setup", group.Code))));
        }

        return Postable(company, group.PayablesAccount, field, reads);
    }

    /// <summary>
    /// The cost account of a resource posting group: <see cref="FinanceErrors.SetupMissingPostingGroup"/>
    /// (suggesting <c>posting.create-resource-group</c>) when the group does not exist,
    /// <see cref="FinanceErrors.SetupMissingAccount"/> (suggesting <c>posting.update-resource-group</c>) when it
    /// has no cost account, and the account checks of a posting rule (<c>account.not-found</c>,
    /// <c>account.blocked</c>).
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="resourceGroup">The resource's posting group code.</param>
    /// <param name="field">JSON path of the field the error should point at, or null.</param>
    /// <param name="reads">The read context.</param>
    public static AccountLookup ResourceCostAccount(CompanyId company, string resourceGroup, string? field, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var group = Rules.IsCode(resourceGroup) ? reads.Get<ResourcePostingGroupState>(FinanceStreams.ResourcePostingGroup(company, resourceGroup)) : null;
        if (group is null)
        {
            return Missing(new TypedError(
                FinanceErrors.SetupMissingPostingGroup,
                $"Resource posting group '{resourceGroup}' does not exist.",
                field,
                "resource-posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateResourcePostingGroup>(), $"Create resource posting group {resourceGroup} with a cost account.")));
        }

        if (group.CostAccount is null)
        {
            return Missing(new TypedError(
                FinanceErrors.SetupMissingAccount,
                $"Resource posting group {group.Code} has no cost account.",
                field,
                "cost-account-set",
                new SuggestedCommand(Rules.Name<UpdateResourcePostingGroup>(), $"Set the cost account of resource posting group {group.Code}."),
                ErrorArgs.Of(("setup", group.Code))));
        }

        return Postable(company, group.CostAccount, field, reads);
    }

    /// <summary>
    /// The product posting group of a resource posting group: <see cref="FinanceErrors.SetupMissingPostingGroup"/>
    /// (suggesting <c>posting.create-resource-group</c>) when the resource posting group does not exist; otherwise
    /// its <see cref="ResourcePostingGroupState.ProductGroup"/> (which may be null when the group sets no override).
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="resourceGroup">The resource's posting group code.</param>
    /// <param name="field">JSON path of the field the error should point at, or null.</param>
    /// <param name="reads">The read context.</param>
    public static ProductGroupLookup ResourceProductGroup(CompanyId company, string resourceGroup, string? field, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var group = Rules.IsCode(resourceGroup) ? reads.Get<ResourcePostingGroupState>(FinanceStreams.ResourcePostingGroup(company, resourceGroup)) : null;
        return group is null
            ? new ProductGroupLookup(null, new TypedError(
                FinanceErrors.SetupMissingPostingGroup,
                $"Resource posting group '{resourceGroup}' does not exist.",
                field,
                "resource-posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateResourcePostingGroup>(), $"Create resource posting group {resourceGroup}.")))
            : new ProductGroupLookup(group.ProductGroup, null);
    }

    /// <summary>
    /// Checks an account a document line names itself (e.g. the expense account of a purchase line): it must
    /// exist (<see cref="FinanceErrors.AccountNotFound"/>, suggesting <c>account.create</c>), not be blocked
    /// (<see cref="FinanceErrors.AccountBlocked"/>) and allow direct posting
    /// (<see cref="FinanceErrors.AccountNoDirectPosting"/>), so a line can never post into a control account.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="account">The account number the line names.</param>
    /// <param name="field">JSON path of the line's account (e.g. <c>lines[0].account</c>), or null.</param>
    /// <param name="reads">The read context.</param>
    public static AccountLookup DirectPostingAccount(CompanyId company, string account, string? field, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var postable = Postable(company, account, field, reads);
        if (!postable.Found)
        {
            return postable;
        }

        var direct = reads.Use<AccountState, bool>(FinanceStreams.Account(company, account), s => s!.DirectPosting);
        return direct
            ? postable
            : Missing(new TypedError(
                FinanceErrors.AccountNoDirectPosting,
                $"Account {account} allows no direct posting: only posting rules post to it.",
                field,
                "account-direct-posting",
                new SuggestedCommand(Rules.Name<UpdateAccount>(), $"Pick an account that allows direct posting, or allow direct posting on account {account}.")));
    }

    /// <summary>
    /// The name of an account, which names the expense lines of a purchase document in the company's language
    /// (e.g. "Kaubad, materjal ja teenused"); the number itself when the account has no record.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="account">The account number.</param>
    /// <param name="reads">The read context.</param>
    public static string AccountName(CompanyId company, string account, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return Rules.IsCode(account)
            ? reads.Use<AccountState, string>(FinanceStreams.Account(company, account), s => s?.Name ?? account)
            : account;
    }

    /// <summary>The sales (revenue) account of a business group and product group.</summary>
    /// <param name="company">The company.</param>
    /// <param name="businessGroup">The business posting group code (the customer's posting group).</param>
    /// <param name="productGroup">The product posting group code of the line.</param>
    /// <param name="field">JSON path of the field the error should point at (e.g. <c>lines[0].productGroup</c>), or null.</param>
    /// <param name="reads">The read context.</param>
    public static AccountLookup SalesAccount(CompanyId company, string businessGroup, string productGroup, string? field, IReadContext reads) =>
        GeneralSetupAccount(company, businessGroup, productGroup, field, reads, sales: true);

    /// <summary>The purchase (expense) account of a business group and product group.</summary>
    /// <param name="company">The company.</param>
    /// <param name="businessGroup">The business posting group code (the vendor's posting group).</param>
    /// <param name="productGroup">The product posting group code of the line.</param>
    /// <param name="field">JSON path of the field the error should point at, or null.</param>
    /// <param name="reads">The read context.</param>
    public static AccountLookup PurchaseAccount(CompanyId company, string businessGroup, string productGroup, string? field, IReadContext reads) =>
        GeneralSetupAccount(company, businessGroup, productGroup, field, reads, sales: false);

    /// <summary>
    /// The description of a product posting group, which names revenue lines in the company's language
    /// (e.g. "Teenused"); the code itself when the group has no record or the code is malformed.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="productGroup">The product posting group code of a line.</param>
    /// <param name="reads">The read context.</param>
    public static string ProductGroupName(CompanyId company, string productGroup, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return Rules.IsCode(productGroup)
            ? reads.Use<ProductPostingGroupState, string>(FinanceStreams.ProductPostingGroup(company, productGroup), s => s?.Description ?? productGroup)
            : productGroup;
    }

    /// <summary>Checks that an account a posting rule found exists and is not blocked.</summary>
    internal static AccountLookup Postable(CompanyId company, string account, string? field, IReadContext reads)
    {
        var state = Rules.IsCode(account) ? reads.Get<AccountState>(FinanceStreams.Account(company, account)) : null;
        if (state is null)
        {
            return Missing(Rules.AccountNotFound(account, field));
        }

        return state.Blocked
            ? Missing(new TypedError(
                FinanceErrors.AccountBlocked,
                $"Account {account} is blocked.",
                field,
                "account-not-blocked",
                new SuggestedCommand(Rules.Name<UpdateAccount>(), $"Unblock account {account}, or change the setup to another account.")))
            : new AccountLookup(account, null);
    }

    private static AccountLookup GeneralSetupAccount(CompanyId company, string businessGroup, string productGroup, string? field, IReadContext reads, bool sales)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var row = Rules.IsCode(businessGroup) && Rules.IsCode(productGroup)
            ? reads.Get<GeneralPostingSetupState>(FinanceStreams.GeneralPostingSetup(company, businessGroup, productGroup))
            : null;
        var fix = new SuggestedCommand(
            Rules.Name<SetGeneralPostingSetup>(),
            $"Set the {(sales ? "sales" : "purchase")} account for business group {businessGroup} and product group {productGroup}.");
        if (row is null)
        {
            return Missing(new TypedError(
                FinanceErrors.SetupMissingPostingSetup,
                $"There is no general posting setup for business group '{businessGroup}' and product group '{productGroup}'.",
                field,
                "general-posting-setup-exists",
                fix,
                ErrorArgs.Of(("businessGroup", businessGroup), ("productGroup", productGroup))));
        }

        var account = sales ? row.SalesAccount : row.PurchaseAccount;
        return account is null
            ? Missing(new TypedError(
                FinanceErrors.SetupMissingAccount,
                $"The general posting setup for {businessGroup} × {productGroup} has no {(sales ? "sales" : "purchase")} account.",
                field,
                sales ? "sales-account-set" : "purchase-account-set",
                fix,
                ErrorArgs.Of(("setup", $"{businessGroup} × {productGroup}"))))
            : Postable(company, account, field, reads);
    }

    private static AccountLookup Missing(TypedError error) => new(null, error);
}
