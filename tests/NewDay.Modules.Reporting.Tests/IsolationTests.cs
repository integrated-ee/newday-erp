using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/slice-4/reporting.md R87: every read is the caller's company's only. A second company B in the same
/// tenant has the same account numbers, the same customer ids and its own postings and definitions; company A's
/// totals, lines, positions, definitions and aged items do not change, and B sees only its own.
/// </summary>
public sealed class IsolationTests
{
    private static readonly DateTimeOffset KnownAt = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    public static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    public static CommandContext InB => TestContexts.Default with { Company = CompanyB };

    private static void GivenIn(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit in B: {Json(result.Errors)}");
        }
    }

    /// <summary>Company B: the same account numbers as A, 7.00 of revenue into the bank and 5.00 owed by party C in March.</summary>
    public static Command[] CompanyBCommands() =>
    [
        new CreateCompany(Id(), CompanyB.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
        Account(Bank, "Bank B", AccountCategory.Asset),
        Account(Receivables, "Receivables B", AccountCategory.Asset),
        Account(Revenue, "Revenue B", AccountCategory.Income),
        Entry(Id(), D(3, 12), "B-1", new(Bank, 7.00m), new(Revenue, -7.00m)),
        Entry(Id(), D(3, 13), "B-2", new(Receivables, 5.00m, Party: C), new(Revenue, -5.00m)),
    ];

    private static ReportService ReportsOfB(InMemoryKernel kernel) => new(new ReadScope(Tenant, CompanyB, kernel, kernel, kernel.Explainer()));

    [Fact]
    public async Task R87_another_company_s_postings_change_nothing_in_this_company_s_reports()
    {
        var kernel = WithEntries();
        var position = (await Run(kernel, StandardReports.TrialBalance, March(KnownAt))).JournalPosition;
        GivenIn(kernel, InB, CompanyBCommands());

        var a = await Run(kernel, StandardReports.TrialBalance, March(KnownAt));
        AssertRows(
            a,
            ("ACCOUNTS:1000", A(2500.00m, 0m, 0m, 0m, 2500.00m)),
            ("ACCOUNTS:1200", A(0m, 1240.00m, 0m, 1240.00m, 1240.00m)),
            ("ACCOUNTS:2100", A(0m, 0m, 300.00m, -300.00m, -300.00m)),
            ("ACCOUNTS:2410", A(0m, 0m, 240.00m, -240.00m, -240.00m)),
            ("ACCOUNTS:2900", A(-2500.00m, 0m, 0m, 0m, -2500.00m)),
            ("ACCOUNTS:3000", A(0m, 0m, 1000.00m, -1000.00m, -1000.00m)),
            ("ACCOUNTS:4000", A(0m, 300.00m, 0m, 300.00m, 300.00m)),
            ("ACCOUNTS", A(0m, 1540.00m, 1540.00m, 0m, 0m)));
        Assert.Equal(position, a.JournalPosition);
        Assert.Equal("Bank", Row(a, "ACCOUNTS:1000").Label);

        var b = await ReportsOfB(kernel).RunAsync(StandardReports.TrialBalance, March(KnownAt), Ct);
        AssertRows(
            b,
            ("ACCOUNTS:1000", A(0m, 7.00m, 0m, 7.00m, 7.00m)),
            ("ACCOUNTS:1200", A(0m, 5.00m, 0m, 5.00m, 5.00m)),
            ("ACCOUNTS:3000", A(0m, 0m, 12.00m, -12.00m, -12.00m)),
            ("ACCOUNTS", A(0m, 12.00m, 12.00m, 0m, 0m)));
        Assert.Equal("Bank B", Row(b, "ACCOUNTS:1000").Label);
    }

    [Fact]
    public async Task R87_explaining_and_the_G_L_detail_list_only_the_company_s_lines()
    {
        var kernel = WithEntries();
        GivenIn(kernel, InB, CompanyBCommands());
        var a = await Run(kernel, StandardReports.TrialBalance, March(KnownAt));
        var query = Cell(a, "ACCOUNTS:1200", "CLOSING").Query;

        var inA = await Reports(kernel).ExplainCellAsync(query, cancellationToken: Ct);
        Assert.Equal(["INV-1"], inA.Lines.Select(l => l.DocumentNo));

        // The same query asked in B explains B's lines: a query names accounts, not another company's entries.
        var inB = await ReportsOfB(kernel).ExplainCellAsync(query, cancellationToken: Ct);
        Assert.Equal(5.00m, inB.Amount);
        Assert.Equal(["B-2"], inB.Lines.Select(l => l.DocumentNo));

        var detailA = await Reports(kernel).GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), KnownAt: KnownAt), Ct);
        Assert.DoesNotContain(detailA.Accounts.SelectMany(x => x.Lines), l => l.DocumentNo is "B-1" or "B-2");
        var detailB = await ReportsOfB(kernel).GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), KnownAt: KnownAt), Ct);
        Assert.Equal(["B-1", "B-2", "B-1", "B-2"], detailB.Accounts.SelectMany(x => x.Lines).Select(l => l.DocumentNo));
    }

    [Fact]
    public async Task R87_definitions_belong_to_their_company()
    {
        var kernel = WithEntries();
        GivenIn(kernel, InB, CompanyBCommands());
        Given(kernel, Pl());

        var refused = await Assert.ThrowsAsync<ReportException>(() => ReportsOfB(kernel).RunAsync("PL", March(KnownAt), Ct));
        Assert.Equal("code", SingleError(refused, ReportingErrors.NotFound).Field);
        Assert.Equal(1000.00m, Amount(await Run(kernel, "PL", March(KnownAt)), "REV", "P"));
    }

    [Fact]
    public async Task R87_aged_reports_list_only_the_company_s_open_items()
    {
        var kernel = AgedTestData.NewKernel();
        var inB = TestContexts.Default with { Company = CompanyB };
        GivenIn(
            kernel,
            inB,
            new CreateCompany(Id(), CompanyB.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
            new CreateCustomer(Id(), AgedTestData.CustomerC, "Acme in B", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
            new PostSalesInvoice(Id(), AgedTestData.CustomerC, AgedTestData.Nov(5), [AgedTestData.Line(10m, 100.00m)]));

        var a = await AgedTestData.Reports(kernel).AgedAsync(new AgedRequest(AgedKind.Receivables, AgedTestData.Nov(30)), Ct);
        Assert.Equal(482.00m, a.Total);
        Assert.Equal(["Acme OÜ", "Beta AS"], a.Parties.Select(p => p.Name));
        Assert.Equal([new ControlAccountCheck(AgedTestData.Receivables, 482.00m, 482.00m, 0m)], a.ControlAccounts);

        var b = await new ReportService(new ReadScope(Tenant, CompanyB, kernel, kernel, kernel.Explainer())).AgedAsync(new AgedRequest(AgedKind.Receivables, AgedTestData.Nov(30)), Ct);
        var party = Assert.Single(b.Parties);
        Assert.Equal(("Acme in B", 1240.00m), (party.Name, party.Total));
        Assert.Equal([new ControlAccountCheck(AgedTestData.Receivables, 1240.00m, 1240.00m, 0m)], b.ControlAccounts);
    }
}
