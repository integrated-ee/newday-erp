using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> decisions 5 and 7, as amended after the review of #272: the most
/// frequent refusals carry the values their texts name as typed arguments, so an Estonian (or English) screen says
/// which account, which posting groups, which tax category, which currency, which document and which first open date,
/// as the server's English message does. Each refusal is raised by the shipped distribution in memory, and every
/// placeholder its catalogue texts need outside an optional part is among its arguments.
/// </summary>
public sealed partial class ErrorArgsReviewTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;
    private static readonly Guid Customer = new("00000000-0000-4000-8000-00000000c0c2");
    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private static readonly Lazy<JsonObject> Errors = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!["messages"]!["errors"]!.AsObject());

    [GeneratedRegex("\\[[^\\]]*\\]", RegexOptions.CultureInvariant)]
    private static partial Regex OptionalPart();

    [GeneratedRegex("\\{([A-Za-z][A-Za-z0-9]*)(?::[a-z]+)?\\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    private static InMemoryKernel NewKernel(params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));
        foreach (var command in new Command[]
        {
            new CreateCompany(Guid.NewGuid(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new CreateCustomer(Guid.NewGuid(), Customer, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
        }.Concat(more))
        {
            var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Setup {ContractNameAttribute.Of(command.GetType())}: {KernelJson.Canonical(result.Errors)}");
        }

        return kernel;
    }

    private static TypedError Refusal(InMemoryKernel kernel, Command command, string code)
    {
        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Errors, e => e.Code == code);
        AssertTextsAreFilled(error);
        return error;
    }

    /// <summary>Every placeholder the catalogue's texts of the code name outside an optional part is an argument of the error.</summary>
    private static void AssertTextsAreFilled(TypedError error)
    {
        var entry = Errors.Value[error.Code];
        Assert.NotNull(entry);
        foreach (var part in new[] { "message", "nextStep" })
        {
            foreach (var language in new[] { "en", "et" })
            {
                if ((string?)entry[part]?[language] is not { } text)
                {
                    continue;
                }

                foreach (Match match in Placeholder().Matches(OptionalPart().Replace(text, "")))
                {
                    Assert.True(error.Args?.ContainsKey(match.Groups[1].Value) == true, $"{error.Code} {part} ({language}) names {match.Value}, which the error does not carry: {error.Message}");
                }
            }
        }
    }

    private static PostSalesInvoice Invoice(string productGroup = EstonianPostingGroups.Services, string taxCategory = EstonianTaxCategories.Standard, string? currency = null, DateOnly? date = null) =>
        new(Guid.NewGuid(), Customer, date ?? Nov5, [new SalesLine("Consulting", 1m, 100.00m, productGroup, taxCategory)], Currency: currency);

    [Fact]
    public void Account_not_found_names_the_account()
    {
        var error = Refusal(NewKernel(), new UpdateAccount(Guid.NewGuid(), "9999", Name: "Nothing"), FinanceErrors.AccountNotFound);

        Assert.Equal("9999", error.Args!["account"]);
        Assert.Equal("account.create", error.Suggestion?.Command);
    }

    [Fact]
    public void Missing_posting_setup_names_the_business_and_the_product_group_and_has_a_next_step()
    {
        var kernel = NewKernel(new CreateProductPostingGroup(Guid.NewGuid(), "PARTS", "Parts"));

        var error = Refusal(kernel, Invoice(productGroup: "PARTS"), FinanceErrors.SetupMissingPostingSetup);

        Assert.Equal(EstonianPostingGroups.Domestic, error.Args!["businessGroup"]);
        Assert.Equal("PARTS", error.Args["productGroup"]);
        Assert.NotNull(Errors.Value[FinanceErrors.SetupMissingPostingSetup]?["nextStep"]?["et"]);
    }

    [Fact]
    public void A_tax_category_without_its_account_is_named()
    {
        var kernel = NewKernel(new CreateTaxCategory(
            Guid.NewGuid(), "NOACCOUNT", "No account", TaxTreatment.Normal, [new TaxRate(new DateOnly(2026, 1, 1), 10m)], new TaxPointRule(TaxPointBasis.EarliestOfSupplyAndPayment)));

        var error = Refusal(kernel, Invoice(taxCategory: "NOACCOUNT"), FinanceErrors.SetupMissingAccount);

        Assert.Equal("NOACCOUNT", error.Args!["setup"]);
        Assert.Equal("tax.update-category", error.Suggestion?.Command);
    }

    [Fact]
    public void Currency_not_found_and_no_rate_name_the_currency_and_the_date()
    {
        var missing = Refusal(NewKernel(), Invoice(currency: "GBP"), FinanceErrors.CurrencyNotFound);
        Assert.Equal("GBP", missing.Args!["currency"]);

        var noRate = Refusal(NewKernel(new CreateCurrency(Guid.NewGuid(), "USD", "US dollar")), Invoice(currency: "USD"), FinanceErrors.CurrencyNoRate);
        Assert.Equal("USD", noRate.Args!["currency"]);
        Assert.Equal("2026-11-05", noRate.Args["date"]);
    }

    [Fact]
    public void A_document_that_does_not_exist_is_named_by_its_number()
    {
        var error = Refusal(NewKernel(), new PostSalesCreditMemo(Guid.NewGuid(), "SI-999", Nov5), SalesErrors.InvoiceNotFound);

        Assert.Equal("SI-999", error.Args!["no"]);
    }

    [Fact]
    public void A_closed_period_names_the_first_open_date_after_it_for_the_next_step()
    {
        var kernel = NewKernel(new ClosePeriod(Guid.NewGuid(), new DateOnly(2026, 10, 1)));

        var error = Refusal(kernel, Invoice(date: new DateOnly(2026, 10, 15)), PeriodErrorCodes.Closed);

        Assert.Equal("2026-10-15", error.Args!["date"]);
        Assert.Equal("2026-10-01", error.Args["from"]);
        Assert.Equal("2026-10-31", error.Args["to"]);
        Assert.Equal("2026-11-01", error.Args["firstOpen"]);
        Assert.Contains("[", (string?)Errors.Value[PeriodErrorCodes.Closed]?["nextStep"]?["et"], StringComparison.Ordinal);
    }

    [Fact]
    public void Without_an_open_date_after_it_the_first_open_date_is_left_out()
    {
        var error = Refusal(NewKernel(), Invoice(date: new DateOnly(2027, 1, 1)), PeriodErrorCodes.NotOpen);

        Assert.Equal("2027-01-01", error.Args!["date"]);
        Assert.False(error.Args.ContainsKey("firstOpen"));
    }

    [Fact]
    public void Period_not_found_and_already_closed_name_the_dates_and_suggest_commands_on_the_surfaces()
    {
        var kernel = NewKernel(new ClosePeriod(Guid.NewGuid(), new DateOnly(2026, 10, 1)));
        var surfaced = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).Commands.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);

        var notFound = Refusal(kernel, new ReopenPeriod(Guid.NewGuid(), new DateOnly(2026, 10, 15)), PeriodErrorCodes.NotFound);
        Assert.Equal("2026-10-15", notFound.Args!["date"]);
        Assert.Equal("company.open-fiscal-year", notFound.Suggestion?.Command);
        Assert.Contains(notFound.Suggestion!.Command, surfaced);

        var closed = Refusal(kernel, new ClosePeriod(Guid.NewGuid(), new DateOnly(2026, 10, 1)), PeriodErrorCodes.AlreadyClosed);
        Assert.Equal("2026-10-01", closed.Args!["from"]);
        Assert.Equal("2026-10-31", closed.Args["to"]);
        Assert.Contains(closed.Suggestion!.Command, surfaced);
    }
}
