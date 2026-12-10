using System.Text.RegularExpressions;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using BillingInterval = NewDay.Modules.Contracts.BillingInterval;
using BillingTiming = NewDay.Modules.Contracts.BillingTiming;
using ContractLine = NewDay.Modules.Contracts.ContractLine;
using CreateContract = NewDay.Modules.Contracts.CreateContract;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Review of #364 (docs/specs/list-usability-2.md section 4, ADR 0026 item 9): the kernel's personal-data check masks a
/// list index partition's filter names and sort columns only when an installed query declares them. Every label the
/// shipped list indexes write must therefore be declared, or a refactor that drops a <c>[Filter]</c> would leave the label
/// in the searched text (and refuse a person whose name it contains). This builds the partitions of every state a seeded
/// demo company holds, masks them with the catalog's sets, and finds no label left.
/// </summary>
public sealed partial class ListIndexPartitionLabelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"\|sort:[a-z][A-Za-z-]*|\|[a-z][A-Za-z-]*:", RegexOptions.CultureInvariant)]
    private static partial Regex Label();

    /// <summary>A partition segment's own label: <c>sort:{name}</c>, <c>{name}:{value}</c> or a bare <c>{name}</c>.</summary>
    [GeneratedRegex(@"^(?:sort:)?(?<name>[a-z][A-Za-z-]*)(?::|$)", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentLabel();

    /// <summary>
    /// The labels of a partition that no installed query declares, checked per segment on the raw partition (integration
    /// of #364 with #370): a value may itself hold a colon (a bank statement's record id <c>{account}:{statementId}</c>)
    /// or be a GUID the mask removes, so neither the masked text nor the mask's effect tells a label from a value.
    /// </summary>
    private static IEnumerable<string> UndeclaredLabels(ModuleCatalog catalog, string partition) =>
        partition.Split('|').Skip(1)
            .Select(segment => SegmentLabel().Match(segment))
            .Where(m => m.Success && m.Groups["name"].Value != "words" && !catalog.PartitionLabels.Contains(m.Groups["name"].Value))
            .Select(m => m.Value);

    [Fact]
    public void Every_label_a_shipped_list_index_writes_is_declared_by_an_installed_query()
    {
        var kernel = Seeded();
        var catalog = kernel.Catalog;
        var undeclared = new SortedSet<string>(StringComparer.Ordinal);
        var labelled = new SortedSet<string>(StringComparer.Ordinal);
        var placements = 0;
        var journalPartitions = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (stream, snapshot) in kernel.Streams())
        {
            foreach (var placement in catalog.ListIndexEntries(stream, snapshot.State))
            {
                placements++;
                if (placement.Index == "ledger.journal-list")
                {
                    journalPartitions.Add(placement.Partition);
                }

                if (Label().IsMatch(placement.Partition))
                {
                    labelled.Add(placement.Index);
                }

                foreach (var left in UndeclaredLabels(catalog, placement.Partition))
                {
                    undeclared.Add($"{placement.Index}: |{left}");
                }
            }
        }

        Assert.True(placements > 100, $"the seed listed only {placements} entries");

        // The indexes with filter or sort partitions this seed reaches; a new one that writes labels joins them on its own.
        foreach (var index in new[]
        {
            "payments.open-item-list", "sales.invoice-list", "sales.credit-memo-list", "purchasing.invoice-list", "purchasing.credit-memo-list",
            "finance.account-list", "crm.contact-list", "crm.opportunity-list", "crm.quote-list", "crm.interaction-list",
            "bank.entry-list", "bank.statement-list", "ledger.journal-list",
        })
        {
            Assert.Contains(index, labelled);
        }

        // recurring-journal-ui RJ26 (#366): the seed reaches the per-template partition, so its label is checked too.
        Assert.True(journalPartitions.Any(p => p.Contains("recurringCode:", StringComparison.Ordinal)), "the seed wrote no recurringCode partition: " + string.Join("; ", journalPartitions));

        Assert.True(undeclared.Count == 0, "Labels no installed query declares: " + string.Join("; ", undeclared));
    }

    [Fact]
    public void An_undeclared_label_is_reported_whatever_its_value_and_a_colon_in_a_value_is_not_a_label()
    {
        // Negative control of the per-segment check: an undeclared label with a GUID value (which the mask removes) is
        // reported, an undeclared sort too; a declared label whose value holds a colon (a statement id) is not.
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        const string Company = "00000000-0000-4000-8000-000000000001";

        Assert.Equal(["undeclared:"], UndeclaredLabels(catalog, Company + "|undeclared:" + Guid.NewGuid().ToString("D")));
        Assert.Equal(["sort:undeclared"], UndeclaredLabels(catalog, Company + "|sort:undeclared"));
        Assert.Empty(UndeclaredLabels(catalog, Company + "|statement:lhv:nov-1"));
        Assert.Empty(UndeclaredLabels(catalog, Company + "|status:open|bankAccount:lhv|words"));
    }

    [Fact]
    public void A_filter_value_is_masked_only_as_one_of_its_own_filters_codes()
    {
        // "person" is an option of contact.list's kind, not a code of an owner: |owner:person stays searched.
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        const string Company = "00000000-0000-4000-8000-000000000001";

        Assert.Equal(" |", catalog.MaskListIndexPartition(Company + "|kind:person"));
        Assert.Equal(" |person", catalog.MaskListIndexPartition(Company + "|owner:person"));
        Assert.Equal(" |", catalog.MaskListIndexPartition(Company + "|kind:e-invoice"));
        Assert.Equal(" |", catalog.MaskListIndexPartition(Company + "|stage:qualify"));
        Assert.Equal(" |maasikas:x", catalog.MaskListIndexPartition(Company + "|maasikas:x"));
    }

    private static readonly Guid Puit = new("00000000-0000-4000-8000-0000003650a1");
    private static readonly Guid Aknad = new("00000000-0000-4000-8000-0000003650a2");
    private static readonly Guid Tarnija = new("00000000-0000-4000-8000-0000003650b1");
    private static readonly Guid Mari = new("00000000-0000-4000-8000-0000003650c1");
    private static readonly Guid PohjaContact = new("00000000-0000-4000-8000-0000003650d1");
    private static readonly Guid MariContact = new("00000000-0000-4000-8000-0000003650d3");

    private static DateOnly Nov(int day) => new(2026, 11, day);

    private static InMemoryKernel Seeded()
    {
        var kernel = new InMemoryKernel(global::NewDay.Server.Distribution.Modules().ToArray());
        var context = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
        Given(kernel, context, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
        var person = context with { Actor = new Actor("seed-person", ActorKind.Person), Provenance = new Provenance(TestContexts.Reason) }; // #368: corrections need a reason
        foreach (var command in Seed())
        {
            Given(kernel, person, CommandPlan.Of(command));
        }

        // A bank account needs a recent sign-in (step-up).
        foreach (var command in BankSeed())
        {
            Given(kernel, person with { SignedInAt = kernel.UtcNow }, CommandPlan.Of(command));
        }

        return kernel;
    }

    private static SalesLine Sale(decimal quantity, decimal price) => new("Consulting", quantity, price, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

    private static IEnumerable<Command> Seed()
    {
        static Guid Id() => Guid.NewGuid();
        var domestic = PartyVatTreatment.Domestic;

        yield return new CreateCustomer(Id(), Puit, "Põhja Puit OÜ", EstonianPostingGroups.Domestic, 14, "10003651", "EE100003651", "Tartu mnt 1, Tallinn", VatTreatment: domestic);
        yield return new CreateCustomer(Id(), Aknad, "Mari Maasikas", EstonianPostingGroups.Domestic, 30, null, null, "Kase 1, Tartu", VatTreatment: domestic);
        yield return new CreateVendor(Id(), Tarnija, "Tarnija AS", EstonianPostingGroups.Domestic, 14, VatTreatment: domestic);
        yield return new CreateAccount(Id(), "9990", "Suspense clearing", AccountCategory.Expense, DirectPosting: false);
        yield return new PostSalesInvoice(Id(), Puit, Nov(1), [Sale(1m, 100m)]);
        yield return new PostSalesInvoice(Id(), Aknad, Nov(3), [Sale(3m, 100m)]);
        yield return new PostPurchaseInvoice(Id(), Tarnija, "A-100", Nov(4), Nov(4), [new PurchaseLine("Paper", 1m, 62m, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)]);
        yield return new PostPurchaseCreditMemo(Id(), "PI-1", Nov(5));
        yield return new RecordReceivedPayment(Id(), Aknad, Nov(12), EstonianAccounts.Bank, 50m);
        yield return new PostSalesCreditMemo(Id(), "SI-1", Nov(21));
        yield return new CreateCalendar(Id(), "STANDARD", "Standard week", [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday], 8m, EstonianHolidays.SetCode);
        yield return new CreateResource(Id(), Mari, "Mari Maasikas", 30m, 80m, "STANDARD");
        yield return new CreateProject(Id(), "WEB-1", "Web shop", Puit, BillingMethod.TimeAndMaterials, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, [new ProjectTask("DEV", "Development")]);
        yield return new RecordProjectTime(Id(), Id(), "WEB-1", "DEV", Mari, Nov(2), 6.5m, "Workshop");
        yield return new CreateContract(Id(), "CT-1", Puit, "Hosting", Nov(1), BillingInterval.Monthly, BillingTiming.InAdvance, [new ContractLine("Hosting", 1m, 49.90m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]);
        yield return new CreateContact(Id(), PohjaContact, ContactKind.Company, "Põhja Puit OÜ", Email: "info@pohjapuit.ee");
        yield return new CreateContact(Id(), MariContact, ContactKind.Person, "Mari Maasikas", PohjaContact, "CFO", "mari@pohjapuit.ee");
        var opportunity = Id();
        yield return new CreateOpportunity(Id(), opportunity, "Website rebuild", PohjaContact, 12_000m, new DateOnly(2026, 12, 15));
        yield return new LogInteraction(Id(), Id(), InteractionKind.Call, "Kick-off", new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero), MariContact, opportunity);
        var quote = Id();
        yield return new CreateSalesQuote(Id(), quote, Puit, Nov(5), Nov(30), [Sale(1m, 100m)]);
        yield return new IssueSalesQuote(Id(), quote);
        // recurring-journal-ui RJ26 (#366): a journal posted from a template lists under the `recurringCode` partition.
        yield return new CreateRecurringJournal(Id(), "RENT", "Office rent", [new JournalLineInput("4100", 500m), new JournalLineInput(EstonianAccounts.Bank, -500m)]);
        yield return new PostRecurringJournal(Id(), "RENT", Nov(30));
    }

    /// <summary>The bank lists of #370 (added at integration): an account, a statement with open entries and a proposal.</summary>
    private static IEnumerable<Command> BankSeed()
    {
        static Guid Id() => Guid.NewGuid();
        const string Iban = "EE367700771000000001";
        yield return new CreateBankAccount(Id(), "LHV", "LHV main", Iban, EstonianAccounts.Bank);
        yield return new ImportBankStatement(Id(), "LHV", Iban, "NOV-1", Nov(1), Nov(30), "EUR", 0m, 250m,
        [
            new BankStatementLine(Nov(12), 300m, BankReference: "B1", CounterpartyName: "Mari Maasikas", RemittanceText: "SI-2"),
            new BankStatementLine(Nov(20), -50m, BankReference: "B2", CounterpartyName: "Tarnija AS"),
        ]);
    }

    private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
    {
        var result = kernel.Execute(context, plan);
        Assert.True(result.Committed && result.Succeeded, $"Test setup {ContractNameAttribute.Of(plan.Commands[0].GetType())} must commit; got " + KernelJson.Canonical(result.Errors));
    }
}
