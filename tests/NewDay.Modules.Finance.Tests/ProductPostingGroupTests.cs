using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>Names the product group of a line the way a posting handler does (<see cref="PostingSetup.ProductGroupName"/>).</summary>
[ContractName("testname.product-group")]
public sealed record NameProductGroup(Guid CommandId, string ProductGroup) : Command(CommandId);

[ContractName("testname.product-group-named")]
public sealed record ProductGroupNamed(string Name) : Event;

public sealed record ProductGroupNameState(string Name);

/// <summary>A stand-in for a posting module that turns <see cref="PostingSetup.ProductGroupName"/>'s answer into an event.</summary>
public sealed class ProductGroupNameModule : IModule
{
    public const string DocCategory = "testname.doc";

    public string Name => "testname";

    public static StreamId Doc(Guid commandId) => StreamId.For(DocCategory, commandId);

    public void Register(IModuleBuilder builder) => builder
        .Event<ProductGroupNamed>()
        .Projection<ProductGroupNameState>(DocCategory, (_, e) => e is ProductGroupNamed n ? new ProductGroupNameState(n.Name) : null)
        .Handle<NameProductGroup>((c, reads) =>
            Decision.Emit(Doc(c.CommandId), new ProductGroupNamed(PostingSetup.ProductGroupName(reads.Context.Company, c.ProductGroup, reads))));
}

/// <summary>
/// ADR 0009 item 5: product posting groups become master data with a code and a description, exactly like
/// customer posting groups (events, versions, the same error codes), so a revenue journal line can be named
/// by what was sold ("SI-1 Teenused") in the company's language. The general posting setup does not require
/// the group to exist, so companies set up before this keep working and their codes name themselves.
/// </summary>
public sealed class ProductPostingGroupTests
{
    private const string PackCode = "XP";

    private static CreateProductPostingGroup Services(string description = "Services") => new(Id(), "SERVICES", description);

    private static StreamId ServicesStream => FinanceStreams.ProductPostingGroup(Company, "SERVICES");

    // --- posting.create-product-group ---------------------------------------------------------

    [Fact]
    public void Creating_a_product_posting_group_emits_it_at_version_1()
    {
        // [SCENARIO] ADR 0009 item 5: the group is versioned master data on its own stream, like a customer
        // posting group; version 1 is the create.
        WithCompany()
            .When(Services())
            .ThenEventsIn(ServicesStream, new ProductPostingGroupCreated("SERVICES", "Services"))
            .ThenState(ServicesStream, new ProductPostingGroupState("SERVICES", "Services", 1));
    }

    [Fact]
    public void The_product_posting_group_stream_is_in_its_own_category_per_company_and_code()
    {
        // [SCENARIO] The read surface lists the groups of a company by category and company prefix; two codes
        // or two companies must never share a stream.
        var other = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2"));

        Assert.Equal("finance.product-posting-group", FinanceStreams.ProductPostingGroupCategory);
        Assert.Equal(FinanceStreams.ProductPostingGroupCategory, ServicesStream.Category);
        Assert.NotEqual(ServicesStream, FinanceStreams.ProductPostingGroup(Company, "GOODS"));
        Assert.NotEqual(ServicesStream, FinanceStreams.ProductPostingGroup(other, "SERVICES"));
        Assert.NotEqual(ServicesStream, FinanceStreams.CustomerPostingGroup(Company, "SERVICES"));
    }

    [Fact]
    public void Creating_a_product_posting_group_needs_the_company_to_exist_first()
    {
        // [SCENARIO] Setup without a company has nowhere to belong; the caller is told to create the company.
        var result = FinanceScenario()
            .When(Services())
            .ThenRefused(FinanceErrors.CompanyNotFound);

        Assert.Equal("company.create", Error(result, FinanceErrors.CompanyNotFound).Suggestion?.Command);
    }

    [Theory]
    [InlineData("")]
    [InlineData("services")]
    [InlineData("SER VICES")]
    public void A_malformed_product_posting_group_code_is_refused(string code) =>
        // [SCENARIO] The code is part of a stream key and of every posting setup row; the same code rule as
        // customer posting groups applies.
        WithCompany()
            .When(new CreateProductPostingGroup(Id(), code, "Services"))
            .ThenRefused(FinanceErrors.PostingCodeInvalid, "code");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_product_posting_group_needs_a_description(string description) =>
        // [SCENARIO] The description is what a revenue journal line prints; a blank one would leave the line
        // reading "SI-1 " with nothing after the number.
        WithCompany()
            .When(Services(description))
            .ThenRefused(FinanceErrors.PostingDescriptionRequired, "description");

    [Fact]
    public void Creating_an_existing_product_posting_group_is_refused_and_suggests_updating_it()
    {
        // [SCENARIO] Create never overwrites: the caller is pointed at the update command.
        var result = WithCompany()
            .GivenExecuted(Services())
            .When(Services("Other services"))
            .ThenRefused(FinanceErrors.PostingGroupDuplicate, "code");

        Assert.Equal("posting.update-product-group", Error(result, FinanceErrors.PostingGroupDuplicate).Suggestion?.Command);
        result.ThenState(ServicesStream, new ProductPostingGroupState("SERVICES", "Services", 1));
    }

    // --- posting.update-product-group ---------------------------------------------------------

    [Fact]
    public void Changing_the_description_emits_the_next_version()
    {
        // [SCENARIO] ADR 0009 item 5: a change is a new version (previous + 1) carrying the whole new state.
        WithCompany()
            .GivenExecuted(Services())
            .When(new UpdateProductPostingGroup(Id(), "SERVICES", "Consulting"))
            .ThenEvents(new ProductPostingGroupUpdated("SERVICES", 2, "Consulting"))
            .ThenState(ServicesStream, new ProductPostingGroupState("SERVICES", "Consulting", 2));
    }

    [Fact]
    public void A_second_change_is_version_3()
    {
        WithCompany()
            .GivenExecuted(Services(), new UpdateProductPostingGroup(Id(), "SERVICES", "Consulting"))
            .When(new UpdateProductPostingGroup(Id(), "SERVICES", "Advisory"))
            .ThenEvents(new ProductPostingGroupUpdated("SERVICES", 3, "Advisory"))
            .ThenState(ServicesStream, new ProductPostingGroupState("SERVICES", "Advisory", 3));
    }

    [Theory]
    [InlineData("Services")]
    [InlineData(null)]
    public void An_update_that_changes_nothing_is_accepted_and_emits_nothing(string? description) =>
        // [SCENARIO] Null keeps the description, and the same description is no change: no event, no new version.
        WithCompany()
            .GivenExecuted(Services())
            .When(new UpdateProductPostingGroup(Id(), "SERVICES", description))
            .ThenNoEvents()
            .ThenState(ServicesStream, new ProductPostingGroupState("SERVICES", "Services", 1));

    [Fact]
    public void Updating_a_missing_product_posting_group_is_refused_and_suggests_creating_it()
    {
        var result = WithCompany()
            .When(new UpdateProductPostingGroup(Id(), "SERVICES", "Services"))
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "code");

        Assert.Equal("posting.create-product-group", Error(result, FinanceErrors.PostingGroupNotFound).Suggestion?.Command);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void An_update_cannot_empty_the_description(string description) =>
        WithCompany()
            .GivenExecuted(Services())
            .When(new UpdateProductPostingGroup(Id(), "SERVICES", description))
            .ThenRefused(FinanceErrors.PostingDescriptionRequired, "description");

    [Fact]
    public void A_customer_posting_group_and_a_product_posting_group_may_share_a_code()
    {
        // [SCENARIO] They are different master data on different streams; a product group named like a customer
        // group is not a duplicate.
        WithCompany()
            .GivenExecuted(new CreateCustomerPostingGroup(Id(), "SERVICES", "Service customers"))
            .When(Services())
            .ThenState(ServicesStream, new ProductPostingGroupState("SERVICES", "Services", 1));
    }

    // --- labels -------------------------------------------------------------------------------

    [Theory]
    [InlineData(typeof(CreateProductPostingGroup), "posting.create-product-group", "Create product posting group", "Loo toote konteerimisgrupp")]
    [InlineData(typeof(UpdateProductPostingGroup), "posting.update-product-group", "Change product posting group", "Muuda toote konteerimisgruppi")]
    public void The_product_posting_group_commands_have_their_agreed_names_and_titles(Type command, string contract, string english, string estonian)
    {
        // [SCENARIO] The contract names are what agents, scopes (posting.* -> setup.admin) and the web app use;
        // the titles are the ones agreed for the forms in both shipped languages.
        var labels = command.GetCustomAttributes<LabelAttribute>(inherit: false).ToArray();

        Assert.Equal(contract, ContractNameAttribute.Of(command));
        Assert.Equal(english, Assert.Single(labels, l => l.Language == "en").Text);
        Assert.Equal(estonian, Assert.Single(labels, l => l.Language == "et").Text);
    }

    // --- PostingSetup.ProductGroupName ----------------------------------------------------------

    [Fact]
    public void The_product_group_name_is_the_groups_description()
    {
        // [SCENARIO] ADR 0009 item 4: a revenue line is named by the group's description, the company's own text.
        WithCompany(new ProductGroupNameModule())
            .GivenExecuted(Services("Teenused"))
            .When(new NameProductGroup(Id(), "SERVICES"))
            .ThenEvents(new ProductGroupNamed("Teenused"));
    }

    [Fact]
    public void The_product_group_name_follows_the_latest_description()
    {
        // [SCENARIO] A posting made after a rename prints the new description; posted entries keep theirs.
        WithCompany(new ProductGroupNameModule())
            .GivenExecuted(Services("Teenused"), new UpdateProductPostingGroup(Id(), "SERVICES", "Konsultatsioon"))
            .When(new NameProductGroup(Id(), "SERVICES"))
            .ThenEvents(new ProductGroupNamed("Konsultatsioon"));
    }

    [Fact]
    public void A_product_group_without_a_record_is_named_by_its_code()
    {
        // [SCENARIO] ADR 0009 item 5: companies set up before product groups were master data have only codes in
        // the general posting setup; their revenue lines read "SI-1 SERVICES" until the group is created.
        WithCompany(new ProductGroupNameModule())
            .GivenExecuted(NewAccount("3000", AccountCategory.Income))
            .Given(FinanceStreams.GeneralPostingSetup(Company, "DOMESTIC", "SERVICES"), new GeneralPostingSetupSet("DOMESTIC", "SERVICES", 1, "3000", null))
            .When(new NameProductGroup(Id(), "SERVICES"))
            .ThenEvents(new ProductGroupNamed("SERVICES"));
    }

    [Theory]
    [InlineData("services")]
    [InlineData("NOT A CODE!")]
    [InlineData("")]
    public void A_malformed_product_group_code_is_named_by_itself_and_never_throws(string code) =>
        // [SCENARIO] The lookup runs inside posting handlers on caller input; a code that cannot be a stream key
        // must give back the text, not crash the handler (the posting setup lookup refuses it separately).
        WithCompany(new ProductGroupNameModule())
            .When(new NameProductGroup(Id(), code))
            .ThenEvents(new ProductGroupNamed(code));

    [Fact]
    public void Another_companys_group_does_not_name_this_companys_lines()
    {
        // [SCENARIO] Setup is per company: a description created in another company must not leak into this
        // company's journal lines.
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };
        var kernel = new InMemoryKernel([new FinanceModule(), new MadeUpCountries(), new ProductGroupNameModule()]);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(NewCompany())).Committed);
        Assert.True(kernel.Execute(other, CommandPlan.Of(new CreateCompany(Id(), other.Company.Value, "Other Ltd", "87654321", "EUR", Country, new DateOnly(2026, 1, 1)))).Committed);
        Assert.True(kernel.Execute(other, CommandPlan.Of(Services("Other company's services"))).Committed);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(new NameProductGroup(Id(), "SERVICES")));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(new ProductGroupNamed("SERVICES"), Assert.Single(result.Events).Event);
    }

    // --- SetupPackBuilder.ProductPostingGroup -----------------------------------------------------

    [Fact]
    public void The_pack_builder_adds_a_product_posting_group_step_with_a_stable_key()
    {
        // [SCENARIO] The key is the record's identity across pack versions: a later version finds the same key
        // and skips it, and the step's command id derives from it.
        var stepId = new Guid("11111111-2222-3333-4444-555555555555");

        var pack = new SetupPackBuilder(PackCode, 1, Country).ProductPostingGroup("SERVICES", "Services").Build();

        var step = Assert.Single(pack.Steps);
        Assert.Equal("product-posting-group:SERVICES", step.Key);
        Assert.Equal(Json(new CreateProductPostingGroup(stepId, "SERVICES", "Services")), Json(step.Create(stepId)));
    }

    [Fact]
    public void A_pack_creates_its_product_posting_groups()
    {
        var pack = new SetupPackBuilder(PackCode, 1, Country)
            .ProductPostingGroup("SERVICES", "Services")
            .ProductPostingGroup("GOODS", "Goods")
            .Build();

        WithCompany(new TestPackModule(pack))
            .When(new ApplyCountryPack(Id(), PackCode))
            .ThenState(ServicesStream, new ProductPostingGroupState("SERVICES", "Services", 1))
            .ThenState(FinanceStreams.ProductPostingGroup(Company, "GOODS"), new ProductPostingGroupState("GOODS", "Goods", 1));
    }

    [Fact]
    public void A_product_posting_group_the_company_already_has_is_skipped_and_kept()
    {
        // [SCENARIO] Merge, not overwrite: the tenant's own description of SERVICES stays as they wrote it, and
        // the pack's other group is still created.
        var pack = new SetupPackBuilder(PackCode, 1, Country)
            .ProductPostingGroup("SERVICES", "Services")
            .ProductPostingGroup("GOODS", "Goods")
            .Build();

        var result = WithCompany(new TestPackModule(pack))
            .GivenExecuted(Services("Our consulting"))
            .When(new ApplyCountryPack(Id(), PackCode));

        Assert.DoesNotContain(result.Simulated.Steps, s => s.Command is CreateProductPostingGroup { Code: "SERVICES" });
        Assert.Single(result.Simulated.Steps, s => s.Command is CreateProductPostingGroup { Code: "GOODS" });
        result
            .ThenState(ServicesStream, new ProductPostingGroupState("SERVICES", "Our consulting", 1))
            .ThenState(FinanceStreams.ProductPostingGroup(Company, "GOODS"), new ProductPostingGroupState("GOODS", "Goods", 1));
    }

    // --- the product-posting-group lookup ---------------------------------------------------------

    [Fact]
    public async Task The_lookup_shows_each_groups_description_and_still_lists_codes_only_in_the_posting_setup()
    {
        // [SCENARIO] ADR 0009 item 5: the lookup offers id = label = code with the description as detail. A code
        // used only in the general posting setup (no record, set up before groups were master data) is still
        // offered, without a detail; a group with a record but no setup row yet is offered too.
        var result = WithCompany()
            .GivenExecuted(
                NewAccount("3000", AccountCategory.Income),
                new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic"),
                Services(),
                new CreateProductPostingGroup(Id(), "GOODS", "Goods"))
            .Given(FinanceStreams.GeneralPostingSetup(Company, "DOMESTIC", "LICENCES"), new GeneralPostingSetupSet("DOMESTIC", "LICENCES", 1, "3000", null))
            .Given(FinanceStreams.GeneralPostingSetup(Company, "EXPORT", "LICENCES"), new GeneralPostingSetupSet("EXPORT", "LICENCES", 1, "3000", null))
            .When(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", SalesAccount: "3000"));
        var kernel = result.Kernel;
        var lookup = Assert.Single(kernel.Catalog.Lookups, l => l.Entity == FinanceReadNames.ProductGroup);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, new ExplainService(kernel.Catalog, kernel));

        var options = await lookup.Search(scope, "", LookupDefinition.DefaultLimit, TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { new LookupOption("GOODS", "GOODS", "Goods"), new LookupOption("LICENCES", "LICENCES", null), new LookupOption("SERVICES", "SERVICES", "Services") },
            options.OrderBy(o => o.Id, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task The_lookup_does_not_offer_another_companys_groups()
    {
        // [SCENARIO] Setup is per company: a group another company created is not offered here.
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };
        var kernel = new InMemoryKernel([new FinanceModule(), new MadeUpCountries()]);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(NewCompany())).Committed);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(Services())).Committed);
        Assert.True(kernel.Execute(other, CommandPlan.Of(new CreateCompany(Id(), other.Company.Value, "Other Ltd", "87654321", "EUR", Country, new DateOnly(2026, 1, 1)))).Committed);
        Assert.True(kernel.Execute(other, CommandPlan.Of(new CreateProductPostingGroup(Id(), "GOODS", "Goods"))).Committed);
        var lookup = Assert.Single(kernel.Catalog.Lookups, l => l.Entity == FinanceReadNames.ProductGroup);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, new ExplainService(kernel.Catalog, kernel));

        var options = await lookup.Search(scope, "", LookupDefinition.DefaultLimit, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { new LookupOption("SERVICES", "SERVICES", "Services") }, options.ToArray());
    }
}
