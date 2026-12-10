using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.TaxReturns.Tests.Settlement;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.VatReturnsWeb;

/// <summary>
/// Spec docs/specs/vat-returns-web.md §2 (VR10–VR19): one tax period with its filings and the return as it would be
/// filed now, also a period never filed; the preview equals the simulation and what filing commits; reads write nothing.
/// </summary>
public sealed class TaxPeriodPreviewTests
{
    private static readonly string[] BoxCodes =
        ["1", "1^1", "1^2", "2", "2^1", "2^2", "3", "3.1", "3.1.1", "3.2", "3.2.1", "4", "4^1", "5", "5.1", "5.2", "5.3", "5.4", "6", "6.1", "7", "7.1", "8", "9", "10", "11", "12", "13"];

    /// <summary>KMD November of tax-returns K46; every other box 0.00.</summary>
    private static readonly Dictionary<string, decimal> NovemberBoxes = new(StringComparer.Ordinal)
    {
        ["1"] = 3700.00m, ["2"] = 100.00m, ["3"] = 2600.00m, ["3.1"] = 1300.00m, ["3.1.1"] = 1000.00m, ["3.2"] = 1000.00m, ["4"] = 897.00m,
        ["5"] = 609.60m, ["6"] = 1200.00m, ["6.1"] = 1000.00m, ["7"] = 100.00m, ["8"] = 200.00m, ["12"] = 287.40m, ["13"] = 0.00m,
    };

    [Fact]
    public async Task VR10_a_period_never_filed_is_read_with_its_layout_and_the_preview_of_the_golden_file()
    {
        // [SCENARIO] VR10.
        var kernel = KmdNovember();
        var log = kernel.Log.Count;
        var states = StatesJson(kernel);

        var detail = await DetailAsync(kernel, Kmd, November);

        Assert.Equal(
            (Kmd, November, Nov(30), (DateOnly?)new DateOnly(2026, 12, 20), TaxPeriodStatus.Open, true, true, true, false),
            (detail.ReturnCode, detail.Start, detail.End, detail.DueDate, detail.Status, detail.Overdue, detail.Ended, detail.Required, detail.FilingPending));
        Assert.Empty(detail.Filings);
        Assert.Empty(detail.LateDocuments);

        // The layout is the definition's form: every box in form order with its labels; formula boxes with their terms.
        Assert.Equal(BoxCodes, detail.Layout.Boxes.Select(b => b.Code));
        foreach (var box in KmdReturn.Definition.Boxes)
        {
            var shown = detail.Layout.Boxes.Single(b => b.Code == box.Code);
            Assert.Equal((box.Labels["en"], box.Labels["et"], box.Clamp), (shown.Labels["en"], shown.Labels["et"], shown.Clamp));
            Assert.Equal(Json(box.Formula), Json(shown.Formula));
        }

        Assert.Equal(TaxReturnClamp.PositivePart, detail.Layout.Boxes.Single(b => b.Code == "12").Clamp);
        Assert.Null(detail.Layout.Boxes.Single(b => b.Code == "1").Formula);
        Assert.Equal(
            [(KmdReturn.SalesAnnex, TaxReturnAnnexGrouping.PerDocument), (KmdReturn.PurchasesAnnex, TaxReturnAnnexGrouping.PerDocument)],
            detail.Layout.Annexes.Select(a => (a.Code, a.Grouping)));
        Assert.All(detail.Layout.Annexes, a => Assert.Empty(a.Columns));

        // The preview: K46's boxes and K47's file, nothing refused, the channels that carry kmd6.
        var preview = detail.Preview;
        Assert.Equal(TaxReturnNextStep.File, preview.Next);
        Assert.Equal(BoxCodes, preview.Return.Boxes.Select(b => b.Code));
        Assert.All(preview.Return.Boxes, b => Assert.True(b.Amount == NovemberBoxes.GetValueOrDefault(b.Code), $"Box {b.Code}: expected {NovemberBoxes.GetValueOrDefault(b.Code)}, got {b.Amount}."));
        Assert.NotNull(preview.File);
        Assert.Equal(("KMD-12345678-2026-11.xml", "application/xml"), (preview.File!.FileName, preview.File.MediaType));
        Assert.Equal(GoldenKmdNovember(), preview.File.Content);
        Assert.Equal(Sha256(preview.File.Content), preview.File.Hash);
        Assert.Empty(preview.Errors);
        Assert.Null(preview.Difference);
        Assert.Equal([TaxFilingChannels.Manual, KmdReturn.ChannelCode], preview.Channels.Select(c => c.Code));

        // A read writes nothing.
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(states, StatesJson(kernel));
    }

    [Fact]
    public async Task VR11_every_lines_box_names_its_documents_and_a_formula_box_none()
    {
        // [SCENARIO] VR11: box 1 is normal sales at 24 % and reverse-charged purchases at 24 %.
        var detail = await DetailAsync(KmdNovember(), Kmd, November);

        var box1 = detail.Preview.Return.Boxes.Single(b => b.Code == "1");
        Assert.Equal(
            Json(new[]
            {
                new TaxReturnSource(TaxDocumentKinds.PurchaseInvoice, "PI-3", 200.00m),
                new TaxReturnSource(TaxDocumentKinds.PurchaseInvoice, "PI-4", 1000.00m),
                new TaxReturnSource(TaxDocumentKinds.PurchaseInvoice, "PI-5", 100.00m),
                new TaxReturnSource(TaxDocumentKinds.SalesCreditMemo, "SC-1", -350.00m),
                new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-1", 350.00m),
                new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-2", 1500.00m),
                new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-3", 900.00m),
            }),
            Json(box1.Sources));
        Assert.Equal(box1.Amount, box1.Sources.Sum(s => s.Amount));
        Assert.Empty(detail.Preview.Return.Boxes.Single(b => b.Code == "4").Sources);

        var infA = detail.Preview.Return.Annexes.Single(a => a.Code == KmdReturn.SalesAnnex);
        Assert.Equal([("SI-1", 24m), ("SI-2", 24m), ("SI-2", 9m), ("SC-1", 24m)], infA.Rows.Select(r => (r.DocumentNo, r.Rate!.Value)));
    }

    [Fact]
    public async Task VR12_the_preview_equals_the_simulation_and_filing_with_its_hash_commits_exactly_it()
    {
        // [SCENARIO] VR12.
        var kernel = KmdNovember();
        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;

        var simulated = Filed(Simulate(kernel, File(Kmd, November, TaxFilingChannels.Manual)));
        Assert.Equal(Json(simulated.Return), Json(preview.Return));
        Assert.Equal(Json(simulated.File), Json(preview.File));

        var filed = Filed(Run(kernel, File(Kmd, November, TaxFilingChannels.Manual, preview.File!.Hash)));
        var after = await DetailAsync(kernel, Kmd, November);

        Assert.Equal(TaxPeriodStatus.Filed, after.Status);
        Assert.Equal(Json(preview.File), Json(Assert.Single(after.Filings).File));
        Assert.Equal(Json(filed.File), Json(after.Filings[0].File));
        Assert.Equal(TaxReturnNextStep.None, after.Preview.Next);
        Assert.NotNull(after.Preview.Difference);
        Assert.Empty(after.Preview.Difference!.Boxes);
        Assert.Empty(after.Preview.Difference.Annexes);
        Assert.Equal(filed.File.Hash, after.Preview.File!.Hash);
        Assert.False(after.Overdue);
    }

    [Fact]
    public async Task VR13_a_filed_period_with_a_late_document_previews_the_amendment_it_needs()
    {
        // [SCENARIO] VR13.
        var kernel = KmdNovember(File(Kmd, November));
        var late = Posted(Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m))));

        var detail = await DetailAsync(kernel, Kmd, November);

        Assert.Equal((TaxPeriodStatus.Filed, TaxReturnNextStep.Amend), (detail.Status, detail.Preview.Next));
        Assert.Equal([late], detail.LateDocuments);
        var difference = detail.Preview.Difference!;
        Assert.Equal(
            Json(new[]
            {
                new TaxReturnBoxChange("1", 3700.00m, 4200.00m, 500.00m),
                new TaxReturnBoxChange("4", 897.00m, 1017.00m, 120.00m),
                new TaxReturnBoxChange("12", 287.40m, 407.40m, 120.00m),
            }),
            Json(difference.Boxes));
        var annex = Assert.Single(difference.Annexes);
        Assert.Equal(KmdReturn.SalesAnnex, annex.Code);
        var added = Assert.Single(annex.Added);
        Assert.Equal((late.No, 24m, 500.00m), (added.DocumentNo, added.Rate!.Value, added.Base));
        Assert.Empty(annex.Removed);

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, November, TaxFilingChannels.Manual, detail.Preview.File!.Hash)));
        Assert.Equal(Json(difference), Json(amended.Difference));
        Assert.Equal(TaxReturnNextStep.None, (await DetailAsync(kernel, Kmd, November)).Preview.Next);
    }

    [Fact]
    public async Task VR14_late_documents_that_change_nothing_still_ask_for_the_amendment_that_clears_them()
    {
        // [SCENARIO] VR14 / K25: D stays below the INF threshold.
        var kernel = KmdNovember(File(Kmd, November));
        var invoice = Posted(Run(kernel, SaleDated(CustomerD, Dec(10), Nov(27), Services(1m, 400.00m))));
        var credit = Posted(Run(kernel, SalesCredit(invoice.No, Dec(11), Nov(28))));

        var detail = await DetailAsync(kernel, Kmd, November);

        Assert.Equal(TaxReturnNextStep.Amend, detail.Preview.Next);
        Assert.Equal([invoice, credit], detail.LateDocuments);
        Assert.Empty(detail.Preview.Difference!.Boxes);
        Assert.Empty(detail.Preview.Difference.Annexes);
    }

    [Theory]
    [InlineData("NOPE", "2026-11-01", "vat.return-unknown", "returnCode")]
    [InlineData("KMD", "2026-11-15", "vat.period-start-invalid", "periodStart")]
    [InlineData("KMD", "2023-12-01", "vat.period-before-definition", "periodStart")] // vat-returns-history section 8: was 2025-06-01
    public async Task VR15_an_unknown_return_or_a_date_that_starts_no_period_is_refused_with_the_filings_codes(string code, string start, string error, string field)
    {
        // [SCENARIO] VR15.
        var kernel = KmdNovember();

        var refused = await Assert.ThrowsAsync<TaxReturnReadException>(() => DetailAsync(kernel, code, DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal((error, field), (refused.Error.Code, refused.Error.Field));
    }

    [Fact]
    public async Task VR16_a_company_without_a_registration_number_sees_the_boxes_and_why_there_is_no_file()
    {
        // [SCENARIO] VR16 / K51.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TaxReturnTestData.Modules()));
        foreach (var command in new Command[] { NewCompany(registrationNo: null), ApplyPack() }.Concat(Parties()).Concat(NovemberDocuments()))
        {
            Run(kernel, command);
        }

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;

        Assert.Equal(3700.00m, Box(preview.Return, "1"));
        Assert.Null(preview.File);
        Assert.Equal(EstonianVatReturnErrors.RegistrationCodeRequired, Assert.Single(preview.Errors).Code);
        Assert.Equal(TaxReturnNextStep.File, preview.Next);
    }

    [Fact]
    public async Task VR17_the_authoritys_answer_pending_then_accepted_is_shown_on_the_filing()
    {
        // [SCENARIO] VR17 (pending, accepted).
        var kernel = KmdNovember(File(Kmd, November, KmdReturn.ChannelCode));

        var pending = await DetailAsync(kernel, Kmd, November);
        Assert.Equal((true, TaxReturnNextStep.None, TaxFilingStatus.Pending), (pending.FilingPending, pending.Preview.Next, Assert.Single(pending.Filings).Status));

        Assert.Equal(TaxFilingOutcome.Accepted, await WorkAsync(kernel, new LocalEmtaFilingChannel()));
        var accepted = await DetailAsync(kernel, Kmd, November);
        var filing = Assert.Single(accepted.Filings);
        Assert.Equal((TaxFilingStatus.Accepted, "LOCAL-" + filing.File.Hash["sha256:".Length..][..12]), (filing.Status, filing.Reference));
        Assert.Equal((TaxPeriodStatus.Filed, false, TaxReturnNextStep.None), (accepted.Status, accepted.FilingPending, accepted.Preview.Next));
    }

    [Fact]
    public async Task VR17_a_rejected_filing_shows_the_problems_and_the_period_is_to_file_again()
    {
        // [SCENARIO] VR17 (rejected).
        var kernel = KmdNovember(File(Kmd, November, KmdReturn.ChannelCode));
        Assert.Equal(TaxFilingOutcome.Rejected, await WorkAsync(kernel, new RejectingEmtaChannel("period-closed")));

        var detail = await DetailAsync(kernel, Kmd, November);

        var filing = Assert.Single(detail.Filings);
        Assert.Equal((TaxFilingStatus.Rejected, (string?)null), (filing.Status, filing.Reference));
        Assert.Equal(["period-closed"], filing.Problems);
        Assert.Equal((TaxPeriodStatus.Open, false, TaxReturnNextStep.File), (detail.Status, detail.FilingPending, detail.Preview.Next));
        Assert.Equal(GoldenKmdNovember(), detail.Preview.File!.Content);
    }

    [Fact]
    public async Task VR18_the_preview_shows_the_settlement_refusal_filing_would_meet()
    {
        // [SCENARIO] VR18 / vat-settlement V32: TEST's PAYABLE leaves out self-assessed output tax.
        var setup = new TaxSettlementSetup(SettlementTestModule.Authority, EstonianAccounts.Rounding, [new TaxReturnTerm("PAYABLE", 1m), new TaxReturnTerm("REFUND", -1m)]);
        var kernel = NewKernel(CoreModules().Append(new SettlementTestModule(false, (Test, setup))).ToArray(), NovemberDocuments());

        var preview = (await DetailAsync(kernel, Test, November)).Preview;

        var error = Assert.Single(preview.Errors);
        Assert.Equal(("vat.settlement-difference", "declared-equals-booked"), (error.Code, error.Rule));
        Assert.True(Try(kernel, File(Test, November)).Errors.Any(e => e.Code == error.Code), "Filing must be refused with the error the preview shows.");
    }

    [Fact]
    public async Task VR19_an_unfinished_period_can_be_previewed()
    {
        // [SCENARIO] VR19: 21 Jan 2027, KMD January 2027.
        var detail = await DetailAsync(KmdNovember(), Kmd, January2027);

        Assert.Equal((false, TaxPeriodStatus.Open, TaxReturnNextStep.File, false), (detail.Ended, detail.Status, detail.Preview.Next, detail.Overdue));
        Assert.All(detail.Preview.Return.Boxes, b => Assert.Equal(0.00m, b.Amount));
    }
}
