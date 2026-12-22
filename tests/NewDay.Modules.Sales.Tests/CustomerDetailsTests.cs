using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// A test localization for country XX (spec slice-4/parties P24): fills <see cref="PartySlots.Numbers"/> so the core is
/// seen to ask the slot with the values after the command and to raise what a provider finds, knowing no country. A
/// party in XX needs a registration number starting with <c>XX-</c>; any VAT number containing <c>666</c> is refused.
/// </summary>
public sealed class TestCountryModule : IModule
{
    public const string RegistrationCode = "localization.xx.invalid-registration-number";

    public const string VatCode = "localization.xx.invalid-vat-number";

    public string Name => "testloc-xx";

    public void Register(IModuleBuilder builder) => builder.Provide(PartySlots.Numbers, new Provider()).Provide(CountryCodes.Added, new MadeUpCountries.Adding("XX"));

    private sealed class Provider : IChainedProvider<PartyNumbersRequest, IReadOnlyList<PartyNumberProblem>>
    {
        public IReadOnlyList<PartyNumberProblem> Provide(PartyNumbersRequest request, IReadOnlyList<PartyNumberProblem> previous, IReadContext reads)
        {
            var problems = previous.ToList();
            if (request.CountryCode == "XX" && !(request.RegistrationNumber ?? "").StartsWith("XX-", StringComparison.Ordinal))
            {
                problems.Add(new PartyNumberProblem(PartyNumber.RegistrationNumber, RegistrationCode, $"A {request.PartyKind} in XX needs an XX- registration number.", "xx-registry"));
            }

            if (request.VatNumber?.Contains("666", StringComparison.Ordinal) == true)
            {
                problems.Add(new PartyNumberProblem(PartyNumber.VatNumber, VatCode, "No VAT number contains 666 in XX.", "xx-vat"));
            }

            return problems;
        }
    }
}

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> P11–P17 and P19–P24, customers: e-mail, phone, contact person, postal code,
/// city, country and language are stored trimmed (country upper case, language lower case), blank is none, and each is
/// checked; registration and VAT numbers pass the core's shape rule and the localization's format rule
/// (<c>finance.party-numbers</c>; the Estonian pack: 8-digit registry code for a party in EE, EE and 9 digits).
/// </summary>
public sealed class CustomerDetailsTests
{
    // --- P11, P12: stored trimmed and normalised; blank is none --------------------------------------------------------

    [Fact]
    public void P11_the_new_fields_are_stored_trimmed_with_the_country_upper_and_the_language_lower_case()
    {
        var kernel = Books();

        Ok(kernel, Customer(CustomerC, CustomerName, "10000001", "EE100000001", "Tartu mnt 1",
            email: " arved@acme.ee ", phone: " +372 5123 4567 ", contactName: " Mari Maasikas ", postalCode: " 10115 ", city: " Tallinn ", countryCode: " ee ", languageCode: " ET "));

        var c = StateOf(kernel, C);
        Assert.Equal(
            ("arved@acme.ee", "+372 5123 4567", "Mari Maasikas", "10115", "Tallinn", "EE", "et", false),
            (c.Email, c.Phone, c.ContactName, c.PostalCode, c.City, c.CountryCode, c.LanguageCode, c.Blocked));
        Assert.Equal(("Tartu mnt 1", "10000001", "EE100000001", "C-0001", 1L), (c.Address, c.RegistrationNumber, c.VatNumber, c.Number, c.Version));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void P12_blank_new_fields_are_stored_as_null(string blank)
    {
        var kernel = Books();

        Ok(kernel, Customer(CustomerC, CustomerName, email: blank, phone: blank, contactName: blank, postalCode: blank, city: blank, countryCode: blank, languageCode: blank));

        var c = StateOf(kernel, C);
        Assert.Equal(
            ((string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null),
            (c.Email, c.Phone, c.ContactName, c.PostalCode, c.City, c.CountryCode, c.LanguageCode));
    }

    // --- P13-P16: checks ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("arved@acme.ee")]
    [InlineData("first.last+tag@sub.example.com")]
    [InlineData("a@b.co")]
    public void P13_one_address_of_the_form_name_at_domain_is_accepted(string email)
    {
        var kernel = Books();

        Ok(kernel, Customer(CustomerC, CustomerName, email: email));

        Assert.Equal(email, StateOf(kernel, C).Email);
    }

    [Theory]
    [InlineData("arved")]
    [InlineData("arved@acme")]
    [InlineData("a b@acme.ee")]
    [InlineData("a@b@acme.ee")]
    [InlineData("@acme.ee")]
    [InlineData("arved@.ee")]
    [InlineData("arved@acme.")]
    [InlineData("arved@acme..ee")]
    [InlineData("a@acme.ee, b@acme.ee")]
    [InlineData("a@acme.ee;b@acme.ee")]
    public void P13_anything_else_is_refused_as_an_invalid_email_and_uses_no_number(string email)
    {
        var kernel = Books();

        var error = Refused(kernel, SalesErrors.CustomerInvalidEmail, "email", Customer(CustomerC, CustomerName, email: email));

        Assert.Equal("email-format", error.Rule);
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Customer));
    }

    [Fact]
    public void P13_an_address_longer_than_254_characters_is_refused()
    {
        var kernel = Books();
        var tooLong = new string('a', 64) + "@" + string.Join('.', Enumerable.Repeat(new string('b', 60), 3)) + ".ee"; // 64 + 1 + 182 + 3 = 250
        Ok(kernel, Customer(CustomerC, CustomerName, email: tooLong));

        Refused(kernel, SalesErrors.CustomerInvalidEmail, "email", Customer(CustomerD, "Beta AS", email: "x" + new string('a', 4) + tooLong));
    }

    [Theory]
    [InlineData("+372 5123 4567")]
    [InlineData("(0)1 23-45-67")]
    [InlineData("5123 4567")]
    [InlineData("+44 20 7946.0958/9")]
    public void P14_a_phone_of_digits_spaces_and_plus_brackets_dash_dot_slash_is_accepted(string phone)
    {
        var kernel = Books();

        Ok(kernel, Customer(CustomerC, CustomerName, phone: phone));

        Assert.Equal(phone, StateOf(kernel, C).Phone);
    }

    [Theory]
    [InlineData("call me")]
    [InlineData("12")]
    [InlineData("1234")]
    [InlineData("372+5123")]
    [InlineData("+372 5123 4567 ext 2")]
    [InlineData("+372 5123 4567 8901 2345 6789 01")]
    public void P14_any_other_phone_is_refused(string phone)
    {
        var kernel = Books();

        var error = Refused(kernel, SalesErrors.CustomerInvalidPhone, "phone", Customer(CustomerC, CustomerName, phone: phone));

        Assert.Equal("phone-format", error.Rule);
    }

    [Theory]
    [InlineData("EST")]
    [InlineData("E1")]
    [InlineData("Estonia")]
    [InlineData("E")]
    [InlineData("Ö1")]
    public void P15_a_country_that_is_not_two_letters_is_refused(string country)
    {
        var error = Refused(Books(), SalesErrors.CustomerInvalidCountryCode, "countryCode", Customer(CustomerC, CustomerName, countryCode: country));

        Assert.Equal("iso-3166-alpha-2", error.Rule);
    }

    [Theory]
    [InlineData("est")]
    [InlineData("e")]
    [InlineData("e1")]
    [InlineData("eesti")]
    public void P15_a_language_that_is_not_two_letters_is_refused(string language)
    {
        var error = Refused(Books(), SalesErrors.CustomerInvalidLanguageCode, "languageCode", Customer(CustomerC, CustomerName, languageCode: language));

        Assert.Equal("iso-639-1", error.Rule);
    }

    [Fact]
    public void P16_every_field_error_of_one_create_is_reported_together()
    {
        var kernel = Books();

        var result = PartyKit.Run(kernel, TestContexts.Default, Customer(CustomerC, CustomerName, email: "arved", phone: "call me", countryCode: "EST", languageCode: "est"));

        Assert.False(result.Committed);
        Assert.Equal(
            new[] { ("countryCode", SalesErrors.CustomerInvalidCountryCode), ("email", SalesErrors.CustomerInvalidEmail), ("languageCode", SalesErrors.CustomerInvalidLanguageCode), ("phone", SalesErrors.CustomerInvalidPhone) },
            result.Errors.Select(e => (e.Field!, e.Code)).Order().ToArray());
    }

    // --- P17: update -----------------------------------------------------------------------------------------------------

    [Fact]
    public void P17_an_update_changes_what_it_gives_null_clears_and_left_out_keeps()
    {
        var kernel = Books(Customer(CustomerC, CustomerName, "10000001", "EE100000001", "Tartu mnt 1",
            "arved@acme.ee", "+372 5123 4567", "Mari Maasikas", "10115", "Tallinn", "EE", "et"));
        var v1 = StateOf(kernel, C);

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, City: Optional.Of("Tartu")));
        Assert.Equal(v1 with { City = "Tartu", Version = 2 }, StateOf(kernel, C));

        Ok(kernel, new UpdateCustomer(Id(), CustomerC,
            Email: Optional.Clear<string?>(), Phone: Optional.Clear<string?>(), ContactName: Optional.Clear<string?>(), PostalCode: Optional.Clear<string?>(),
            City: Optional.Clear<string?>(), CountryCode: Optional.Clear<string?>(), LanguageCode: Optional.Clear<string?>()));
        Assert.Equal(
            v1 with { Email = null, Phone = null, ContactName = null, PostalCode = null, City = null, CountryCode = null, LanguageCode = null, Version = 3 },
            StateOf(kernel, C));

        var nothing = Ok(kernel, new UpdateCustomer(Id(), CustomerC));
        Assert.Empty(nothing.Records);
        Assert.Equal(3L, StateOf(kernel, C).Version);
    }

    [Fact]
    public void P17_an_update_checks_and_normalises_the_new_fields_as_a_create_does()
    {
        var kernel = Books(NewCustomer());

        Refused(kernel, SalesErrors.CustomerInvalidEmail, "email", new UpdateCustomer(Id(), CustomerC, Email: Optional.Of("arved@acme")));
        Refused(kernel, SalesErrors.CustomerInvalidCountryCode, "countryCode", new UpdateCustomer(Id(), CustomerC, CountryCode: Optional.Of("EST")));
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, CountryCode: Optional.Of(" fi "), LanguageCode: Optional.Of("EN"), Email: Optional.Of("  ")));

        var c = StateOf(kernel, C);
        Assert.Equal(("FI", "en", (string?)null, 2L), (c.CountryCode, c.LanguageCode, c.Email, c.Version));
    }

    // --- P19: the core's shape rule ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("not a vat")]
    [InlineData("EE")]
    [InlineData("---")]
    [InlineData("EE10000000#1")]
    public void P19_a_vat_number_without_a_digit_or_with_other_characters_is_refused(string vat)
    {
        var error = Refused(Books(), SalesErrors.CustomerInvalidVatNumber, "vatNumber", Customer(CustomerC, CustomerName, vatNumber: vat));

        Assert.Equal("number-shape", error.Rule);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("12_34")]
    public void P19_a_registration_number_without_a_digit_or_with_other_characters_is_refused(string registration)
    {
        var error = Refused(Books(), SalesErrors.CustomerInvalidRegistrationNumber, "registrationNumber", Customer(CustomerC, CustomerName, registrationNumber: registration));

        Assert.Equal("number-shape", error.Rule);
    }

    [Fact]
    public void P19_an_update_giving_a_bad_vat_number_is_refused_too() =>
        Refused(Books(NewCustomer()), SalesErrors.CustomerInvalidVatNumber, "vatNumber", new UpdateCustomer(Id(), CustomerC, VatNumber: Optional.Of("not a vat")));

    // --- P20, P21: the Estonian pack's formats ---------------------------------------------------------------------------

    [Theory]
    [InlineData("EE12345678")]
    [InlineData("EE1000000010")]
    [InlineData("EE10000000A")]
    [InlineData("ee 1000 0000")]
    public void P20_a_vat_number_starting_with_EE_must_be_EE_and_9_digits(string vat)
    {
        var error = Refused(Books(), EstonianPartyNumbers.InvalidVatNumber, "vatNumber", Customer(CustomerC, CustomerName, vatNumber: vat));

        Assert.Equal(EstonianPartyNumbers.VatNumberRule, error.Rule);
    }

    [Theory]
    [InlineData("ee 100 000 001")]
    [InlineData("EE100000001")]
    [InlineData("SE556677889901")]
    [InlineData("IE6388047V")]
    public void P20_an_estonian_vat_number_with_spaces_or_in_lower_case_and_foreign_ones_are_accepted_as_typed(string vat)
    {
        var kernel = Books();

        Ok(kernel, Customer(CustomerC, CustomerName, vatNumber: vat));

        Assert.Equal(vat, StateOf(kernel, C).VatNumber);
    }

    [Theory]
    [InlineData("1234567")]
    [InlineData("123456789")]
    [InlineData("1000000A")]
    [InlineData("1000-0001")]
    public void P21_a_party_in_Estonia_needs_an_8_digit_registry_code(string registration)
    {
        var error = Refused(Books(), EstonianPartyNumbers.InvalidRegistrationNumber, "registrationNumber", Customer(CustomerC, CustomerName, registrationNumber: registration, countryCode: "EE"));

        Assert.Equal(EstonianPartyNumbers.RegistrationNumberRule, error.Rule);
    }

    [Theory]
    [InlineData("10000001", "EE")]
    [InlineData("10000001", "ee")]
    [InlineData("1234567-8", "FI")]
    [InlineData("Q-1001", null)]
    [InlineData("1234567", null)]
    public void P21_a_registry_code_of_8_digits_a_foreign_party_and_a_party_without_a_country_are_accepted(string registration, string? country)
    {
        var kernel = Books();

        Ok(kernel, Customer(CustomerC, CustomerName, registrationNumber: registration, countryCode: country));

        Assert.Equal(registration, StateOf(kernel, C).RegistrationNumber);
    }

    [Fact]
    public void P22_setting_the_country_checks_the_registration_number_the_party_already_has_but_a_rename_does_not()
    {
        // [SCENARIO] P22: the problem is about a number the command did not give, so it is raised on the country it changed;
        // an update that touches neither the numbers nor the country is never refused for them.
        var kernel = Books(Customer(CustomerC, CustomerName, registrationNumber: "Q-1001"));

        Refused(kernel, EstonianPartyNumbers.InvalidRegistrationNumber, "countryCode", new UpdateCustomer(Id(), CustomerC, CountryCode: Optional.Of("EE")));
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Name: "Quill Eesti OÜ"));
        Refused(kernel, EstonianPartyNumbers.InvalidRegistrationNumber, "registrationNumber", new UpdateCustomer(Id(), CustomerC, RegistrationNumber: Optional.Of("12345"), CountryCode: Optional.Of("EE")));
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, RegistrationNumber: Optional.Of("10000001"), CountryCode: Optional.Of("EE")));

        Assert.Equal(("10000001", "EE", 3L), (StateOf(kernel, C).RegistrationNumber, StateOf(kernel, C).CountryCode, StateOf(kernel, C).Version));
    }

    [Fact]
    public void P23_the_estonian_formats_run_only_for_a_company_with_the_estonian_pack_but_the_shape_rule_always_runs()
    {
        // [SCENARIO] P23: the same setup applied under another pack code: no Estonian rule, the core's rule still applies.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new PackAs(EstonianContentAsXx())]));
        Given(kernel, TestContexts.Default, NewCompany(), new ApplyCountryPack(Id(), "XX"));

        Ok(kernel, Customer(CustomerC, CustomerName, registrationNumber: "123", vatNumber: "EE123", countryCode: "EE"));
        Refused(kernel, SalesErrors.CustomerInvalidVatNumber, "vatNumber", Customer(CustomerD, "Beta AS", vatNumber: "not a vat"));

        Assert.Equal(("123", "EE123"), (StateOf(kernel, C).RegistrationNumber, StateOf(kernel, C).VatNumber));
    }

    [Fact]
    public void P24_the_core_asks_the_party_numbers_slot_with_the_values_after_the_command_and_raises_what_it_finds()
    {
        // [SCENARIO] P24: country neutrality. A test localization refuses what the core cannot know.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new TestCountryModule()]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());

        var create = Refused(kernel, TestCountryModule.RegistrationCode, "registrationNumber", Customer(CustomerC, CustomerName, registrationNumber: "123", countryCode: "xx"));
        Assert.Equal("xx-registry", create.Rule);
        Refused(kernel, TestCountryModule.VatCode, "vatNumber", Customer(CustomerC, CustomerName, vatNumber: "DE666"));

        Ok(kernel, Customer(CustomerC, CustomerName, registrationNumber: "123"));
        Refused(kernel, TestCountryModule.RegistrationCode, "countryCode", new UpdateCustomer(Id(), CustomerC, CountryCode: Optional.Of("XX")));
        Refused(kernel, TestCountryModule.VatCode, "vatNumber", new UpdateCustomer(Id(), CustomerC, VatNumber: Optional.Of("FR666")));
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, RegistrationNumber: Optional.Of("XX-123"), CountryCode: Optional.Of("XX")));
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, City: Optional.Of("Xville")));

        Assert.Equal(("XX-123", "XX", "Xville"), (StateOf(kernel, C).RegistrationNumber, StateOf(kernel, C).CountryCode, StateOf(kernel, C).City));
    }
}
