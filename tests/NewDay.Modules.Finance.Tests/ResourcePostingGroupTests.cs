using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.ChartOfAccountsGiven;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec posting-groups-setup §1 (PG1–PG9, #58): resource posting groups, lookups (<see cref="PostingSetup.ResourceCostAccount"/>,
/// <see cref="PostingSetup.ResourceProductGroup"/>), account-uses protection, setup packs, and read/UI surface.
/// </summary>
public sealed class ResourcePostingGroupTests
{
    private const string PackCode = "XX";

    private static Scenario WithSetup(params IModule[] more) => WithCompany(more)
        .GivenExecuted(
            NewAccount("5000", AccountCategory.Expense),
            NewAccount("5010", AccountCategory.Expense),
            new CreateProductPostingGroup(Id(), "SERVICES", "Services"),
            new CreateProductPostingGroup(Id(), "DEVELOPMENT", "Development"));

    // --- PG1–PG4: create & update -----------------------------------------------------------------------------------

    [Fact]
    public void PG1_creating_a_resource_posting_group_emits_version_1_with_product_group_and_cost_account() =>
        WithSetup()
            .When(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", "SERVICES", "5000"))
            .ThenEventsIn(
                FinanceStreams.ResourcePostingGroup(Company, "CONSULTING"),
                new ResourcePostingGroupCreated("CONSULTING", "Consultants", "SERVICES", "5000"))
            .ThenState(
                FinanceStreams.ResourcePostingGroup(Company, "CONSULTING"),
                new ResourcePostingGroupState("CONSULTING", "Consultants", "SERVICES", "5000", 1));

    [Fact]
    public void PG2_a_resource_posting_group_may_be_created_without_product_group_or_cost_account() =>
        WithSetup()
            .When(new CreateResourcePostingGroup(Id(), "GENERIC", "General resources"))
            .ThenEvents(new ResourcePostingGroupCreated("GENERIC", "General resources", null, null))
            .ThenState(
                FinanceStreams.ResourcePostingGroup(Company, "GENERIC"),
                new ResourcePostingGroupState("GENERIC", "General resources", null, null, 1));

    [Theory]
    [InlineData("")]
    [InlineData("consulting")]
    [InlineData("CON SULTING")]
    public void PG3_a_malformed_resource_posting_group_code_is_refused(string code) =>
        WithSetup()
            .When(new CreateResourcePostingGroup(Id(), code, "Consultants"))
            .ThenRefused(FinanceErrors.PostingCodeInvalid, "code");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void PG3_a_resource_posting_group_needs_a_description(string description) =>
        WithSetup()
            .When(new CreateResourcePostingGroup(Id(), "CONSULTING", description))
            .ThenRefused(FinanceErrors.PostingDescriptionRequired, "description");

    [Fact]
    public void PG3_creating_with_an_unknown_product_group_or_cost_account_is_refused_with_suggestions()
    {
        var result = WithSetup()
            .When(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", "NOSUCH", "9999"))
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "productGroup")
            .ThenRefused(FinanceErrors.AccountNotFound, "costAccount");

        Assert.Equal("posting.create-product-group", Error(result, FinanceErrors.PostingGroupNotFound).Suggestion?.Command);
        Assert.Equal("account.create", Error(result, FinanceErrors.AccountNotFound).Suggestion?.Command);
    }

    [Fact]
    public void PG3_creating_a_duplicate_resource_posting_group_suggests_updating_it()
    {
        var result = WithSetup()
            .GivenExecuted(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", "SERVICES", "5000"))
            .When(new CreateResourcePostingGroup(Id(), "CONSULTING", "Again"))
            .ThenRefused(FinanceErrors.PostingGroupDuplicate, "code");

        Assert.Equal("posting.update-resource-group", Error(result, FinanceErrors.PostingGroupDuplicate).Suggestion?.Command);
    }

    [Fact]
    public void PG4_updating_keeps_omitted_fields_clears_explicit_null_product_group_and_skips_no_ops()
    {
        WithSetup()
            .GivenExecuted(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", "SERVICES", "5000"))
            .When(new UpdateResourcePostingGroup(Id(), "CONSULTING", Description: "Senior consultants"))
            .ThenEvents(new ResourcePostingGroupUpdated("CONSULTING", 2, "Senior consultants", "SERVICES", "5000"));

        WithSetup()
            .GivenExecuted(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", "SERVICES", "5000"))
            .When(new UpdateResourcePostingGroup(Id(), "CONSULTING", ProductGroup: Optional.Of((string?)null)))
            .ThenEvents(new ResourcePostingGroupUpdated("CONSULTING", 2, "Consultants", null, "5000"));

        WithSetup()
            .GivenExecuted(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", "SERVICES", "5000"))
            .When(new UpdateResourcePostingGroup(Id(), "CONSULTING", ProductGroup: Optional.Of("DEVELOPMENT"), CostAccount: "5010"))
            .ThenEvents(new ResourcePostingGroupUpdated("CONSULTING", 2, "Consultants", "DEVELOPMENT", "5010"));

        WithSetup()
            .GivenExecuted(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", "SERVICES", "5000"))
            .When(new UpdateResourcePostingGroup(Id(), "CONSULTING", "Consultants", Optional.Of("SERVICES"), "5000"))
            .ThenNoEvents();

        var missing = WithSetup()
            .When(new UpdateResourcePostingGroup(Id(), "NOSUCH", Description: "Updated"))
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "code");
        Assert.Equal("posting.create-resource-group", Error(missing, FinanceErrors.PostingGroupNotFound).Suggestion?.Command);
    }

    // --- PG5: account.uses protection -------------------------------------------------------------------------------

    [Fact]
    public async Task PG5_resource_cost_account_respects_and_publishes_account_uses()
    {
        var protectedAccount = new AccountUse("1500", "inventory", "inventory", NoDirectPosting: true);

        WithSetup(new ProtectingModule(protectedAccount))
            .GivenExecuted(NewAccount("1500", AccountCategory.Asset))
            .When(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", CostAccount: "1500"))
            .ThenRefused(FinanceErrors.AccountInUse, "costAccount");

        WithSetup(new ProtectingModule(protectedAccount))
            .GivenExecuted(
                NewAccount("1500", AccountCategory.Asset),
                new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", CostAccount: "5000"))
            .When(new UpdateResourcePostingGroup(Id(), "CONSULTING", CostAccount: "1500"))
            .ThenRefused(FinanceErrors.AccountInUse, "costAccount");

        var created = WithSetup()
            .When(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", "SERVICES", "5000"));
        var uses = await created.Kernel.ReadCommittedAsync(
            TestContexts.Default,
            r => r.Provide(FinanceSlots.AccountUses, Company),
            TestContext.Current.CancellationToken);
        Assert.Contains(uses, u => (u.Account, u.Use, u.Owner) == ("5000", "resource-cost", FinanceModule.ModuleName));
    }

    // --- PG6 & PG7: PostingSetup lookups ----------------------------------------------------------------------------

    [Fact]
    public void PG6_resource_cost_account_lookup_returns_account_or_typed_error_with_fix()
    {
        WithSetup(new ResourceLookupModule())
            .GivenExecuted(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", CostAccount: "5000"))
            .When(new LookupResourceCost(Id(), "CONSULTING"))
            .ThenEvents(new ResourceLookedUp("5000"));

        var missingGroup = WithSetup(new ResourceLookupModule())
            .When(new LookupResourceCost(Id(), "CONSULTING"))
            .ThenRefused(FinanceErrors.SetupMissingPostingGroup, "resourceGroup");
        Assert.Equal("posting.create-resource-group", Error(missingGroup, FinanceErrors.SetupMissingPostingGroup).Suggestion?.Command);

        var missingAccount = WithSetup(new ResourceLookupModule())
            .GivenExecuted(new CreateResourcePostingGroup(Id(), "EMPTY", "No cost account"))
            .When(new LookupResourceCost(Id(), "EMPTY"))
            .ThenRefused(FinanceErrors.SetupMissingAccount, "resourceGroup");
        Assert.Equal("posting.update-resource-group", Error(missingAccount, FinanceErrors.SetupMissingAccount).Suggestion?.Command);

        var blocked = WithSetup(new ResourceLookupModule())
            .GivenExecuted(
                new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", CostAccount: "5000"),
                new UpdateAccount(Id(), "5000", Blocked: true))
            .When(new LookupResourceCost(Id(), "CONSULTING"))
            .ThenRefused(FinanceErrors.AccountBlocked, "resourceGroup");
        Assert.Equal("account.update", Error(blocked, FinanceErrors.AccountBlocked).Suggestion?.Command);
    }

    [Fact]
    public void PG7_resource_product_group_lookup_returns_group_null_or_missing_group_error()
    {
        WithSetup(new ResourceLookupModule())
            .GivenExecuted(new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", "SERVICES"))
            .When(new LookupResourceProduct(Id(), "CONSULTING"))
            .ThenEvents(new ResourceLookedUp("SERVICES"));

        WithSetup(new ResourceLookupModule())
            .GivenExecuted(new CreateResourcePostingGroup(Id(), "GENERIC", "General"))
            .When(new LookupResourceProduct(Id(), "GENERIC"))
            .ThenEvents(new ResourceLookedUp(null));

        var missing = WithSetup(new ResourceLookupModule())
            .When(new LookupResourceProduct(Id(), "NOSUCH"))
            .ThenRefused(FinanceErrors.SetupMissingPostingGroup, "resourceGroup");
        Assert.Equal("posting.create-resource-group", Error(missing, FinanceErrors.SetupMissingPostingGroup).Suggestion?.Command);
    }

    // --- PG8: SetupPackBuilder --------------------------------------------------------------------------------------

    [Fact]
    public void PG8_setup_pack_creates_resource_posting_group_and_skips_existing_ones()
    {
        var pack = new SetupPackBuilder(PackCode, 1, Country)
            .Account("5000", "Direct labour", AccountCategory.Expense)
            .ProductPostingGroup("SERVICES", "Services")
            .ResourcePostingGroup("CONSULTING", "Consultants", "SERVICES", "5000")
            .ResourcePostingGroup("DEV", "Developers", "SERVICES", "5000")
            .Build();

        Assert.Contains(pack.Steps, s => s.Key == "resource-posting-group:CONSULTING" && s.Kind == PackStepKind.Additive);

        var applied = WithCompany(new TestPackModule(pack))
            .GivenExecuted(
                NewAccount("5000", AccountCategory.Expense),
                new CreateProductPostingGroup(Id(), "SERVICES", "Services"),
                new CreateResourcePostingGroup(Id(), "CONSULTING", "Our custom consultants"))
            .When(new ApplyCountryPack(Id(), PackCode));

        applied
            .ThenState(FinanceStreams.ResourcePostingGroup(Company, "CONSULTING"), new ResourcePostingGroupState("CONSULTING", "Our custom consultants", null, null, 1))
            .ThenState(FinanceStreams.ResourcePostingGroup(Company, "DEV"), new ResourcePostingGroupState("DEV", "Developers", "SERVICES", "5000", 1));
    }

    // --- PG9: Read surface, lookup, Setup grid ----------------------------------------------------------------------

    [Fact]
    public async Task PG9_resource_posting_groups_are_listed_opened_looked_up_and_shown_in_setup_grid()
    {
        var kernel = NewKernel();
        Given(
            kernel,
            NewAccount("5000", AccountCategory.Expense),
            new CreateProductPostingGroup(Id(), "SERVICES", "Services"),
            new CreateResourcePostingGroup(Id(), "SUBCONTRACTOR", "Subcontractors", "SERVICES", "5000"),
            new CreateResourcePostingGroup(Id(), "CONSULTING", "Consultants", "SERVICES", null));
        Given(kernel, Other, new CreateResourcePostingGroup(Id(), "OTHER", "Other company"));

        var rows = await PagedReadProbe.AllAsync<ResourcePostingGroupRow>(kernel, FinanceReadNames.ResourcePostingGroupList, null, QueryDefinition.DefaultLimit, Ct);
        Assert.Equal(
            [
                new ResourcePostingGroupRow("CONSULTING", "CONSULTING", "Consultants", "SERVICES", null, null),
                new ResourcePostingGroupRow("SUBCONTRACTOR", "SUBCONTRACTOR", "Subcontractors", "SERVICES", "5000", "Account 5000"),
            ],
            rows);

        var record = await Record(kernel, FinanceReadNames.ResourcePostingGroup).Read(Scope(kernel), "SUBCONTRACTOR", Ct);
        Assert.NotNull(record);
        Assert.Equal(new ResourcePostingGroupRow("SUBCONTRACTOR", "SUBCONTRACTOR", "Subcontractors", "SERVICES", "5000", "Account 5000"), record.Values);
        Assert.Equal(FinanceStreams.ResourcePostingGroupCategory, record.Stream.Category);
        Assert.True(Record(kernel, FinanceReadNames.ResourcePostingGroup).History);
        var edit = Assert.Single(Record(kernel, FinanceReadNames.ResourcePostingGroup).Actions, a => a.Command == "posting.update-resource-group");
        Assert.Equal(("$self", "description", "productGroup", "costAccount"), (edit.Prefill["code"], edit.Prefill["description"], edit.Prefill["productGroup"], edit.Prefill["costAccount"]));

        Assert.Null(await Record(kernel, FinanceReadNames.ResourcePostingGroup).Read(Scope(kernel), "OTHER", Ct));

        var options = await Lookup(kernel, FinanceReadNames.ResourcePostingGroup).Search(Scope(kernel), "", LookupDefinition.DefaultLimit, Ct);
        Assert.Equal(["CONSULTING", "SUBCONTRACTOR"], options.Select(o => o.Id).ToArray());

        var view = kernel.Catalog.Views
            .Select(v => JsonElement.Parse(v))
            .Single(v => v.GetProperty("id").GetString() == FinanceReadNames.ResourcePostingGroupList);
        Assert.Equal("grid", view.GetProperty("kind").GetString());
        Assert.Equal("setup", view.GetProperty("section").GetProperty("id").GetString());
        Assert.Equal("setup.admin", view.GetProperty("scope").GetString());
        Assert.Equal(35, view.GetProperty("navOrder").GetInt32());
    }

    // --- Test helper modules ----------------------------------------------------------------------------------------

    private sealed class ProtectingModule(AccountUse use) : IModule
    {
        public string Name => "test-protect";

        public void Register(IModuleBuilder builder) =>
            builder.Provide(FinanceSlots.AccountUses, new FixedProvider(use));

        private sealed class FixedProvider(AccountUse use) : IChainedProvider<CompanyId, IReadOnlyList<AccountUse>>
        {
            public IReadOnlyList<AccountUse> Provide(CompanyId request, IReadOnlyList<AccountUse> previous, IReadContext reads) =>
                [.. previous, use];
        }
    }

    [ContractName("test.lookup-resource-cost")]
    private sealed record LookupResourceCost(Guid CommandId, string Group) : Command(CommandId);

    [ContractName("test.lookup-resource-product")]
    private sealed record LookupResourceProduct(Guid CommandId, string Group) : Command(CommandId);

    [ContractName("test.resource-looked-up")]
    private sealed record ResourceLookedUp(string? Value) : Event;

    private sealed class ResourceLookupModule : IModule
    {
        public string Name => "test-resource-lookup";

        public void Register(IModuleBuilder builder) => builder
            .Event<ResourceLookedUp>()
            .Projection<string>("test.lookup", (state, e) => e is ResourceLookedUp l ? l.Value ?? "" : state)
            .Handle<LookupResourceCost>((c, reads) =>
            {
                var lookup = PostingSetup.ResourceCostAccount(reads.Context.Company, c.Group, "resourceGroup", reads);
                return lookup.Found
                    ? Decision.Emit(StreamId.For("test.lookup", c.CommandId), new ResourceLookedUp(lookup.Account))
                    : Decision.Refuse(lookup.Error!);
            })
            .Handle<LookupResourceProduct>((c, reads) =>
            {
                var lookup = PostingSetup.ResourceProductGroup(reads.Context.Company, c.Group, "resourceGroup", reads);
                return lookup.Found
                    ? Decision.Emit(StreamId.For("test.lookup", c.CommandId), new ResourceLookedUp(lookup.ProductGroup))
                    : Decision.Refuse(lookup.Error!);
            });
    }
}
