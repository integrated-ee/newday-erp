using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> decisions 1 and 3, the Estonian pack: version 10 defines the customer and
/// vendor number series C and V (C-0001, V-0001); the format of an Estonian registry code (exactly 8 digits) and of an
/// Estonian VAT number (EE and exactly 9 digits, case and spaces ignored), as pure functions and as properties.
/// </summary>
public sealed class EstonianPartyNumberTests
{
    private static readonly Gen<string> Digits = Gen.Char['0', '9'].Array[0, 12].Select(c => new string(c));

    [Fact]
    public void Pack_version_10_defines_the_customer_and_vendor_series_with_four_digits()
    {
        // Series C and V since version 10; spec bank-web BW1 (#370) raised the pack to 11 (series BP), keeping them.
        Assert.True(EstonianSetup.Version >= 10, $"Pack version {EstonianSetup.Version} predates the party series.");
        Assert.Equal(SalesNumberSeries.Customer, EstonianNumberSeries.Customer);
        Assert.Equal(PurchaseNumberSeries.Vendor, EstonianNumberSeries.Vendor);

        var steps = EstonianSetup.Pack.Steps.ToDictionary(s => s.Key, s => s.Create(Guid.Empty), StringComparer.Ordinal);
        Assert.Equal(new DefineNumberSeries(Guid.Empty, "C", "C-", 4), steps["number-series:C"]);
        Assert.Equal(new DefineNumberSeries(Guid.Empty, "V", "V-", 4), steps["number-series:V"]);
        Assert.Equal("C-0001", NumberSeries.Format("C-", 4, 1));
    }

    [Fact]
    public void A_company_on_pack_version_7_gets_the_two_series_on_upgrade_and_then_numbers_its_parties()
    {
        // ADR 0009 item 5: a company on an earlier version receives only what is new; after the upgrade its next customer
        // is C-0001 (series C starts at 0, so parties created before the upgrade never existed for it).
        var pack = EstonianSetup.Pack;
        var v7 = new SetupPack(pack.Code, 7, pack.Country, [.. pack.Steps.Where(s => s.Key is not ("number-series:C" or "number-series:V"))]);
        var context = TestContexts.Default;
        var company = new CreateCompany(Guid.NewGuid(), context.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1));
        var old = Scenario.For(new FinanceModule(), new Localization.EU.EuLocalizationModule(), new OlderPack(v7))
            .GivenExecuted(company)
            .When(new ApplyCountryPack(Guid.NewGuid(), pack.Code));
        Assert.True(old.Executed.Committed, KernelJson.Canonical(old.Executed.Errors));
        Assert.Null(old.Kernel.State<NumberSeriesState>(NumberSeries.Definition(context.Company, "C")));

        var upgraded = new InMemoryKernel(ModuleCatalog.Build([new FinanceModule(), new SalesModule(), new PurchasingModule(), new Localization.EU.EuLocalizationModule(), new EstonianLocalizationModule()]));
        foreach (var recorded in old.Kernel.Log)
        {
            upgraded.Seed(recorded.Stream, recorded.Event);
        }

        var apply = upgraded.Execute(context, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), pack.Code)));
        Assert.True(apply.Committed, KernelJson.Canonical(apply.Errors));
        var customer = upgraded.Execute(context, CommandPlan.Of(new CreateCustomer(Guid.NewGuid(), Guid.NewGuid(), "Acme OÜ", EstonianPostingGroups.Domestic, VatTreatment: PartyVatTreatment.Domestic)));
        var vendor = upgraded.Execute(context, CommandPlan.Of(new CreateVendor(Guid.NewGuid(), Guid.NewGuid(), "Tarnija OÜ", EstonianPostingGroups.Domestic, VatTreatment: PartyVatTreatment.Domestic)));

        Assert.Equal("C-0001", Assert.Single(customer.Numbers).Value);
        Assert.Equal("V-0001", Assert.Single(vendor.Numbers).Value);
    }

    [Theory]
    [InlineData("10000001", true)]
    [InlineData(" 12345678 ", true)]
    [InlineData("1234567", false)]
    [InlineData("123456789", false)]
    [InlineData("1000000A", false)]
    [InlineData("1000 0001", false)]
    [InlineData("1000-0001", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("１２３４５６７８", false)] // full-width digits are not ASCII digits
    public void A_registry_code_is_exactly_8_ascii_digits(string? text, bool expected) =>
        Assert.Equal(expected, EstonianPartyNumbers.IsRegistryCode(text));

    [Theory]
    [InlineData("EE100000001", true)]
    [InlineData("ee100000001", true)]
    [InlineData("EE 100 000 001", true)]
    [InlineData(" Ee100000001 ", true)]
    [InlineData("EE10000000", false)]
    [InlineData("EE1000000010", false)]
    [InlineData("EE10000000A", false)]
    [InlineData("EE-100000001", false)]
    [InlineData("100000001", false)]
    [InlineData("FI12345678", false)]
    [InlineData("EE", false)]
    [InlineData(null, false)]
    public void An_estonian_vat_number_is_EE_and_exactly_9_digits_case_and_spaces_ignored(string? text, bool expected) =>
        Assert.Equal(expected, EstonianPartyNumbers.IsVatNumber(text));

    [Fact]
    public void Any_string_of_digits_is_a_registry_code_exactly_when_it_has_8()
    {
        Digits.Sample(d => Assert.Equal(d.Length == 8, EstonianPartyNumbers.IsRegistryCode(d)), iter: 500);
    }

    [Fact]
    public void EE_and_any_string_of_digits_is_a_vat_number_exactly_when_it_has_9_wherever_spaces_are()
    {
        Gen.Select(Digits, Gen.Int[0, 12], Gen.Bool, (d, space, lower) => (d, space, lower)).Sample(
            sample =>
            {
                var digits = sample.d;
                var spaced = sample.space < digits.Length ? digits.Insert(sample.space, " ") : digits + " ";
                var text = (sample.lower ? "ee" : "EE") + spaced;
                Assert.Equal(digits.Length == 9, EstonianPartyNumbers.IsVatNumber(text));
            },
            iter: 500);
    }

    [Fact]
    public void The_codes_are_owned_by_the_estonian_localization()
    {
        Assert.StartsWith("localization.ee.", EstonianPartyNumbers.InvalidRegistrationNumber, StringComparison.Ordinal);
        Assert.StartsWith("localization.ee.", EstonianPartyNumbers.InvalidVatNumber, StringComparison.Ordinal);
        Assert.Equal(("ee-registry-code", "ee-vat-number"), (EstonianPartyNumbers.RegistrationNumberRule, EstonianPartyNumbers.VatNumberRule));
    }

    /// <summary>Supplies the Estonian pack code with an earlier version's content.</summary>
    private sealed class OlderPack(SetupPack pack) : IModule
    {
        public string Name => "ee-older";

        public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(pack));

        private sealed class Supplier(SetupPack pack) : IChainedProvider<SetupPackRequest, SetupPack?>
        {
            public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
                request.PackCode == pack.Code ? pack : previous;
        }
    }
}
