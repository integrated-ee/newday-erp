using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.ChartOfAccountsGiven;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec posting-groups-setup §4 (PG20–PG22, #58): VAT treatment mappings are readable in Setup
/// (<c>tax-treatment-mapping.list</c>, <c>tax-treatment-mapping</c> record with History and Edit prefill, and Setup grid).
/// </summary>
public sealed class TaxTreatmentMappingReadsTests
{
    private static readonly TaxRate Rate24 = new(new DateOnly(2025, 7, 1), 24m);

    private static InMemoryKernel SetupKernel()
    {
        var kernel = NewKernel();
        Given(
            kernel,
            NewAccount("1310", AccountCategory.Asset),
            NewAccount("2411", AccountCategory.Liability),
            new CreateProductPostingGroup(Id(), "SERVICES", "Services"),
            new CreateProductPostingGroup(Id(), "GOODS", "Goods"),
            new CreateTaxCategory(Id(), "STD", "Standard", TaxTreatment.Normal, [Rate24], new TaxPointRule(TaxPointBasis.DocumentDate), PayableAccount: "2410", DeductibleAccount: "1310"),
            new CreateTaxCategory(Id(), "EU-SVC", "EU services", TaxTreatment.ReverseCharge, [], new TaxPointRule(TaxPointBasis.DocumentDate)),
            new CreateTaxCategory(Id(), "RC-BUY", "RC purchase", TaxTreatment.ReverseCharge, [Rate24], new TaxPointRule(TaxPointBasis.DocumentDate), DeductibleAccount: "1310", ReverseChargePayableAccount: "2411"),
            new CreateTaxCategory(Id(), "EXPORT", "Export", TaxTreatment.ZeroRated, [], new TaxPointRule(TaxPointBasis.DocumentDate)),
            new SetTaxTreatmentMapping(
                Id(),
                PartyVatTreatment.Eu,
                [
                    new TaxTreatmentMappingRow(TaxDirection.Sales, "STD", "EU-SVC", "SERVICES"),
                    new TaxTreatmentMappingRow(TaxDirection.Purchase, "STD", "RC-BUY", "SERVICES"),
                ]),
            new SetTaxTreatmentMapping(
                Id(),
                PartyVatTreatment.NonEu,
                [
                    new TaxTreatmentMappingRow(TaxDirection.Sales, "STD", "EXPORT", "GOODS"),
                ]));

        Given(
            kernel,
            Other,
            new CreateTaxCategory(Id(), "STD", "Standard", TaxTreatment.Normal, [Rate24], new TaxPointRule(TaxPointBasis.DocumentDate)),
            new CreateTaxCategory(Id(), "EU-SVC", "EU services", TaxTreatment.ReverseCharge, [], new TaxPointRule(TaxPointBasis.DocumentDate)),
            new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu, [new TaxTreatmentMappingRow(TaxDirection.Sales, "STD", "EU-SVC")]));
        return kernel;
    }

    [Fact]
    public async Task PG20_vat_treatment_mappings_are_listed_by_treatment_and_scoped_to_company()
    {
        var kernel = SetupKernel();

        var rows = await PagedReadProbe.AllAsync<TaxTreatmentMappingListRow>(kernel, FinanceReadNames.TaxTreatmentMappingList, null, QueryDefinition.DefaultLimit, Ct);

        Assert.Equal(
            [
                new TaxTreatmentMappingListRow("eu", "eu", 2, 1),
                new TaxTreatmentMappingListRow("non-eu", "non-eu", 1, 1),
            ],
            rows);

        var filtered = await PagedReadProbe.AllAsync<TaxTreatmentMappingListRow>(
            kernel,
            FinanceReadNames.TaxTreatmentMappingList,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["treatment"] = "non-eu" },
            QueryDefinition.DefaultLimit,
            Ct);
        Assert.Equal([new TaxTreatmentMappingListRow("non-eu", "non-eu", 1, 1)], filtered);
    }

    [Fact]
    public async Task PG21_a_vat_treatment_mapping_record_shows_its_rows_history_and_edit_prefill()
    {
        var kernel = SetupKernel();

        var eu = await Record(kernel, FinanceReadNames.TaxTreatmentMapping).Read(Scope(kernel), "eu", Ct);
        Assert.NotNull(eu);
        Assert.Equal(FinanceStreams.TaxTreatmentMappingCategory, eu.Stream.Category);
        Assert.Equal(1L, eu.Version);
        Assert.True(Record(kernel, FinanceReadNames.TaxTreatmentMapping).History);

        var view = Assert.IsType<TaxTreatmentMappingView>(eu.Values);
        Assert.Equal("eu", view.Treatment);
        Assert.Equal(
            [
                new TaxTreatmentMappingRowView("sales", "STD", "EU-SVC", "SERVICES"),
                new TaxTreatmentMappingRowView("purchase", "STD", "RC-BUY", "SERVICES"),
            ],
            view.Rows);

        var edit = Assert.Single(Record(kernel, FinanceReadNames.TaxTreatmentMapping).Actions, a => a.Command == "tax.set-treatment-mapping");
        Assert.Equal(("$self", "rows"), (edit.Prefill["treatment"], edit.Prefill["rows"]));

        Assert.Null(await Record(kernel, FinanceReadNames.TaxTreatmentMapping).Read(Scope(kernel), "domestic", Ct));
        Assert.Null(await Record(kernel, FinanceReadNames.TaxTreatmentMapping).Read(Scope(kernel), "other", Ct));

        var otherScope = Scope(kernel) with { Company = Other.Company };
        Assert.Null(await Record(kernel, FinanceReadNames.TaxTreatmentMapping).Read(otherScope, "non-eu", Ct));
        var otherEu = await Record(kernel, FinanceReadNames.TaxTreatmentMapping).Read(otherScope, "eu", Ct);
        Assert.NotNull(otherEu);
        Assert.Single(Assert.IsType<TaxTreatmentMappingView>(otherEu.Values).Rows);
    }

    [Fact]
    public void PG22_vat_treatment_mappings_grid_is_in_setup_section_for_setup_admins()
    {
        var view = NewKernel().Catalog.Views
            .Select(v => JsonElement.Parse(v))
            .Single(v => v.GetProperty("id").GetString() == FinanceReadNames.TaxTreatmentMappingList);

        Assert.Equal("grid", view.GetProperty("kind").GetString());
        Assert.Equal(FinanceReadNames.TaxTreatmentMappingList, view.GetProperty("query").GetString());
        Assert.Equal("setup", view.GetProperty("section").GetProperty("id").GetString());
        Assert.Equal("setup.admin", view.GetProperty("scope").GetString());
        Assert.Equal(55, view.GetProperty("navOrder").GetInt32());
    }
}
