using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.History;

/// <summary>
/// Spec docs/specs/vat-returns-history.md §2 (VH10–VH14) and VH63, decisions 4–6, 9 and 14: the EE pack offers KMD4
/// (2024), KMD5 (01–06.2025) and KMD6 (from 07.2025) as three versions of KMD, each following its period's official form
/// with KMD6's rules, annexes and settlement; VD from January 2024; the <c>emta</c> channel carries every version's
/// format; the pack's legacy first period is KMD6's.
/// <para>Scenarios covered here: VH10, VH11, VH12, VH13, VH14, VH63, decision 14's EE legacy answer.</para>
/// </summary>
public sealed class KmdVersionTests
{
    private static readonly string[] Kmd4Codes =
        ["1", "1^1", "2", "2^1", "3", "3.1", "3.1.1", "3.2", "3.2.1", "4", "4^1", "5", "5.1", "5.2", "5.3", "5.4", "6", "6.1", "7", "7.1", "8", "9", "10", "11", "12", "13"];

    private static readonly string[] Kmd5Codes =
        ["1", "1^1", "2", "2^1", "2^2", "3", "3.1", "3.1.1", "3.2", "3.2.1", "4", "4^1", "5", "5.1", "5.2", "5.3", "5.4", "6", "6.1", "7", "7.1", "8", "9", "10", "11", "12", "13"];

    private static readonly string[] RateRows = ["1", "1^1", "1^2", "2", "2^1", "2^2", "4"];

    private static TaxReturnBox Kmd6Box(string code) => KmdReturn.Definition.Boxes.Single(b => b.Code == code);

    private static TaxReturnBox BoxOf(TaxReturnDefinition definition, string code) => definition.Boxes.Single(b => b.Code == code);

    private static string Terms(IEnumerable<TaxReturnTerm>? terms) => Json((terms ?? []).OrderBy(t => t.Box, StringComparer.Ordinal).ToArray());

    private static string[] Ask(string slot, string country, string? returnCode = null)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. TaxReturnTestData.Modules(), new SlotProbeModule()]));
        var answered = Assert.IsType<TaxSlotAnswered>(Assert.Single(Run(kernel, new ProbeTaxSlot(Id(), slot, country, returnCode)).Events).Event);
        return [.. answered.Answer];
    }

    [Fact]
    public void VH10_the_pack_offers_three_KMD_versions_and_VD_from_2024_to_Estonia_only_and_they_conform()
    {
        // [SCENARIO] VH10.
        Assert.Equal(["KMD|2024-01-01|kmd4", "KMD|2025-01-01|kmd5", "KMD|2025-07-01|kmd6", "VD|2024-01-01|vd-xml"], Ask("definitions", "EE"));
        Assert.Empty(Ask("definitions", "LV"));
        Assert.Empty(TaxReturnVersions.Problems([.. KmdReturn.Definitions, VdReturn.Definition]));
    }

    [Fact]
    public void VH11_KMD4_has_the_26_rows_of_the_2024_form_with_KMD6s_rules_at_its_rates()
    {
        // [SCENARIO] VH11.
        var kmd4 = KmdReturn.Kmd4Definition;

        Assert.Equal((KmdReturn.Code, 1, new DateOnly(2024, 1, 1), Kmd4Format.FormatCode, true), (kmd4.Code, kmd4.PeriodMonths, kmd4.ValidFrom, kmd4.Format, kmd4.NilReturnRequired));
        Assert.Equal(new TaxReturnDueRule(1, 20), kmd4.Due);
        Assert.Equal(Kmd4Codes, kmd4.Boxes.Select(b => b.Code));
        Assert.All(kmd4.Boxes, b => Assert.True(!string.IsNullOrWhiteSpace(b.Labels.GetValueOrDefault("en")) && !string.IsNullOrWhiteSpace(b.Labels.GetValueOrDefault("et")), $"Box {b.Code} needs English and Estonian labels."));
        Assert.Equal(("Supplies and transactions taxable at 22%", "22% määraga maksustatavad toimingud ja tehingud"), (BoxOf(kmd4, "1").Labels["en"], BoxOf(kmd4, "1").Labels["et"]));

        // The rate rows have KMD6's rules with the version's rate: KMD4 row 1 is KMD6's 22 % row (1²).
        Assert.Equal(Json(Kmd6Box("1^2").Rules), Json(BoxOf(kmd4, "1").Rules));
        Assert.Equal(Json(Kmd6Box("1^1").Rules), Json(BoxOf(kmd4, "1^1").Rules));
        Assert.Equal(Json(Kmd6Box("2").Rules), Json(BoxOf(kmd4, "2").Rules));
        Assert.Equal(Json(Kmd6Box("2^1").Rules), Json(BoxOf(kmd4, "2^1").Rules));
        Assert.Equal(22m, Assert.Single(BoxOf(kmd4, "1").Rules!.Select(r => r.Rate).Distinct()));
        Assert.Equal(
            Terms([new TaxReturnTerm("1", 0.22m), new TaxReturnTerm("1^1", 0.20m), new TaxReturnTerm("2", 0.09m), new TaxReturnTerm("2^1", 0.05m)]),
            Terms(BoxOf(kmd4, "4").Formula));

        // Every other row is KMD6's, rule and labels (12 and 13 included); the annexes are KMD6's.
        foreach (var code in Kmd4Codes.Except(RateRows))
        {
            Assert.Equal(Json(Kmd6Box(code)), Json(BoxOf(kmd4, code)));
        }

        Assert.Equal(Json(KmdReturn.Definition.Annexes), Json(kmd4.Annexes));
        Assert.Equal(Json(KmdReturn.Definition.Labels), Json(kmd4.Labels));
    }

    [Fact]
    public void VH12_KMD5_is_KMD4_plus_row_2_2_at_13_percent_after_2_1()
    {
        // [SCENARIO] VH12.
        var kmd5 = KmdReturn.Kmd5Definition;
        var kmd4 = KmdReturn.Kmd4Definition;

        Assert.Equal((KmdReturn.Code, 1, new DateOnly(2025, 1, 1), Kmd5Format.FormatCode, true), (kmd5.Code, kmd5.PeriodMonths, kmd5.ValidFrom, kmd5.Format, kmd5.NilReturnRequired));
        Assert.Equal(Kmd5Codes, kmd5.Boxes.Select(b => b.Code));
        Assert.Equal(Json(Kmd6Box("2^2").Rules), Json(BoxOf(kmd5, "2^2").Rules));
        Assert.Equal(13m, Assert.Single(BoxOf(kmd5, "2^2").Rules!.Select(r => r.Rate).Distinct()));
        Assert.Equal(Terms([.. BoxOf(kmd4, "4").Formula!, new TaxReturnTerm("2^2", 0.13m)]), Terms(BoxOf(kmd5, "4").Formula));
        foreach (var code in Kmd4Codes.Where(c => c != "4"))
        {
            Assert.Equal(Json(BoxOf(kmd4, code)), Json(BoxOf(kmd5, code)));
        }

        Assert.Equal(Json(KmdReturn.Definition.Annexes), Json(kmd5.Annexes));
        Assert.Equal(new TaxReturnDueRule(1, 20), kmd5.Due);
    }

    [Fact]
    public void VH13_KMD6_stays_as_it_is_and_the_versions_are_listed_oldest_first()
    {
        // [SCENARIO] VH13 (K45, VR10's layout).
        var kmd6 = KmdReturn.Definition;

        Assert.Equal((KmdReturn.Code, 1, new DateOnly(2025, 7, 1), Kmd6Format.FormatCode, 28), (kmd6.Code, kmd6.PeriodMonths, kmd6.ValidFrom, kmd6.Format, kmd6.Boxes.Count));
        Assert.Equal([Kmd4Format.FormatCode, Kmd5Format.FormatCode, Kmd6Format.FormatCode], KmdReturn.Definitions.Select(d => d.Format));
        Assert.Same(kmd6, KmdReturn.Definitions[2]);
        Assert.Equal(
            (new DateOnly(2024, 1, 1), new DateOnly(2025, 1, 1), new DateOnly(2025, 7, 1)),
            (KmdReturn.ValidFrom, KmdReturn.Kmd5From, KmdReturn.Kmd6From));
    }

    [Fact]
    public void VH14_KMD4_and_KMD5_map_their_rows_to_the_rate_elements_in_the_XSDs_order()
    {
        // [SCENARIO] VH14 (decision 6).
        var shared = Kmd6Format.BodyElements.SkipWhile(e => e.Box != "3").ToArray();
        Assert.Equal(("3", "transactionsZeroVat"), shared[0]);
        Assert.Equal(("11", "adjustmentsMinus"), shared[^1]);

        Assert.Equal(
            [("1", "transactions22"), ("1^1", "transactions20"), ("2", "transactions9"), ("2^1", "transactions5"), .. shared],
            Kmd4Format.BodyElements);
        Assert.Equal(
            [("1", "transactions22"), ("1^1", "transactions20"), ("2", "transactions9"), ("2^1", "transactions5"), ("2^2", "transactions13"), .. shared],
            Kmd5Format.BodyElements);
        Assert.Equal(("KMD4", "KMD5", "kmd4", "kmd5"), (Kmd4Format.Version, Kmd5Format.Version, new Kmd4Format().Code, new Kmd5Format().Code));
    }

    [Fact]
    public void Decision9_VD_has_one_definition_from_2024()
    {
        // Decision 9: VdReturn.ValidFrom moves to 2024-01-01 with no second version.
        Assert.Equal(new DateOnly(2024, 1, 1), VdReturn.ValidFrom);
        Assert.Equal(new DateOnly(2024, 1, 1), VdReturn.Definition.ValidFrom);
    }

    [Fact]
    public void VH63_the_emta_channel_carries_every_KMD_version_and_VD()
    {
        // [SCENARIO] VH63.
        Assert.Contains("emta|True|kmd4,kmd5,kmd6,vd-xml", Ask("channels", "EE"));
    }

    [Fact]
    public void Decision14_the_pack_states_its_history_KMD6s_first_period_for_KMD_and_VD()
    {
        // Decision 14: the EE legacy answer; the core names no date.
        Assert.Equal(["2025-07-01"], Ask("legacy", "EE", KmdReturn.Code));
        Assert.Equal(["2025-07-01"], Ask("legacy", "EE", VdReturn.Code));
        Assert.Equal([""], Ask("legacy", "EE", "TEST"));
        Assert.Equal([""], Ask("legacy", "LV", KmdReturn.Code));
    }
}
