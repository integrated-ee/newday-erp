using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// A test localization for country ZZ (spec registration-normalisation RG11): fills
/// <see cref="PartySlots.RegistrationNumberForm"/> so the core is seen to ask the slot, store its answer and run every
/// check on it, knowing no country. For a party in ZZ it removes every <c>-</c> and turns every <c>X</c> into <c>0</c>;
/// it records each request it is asked.
/// </summary>
public sealed class ZzRegistrationFormModule : IModule
{
    private readonly List<PartyRegistrationNumberRequest> _requests = [];

    public string Name => "testloc-zz";

    /// <summary>Every request the slot was asked, in order (simulations included).</summary>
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

    private sealed class Provider(ZzRegistrationFormModule owner) : IChainedProvider<PartyRegistrationNumberRequest, string>
    {
        public string Provide(PartyRegistrationNumberRequest request, string previous, IReadContext reads)
        {
            lock (owner._requests)
            {
                owner._requests.Add(request);
            }

            return request.CountryCode == "ZZ" ? previous.Replace("-", "", StringComparison.Ordinal).Replace('X', '0') : previous;
        }
    }
}

/// <summary>Test setup only: saves customer <paramref name="CustomerId"/>'s registration number exactly as given, as stored before #419.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="RegistrationNumber">The number as entered before normalisation.</param>
[ContractName("testlegacy-sales-registration.set")]
public sealed record SetLegacyRegistration(Guid CommandId, Guid CustomerId, string RegistrationNumber) : Command(CommandId);

/// <summary>Stands in for a party record written before spec registration-normalisation. Never shipped.</summary>
public sealed class LegacySalesRegistrationModule : IModule
{
    public string Name => "testlegacy-sales-registration";

    public void Register(IModuleBuilder builder) => builder.Handle<SetLegacyRegistration>((c, reads) =>
    {
        var stream = SalesStreams.Customer(reads.Context.Company, c.CustomerId);
        var state = reads.Get<CustomerState>(stream)!;
        return Decision.Save(stream, state with { RegistrationNumber = c.RegistrationNumber, Version = state.Version + 1 });
    });
}

/// <summary>
/// Spec <c>docs/specs/registration-normalisation.md</c> §1 (#419), customers: with the Estonian pack applied,
/// <c>customer.create</c> and <c>customer.update</c> store the registration number in its compact form (white space and
/// format characters removed, upper case; hyphens, dots and slashes kept) and every check sees that form; what still
/// fails a rule is refused as before; without the pack the core stores it as entered (trimmed); a localization's
/// <c>finance.party-registration-number</c> answer is what is checked and stored. Every command is simulated first and
/// must agree with its execution (RG12).
/// </summary>
public sealed class RegistrationNormalisationTests
{
    private static readonly Guid CustomerF = new("00000000-0000-4000-8000-0000000c4001");

    private static readonly StreamId F = SalesStreams.Customer(Company, CustomerF);

    /// <summary>Customer F "Foxtrot Net OÜ" (no country unless given) with <paramref name="registration"/>.</summary>
    private static CreateCustomer NewF(string? registration, string? countryCode = null) =>
        Customer(CustomerF, "Foxtrot Net OÜ", registrationNumber: registration, countryCode: countryCode);

    /// <summary>A kernel with the pack applied, the legacy module and <paramref name="more"/> (each the given module or modules).</summary>
    private static InMemoryKernel With(params IModule[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), .. more]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());
        return kernel;
    }

    // --- RG1 white space and format characters ---------------------------------------------------------------------------

    [Theory]
    [InlineData(" 1234 567 ")]
    [InlineData("1234\u00A0567")]
    [InlineData("1234\t567")]
    [InlineData("\u200B1234567\uFEFF")]
    [InlineData("1 2 3 4 5 6 7")]
    [InlineData("1234\u202F567")]
    public void RG1_a_registration_number_is_stored_without_white_space_or_format_characters(string entered)
    {
        var kernel = Books();

        Ok(kernel, NewF(entered));

        Assert.Equal("1234567", StateOf(kernel, F).RegistrationNumber);
    }

    [Fact]
    public void RG1_the_next_invoice_carries_the_compact_number_in_its_snapshot()
    {
        var kernel = Books(NewF("1234\u00A0567"));

        var posted = Ok(kernel, new PostSalesInvoice(Id(), CustomerF, Nov5, [Line(1m, 10.00m)]));

        var invoice = Assert.Single(posted.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
        Assert.Equal("1234567", invoice.Customer!.RegistrationNumber);
    }

    // --- RG2 an Estonian party's spaced registry code is accepted -------------------------------------------------------

    [Theory]
    [InlineData("1000 0005")]
    [InlineData("1000\u00A00005")]
    [InlineData("\u202F10000005 ")]
    public void RG2_a_party_in_Estonia_with_a_spaced_8_digit_registry_code_is_accepted_and_stored_compact(string entered)
    {
        var kernel = Books();

        Ok(kernel, NewF(entered, "EE"));

        Assert.Equal(("10000005", "EE"), (StateOf(kernel, F).RegistrationNumber, StateOf(kernel, F).CountryCode));
    }

    // --- RG3 case, hyphens, dots, slashes ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("q-1001", null, "Q-1001")]
    [InlineData("q - 1001", null, "Q-1001")]
    [InlineData("12.345.678", null, "12.345.678")]
    [InlineData("ab 12/3", null, "AB12/3")]
    [InlineData("a\u00FC-1", null, "A\u00FC-1")] // only ASCII a-z is upper-cased
    [InlineData("1000 0005", "EE", "10000005")]
    public void RG3_letters_are_stored_upper_case_and_hyphens_dots_and_slashes_are_kept(string entered, string? country, string expected)
    {
        var kernel = Books();

        Ok(kernel, NewF(entered, country));

        Assert.Equal(expected, StateOf(kernel, F).RegistrationNumber);
    }

    // --- RG3a a foreign party's number is only trimmed --------------------------------------------------------------------

    [Theory]
    [InlineData(" 1234567-8 ", "FI", "1234567-8")]
    [InlineData("q-1001", "FI", "q-1001")]
    [InlineData("HRB 12345 B", "DE", "HRB 12345 B")]
    [InlineData(" hrb 12345 b ", "DE", "hrb 12345 b")]
    public void RG3a_a_foreign_partys_number_is_only_trimmed(string entered, string country, string expected)
    {
        var kernel = Books();

        Ok(kernel, NewF(entered, country));

        Assert.Equal(expected, StateOf(kernel, F).RegistrationNumber);
    }

    // --- RG4 what normalisation cannot fix is refused as before ---------------------------------------------------------

    [Theory]
    [InlineData("1234 567")]
    [InlineData("1000-0005")]
    [InlineData("1000.0005")]
    [InlineData("1000 000 5 1")]
    public void RG4_a_party_in_Estonia_whose_compact_number_is_not_8_digits_is_refused_and_nothing_is_saved(string entered)
    {
        var kernel = Books();

        var error = Refused(kernel, EstonianPartyNumbers.InvalidRegistrationNumber, "registrationNumber", NewF(entered, "EE"));

        Assert.Equal(EstonianPartyNumbers.RegistrationNumberRule, error.Rule);
        Assert.Null(kernel.State<CustomerState>(F));
    }

    // --- RG5 nothing left is none ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("\u200B")]
    [InlineData(" \u00A0 ")]
    public void RG5_a_number_of_only_white_space_or_format_characters_is_none(string entered)
    {
        var kernel = Books();

        Ok(kernel, NewF(entered));

        Assert.Null(StateOf(kernel, F).RegistrationNumber);
    }

    [Fact]
    public void RG5_an_update_giving_only_a_format_character_clears_the_number()
    {
        var kernel = Books(NewF("1234567"));

        Ok(kernel, new UpdateCustomer(Id(), CustomerF, RegistrationNumber: Optional.Of("\u200B")));

        Assert.Null(StateOf(kernel, F).RegistrationNumber);
    }

    // --- RG6 the length cap counts the compact number --------------------------------------------------------------------

    [Fact]
    public void RG6_the_length_cap_counts_the_compact_number()
    {
        var ten = "1234567890";
        var fifty = string.Join(' ', Enumerable.Repeat(ten, 5));      // 54 characters, 50 digits
        var fiftyOne = string.Join(' ', Enumerable.Repeat(ten, 5)) + " 1"; // 56 characters, 51 digits
        var kernel = Books();

        Ok(kernel, NewF(fifty));
        Assert.Equal(string.Concat(Enumerable.Repeat(ten, 5)), StateOf(kernel, F).RegistrationNumber);

        var error = Refused(kernel, SalesErrors.CustomerRegistrationNumberTooLong, "registrationNumber", Customer(CustomerD, "Beta AS", registrationNumber: fiftyOne));
        Assert.Equal("max-length", error.Rule);
        Assert.Equal("50", error.Args!["max"]);
    }

    [Fact]
    public void RG6_a_raw_number_over_200_characters_is_refused_before_the_slot_is_asked()
    {
        var zz = new ZzRegistrationFormModule();
        var kernel = With(zz);
        var twoHundred = "1" + new string(' ', 198) + "2";
        var twoHundredOne = "1" + new string(' ', 199) + "2";

        Ok(kernel, NewF(twoHundred));
        Assert.Equal("12", StateOf(kernel, F).RegistrationNumber);

        var error = Refused(kernel, SalesErrors.CustomerRegistrationNumberTooLong, "registrationNumber", Customer(CustomerD, "Beta AS", registrationNumber: twoHundredOne));
        Assert.Equal(("max-length", "50"), (error.Rule, error.Args!["max"]));
        Assert.Contains(zz.Requests, r => r.RegistrationNumber == twoHundred);
        Assert.DoesNotContain(zz.Requests, r => r.RegistrationNumber.Length > 200);
    }

    // --- RG7 updates ------------------------------------------------------------------------------------------------------

    [Fact]
    public void RG7_an_update_stores_the_compact_number_and_is_checked_on_it()
    {
        var kernel = Books(NewF("1234567"));

        var same = Ok(kernel, new UpdateCustomer(Id(), CustomerF, RegistrationNumber: Optional.Of(" 1234 567")));
        Assert.Equal("1234567", StateOf(kernel, F).RegistrationNumber);
        Assert.Empty(same.Warnings);

        Refused(kernel, EstonianPartyNumbers.InvalidRegistrationNumber, "registrationNumber", new UpdateCustomer(Id(), CustomerF, RegistrationNumber: Optional.Of("1234 567"), CountryCode: Optional.Of("EE")));

        Ok(kernel, new UpdateCustomer(Id(), CustomerF, RegistrationNumber: Optional.Of("1000 0005"), CountryCode: Optional.Of("EE")));
        Assert.Equal(("10000005", "EE"), (StateOf(kernel, F).RegistrationNumber, StateOf(kernel, F).CountryCode));
    }

    [Fact]
    public void RG7_an_update_that_does_not_give_the_number_leaves_it_as_stored()
    {
        var kernel = Books(NewF("q-1001"));
        Assert.Equal("Q-1001", StateOf(kernel, F).RegistrationNumber);

        Ok(kernel, new UpdateCustomer(Id(), CustomerF, Name: "Foxtrot Grupp OÜ"));

        Assert.Equal(("Q-1001", "Foxtrot Grupp OÜ"), (StateOf(kernel, F).RegistrationNumber, StateOf(kernel, F).Name));
    }

    // --- RG7a a country-only update asks the slot again with the stored number ------------------------------------------

    [Fact]
    public void RG7a_a_country_only_update_re_asks_the_slot_with_the_stored_number_and_stores_the_answer()
    {
        var zz = new ZzRegistrationFormModule();
        var kernel = With(zz);
        Ok(kernel, Customer(CustomerC, CustomerName, registrationNumber: "1-2"));
        Assert.Equal("1-2", StateOf(kernel, C).RegistrationNumber);

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, CountryCode: Optional.Of("ZZ")));

        Assert.Equal(("12", "ZZ"), (StateOf(kernel, C).RegistrationNumber, StateOf(kernel, C).CountryCode));
        Assert.Contains(zz.Requests, r => r.RegistrationNumber == "1-2" && r.CountryCode == "ZZ" && r.PartyKind == "customer");
    }

    [Fact]
    public void RG7a_a_legacy_spaced_number_becomes_compact_and_valid_when_the_country_is_set_to_EE()
    {
        var kernel = With(new LegacySalesRegistrationModule());
        Ok(kernel, NewF(null));
        Ok(kernel, new SetLegacyRegistration(Id(), CustomerF, "1000 0005"));
        Assert.Equal("1000 0005", StateOf(kernel, F).RegistrationNumber);

        Ok(kernel, new UpdateCustomer(Id(), CustomerF, CountryCode: Optional.Of("EE")));

        Assert.Equal(("10000005", "EE"), (StateOf(kernel, F).RegistrationNumber, StateOf(kernel, F).CountryCode));
    }

    [Fact]
    public void RG7a_a_country_only_update_whose_answer_fails_a_rule_is_refused_on_the_country()
    {
        var kernel = Books(NewF("Q-1001"));

        var error = Refused(kernel, EstonianPartyNumbers.InvalidRegistrationNumber, "countryCode", new UpdateCustomer(Id(), CustomerF, CountryCode: Optional.Of("EE")));

        Assert.Equal(EstonianPartyNumbers.RegistrationNumberRule, error.Rule);
        Assert.Equal(("Q-1001", (string?)null), (StateOf(kernel, F).RegistrationNumber, StateOf(kernel, F).CountryCode));
    }

    // --- RG8 duplicates --------------------------------------------------------------------------------------------------

    [Fact]
    public void RG8_a_spaced_duplicate_is_stored_compact_and_warns_naming_the_other_customer()
    {
        var kernel = Books(Customer(CustomerC, CustomerName, registrationNumber: "10000001"));

        var result = Ok(kernel, Customer(CustomerD, "Beta AS", registrationNumber: "1000\u00A00001"));

        Assert.Equal("10000001", StateOf(kernel, D).RegistrationNumber);
        var warning = Assert.Single(result.Warnings, w => w.Code == SalesErrors.CustomerDuplicateRegistrationNumber);
        Assert.Equal(("registrationNumber", CustomerC.ToString("D"), "C-0001"), (warning.Field, warning.Args!["customerId"], warning.Args["number"]));
    }

    [Fact]
    public void RG8_the_duplicate_index_compares_the_slots_answer_not_the_input()
    {
        var kernel = With(new ZzRegistrationFormModule());
        Ok(kernel, Customer(CustomerC, CustomerName, registrationNumber: "10000001"));

        // "1X000001" compares as 1X000001 on its own; ZZ's answer is 10000001, C's number.
        var result = Ok(kernel, Customer(CustomerD, "Beta AS", registrationNumber: "1X000001", countryCode: "ZZ"));

        Assert.Equal("10000001", StateOf(kernel, D).RegistrationNumber);
        var warning = Assert.Single(result.Warnings, w => w.Code == SalesErrors.CustomerDuplicateRegistrationNumber);
        Assert.Equal((CustomerC.ToString("D"), "C-0001"), (warning.Args!["customerId"], warning.Args["number"]));
    }

    // --- RG10 the core has no rule ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(" 1234 567 ", "1234 567")]
    [InlineData("q-1001", "q-1001")]
    public void RG10_without_the_estonian_pack_the_number_is_stored_as_entered_trimmed(string entered, string expected)
    {
        // As P23: the Estonian content applied under another pack code, so no Estonian rule runs.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new PackAs(EstonianContentAsXx())]));
        Given(kernel, TestContexts.Default, NewCompany(), new ApplyCountryPack(Id(), "XX"));

        Ok(kernel, NewF(entered));

        Assert.Equal(expected, StateOf(kernel, F).RegistrationNumber);
    }

    [Theory]
    [InlineData("1234\u00A0567")]
    [InlineData("\u200B1234567")]
    public void RG10_without_the_estonian_pack_the_core_shape_rule_still_refuses_invisible_characters(string entered)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new PackAs(EstonianContentAsXx())]));
        Given(kernel, TestContexts.Default, NewCompany(), new ApplyCountryPack(Id(), "XX"));

        var error = Refused(kernel, SalesErrors.CustomerInvalidRegistrationNumber, "registrationNumber", NewF(entered));

        Assert.Equal("number-shape", error.Rule);
    }

    // --- RG13 a restore is not normalised -----------------------------------------------------------------------------------

    [Fact]
    public void RG13_restoring_a_version_stored_before_this_change_brings_back_its_number_as_stored()
    {
        var kernel = With(new LegacySalesRegistrationModule());
        Ok(kernel, NewF("1234567"));
        Ok(kernel, new SetLegacyRegistration(Id(), CustomerF, " 1234 567"));
        var legacyVersion = StateOf(kernel, F).Version;
        Ok(kernel, new UpdateCustomer(Id(), CustomerF, RegistrationNumber: Optional.Of("1234567")));
        Assert.Equal("1234567", StateOf(kernel, F).RegistrationNumber);

        Ok(kernel, new RestoreCustomerVersion(Id(), CustomerF, legacyVersion));

        Assert.Equal(" 1234 567", StateOf(kernel, F).RegistrationNumber);
    }

    // --- RG11 the core asks the slot ---------------------------------------------------------------------------------------

    [Fact]
    public void RG11_the_core_stores_and_checks_the_slots_answer_asked_with_the_trimmed_number_and_the_country_after_the_command()
    {
        var zz = new ZzRegistrationFormModule();
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), zz]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());

        // 60 characters as entered, 30 after the slot: the length cap counts the slot's answer.
        Ok(kernel, Customer(CustomerC, CustomerName, registrationNumber: " " + string.Concat(Enumerable.Repeat("1-", 30)), countryCode: "ZZ"));
        Assert.Equal(new string('1', 30), StateOf(kernel, C).RegistrationNumber);
        Assert.Contains(zz.Requests, r => r.RegistrationNumber == string.Concat(Enumerable.Repeat("1-", 30)) && r.PartyKind == "customer" && r.CountryCode == "ZZ" && r.Company == Company);

        // Not in ZZ: the slot leaves it.
        Ok(kernel, Customer(CustomerD, "Beta AS", registrationNumber: "1-2"));
        Assert.Equal("1-2", StateOf(kernel, D).RegistrationNumber);

        // Asked with the country the party has after the command, which the update does not give.
        Ok(kernel, Customer(CustomerE, "Gamma AS", countryCode: "ZZ"));
        Ok(kernel, new UpdateCustomer(Id(), CustomerE, RegistrationNumber: Optional.Of("1-2-3")));
        Assert.Equal("123", StateOf(kernel, E).RegistrationNumber);
        Assert.Contains(zz.Requests, r => r.RegistrationNumber == "1-2-3" && r.CountryCode == "ZZ");

        // Blank is none and is never asked about.
        Assert.DoesNotContain(zz.Requests, r => string.IsNullOrWhiteSpace(r.RegistrationNumber));
    }

    // --- invariant (c): any spacing or casing variant is stored compact ----------------------------------------------------

    private static readonly string[] Pool = ["10000005", "1234567", "Q-1001", "1234567-8", "AB12/3"];

    private static readonly char[] Removable = [' ', '\u00A0', '\u2007', '\u202F', '\t', '\u200B', '\uFEFF'];

    private static readonly Gen<(string Number, string Variant)> Variants =
        Gen.Select(Gen.Int[0, Pool.Length - 1], Gen.Bool.Array[10], Gen.Int[0, Removable.Length - 1].Array[0, 4], Gen.Int[0, 10].Array[0, 4], (n, cases, inserts, positions) =>
        {
            var number = Pool[n];
            var chars = number.Select((ch, i) => cases[i] ? char.ToLowerInvariant(ch) : ch).ToList();
            for (var i = 0; i < Math.Min(inserts.Length, positions.Length); i++)
            {
                chars.Insert(Math.Min(positions[i], chars.Count), Removable[inserts[i]]);
            }

            return (number, new string([.. chars]));
        });

    [Fact]
    public void Any_spacing_or_casing_variant_is_stored_in_compact_form_by_create_and_update_and_snapshotted_so()
    {
        Gen.Select(Variants, Variants).Sample(
            pair =>
            {
                var (first, second) = pair;
                var kernel = Books();

                Ok(kernel, NewF(first.Variant));
                Assert.Equal(first.Number, StateOf(kernel, F).RegistrationNumber);

                Ok(kernel, new UpdateCustomer(Id(), CustomerF, RegistrationNumber: Optional.Of(second.Variant)));
                Assert.Equal(second.Number, StateOf(kernel, F).RegistrationNumber);

                var invoice = Assert.Single(Ok(kernel, new PostSalesInvoice(Id(), CustomerF, Nov5, [Line(1m, 10.00m)])).Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
                Assert.Equal(second.Number, invoice.Customer!.RegistrationNumber);
            },
            iter: 60);
    }
}
