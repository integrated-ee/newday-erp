using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> E16 and E28 (decisions 5 and 12; #242, #244): a refusal carries its
/// values as named arguments on the wire, so the web app can say it in the user's language with the user's date
/// format; and the next step it suggests is a command people can actually run (on the surfaces), not a kernel
/// command no screen offers. The whole shipped distribution, in memory.
/// </summary>
public sealed class ErrorArgsAndSuggestionTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;
    private static readonly Guid Customer = new("00000000-0000-4000-8000-00000000c0c1");

    private static InMemoryKernel NewDistributionKernel()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));
        foreach (Command command in new Command[]
        {
            new CreateCompany(Guid.NewGuid(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new CreateCustomer(Guid.NewGuid(), Customer, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
        })
        {
            var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Setup {ContractNameAttribute.Of(command.GetType())}: {KernelJson.Canonical(result.Errors)}");
        }

        return kernel;
    }

    private static TypedError PostInto2027(InMemoryKernel kernel)
    {
        var invoice = new PostSalesInvoice(
            Guid.NewGuid(),
            Customer,
            new DateOnly(2027, 1, 1),
            [new SalesLine("Consulting", 1m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]);
        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(invoice));
        Assert.False(result.Succeeded);
        return Assert.Single(result.Errors, e => e.Code == PeriodErrorCodes.NotOpen);
    }

    [Fact]
    public void E16_period_not_open_carries_the_date_as_an_invariant_arg_and_keeps_an_English_message()
    {
        var error = PostInto2027(NewDistributionKernel());

        var wire = JsonSerializer.SerializeToNode(error, ContractJson.Options)!.AsObject();

        var args = Assert.IsType<JsonObject>(wire["args"]);
        Assert.Equal("2027-01-01", (string?)args["date"]);
        Assert.Contains("2027-01-01", error.Message, StringComparison.Ordinal);
        Assert.Equal("postingDate", error.Field);
    }

    [Fact]
    public void E16_an_error_without_values_has_no_args_member_or_an_empty_one()
    {
        // args is optional: errors that name no value do not need to invent one.
        var error = new TypedError("customer.name-required", "The customer needs a name.", "name", "name-required");

        var args = JsonSerializer.SerializeToNode(error, ContractJson.Options)!["args"];

        Assert.True(args is null || args.AsObject().Count == 0);
    }

    [Fact]
    public void E28_the_next_step_of_period_not_open_is_a_command_on_the_surfaces_open_fiscal_year()
    {
        var error = PostInto2027(NewDistributionKernel());
        var surfaced = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).Commands.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);

        Assert.NotNull(error.Suggestion);
        Assert.Contains(error.Suggestion.Command, surfaced);
        Assert.Equal("company.open-fiscal-year", error.Suggestion.Command);
    }
}
