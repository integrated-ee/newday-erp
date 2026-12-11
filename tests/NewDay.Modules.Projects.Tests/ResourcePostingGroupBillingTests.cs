using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec posting-groups-setup §2 (PG10–PG14, #58): resources reference a Finance resource posting group, and
/// time-and-materials billing routes a resource's time lines through that group's product posting group when set.
/// </summary>
public sealed class ResourcePostingGroupBillingTests
{
    private const string DevProductGroup = "DEVELOPMENT";
    private const string DevRevenueAccount = "3010";
    private const string ConsultingGroup = "CONSULTING";
    private const string DevGroup = "DEV";

    private static Scenario WithResourceGroups() => WithPack().GivenExecuted(
        NewCalendar(),
        new CreateAccount(Id(), DevRevenueAccount, "Development revenue", AccountCategory.Income),
        new CreateProductPostingGroup(Id(), DevProductGroup, "Development", EstonianTaxCategories.Standard),
        new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, DevProductGroup, DevRevenueAccount, EstonianAccounts.Purchases),
        new CreateResourcePostingGroup(Id(), ConsultingGroup, "Consultants", EstonianPostingGroups.Services),
        new CreateResourcePostingGroup(Id(), DevGroup, "Developers", DevProductGroup));

    [Fact]
    public void PG10_resource_create_stores_valid_posting_group_and_refuses_unknown_group()
    {
        var created = WithResourceGroups()
            .When(NewR1() with { PostingGroup = ConsultingGroup });
        Assert.Equal(ConsultingGroup, Resource(created.Kernel, R1)?.PostingGroup);

        var without = WithResourceGroups().When(NewR2());
        Assert.Null(Resource(without.Kernel, R2)?.PostingGroup);

        var missing = WithResourceGroups()
            .When(NewR1() with { PostingGroup = "NOSUCH" })
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "postingGroup");
        Assert.Equal("posting.create-resource-group", Error(missing, FinanceErrors.PostingGroupNotFound).Suggestion?.Command);
    }

    [Fact]
    public void PG11_resource_update_keeps_changes_clears_and_validates_posting_group()
    {
        var kept = WithResourceGroups()
            .GivenExecuted(NewR1() with { PostingGroup = ConsultingGroup })
            .When(new UpdateResource(Id(), R1, Name: "Mari M."));
        Assert.Equal(ConsultingGroup, Resource(kept.Kernel, R1)?.PostingGroup);

        var changed = WithResourceGroups()
            .GivenExecuted(NewR1() with { PostingGroup = ConsultingGroup })
            .When(new UpdateResource(Id(), R1, PostingGroup: Optional.Of(DevGroup)));
        Assert.Equal(DevGroup, Resource(changed.Kernel, R1)?.PostingGroup);

        var cleared = WithResourceGroups()
            .GivenExecuted(NewR1() with { PostingGroup = ConsultingGroup })
            .When(new UpdateResource(Id(), R1, PostingGroup: Optional.Of((string?)null)));
        Assert.Null(Resource(cleared.Kernel, R1)?.PostingGroup);

        WithResourceGroups()
            .GivenExecuted(NewR1() with { PostingGroup = ConsultingGroup })
            .When(new UpdateResource(Id(), R1, PostingGroup: Optional.Of("NOSUCH")))
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "postingGroup");
    }

    [Fact]
    public void PG12_tm_billing_uses_resource_posting_groups_product_group_for_time_and_keeps_project_group_for_others()
    {
        var result = WithResourceGroups()
            .GivenExecuted(
                NewR1() with { PostingGroup = DevGroup },
                NewR2(),
                NewWeb1(),
                new RecordProjectTime(Id(), E1, Web1, Dev, R1, Nov2, 5m, "Backend API", true),
                new RecordProjectTime(Id(), E2, Web1, Analysis, R2, Nov3, 4m, "Analysis", true),
                new RecordProjectExpense(Id(), X1, Web1, Analysis, Nov2, "Cloud test", 100m, 100m, true, R1),
                new ApproveProjectEntries(Id(), [E1, E2, X1]))
            .When(InvoiceTm(Nov30, Nov30));

        result.ThenNumbers("SI-1").ThenLedgerBalances();
        var invoice = Invoice(result.Executed);
        Assert.Equal(3, invoice.Lines.Count);

        // R1 time (5h * 80 = 400) -> DEVELOPMENT -> 3010; X1 expense (100) + R2 time (4h * 65 = 260) -> SERVICES -> 3000.
        Assert.Equal(DevProductGroup, invoice.Lines[0].ProductGroup);
        Assert.Equal(EstonianPostingGroups.Services, invoice.Lines[1].ProductGroup);
        Assert.Equal(EstonianPostingGroups.Services, invoice.Lines[2].ProductGroup);

        // Net = 760.00, VAT 24% = 182.40, Total = 942.40.
        result.ThenLines(
            (EstonianAccounts.Receivables, 942.40m),
            (DevRevenueAccount, -400.00m),
            (EstonianAccounts.Revenue, -360.00m),
            (EstonianAccounts.VatPayable, -182.40m));
    }

    [Fact]
    public void PG13_tm_billing_refuses_when_resource_product_group_has_no_general_posting_setup()
    {
        var result = WithPack()
            .GivenExecuted(
                NewCalendar(),
                new CreateProductPostingGroup(Id(), "UNMAPPED", "Unmapped services", EstonianTaxCategories.Standard),
                new CreateResourcePostingGroup(Id(), "SPECIAL", "Specialists", "UNMAPPED"),
                NewR1() with { PostingGroup = "SPECIAL" },
                NewR2(),
                NewWeb1(),
                new RecordProjectTime(Id(), E1, Web1, Analysis, R1, Nov2, 2m, "Audit", true),
                new ApproveProjectEntries(Id(), [E1]))
            .When(InvoiceTm(Nov30, Nov30))
            .ThenRefused(FinanceErrors.SetupMissingPostingSetup, "lines[0].productGroup");

        Assert.Equal("posting.set-general-setup", Error(result, FinanceErrors.SetupMissingPostingSetup).Suggestion?.Command);
    }

    [Fact]
    public async Task PG14_resource_record_shows_posting_group_and_prefills_it_on_edit()
    {
        var result = WithResourceGroups()
            .When(NewR1() with { PostingGroup = ConsultingGroup });

        var kernel = result.Kernel;
        var reader = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == ProjectReadNames.Resource);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, new ExplainService(kernel.Catalog, kernel));
        var snapshot = await reader.Read(scope, R1.ToString("D"), TestContext.Current.CancellationToken);

        Assert.NotNull(snapshot);
        var view = Assert.IsType<ResourceView>(snapshot.Values);
        Assert.Equal(ConsultingGroup, view.PostingGroup);

        var edit = Assert.Single(reader.Actions, a => a.Command == "resource.update");
        Assert.Equal("postingGroup", edit.Prefill["postingGroup"]);
    }

    [Fact]
    public void PG13_tm_billing_refuses_once_when_resource_posting_group_is_missing_across_multiple_entries()
    {
        var result = Scenario.For([.. AllModules(), new PatchResourceModule()])
            .GivenExecuted(
                NewCompany(),
                ApplyPack(),
                NewCustomer(),
                NewCalendar(),
                NewR1(),
                NewR2(),
                NewWeb1(),
                new RecordProjectTime(Id(), E1, Web1, Analysis, R1, Nov2, 2m, "Day 1", true),
                new RecordProjectTime(Id(), E2, Web1, Analysis, R1, Nov3, 3m, "Day 2", true),
                new ApproveProjectEntries(Id(), [E1, E2]),
                new PatchResourcePostingGroup(Id(), R1, "MISSING"))
            .When(InvoiceTm(Nov30, Nov30))
            .ThenRefused(FinanceErrors.SetupMissingPostingGroup, "projectCode");

        var missingErrors = result.Executed.Errors.Where(e => e.Code == FinanceErrors.SetupMissingPostingGroup).ToArray();
        Assert.Single(missingErrors);
        Assert.Equal("posting.create-resource-group", missingErrors[0].Suggestion?.Command);
    }

    [ContractName("test.patch-resource-posting-group")]
    private sealed record PatchResourcePostingGroup(Guid CommandId, Guid ResourceId, string PostingGroup) : Command(CommandId);

    private sealed class PatchResourceModule : IModule
    {
        public string Name => "test-patch-resource";

        public void Register(IModuleBuilder builder) =>
            builder.Handle<PatchResourcePostingGroup>((c, reads) =>
            {
                var stream = ProjectStreams.Resource(reads.Context.Company, c.ResourceId);
                var current = reads.Get<ResourceState>(stream)!;
                return Decision.Save(stream, current with { PostingGroup = c.PostingGroup, Version = current.Version + 1 });
            });
    }
}
