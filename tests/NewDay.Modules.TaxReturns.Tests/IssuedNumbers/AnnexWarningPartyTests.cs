using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.IssuedNumbers.IssuedNumbersTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.IssuedNumbers;

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> section 7 (CW56, CW57; amends IN30 of
/// <c>issued-numbers-and-annex-warnings.md</c>): the VAT annex warning names its party by kind, id and number, never by
/// name; the period read adds <c>warningParties</c> with the party's current name, which nothing stores; the filed
/// command's audit record keeps the warning without the name.
/// </summary>
public sealed class AnnexWarningPartyTests
{
    private const string InfA = KmdReturn.SalesAnnex;

    private static InMemoryKernel FNovemberKernel() => KmdNovember([NewF(), .. FNovember()]);

    [Fact]
    public async Task CW56_the_KMD_preview_names_F_by_kind_id_and_number_and_its_warning_parties_carry_the_current_name()
    {
        // [SCENARIO] CW56
        var kernel = FNovemberKernel();
        // Erratum 20: the spec's given says C-0006, but the issued-numbers test data numbers F as the kernel draws it
        // (C-0005 today). The scenario is about kind, id and number, so the test uses the number F actually has.
        var number = CustomerNo(kernel, CustomerF);
        Assert.Matches("^C-[0-9]{4}$", number);

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;

        var warning = Assert.Single(preview.Warnings);
        Assert.Equal((TaxReturnErrors.AnnexIdentifierMissing, "annexes", "annex-identifier"), (warning.Code, warning.Field, warning.Rule));
        Assert.Equal(
            ExpectedArgs(
                ("annex", "INF-A"),
                ("partyKind", "customer"),
                ("partyId", "00000000-0000-4000-8000-0000000c4001"),
                ("partyNumber", number!),
                ("amount", "7378.00"),
                ("threshold", "1000.00"),
                ("documents", "SI-7, SI-8"),
                ("confirmKey", "INF-A:p:customer:00000000-0000-4000-8000-0000000c4001")),
            ArgsJson(warning));
        Assert.DoesNotContain(Foxtrot, warning.Message, StringComparison.Ordinal);
        Assert.StartsWith($"A party ({number}) reaches the INF-A threshold", warning.Message, StringComparison.Ordinal);
        Assert.Null(ShippedWarnings.Violation(warning, ShippedWarnings.All));

        var parties = JsonNode.Parse(Json(preview.WarningParties))!.AsArray();
        var party = Assert.Single(parties)!;
        Assert.Equal(
            (FKey(), "customer", CustomerF.ToString("D"), Foxtrot),
            ((string?)party["confirmKey"], (string?)party["partyKind"], (string?)party["partyId"], (string?)party["name"]));
    }

    [Fact]
    public async Task The_warning_parties_follow_the_warnings_order_and_show_the_name_as_it_is_now()
    {
        // Section 7: one entry per annex warning in the same order; the name is read now, so a rename shows at once while
        // the warning itself is unchanged.
        var kernel = KmdNovember([NewF(), .. FNovember(), NewG()]);
        Run(kernel, Purchase(VendorG, "GT-1", Nov(10), Nov(10), Bought(1m, 1500.00m)));
        var before = (await DetailAsync(kernel, Kmd, November)).Preview;
        Run(kernel, new UpdateCustomer(Id(), CustomerF, Name: "Foxtrot Group OÜ"));

        var after = (await DetailAsync(kernel, Kmd, November)).Preview;

        Assert.Equal(Json(before.Warnings), Json(after.Warnings));
        var parties = JsonNode.Parse(Json(after.WarningParties))!.AsArray();
        Assert.Equal(
            after.Warnings.Select(w => (w.Args!["confirmKey"], w.Args["partyKind"], w.Args["partyId"])).ToArray(),
            parties.Select(p => ((string)p!["confirmKey"]!, (string)p["partyKind"]!, (string)p["partyId"]!)).ToArray());
        Assert.Equal(new[] { "Foxtrot Group OÜ", GarageTools }, parties.Select(p => (string?)p!["name"]).ToArray());
        Assert.Equal("vendor", after.Warnings[1].Args!["partyKind"]);
        Assert.Equal(VendorNo(kernel, VendorG), after.Warnings[1].Args!.GetValueOrDefault("partyNumber"));
    }

    [Fact]
    public async Task CW57_filing_with_the_key_stores_CW56s_warning_without_the_name()
    {
        // [SCENARIO] CW57
        var kernel = FNovemberKernel();
        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;
        var command = FileConfirming(Kmd, November, preview.File!.Hash, FKey());

        var result = Run(kernel, command);

        Assert.True(result.Committed, Json(result.Errors));
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == command.CommandId);
        var stored = Assert.Single(audit.Warnings, w => w.Code == TaxReturnErrors.AnnexIdentifierMissing);
        Assert.Equal(Json(Assert.Single(preview.Warnings)), Json(stored));
        Assert.DoesNotContain(Foxtrot, Json(audit.Warnings), StringComparison.Ordinal);
        Assert.Equal(Json(result.Warnings), Json(audit.Warnings));
    }
}
