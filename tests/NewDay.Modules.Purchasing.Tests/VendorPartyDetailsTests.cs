using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c>, vendors: P9 (numbers from series V), P18 (contact details), P25 (number
/// formats), P34 (duplicate warnings, separate from customers), P41–P42 (blocked: no new purchase invoice; credit memos
/// still post), P46 (the snapshot's address) and P47 (record, list, picker). Every command is simulated first and must
/// agree with its execution, warnings included (design rule 3).
/// </summary>
public sealed class VendorPartyDetailsTests
{
    private static readonly Guid VendorX = new("00000000-0000-4000-8000-00000000f0f3");

    private static readonly StreamId V = PurchaseStreams.Vendor(Company, VendorV);

    private static readonly StreamId W = PurchaseStreams.Vendor(Company, VendorW);

    private static readonly StreamId X = PurchaseStreams.Vendor(Company, VendorX);

    private static CreateVendor Vendor(
        Guid id,
        string name,
        string? registrationNumber = null,
        string? vatNumber = null,
        string? email = null,
        string? phone = null,
        string? contactName = null,
        string? postalCode = null,
        string? city = null,
        string? countryCode = null,
        string? languageCode = null,
        IReadOnlyList<VendorBankAccount>? bankAccounts = null) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, 14, registrationNumber, vatNumber, "Pärnu mnt 10", bankAccounts, PartyVatTreatment.Domestic,
            email, phone, contactName, postalCode, city, countryCode, languageCode);

    private static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events,
        journal = s.JournalEntries,
        numbers = s.Numbers,
        records = s.Records,
        errors = s.Errors,
        warnings = s.Warnings,
    }).ToArray());

    private static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Count,
        Journal = kernel.Journal.Count,
        Versions = kernel.RecordVersions.Count,
        Numbers = kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}#{n.Value}").ToArray(),
    });

    private static ExecutionResult Run(InMemoryKernel kernel, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(TestContexts.Default, plan);
        Assert.Equal(before, Snapshot(kernel));
        var executed = kernel.Execute(TestContexts.Default, plan);
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    private static ExecutionResult Ok(InMemoryKernel kernel, params Command[] commands)
    {
        var result = Run(kernel, commands);
        Assert.True(result.Committed && result.Succeeded, $"Must commit, but got {Json(result.Errors)}");
        return result;
    }

    private static TypedError Refused(InMemoryKernel kernel, string code, string? field, params Command[] commands)
    {
        var before = Snapshot(kernel);
        var result = Run(kernel, commands);
        Assert.False(result.Committed, $"Expected {code}, but the plan committed.");
        Assert.Equal(before, Snapshot(kernel));
        Assert.Empty(result.Warnings);
        var error = Assert.Single(result.Errors, e => e.Code == code);
        Assert.Equal(field, error.Field);
        return error;
    }

    private static VendorState StateOf(InMemoryKernel kernel, StreamId stream) =>
        kernel.State<VendorState>(stream) ?? throw new InvalidOperationException($"{stream} has no state.");

    // --- P9 numbers ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void P9_vendors_are_numbered_from_series_V_and_keep_their_number()
    {
        var kernel = NewKernel(null);

        var v = Ok(kernel, NewVendor());
        Ok(kernel, NewVendorW());
        Ok(kernel, new UpdateVendor(Id(), VendorV, Name: "Kontoritarbed Grupp OÜ", Blocked: true));
        Ok(kernel, new RestoreVendorVersion(Id(), VendorV, 1));

        Assert.Equal([new DrawnNumber(PurchaseNumberSeries.Vendor, 1, "V-0001")], v.Numbers);
        Assert.All(kernel.RecordVersions.Where(r => r.Record == V), r => Assert.Equal("V-0001", Assert.IsType<VendorState>(r.State).Number));
        Assert.Equal("V-0002", StateOf(kernel, W).Number);
    }

    [Fact]
    public void P9_a_refused_or_simulated_create_uses_no_number_and_a_retry_draws_none()
    {
        var kernel = NewKernel(null);
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(NewVendor()));
        Assert.Equal("V-0001", Assert.Single(simulated.Numbers).Value);

        Refused(kernel, PurchaseErrors.VendorNameRequired, "name", NewVendor(name: " "));
        var create = NewVendor();
        Ok(kernel, create);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(create)).Duplicate);
        Ok(kernel, NewVendorW());

        Assert.Equal(("V-0001", "V-0002"), (StateOf(kernel, V).Number, StateOf(kernel, W).Number));
    }

    [Fact]
    public void P9_customers_and_vendors_are_numbered_separately_in_one_company()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([new FinanceModule(), new Sales.SalesModule(), new PurchasingModule(), new Localization.EU.EuLocalizationModule(), new EstonianLocalizationModule()]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());

        var customer = Ok(kernel, new Sales.CreateCustomer(Id(), Guid.NewGuid(), "Acme OÜ", EstonianPostingGroups.Domestic, VatTreatment: PartyVatTreatment.Domestic));
        var vendor = Ok(kernel, NewVendor());

        Assert.Equal("C-0001", Assert.Single(customer.Numbers).Value);
        Assert.Equal("V-0001", Assert.Single(vendor.Numbers).Value);
    }

    // --- P18 contact details ------------------------------------------------------------------------------------------------

    [Fact]
    public void P18_the_new_fields_are_stored_normalised_and_checked_and_bank_accounts_are_untouched()
    {
        var kernel = NewKernel(null);
        Ok(kernel, Vendor(VendorV, VendorVName, VendorVReg, VendorVVat, " arved@kontor.ee ", "+372 600 0000", "Jaan Tamm", "10145", " Tallinn ", "ee", "ET", [new VendorBankAccount(IbanA)]));

        var v = StateOf(kernel, V);
        Assert.Equal(("arved@kontor.ee", "+372 600 0000", "Jaan Tamm", "10145", "Tallinn", "EE", "et", false, "V-0001"),
            (v.Email, v.Phone, v.ContactName, v.PostalCode, v.City, v.CountryCode, v.LanguageCode, v.Blocked, v.Number));
        Assert.Empty(v.BankAccounts);
        Assert.Equal([new VendorBankAccount(IbanA)], v.PendingBankAccounts);

        Refused(kernel, PurchaseErrors.VendorInvalidEmail, "email", new UpdateVendor(Id(), VendorV, Email: Optional.Of("arved@kontor")));
        // Vendors keep their one phone rule (review of #248, decision 2): vendor.phone-invalid, rule phone-valid.
        var phone = Refused(kernel, PurchaseErrors.VendorPhoneInvalid, "phone", new UpdateVendor(Id(), VendorV, Phone: Optional.Of("call me")));
        Assert.Equal("phone-valid", phone.Rule);
        Refused(kernel, PurchaseErrors.VendorPhoneInvalid, "phone", new UpdateVendor(Id(), VendorV, Phone: Optional.Of("123456")));
        Refused(kernel, PurchaseErrors.VendorInvalidCountryCode, "countryCode", new UpdateVendor(Id(), VendorV, CountryCode: Optional.Of("EST")));
        Refused(kernel, PurchaseErrors.VendorInvalidLanguageCode, "languageCode", new UpdateVendor(Id(), VendorV, LanguageCode: Optional.Of("est")));
        Ok(kernel, new UpdateVendor(Id(), VendorV, City: Optional.Clear<string?>(), ContactName: Optional.Of("Mari Mets")));

        var after = StateOf(kernel, V);
        Assert.Equal(v with { City = null, ContactName = "Mari Mets", Version = 2 }, after, VendorComparer.Instance);
    }

    // --- P25 number formats ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("not a vat", null, PurchaseErrors.VendorInvalidVatNumber, "vatNumber")]
    [InlineData("EE12345678", null, EstonianPartyNumbers.InvalidVatNumber, "vatNumber")]
    [InlineData(null, "1234567", EstonianPartyNumbers.InvalidRegistrationNumber, "registrationNumber")]
    public void P25_vendor_numbers_pass_the_same_shape_and_estonian_rules(string? vat, string? registration, string code, string field)
    {
        var kernel = NewKernel(null);

        Refused(kernel, code, field, Vendor(VendorV, VendorVName, registration, vat, countryCode: "EE"));
    }

    [Fact]
    public void P25_setting_the_country_of_a_vendor_checks_its_registration_number_on_the_country()
    {
        var kernel = NewKernel(null);
        Ok(kernel, Vendor(VendorX, "Quill Ltd", "Q-1001"));

        Refused(kernel, EstonianPartyNumbers.InvalidRegistrationNumber, "countryCode", new UpdateVendor(Id(), VendorX, CountryCode: Optional.Of("EE")));
        Ok(kernel, new UpdateVendor(Id(), VendorX, CountryCode: Optional.Of("NZ")));
        Assert.Equal("NZ", StateOf(kernel, X).CountryCode);
    }

    // --- P34 duplicates ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void P34_a_vendor_with_another_vendors_numbers_is_saved_with_warnings_naming_it()
    {
        var kernel = NewKernel(null, NewVendor());

        var result = Ok(kernel, Vendor(VendorX, "Kontoritarbed Duplikaat", "1000 0002", "ee100000002"));

        var registration = Assert.Single(result.Warnings, w => w.Code == PurchaseErrors.VendorDuplicateRegistrationNumber);
        var vat = Assert.Single(result.Warnings, w => w.Code == PurchaseErrors.VendorDuplicateVatNumber);
        Assert.Equal(2, result.Warnings.Count);
        Assert.Equal(("registrationNumber", "vatNumber"), (registration.Field, vat.Field));
        Assert.All(new[] { registration, vat }, w =>
        {
            Assert.Equal("V-0001", w.Args!["number"]);
            Assert.False(w.Args.ContainsKey("name")); // by number only (review of #248, decision 4)
            Assert.Equal(VendorV.ToString("D"), w.Args["vendorId"]);
        });
        Assert.Equal("V-0002", StateOf(kernel, X).Number);
    }

    [Fact]
    public void P34_a_vendor_is_not_its_own_duplicate_and_a_customer_is_none_either()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([new FinanceModule(), new Sales.SalesModule(), new PurchasingModule(), new Localization.EU.EuLocalizationModule(), new EstonianLocalizationModule()]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack(),
            new Sales.CreateCustomer(Id(), Guid.NewGuid(), "Kontoritarbed OÜ (customer)", EstonianPostingGroups.Domestic, 14, VendorVReg, VendorVVat, VatTreatment: PartyVatTreatment.Domestic));

        var created = Ok(kernel, NewVendor());
        var renamed = Ok(kernel, new UpdateVendor(Id(), VendorV, Name: "Kontoritarbed Grupp OÜ", VatNumber: Optional.Of(VendorVVat)));

        Assert.Empty(created.Warnings);
        Assert.Empty(renamed.Warnings);
    }

    // --- P41, P42 blocked --------------------------------------------------------------------------------------------------------

    [Fact]
    public void P41_a_purchase_invoice_of_a_blocked_vendor_is_refused_on_the_vendor()
    {
        var kernel = NewKernel(null, NewVendor(), new UpdateVendor(Id(), VendorV, Blocked: true));

        var error = Refused(kernel, PurchaseErrors.VendorBlocked, "vendorId", P21Invoice());

        Assert.Equal(("vendor-not-blocked", "vendor.update"), (error.Rule, error.Suggestion?.Command));
        Assert.Empty(kernel.Journal);
    }

    [Fact]
    public void P41_unblocked_the_vendor_is_invoiced_again_and_a_restore_keeps_the_flag()
    {
        var kernel = NewKernel(null, NewVendor(), new UpdateVendor(Id(), VendorV, Blocked: true));

        Ok(kernel, new RestoreVendorVersion(Id(), VendorV, 1));
        Assert.True(StateOf(kernel, V).Blocked);
        Ok(kernel, new UpdateVendor(Id(), VendorV, Blocked: false));
        var posted = Ok(kernel, P21Invoice());

        Assert.Equal("PI-1", Assert.Single(posted.Numbers).Value);
    }

    [Fact]
    public void P42_the_invoices_of_a_blocked_vendor_can_still_be_credited()
    {
        var kernel = NewKernel(null, NewVendor(), P21Invoice(), new UpdateVendor(Id(), VendorV, Blocked: true));

        var credited = Ok(kernel, CreditMemo("PI-1", Nov5, "CR-1"));

        Assert.Equal("PC-1", Assert.Single(credited.Numbers).Value);
    }

    // --- P46 snapshot -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void P46_the_purchase_invoice_names_the_vendors_postal_code_city_and_country()
    {
        var kernel = NewKernel(null, Vendor(VendorV, VendorVName, VendorVReg, VendorVVat, postalCode: "10145", city: "Tallinn", countryCode: "EE"));

        var posted = Ok(kernel, P21Invoice());

        var snapshot = Assert.Single(posted.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>()).Vendor;
        Assert.Equal(new PartySnapshot(VendorVName, VendorVReg, VendorVVat, "Pärnu mnt 10", 1, "10145", "Tallinn", "EE"), snapshot);
    }

    // --- P47 read side ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task P47_the_vendor_record_list_and_picker_show_the_number_and_the_new_fields()
    {
        var kernel = NewKernel(null, Vendor(VendorV, VendorVName, VendorVReg, VendorVVat, "arved@kontor.ee", "+372 600 0000", "Jaan Tamm", "10145", "Tallinn", "EE", "et"), NewVendorW(), new UpdateVendor(Id(), VendorW, Blocked: true));
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

        var record = await Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == PurchaseReadNames.Vendor).Read(scope, VendorV.ToString("D"), Ct);
        var view = Assert.IsType<VendorView>(record!.Values);
        Assert.Equal(("V-0001", "arved@kontor.ee", "+372 600 0000", "Jaan Tamm", "10145", "Tallinn", "EE", "et", false),
            (view.Number, view.Email, view.Phone, view.ContactName, view.PostalCode, view.City, view.CountryCode, view.LanguageCode, view.Blocked));

        var page = await Assert.Single(kernel.Catalog.Queries, q => q.Name == PurchaseReadNames.VendorList).Read(scope, new QueryRequest(new Dictionary<string, string>(), null, 10), Ct);
        var rows = page.Rows.Cast<VendorListRow>().ToDictionary(r => r.Id, StringComparer.Ordinal);
        Assert.Equal(("V-0001", false), (rows[VendorV.ToString("D")].Number, rows[VendorV.ToString("D")].Blocked));
        Assert.Equal(("V-0002", true), (rows[VendorW.ToString("D")].Number, rows[VendorW.ToString("D")].Blocked));

        var options = await Assert.Single(kernel.Catalog.Lookups, l => l.Entity == PurchaseReadNames.Vendor).Search(scope, "v-0002", LookupDefinition.DefaultLimit, Ct);
        Assert.Equal((VendorWName, "V-0002"), (Assert.Single(options).Label, Assert.Single(options).Detail));
        var byNumber = await Assert.Single(kernel.Catalog.Lookups, l => l.Entity == PurchaseReadNames.Vendor).Search(scope, "V-0001", LookupDefinition.DefaultLimit, Ct);
        Assert.Equal("V-0001 · " + VendorVReg, Assert.Single(byNumber).Detail);
    }

    // --- P54: the review of #248 for vendors ---------------------------------------------------------------------------------

    private static ExecutionResult RunAs(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(context, CommandPlan.Of(command));
        Assert.Equal(before, Snapshot(kernel));
        var executed = kernel.Execute(context, CommandPlan.Of(command));
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    public static readonly TheoryData<string> NonPersons = new("agent-for-user", "plugin", "system");

    private static CommandContext As(string actor) => actor switch
    {
        "agent-for-user" => TestContexts.AgentForUser,
        "plugin" => TestContexts.Default with { Actor = new Actor("test-plugin", ActorKind.Plugin), OnBehalfOf = null },
        _ => TestContexts.Default with { Actor = new Actor("test-system", ActorKind.System), OnBehalfOf = null },
    };

    [Fact]
    public void P54_vendor_numbers_longer_than_50_characters_are_refused()
    {
        var fifty = string.Concat(Enumerable.Repeat("1234567890", 5));
        var kernel = NewKernel(null);

        var registration = Refused(kernel, PurchaseErrors.VendorRegistrationNumberTooLong, "registrationNumber", Vendor(VendorX, "Long Ltd", fifty + "1"));
        Refused(kernel, PurchaseErrors.VendorVatNumberTooLong, "vatNumber", Vendor(VendorX, "Long Ltd", vatNumber: new string('Ж', 399) + "1"));
        Ok(kernel, Vendor(VendorX, "Long Ltd", fifty));

        Assert.Equal(("max-length", "50"), (registration.Rule, registration.Args!["max"]));
        Assert.Equal("V-0001", StateOf(kernel, X).Number);
    }

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void P54_only_a_person_unblocks_a_vendor_and_only_a_person_is_told_to(string actor)
    {
        var kernel = NewKernel(null, NewVendor(), new UpdateVendor(Id(), VendorV, Blocked: true));

        var unblock = RunAs(kernel, As(actor), new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ", Blocked: false));
        var invoice = RunAs(kernel, As(actor), P21Invoice());
        var personInvoice = RunAs(kernel, TestContexts.Default, P21Invoice());

        var error = Assert.Single(unblock.Errors, e => e.Code == PurchaseErrors.VendorUnblockNeedsPerson);
        Assert.Equal(("blocked", "person-required", (SuggestedCommand?)null), (error.Field, error.Rule, error.Suggestion));
        Assert.Equal((VendorVName, true), (StateOf(kernel, V).Name, StateOf(kernel, V).Blocked));
        Assert.Null(Assert.Single(invoice.Errors, e => e.Code == PurchaseErrors.VendorBlocked).Suggestion);
        Assert.Equal("vendor.update", Assert.Single(personInvoice.Errors, e => e.Code == PurchaseErrors.VendorBlocked).Suggestion?.Command);

        Assert.True(RunAs(kernel, As(actor), new UpdateVendor(Id(), VendorV, Blocked: true)).Committed); // blocking again: no change, accepted
        Ok(kernel, new UpdateVendor(Id(), VendorV, Blocked: false));
        Assert.False(StateOf(kernel, V).Blocked);
    }

    [Fact]
    public void P54_a_vendor_warning_names_at_most_ten_vendors_with_the_lowest_numbers()
    {
        var kernel = NewKernel(null, [.. Enumerable.Range(1, 11).Select(i => (Command)Vendor(Guid.NewGuid(), $"Holder {i}", vatNumber: "EE100000002"))]);

        var result = Ok(kernel, Vendor(VendorX, "Twelfth OÜ", vatNumber: "EE100000002"));

        Assert.Equal(Enumerable.Range(1, 10).Select(i => $"V-{i:0000}"), result.Warnings.Where(w => w.Code == PurchaseErrors.VendorDuplicateVatNumber).Select(w => w.Args!["number"]));
    }

    /// <summary>Compares two vendor states as JSON (the record holds lists, which record equality compares by reference).</summary>
    private sealed class VendorComparer : IEqualityComparer<VendorState>
    {
        public static readonly VendorComparer Instance = new();

        public bool Equals(VendorState? x, VendorState? y) => Json(x) == Json(y);

        public int GetHashCode(VendorState obj) => Json(obj).GetHashCode(StringComparison.Ordinal);
    }
}
