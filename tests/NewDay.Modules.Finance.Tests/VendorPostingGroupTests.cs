using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec purchases P2, P3 (Slice 2, docs/specs/slice-2/purchases.md) and the vendor side of #58: vendor posting groups
/// are finance setup beside customer posting groups (codes, events, versions), and the lookups a purchase posting
/// handler uses - the payables account of a vendor's group, the account a document line names itself, and the account
/// name that labels an expense line - return the account or a typed error with the command that fixes the setup.
/// </summary>
public sealed class VendorPostingGroupTests
{
    /// <summary>Accounts 2100 (payables, no direct posting), 2110 (payables), 4000 and 4100 (expenses).</summary>
    private static Scenario WithAccounts(params IModule[] more) => WithCompany(more)
        .GivenExecuted(
            new CreateAccount(Id(), "2100", "Trade payables", AccountCategory.Liability, DirectPosting: false),
            new CreateAccount(Id(), "2110", "Other payables", AccountCategory.Liability),
            new CreateAccount(Id(), "4000", "Goods and services", AccountCategory.Expense),
            new CreateAccount(Id(), "4100", "Operating expenses", AccountCategory.Expense));

    private static CreateVendorPostingGroup Domestic(string? payables = "2100") => new(Id(), "DOMESTIC", "Domestic vendors", payables);

    private static StreamId Group(string code) => FinanceStreams.VendorPostingGroup(Company, code);

    // --- posting.create-vendor-group (P2) -----------------------------------------------------

    [Fact]
    public void P2_creating_a_vendor_posting_group_emits_it_at_version_1() =>
        WithAccounts()
            .When(Domestic())
            .ThenEvents(new VendorPostingGroupCreated("DOMESTIC", "Domestic vendors", "2100"))
            .ThenEventsIn(Group("DOMESTIC"), new VendorPostingGroupCreated("DOMESTIC", "Domestic vendors", "2100"))
            .ThenState(Group("DOMESTIC"), new VendorPostingGroupState("DOMESTIC", "Domestic vendors", "2100", 1));

    [Fact]
    public void The_stream_of_a_vendor_posting_group_is_keyed_by_company_and_code() =>
        Assert.Equal($"finance.vendor-posting-group/{Company.Value:D}:DOMESTIC", Group("DOMESTIC").ToString());

    [Fact]
    public void P2_a_vendor_posting_group_may_be_created_without_a_payables_account() =>
        WithAccounts()
            .When(Domestic(payables: null))
            .ThenState(Group("DOMESTIC"), new VendorPostingGroupState("DOMESTIC", "Domestic vendors", null, 1));

    [Fact]
    public void P2_a_vendor_group_and_a_customer_group_may_share_a_code_without_touching_each_other()
    {
        // [SCENARIO] The Estonian pack has DOMESTIC for both customers and vendors; they are separate records.
        var result = WithAccounts()
            .GivenExecuted(new CreateAccount(Id(), "1200", "Receivables", AccountCategory.Asset), new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic customers", "1200"))
            .When(Domestic())
            .ThenState(Group("DOMESTIC"), new VendorPostingGroupState("DOMESTIC", "Domestic vendors", "2100", 1))
            .ThenState(FinanceStreams.CustomerPostingGroup(Company, "DOMESTIC"), new CustomerPostingGroupState("DOMESTIC", "Domestic customers", "1200", 1));

        Assert.All(result.Executed.Events, e => Assert.Equal(FinanceStreams.VendorPostingGroupCategory, e.Stream.Category));
    }

    [Fact]
    public void P2_creating_an_existing_vendor_posting_group_is_refused_and_suggests_updating_it()
    {
        var result = WithAccounts()
            .GivenExecuted(Domestic())
            .When(Domestic(payables: "2110"))
            .ThenRefused("posting.group-duplicate", "code")
            .ThenState(Group("DOMESTIC"), new VendorPostingGroupState("DOMESTIC", "Domestic vendors", "2100", 1));

        Assert.Equal("posting.update-vendor-group", Error(result, "posting.group-duplicate").Suggestion?.Command);
    }

    [Fact]
    public void P2_a_payables_account_that_does_not_exist_is_refused_on_its_field() =>
        WithAccounts()
            .When(Domestic(payables: "9999"))
            .ThenRefused("account.not-found", "payablesAccount");

    [Theory]
    [InlineData("")]
    [InlineData("domestic")]
    [InlineData("DOM ESTIC")]
    public void P2_a_malformed_vendor_posting_group_code_is_refused(string code) =>
        WithAccounts()
            .When(new CreateVendorPostingGroup(Id(), code, "Domestic vendors", "2100"))
            .ThenRefused("posting.code-invalid", "code");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void P2_a_vendor_posting_group_needs_a_description(string description) =>
        WithAccounts()
            .When(new CreateVendorPostingGroup(Id(), "DOMESTIC", description, "2100"))
            .ThenRefused("posting.description-required", "description");

    [Fact]
    public void A_vendor_posting_group_needs_the_company() =>
        FinanceScenario()
            .When(Domestic())
            .ThenRefused("company.not-found");

    // --- posting.update-vendor-group (P3) -----------------------------------------------------

    [Fact]
    public void P3_an_update_emits_the_whole_new_version() =>
        WithAccounts()
            .GivenExecuted(Domestic())
            .When(new UpdateVendorPostingGroup(Id(), "DOMESTIC", PayablesAccount: "2110"))
            .ThenEvents(new VendorPostingGroupUpdated("DOMESTIC", 2, "Domestic vendors", "2110"))
            .ThenState(Group("DOMESTIC"), new VendorPostingGroupState("DOMESTIC", "Domestic vendors", "2110", 2));

    [Fact]
    public void P3_an_update_of_the_description_keeps_the_account() =>
        WithAccounts()
            .GivenExecuted(Domestic())
            .When(new UpdateVendorPostingGroup(Id(), "DOMESTIC", Description: "Kodumaised tarnijad"))
            .ThenEvents(new VendorPostingGroupUpdated("DOMESTIC", 2, "Kodumaised tarnijad", "2100"));

    [Fact]
    public void P3_an_update_that_changes_nothing_emits_nothing() =>
        WithAccounts()
            .GivenExecuted(Domestic())
            .When(new UpdateVendorPostingGroup(Id(), "DOMESTIC", Description: "Domestic vendors", PayablesAccount: "2100"))
            .ThenNoEvents()
            .ThenState(Group("DOMESTIC"), new VendorPostingGroupState("DOMESTIC", "Domestic vendors", "2100", 1));

    [Fact]
    public void P3_updating_a_group_that_does_not_exist_is_refused_suggesting_its_creation()
    {
        var result = WithAccounts()
            .When(new UpdateVendorPostingGroup(Id(), "DOMESTIC", Description: "Domestic"))
            .ThenRefused("posting.group-not-found", "code");

        Assert.Equal("posting.create-vendor-group", Error(result, "posting.group-not-found").Suggestion?.Command);
    }

    [Fact]
    public void P3_an_update_to_a_missing_account_is_refused() =>
        WithAccounts()
            .GivenExecuted(Domestic())
            .When(new UpdateVendorPostingGroup(Id(), "DOMESTIC", PayablesAccount: "9999"))
            .ThenRefused("account.not-found", "payablesAccount");

    [Fact]
    public void P3_an_update_cannot_empty_the_description() =>
        WithAccounts()
            .GivenExecuted(Domestic())
            .When(new UpdateVendorPostingGroup(Id(), "DOMESTIC", Description: " "))
            .ThenRefused("posting.description-required", "description");

    // --- PostingSetup.PayablesAccount ---------------------------------------------------------

    [Fact]
    public void The_payables_lookup_returns_the_group_account_even_though_it_allows_no_direct_posting() =>
        // A control account is exactly what a posting rule posts to.
        WithAccounts(new TestPayablesModule())
            .GivenExecuted(Domestic())
            .When(new LookupPayables(Id(), "DOMESTIC"))
            .ThenEvents(new PayablesFound("2100"));

    [Fact]
    public void The_payables_lookup_of_a_missing_group_suggests_creating_the_vendor_group() =>
        AssertRefused(
            WithAccounts(new TestPayablesModule()).When(new LookupPayables(Id(), "DOMESTIC")),
            "setup.missing-posting-group",
            TestPayablesModule.VendorField,
            "posting.create-vendor-group");

    [Fact]
    public void The_payables_lookup_does_not_take_a_customer_group_for_a_vendor_group() =>
        AssertRefused(
            WithAccounts(new TestPayablesModule())
                .GivenExecuted(new CreateAccount(Id(), "1200", "Receivables", AccountCategory.Asset), new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic customers", "1200"))
                .When(new LookupPayables(Id(), "DOMESTIC")),
            "setup.missing-posting-group",
            TestPayablesModule.VendorField,
            "posting.create-vendor-group");

    [Fact]
    public void The_payables_lookup_of_a_group_without_an_account_suggests_updating_the_vendor_group() =>
        // Spec P38.
        AssertRefused(
            WithAccounts(new TestPayablesModule()).GivenExecuted(Domestic(payables: null)).When(new LookupPayables(Id(), "DOMESTIC")),
            "setup.missing-account",
            TestPayablesModule.VendorField,
            "posting.update-vendor-group");

    [Fact]
    public void The_payables_lookup_refuses_a_blocked_account() =>
        AssertRefused(
            WithAccounts(new TestPayablesModule())
                .GivenExecuted(Domestic(), new UpdateAccount(Id(), "2100", Blocked: true))
                .When(new LookupPayables(Id(), "DOMESTIC")),
            "account.blocked",
            TestPayablesModule.VendorField,
            "account.update");

    [Theory]
    [InlineData("")]
    [InlineData("domestic")]
    public void The_payables_lookup_of_a_malformed_group_code_is_a_missing_group(string code) =>
        WithAccounts(new TestPayablesModule())
            .When(new LookupPayables(Id(), code))
            .ThenRefused("setup.missing-posting-group", TestPayablesModule.VendorField);

    // --- PostingSetup.DirectPostingAccount and AccountName ------------------------------------

    [Theory]
    [InlineData("4000")]
    [InlineData("2110")]
    public void A_line_may_name_an_account_that_allows_direct_posting(string account) =>
        WithAccounts(new TestPayablesModule())
            .When(new LookupLineAccount(Id(), account))
            .ThenEvents(new LineAccountFound(account));

    [Fact]
    public void A_line_naming_a_control_account_is_refused_with_account_no_direct_posting()
    {
        // [SCENARIO] Spec P36: posting rules post to 2100; a document line must not, or open items and the control
        // account drift apart.
        var result = WithAccounts(new TestPayablesModule())
            .When(new LookupLineAccount(Id(), "2100"))
            .ThenRefused(FinanceErrors.AccountNoDirectPosting, TestPayablesModule.LineField);

        Assert.Equal("account.no-direct-posting", FinanceErrors.AccountNoDirectPosting);
        Assert.Contains("2100", Error(result, FinanceErrors.AccountNoDirectPosting).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_naming_a_missing_account_is_refused_suggesting_its_creation() =>
        AssertRefused(
            WithAccounts(new TestPayablesModule()).When(new LookupLineAccount(Id(), "9999")),
            "account.not-found",
            TestPayablesModule.LineField,
            "account.create");

    [Theory]
    [InlineData("")]
    [InlineData("not a code")]
    public void A_line_naming_a_malformed_account_is_refused_as_not_found(string account) =>
        WithAccounts(new TestPayablesModule())
            .When(new LookupLineAccount(Id(), account))
            .ThenRefused("account.not-found", TestPayablesModule.LineField);

    [Fact]
    public void A_line_naming_a_blocked_account_is_refused() =>
        AssertRefused(
            WithAccounts(new TestPayablesModule())
                .GivenExecuted(new UpdateAccount(Id(), "4100", Blocked: true))
                .When(new LookupLineAccount(Id(), "4100")),
            "account.blocked",
            TestPayablesModule.LineField,
            "account.update");

    [Fact]
    public void An_account_allowed_direct_posting_again_is_found_again() =>
        WithAccounts(new TestPayablesModule())
            .GivenExecuted(new UpdateAccount(Id(), "2100", DirectPosting: true))
            .When(new LookupLineAccount(Id(), "2100"))
            .ThenEvents(new LineAccountFound("2100"));

    [Theory]
    [InlineData("4000", "Goods and services")]
    [InlineData("9999", "9999")]
    [InlineData("not a code", "not a code")]
    public void The_account_name_labels_an_expense_line_and_falls_back_to_the_number(string account, string name) =>
        WithAccounts(new TestPayablesModule())
            .When(new NameAccount(Id(), account))
            .ThenEvents(new AccountNamed(name));

    [Fact]
    public void The_account_name_follows_a_rename() =>
        WithAccounts(new TestPayablesModule())
            .GivenExecuted(new UpdateAccount(Id(), "4000", Name: "Kaubad, materjal ja teenused"))
            .When(new NameAccount(Id(), "4000"))
            .ThenEvents(new AccountNamed("Kaubad, materjal ja teenused"));

    private static void AssertRefused(ScenarioResult result, string code, string field, string suggestion)
    {
        result.ThenRefused(code, field);
        Assert.Equal(suggestion, Error(result, code).Suggestion?.Command);
    }
}

// A stand-in for the purchasing module: its handlers call the finance lookups exactly as a purchase posting handler will.

/// <summary>Looks up a vendor group's payables account (field <c>vendorId</c>).</summary>
[ContractName("testpay.lookup-payables")]
public sealed record LookupPayables(Guid CommandId, string VendorGroup) : Command(CommandId);

/// <summary>Checks the account a document line names (field <c>lines[0].account</c>).</summary>
[ContractName("testpay.lookup-line-account")]
public sealed record LookupLineAccount(Guid CommandId, string Account) : Command(CommandId);

/// <summary>Reads the name of an account.</summary>
[ContractName("testpay.name-account")]
public sealed record NameAccount(Guid CommandId, string Account) : Command(CommandId);

[ContractName("testpay.payables-found")]
public sealed record PayablesFound(string Account) : Event;

[ContractName("testpay.line-account-found")]
public sealed record LineAccountFound(string Account) : Event;

[ContractName("testpay.account-named")]
public sealed record AccountNamed(string Name) : Event;

public sealed record TestPayablesState(int Events);

public sealed class TestPayablesModule : IModule
{
    public const string DocCategory = "testpay.doc";

    /// <summary>The JSON path the module passes for a payables lookup.</summary>
    public const string VendorField = "vendorId";

    /// <summary>The JSON path the module passes for a line's account.</summary>
    public const string LineField = "lines[0].account";

    public string Name => "testpay";

    private static StreamId Doc(Guid commandId) => StreamId.For(DocCategory, commandId);

    public void Register(IModuleBuilder builder) => builder
        .Event<PayablesFound>()
        .Event<LineAccountFound>()
        .Event<AccountNamed>()
        .Projection<TestPayablesState>(DocCategory, (state, _) => new TestPayablesState((state?.Events ?? 0) + 1))
        .Handle<LookupPayables>((c, reads) =>
            Found(PostingSetup.PayablesAccount(reads.Context.Company, c.VendorGroup, VendorField, reads), a => Decision.Emit(Doc(c.CommandId), new PayablesFound(a))))
        .Handle<LookupLineAccount>((c, reads) =>
            Found(PostingSetup.DirectPostingAccount(reads.Context.Company, c.Account, LineField, reads), a => Decision.Emit(Doc(c.CommandId), new LineAccountFound(a))))
        .Handle<NameAccount>((c, reads) =>
            Decision.Emit(Doc(c.CommandId), new AccountNamed(PostingSetup.AccountName(reads.Context.Company, c.Account, reads))));

    private static Decision Found(AccountLookup lookup, Func<string, Decision> then) =>
        lookup.Error is { } error ? Decision.Refuse(error) : then(lookup.Account!);
}
