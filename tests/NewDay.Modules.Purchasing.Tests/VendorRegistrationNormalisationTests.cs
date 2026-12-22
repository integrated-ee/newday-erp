using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/registration-normalisation.md</c> RG9 and RG11 (#419), vendors: <c>vendor.create</c> and
/// <c>vendor.update</c> store the registration number in its compact form under the Estonian pack, refuse what still
/// fails the Estonian rule, and store and check what a localization's <c>finance.party-registration-number</c> answers,
/// asked with kind <c>vendor</c>. Every command is simulated first and must agree with its execution (RG12).
/// </summary>
public sealed class VendorRegistrationNormalisationTests
{
    private static readonly Guid VendorG = new("00000000-0000-4000-8000-0000000f4001");

    private static readonly Guid VendorH = new("00000000-0000-4000-8000-0000000f4002");

    private static readonly StreamId G = PurchaseStreams.Vendor(Company, VendorG);

    private static readonly StreamId H = PurchaseStreams.Vendor(Company, VendorH);

    private static CreateVendor Vendor(Guid id, string name, string? registrationNumber, string? countryCode = null) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, 14, registrationNumber, null, "Peterburi tee 9, Tallinn", null, PartyVatTreatment.Domestic, CountryCode: countryCode);

    private static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new { s.Command, s.Events, s.Records, s.Numbers, s.Errors, s.Warnings }).ToArray());

    private static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Count,
        Versions = kernel.RecordVersions.Count,
        Numbers = kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}#{n.Value}").ToArray(),
    });

    private static ExecutionResult Run(InMemoryKernel kernel, Command command)
    {
        var plan = CommandPlan.Of(command);
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(TestContexts.Default, plan);
        Assert.Equal(before, Snapshot(kernel));
        var executed = kernel.Execute(TestContexts.Default, plan);
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    private static void Ok(InMemoryKernel kernel, Command command)
    {
        var result = Run(kernel, command);
        Assert.True(result.Committed && result.Succeeded, $"Must commit, but got {Json(result.Errors)}");
    }

    private static string? RegistrationOf(InMemoryKernel kernel, StreamId vendor) =>
        (kernel.State<VendorState>(vendor) ?? throw new InvalidOperationException($"{vendor} has no state.")).RegistrationNumber;

    private static string Json(object? value) => KernelJson.Canonical(value);

    [Fact]
    public void RG9_vendor_registration_numbers_are_stored_compact_and_what_still_fails_the_estonian_rule_is_refused()
    {
        var kernel = NewKernel(null);

        Ok(kernel, Vendor(VendorG, "Garage Tools OÜ", " 1234\u00A0567"));
        Assert.Equal("1234567", RegistrationOf(kernel, G));

        Ok(kernel, Vendor(VendorH, "Tööriistad OÜ", "1000 0005", "EE"));
        Assert.Equal("10000005", RegistrationOf(kernel, H));

        var log = kernel.Log.Count;
        var refused = Run(kernel, Vendor(Guid.NewGuid(), "Viga OÜ", "1234 567", "EE"));
        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors, e => e.Code == EstonianPartyNumbers.InvalidRegistrationNumber);
        Assert.Equal(("registrationNumber", EstonianPartyNumbers.RegistrationNumberRule), (error.Field, error.Rule));
        Assert.Equal(log, kernel.Log.Count);

        Ok(kernel, new UpdateVendor(Id(), VendorG, RegistrationNumber: Optional.Of("q-1001")));
        Assert.Equal("Q-1001", RegistrationOf(kernel, G));

        Ok(kernel, new UpdateVendor(Id(), VendorG, RegistrationNumber: Optional.Of("1234567-8 ")));
        Assert.Equal("1234567-8", RegistrationOf(kernel, G));
    }

    [Fact]
    public void RG3a_a_german_vendors_register_number_is_stored_as_typed_trimmed()
    {
        var kernel = NewKernel(null);

        Ok(kernel, Vendor(VendorG, "Werkzeug GmbH", " HRB 12345 B ", "DE"));

        Assert.Equal("HRB 12345 B", RegistrationOf(kernel, G));
    }

    [Fact]
    public void RG7a_a_vendors_country_only_update_re_asks_the_slot_with_the_stored_number()
    {
        var zz = new ZzVendorRegistrationFormModule();
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), zz]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());
        Ok(kernel, Vendor(VendorG, "Garage Tools OÜ", "1-2"));

        Ok(kernel, new UpdateVendor(Id(), VendorG, CountryCode: Optional.Of("ZZ")));

        Assert.Equal("12", RegistrationOf(kernel, G));
        Assert.Contains(zz.Requests, r => r.PartyKind == "vendor" && r.CountryCode == "ZZ" && r.RegistrationNumber == "1-2");
    }

    [Fact]
    public void RG11_the_vendor_side_asks_the_slot_with_kind_vendor_and_stores_its_answer()
    {
        var zz = new ZzVendorRegistrationFormModule();
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), zz]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());

        Ok(kernel, Vendor(VendorG, "Garage Tools OÜ", string.Concat(Enumerable.Repeat("1-", 30)), "ZZ"));
        Assert.Equal(new string('1', 30), RegistrationOf(kernel, G));

        Ok(kernel, Vendor(VendorH, "Tööriistad OÜ", null, "ZZ"));
        Ok(kernel, new UpdateVendor(Id(), VendorH, RegistrationNumber: Optional.Of(" 1-2-3 ")));
        Assert.Equal("123", RegistrationOf(kernel, H));

        Assert.Contains(zz.Requests, r => r.PartyKind == "vendor" && r.CountryCode == "ZZ" && r.RegistrationNumber == "1-2-3");
        Assert.DoesNotContain(zz.Requests, r => r.PartyKind != "vendor");
    }
}

/// <summary>The test localization ZZ of RG11 for vendors: removes every <c>-</c> of a party in ZZ and records the requests.</summary>
public sealed class ZzVendorRegistrationFormModule : IModule
{
    private readonly List<PartyRegistrationNumberRequest> _requests = [];

    public string Name => "testloc-zz";

    public IReadOnlyList<PartyRegistrationNumberRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    public void Register(IModuleBuilder builder) => builder.Provide(PartySlots.RegistrationNumberForm, new Provider(this)).Provide(CountryCodes.Added, new MadeUpCountries.Adding("ZZ"));

    private sealed class Provider(ZzVendorRegistrationFormModule owner) : IChainedProvider<PartyRegistrationNumberRequest, string>
    {
        public string Provide(PartyRegistrationNumberRequest request, string previous, IReadContext reads)
        {
            lock (owner._requests)
            {
                owner._requests.Add(request);
            }

            return request.CountryCode == "ZZ" ? previous.Replace("-", "", StringComparison.Ordinal) : previous;
        }
    }
}
