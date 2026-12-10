using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// ADR 0008 items 8-9 and slice 1 spec R1: the demo company gets three Estonian customers and USD at
/// 0.92 EUR per USD from 1 Jan 2026, as one more plan after the company plan
/// (<see cref="EstonianDemoCompany.DemoDataPlan(Guid)"/>). It is seeded on every server start, so its ids derive
/// from the company only: a restart is a duplicate that writes nothing and never overwrites later changes.
/// </summary>
public sealed partial class EstonianDemoDataTests
{
    private static readonly CommandContext Context = TestContexts.Default;

    private static readonly Guid Company = Context.Company.Value;

    private static readonly Guid OtherCompany = new("00000000-0000-0000-0000-0000000000c2");

    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static InMemoryKernel NewKernel() =>
        new(new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule());

    /// <summary>A kernel with the demo company set up (2026 open, Estonian pack applied) and nothing else.</summary>
    private static InMemoryKernel DemoCompany()
    {
        var kernel = NewKernel();
        var company = kernel.Execute(Context, EstonianDemoCompany.Plan(Company, 2026));
        Assert.True(company.Committed && company.Succeeded, "Test setup: the demo company must be seeded; got " + Json(company.Errors));
        return kernel;
    }

    /// <summary>A kernel with the demo company and its demo data; fails unless the demo data commits.</summary>
    private static InMemoryKernel Seeded()
    {
        var kernel = DemoCompany();
        var data = kernel.Execute(Context, EstonianDemoCompany.DemoDataPlan(Company));
        Assert.True(data.Committed && data.Succeeded, "The demo data plan must commit on a fresh demo company; got " + Json(data.Errors));
        return kernel;
    }

    [GeneratedRegex("^[0-9]{8}$")]
    private static partial Regex RegistrationNumber();

    [GeneratedRegex("^EE[0-9]{9}$")]
    private static partial Regex VatNumber();

    [Fact]
    public void R1_the_demo_customers_are_the_three_Estonian_companies_with_complete_domestic_master_data()
    {
        // [SCENARIO] R1 / ADR 0008 item 8: a developer opening the app must find three realistic customers to
        // invoice right away - Põhja Puit OÜ, Aknad ja Uksed AS and Saare Kala OÜ - each domestic (DOMESTIC),
        // with an 8-digit business register code, an Estonian VAT number (EE + 9 digits), an address and
        // payment terms, so the invoice form, lookups and record views have every field filled.
        var customers = EstonianDemoCompany.Customers(Company);

        Assert.Equal(
            new[] { "Aknad ja Uksed AS", "Põhja Puit OÜ", "Saare Kala OÜ" },
            customers.Select(c => c.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.All(customers, c =>
        {
            Assert.NotEqual(Guid.Empty, c.Id);
            Assert.Matches(RegistrationNumber(), c.RegistrationNumber);
            Assert.Matches(VatNumber(), c.VatNumber);
            Assert.False(string.IsNullOrWhiteSpace(c.Address), $"{c.Name} needs an address.");
            Assert.Equal(EstonianPostingGroups.Domestic, c.PostingGroup);
            Assert.InRange(c.PaymentTermsDays, 1, 999);
        });
        Assert.Equal(3, customers.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public void The_demo_customer_ids_are_fixed_per_company()
    {
        // [SCENARIO] ADR 0008 item 8: the ids derive from the company only, so every restart names the same
        // customers (a duplicate, not three more), while another company gets customers of its own.
        var first = EstonianDemoCompany.Customers(Company);
        var again = EstonianDemoCompany.Customers(Company);
        var other = EstonianDemoCompany.Customers(OtherCompany);

        Assert.Equal(first, again);
        Assert.Empty(other.Select(c => c.Id).Intersect(first.Select(c => c.Id)));
    }

    [Fact]
    public void The_demo_data_plan_creates_the_demo_customers_and_USD_at_0_92_from_1_Jan_2026_and_nothing_else()
    {
        // [SCENARIO] ADR 0008 item 8 / spec V7: the plan creates exactly the Customers() records with all their
        // data, the currency USD (2 decimals) and its rate 0.92 EUR per USD valid from 1 Jan 2026 - so a USD
        // invoice anywhere in 2026 has a rate. The currency is created before its rate is set.
        var plan = EstonianDemoCompany.DemoDataPlan(Company);
        var commands = plan.Commands.ToArray();

        Assert.Equal("USD", EstonianDemoCompany.DemoCurrency);
        Assert.Equal(0.92m, EstonianDemoCompany.DemoUsdRate);
        Assert.Equal(new DateOnly(2026, 1, 1), EstonianDemoCompany.DemoRateValidFrom);
        Assert.Equal(5, commands.Length);

        var created = commands.OfType<CreateCustomer>()
            .Select(c => new DemoCustomer(c.CustomerId, c.Name, c.RegistrationNumber!, c.VatNumber!, c.Address!, c.PaymentTermsDays ?? SalesDefaults.PaymentTermsDays, c.PostingGroup))
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(EstonianDemoCompany.Customers(Company).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray(), created);

        var currency = Assert.Single(commands.OfType<CreateCurrency>());
        Assert.Equal(("USD", 2), (currency.Code, currency.Decimals));
        Assert.False(string.IsNullOrWhiteSpace(currency.Name), "USD needs a display name.");
        var rate = Assert.Single(commands.OfType<SetExchangeRate>());
        Assert.Equal(("USD", new DateOnly(2026, 1, 1), 0.92m), (rate.Currency, rate.ValidFrom, rate.Rate));
        Assert.True(Array.IndexOf(commands, currency) < Array.IndexOf(commands, rate), "USD must be created before its rate is set.");
    }

    [Fact]
    public void The_demo_data_plan_is_the_same_when_built_again_and_its_ids_derive_from_the_company()
    {
        // [SCENARIO] ADR 0008 item 8: plan and command ids from the company only - the same plan every start,
        // other ids for another company, and ids that never collide with the company plan (or the demo data
        // would be taken for a duplicate of the company setup and silently skipped).
        var first = EstonianDemoCompany.DemoDataPlan(Company);
        var again = EstonianDemoCompany.DemoDataPlan(Company);
        var other = EstonianDemoCompany.DemoDataPlan(OtherCompany);
        var companyPlan = EstonianDemoCompany.Plan(Company, 2026);
        var ids = first.Commands.Select(c => c.CommandId).ToHashSet();

        Assert.Equal(first.PlanId, again.PlanId);
        Assert.Equal(Json(first.Commands.ToArray()), Json(again.Commands.ToArray()));
        Assert.Equal(first.Commands.Count, ids.Count);
        Assert.DoesNotContain(Guid.Empty, ids);
        Assert.NotEqual(first.PlanId, other.PlanId);
        Assert.DoesNotContain(other.Commands, c => ids.Contains(c.CommandId));
        Assert.NotEqual(companyPlan.PlanId, first.PlanId);
        Assert.DoesNotContain(companyPlan.Commands, c => ids.Contains(c.CommandId) || c.CommandId == first.PlanId);
    }

    [Fact]
    public void On_a_fresh_demo_company_the_plan_simulates_and_commits_and_the_customers_and_USD_are_readable()
    {
        // [SCENARIO] R1: after the company plan, the demo data plan commits in the demo company's context (and
        // its simulation shows the same steps, design rule 3). Each customer is version 1 with exactly its demo
        // data, and USD carries the one rate 0.92 from 1 Jan 2026.
        var kernel = DemoCompany();
        var plan = EstonianDemoCompany.DemoDataPlan(Company);

        var simulated = kernel.Simulate(Context, plan);
        var executed = kernel.Execute(Context, plan);

        Assert.True(simulated.Succeeded, "The demo data must simulate; got " + Json(simulated.Errors));
        Assert.True(executed.Committed && executed.Succeeded, "The demo data must commit; got " + Json(executed.Errors));
        Assert.Equal(Json(simulated.Steps.Select(s => s.Command).ToArray()), Json(executed.Steps.Select(s => s.Command).ToArray()));
        foreach (var (customer, i) in EstonianDemoCompany.Customers(Company).Select((c, i) => (c, i)))
        {
            // Number: drawn from series C in the plan's order (spec slice-4/parties P1, #248).
            Assert.Equal(
                new CustomerState(customer.Id, customer.Name, customer.PostingGroup, customer.PaymentTermsDays, customer.RegistrationNumber, customer.VatNumber, customer.Address, 1, VatTreatment: PartyVatTreatment.Domestic, Number: $"C-{i + 1:0000}"),
                kernel.State<CustomerState>(SalesStreams.Customer(Context.Company, customer.Id)));
        }

        var usd = kernel.State<CurrencyState>(FinanceStreams.Currency(Context.Company, "USD"));
        Assert.NotNull(usd);
        Assert.Equal(2, usd.Decimals);
        Assert.Equal(new[] { new ExchangeRate(new DateOnly(2026, 1, 1), 0.92m) }, usd.Rates.ToArray());
    }

    [Fact]
    public void V7_a_100_USD_invoice_to_each_demo_customer_on_5_Nov_2026_posts_114_08_92_00_and_22_08_EUR()
    {
        // [SCENARIO] Spec V7 on the seeded demo data, with nothing else set up: 100.00 USD at 24% to any demo
        // customer posts receivables 1200 debit 114.08, revenue 3000 credit 92.00 and VAT 2410 credit 22.08 EUR
        // (0.92 EUR per USD from 1 Jan 2026). Each of the three customers must be ready to invoice.
        var kernel = Seeded();

        foreach (var customer in EstonianDemoCompany.Customers(Company))
        {
            var invoice = new PostSalesInvoice(
                Guid.NewGuid(),
                customer.Id,
                Nov5,
                [new SalesLine("Consulting", 1m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)],
                Currency: "USD");

            var result = kernel.Execute(Context, CommandPlan.Of(invoice));

            Assert.True(result.Committed && result.Succeeded, $"A USD invoice to {customer.Name} must post; got {Json(result.Errors)}");
            var entry = Assert.Single(result.Steps.SelectMany(s => s.JournalEntries));
            Assert.Equal(
                new[] { (EstonianAccounts.Receivables, 114.08m), (EstonianAccounts.Revenue, -92.00m), (EstonianAccounts.VatPayable, -22.08m) },
                entry.Lines.Select(l => (l.Account, l.Amount.Amount)).ToArray());
            Assert.All(entry.Lines, l => Assert.Equal("USD", l.SourceAmount?.Currency.Code));
        }
    }

    [Fact]
    public void Running_the_demo_data_plan_again_is_a_duplicate_that_writes_nothing()
    {
        // [SCENARIO] ADR 0008 item 8: the server seeds on every start; the second run must be recognised as the
        // same plan, not refused (customer exists) and not a second set of customers.
        var kernel = Seeded();
        var log = kernel.Log.Count;

        var again = kernel.Execute(Context, EstonianDemoCompany.DemoDataPlan(Company));

        Assert.True(again.Duplicate, "Seeding the demo data again must be a duplicate; got " + Json(again.Errors));
        Assert.Equal(log, kernel.Log.Count);
    }

    [Fact]
    public void A_restart_never_overwrites_a_demo_customer_changed_since_seeding()
    {
        // [SCENARIO] ADR 0008 item 8: "changes made since are never overwritten". A developer renames a demo
        // customer; the next start runs the plan again, which is a duplicate, so the customer keeps the new name
        // and version 2.
        var kernel = Seeded();
        var customer = EstonianDemoCompany.Customers(Company)[0];
        var renamed = kernel.Execute(Context, CommandPlan.Of(new UpdateCustomer(Guid.NewGuid(), customer.Id, Name: "Renamed OÜ")));
        Assert.True(renamed.Committed, "Test setup: the rename must commit; got " + Json(renamed.Errors));

        var again = kernel.Execute(Context, EstonianDemoCompany.DemoDataPlan(Company));

        Assert.True(again.Duplicate, "The restart's seed must be a duplicate.");
        var state = kernel.State<CustomerState>(SalesStreams.Customer(Context.Company, customer.Id));
        Assert.NotNull(state);
        Assert.Equal(("Renamed OÜ", 2L), (state.Name, state.Version));
    }
}
