using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec purchases P5–P10: vendors are versioned master-data records of the context's company (ADR 0006 items 1–6,
/// built like customers in ADR 0007 item 2). Every accepted change saves the whole record as a new version with the
/// command that made it; a change that changes nothing saves nothing; set-back is a command that adds a version.
/// Record changes publish no events.
/// </summary>
public sealed class VendorTests
{
    private static readonly StreamId V = PurchaseStreams.Vendor(Company, VendorV);

    private static VendorState StateV(
        long version,
        string name = VendorVName,
        string group = EstonianPostingGroups.Domestic,
        int terms = 14,
        string? reg = VendorVReg,
        string? vat = VendorVVat,
        string? address = VendorVAddress) =>
        new(VendorV, name, group, terms, reg, vat, address, [], null, version, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic, Number: "V-0001"); // Number: spec slice-4/parties P1 (#248)

    /// <summary>Every saved version of vendor V, oldest first.</summary>
    private static StoredRecordVersion[] Versions(InMemoryKernel kernel) =>
        [.. kernel.RecordVersions.Where(v => v.Record == V).OrderBy(v => v.Version)];

    /// <summary>Fails unless the plan succeeded, saved exactly <paramref name="expected"/> (compared as JSON) and emitted no events.</summary>
    private static void AssertSaved(ScenarioResult result, params SavedRecord[] expected)
    {
        Assert.True(result.Executed.Succeeded, $"The plan must succeed: {Json(result.Executed.Errors)}");
        Assert.Equal(Json(expected), Json(result.Executed.Records));
        Assert.Empty(result.Executed.Events);
    }

    private static void AssertNothingSaved(ScenarioResult result)
    {
        Assert.True(result.Executed.Succeeded, $"The plan must succeed: {Json(result.Executed.Errors)}");
        Assert.Empty(result.Executed.Records);
        Assert.Empty(result.Executed.Events);
    }

    // --- vendor.create (P5–P8) ---------------------------------------------------------------------

    [Fact]
    public void P5_creating_a_vendor_saves_version_1_without_bank_accounts_and_nothing_pending()
    {
        // [SCENARIO] P5: the create is the record's version 1, visible in the step result, as the current state and
        // as the one row of the change log, tied to the creating command. A vendor created without bank accounts has
        // none in effect and none pending.
        var create = NewVendor();

        var result = WithPack().When(create).ThenState(V, StateV(1));

        AssertSaved(result, new SavedRecord(V, 1, StateV(1)));
        Assert.Equal(1L, result.Kernel.Load(V).Version);
        var stored = Assert.Single(Versions(result.Kernel));
        Assert.Equal(Json(StateV(1)), Json(stored.State));
        Assert.Equal(create.CommandId, stored.CommandId);
        Assert.Equal(PurchaseStreams.VendorCategory + "/" + Company.Value.ToString("D") + ":" + VendorV.ToString("D"), V.ToString());
    }

    [Fact]
    public void Blank_optional_texts_are_stored_as_null() =>
        // [SCENARIO] An empty or whitespace registration number, VAT number or address means "none".
        WithPack()
            .When(new CreateVendor(Id(), VendorV, VendorVName, EstonianPostingGroups.Domestic, 14, "  ", "", null, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic))
            .ThenState(V, StateV(1, reg: null, vat: null, address: null));

    [Fact]
    public void P6_a_vendor_without_a_name_is_refused_on_the_name_field()
    {
        var result = WithPack()
            .When(NewVendor(name: " "))
            .ThenRefused(PurchaseErrors.VendorNameRequired, "name");

        Assert.Null(result.Kernel.State<VendorState>(V));
    }

    [Theory]
    [InlineData("NOSUCH")]
    [InlineData("domestic")]
    [InlineData("")]
    public void P6_a_vendor_posting_group_that_does_not_exist_is_refused_with_the_command_that_creates_it(string group)
    {
        // [SCENARIO] P6: the vendor posting group decides the payables account; a vendor in a group that does not
        // exist could never be invoiced. The customer posting group DOMESTIC existing is not enough.
        var result = WithPack()
            .When(NewVendor(postingGroup: group))
            .ThenRefused(PurchaseErrors.VendorPostingGroupNotFound, "postingGroup");

        Assert.Equal("posting.create-vendor-group", Error(result, PurchaseErrors.VendorPostingGroupNotFound).Suggestion?.Command);
    }

    [Fact]
    public void P6_a_customer_posting_group_is_not_a_vendor_posting_group() =>
        // [SCENARIO] Customer and vendor groups are separate setup: a code that exists only as a customer group is refused.
        WithPack()
            .GivenExecuted(new CreateCustomerPostingGroup(Id(), "CUSTONLY", "Ainult kliendid", EstonianAccounts.Receivables))
            .When(NewVendor(postingGroup: "CUSTONLY"))
            .ThenRefused(PurchaseErrors.VendorPostingGroupNotFound, "postingGroup");

    [Theory]
    [InlineData(-1)]
    [InlineData(1000)]
    public void P6_payment_terms_outside_0_to_999_days_are_refused(int days) =>
        WithPack()
            .When(NewVendor(paymentTermsDays: days))
            .ThenRefused(PurchaseErrors.VendorPaymentTermsInvalid, "paymentTermsDays");

    [Fact]
    public void P6_every_field_error_of_a_create_is_reported_together() =>
        WithPack()
            .When(new CreateVendor(Id(), Guid.Empty, "", "NOSUCH", 1000, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic))
            .ThenRefused(PurchaseErrors.VendorIdRequired, "vendorId")
            .ThenRefused(PurchaseErrors.VendorNameRequired, "name")
            .ThenRefused(PurchaseErrors.VendorPaymentTermsInvalid, "paymentTermsDays")
            .ThenRefused(PurchaseErrors.VendorPostingGroupNotFound, "postingGroup");

    [Fact]
    public void A_vendor_of_a_company_that_does_not_exist_is_refused() =>
        Scenario.For(AllModules())
            .When(NewVendor())
            .ThenRefused(FinanceErrors.CompanyNotFound);

    [Fact]
    public void P7_a_vendor_created_without_payment_terms_gets_14_days()
    {
        // [SCENARIO] P7: as for customers (ADR 0009 item 6), an empty field has the obvious safe meaning.
        Assert.Equal(14, PurchaseDefaults.PaymentTermsDays);

        WithPack()
            .When(new CreateVendor(Id(), VendorV, VendorVName, EstonianPostingGroups.Domestic, RegistrationNumber: VendorVReg, VatNumber: VendorVVat, Address: VendorVAddress, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic))
            .ThenState(V, StateV(1, terms: 14));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    public void P7_payment_terms_from_0_to_999_days_are_kept_as_given(int days) =>
        // [SCENARIO] 0 is a real choice (due on the vendor's invoice date), not "not given".
        WithPack()
            .When(NewVendor(paymentTermsDays: days))
            .ThenState(V, StateV(1, terms: days));

    [Fact]
    public void P8_creating_a_vendor_whose_id_exists_is_refused_suggesting_an_update()
    {
        var result = WithVendor()
            .When(NewVendor(name: "Other Ltd"))
            .ThenRefused(PurchaseErrors.VendorExists, "vendorId")
            .ThenState(V, StateV(1));

        Assert.Equal("vendor.update", Error(result, PurchaseErrors.VendorExists).Suggestion?.Command);
    }

    [Fact]
    public void A_vendor_and_a_customer_may_share_an_id_without_colliding()
    {
        // [SCENARIO] Vendors live in their own record category; nothing about customers is read or written.
        var result = WithPack().When(NewVendor());

        Assert.All(result.Executed.Records, r => Assert.Equal(PurchaseStreams.VendorCategory, r.Record.Category));
    }

    // --- vendor.update (P9) ------------------------------------------------------------------------

    [Fact]
    public void P9_an_update_saves_version_2_with_the_whole_record_and_keeps_version_1()
    {
        var v2 = StateV(2, name: "Kontoritarbed ja Paber OÜ");
        var rename = new UpdateVendor(Id(), VendorV, Name: "Kontoritarbed ja Paber OÜ");

        var result = WithVendor().When(rename).ThenState(V, v2);

        AssertSaved(result, new SavedRecord(V, 2, v2));
        var versions = Versions(result.Kernel);
        Assert.Equal(new long[] { 1, 2 }, versions.Select(v => v.Version).ToArray());
        Assert.Equal(Json(StateV(1)), Json(versions[0].State));
        Assert.Equal(rename.CommandId, versions[1].CommandId);
    }

    [Fact]
    public void P9_an_update_changes_every_given_field_and_an_empty_text_clears_an_optional_field()
    {
        var v2 = StateV(2, group: EstonianPostingGroups.Foreign, terms: 30, reg: null, vat: null, address: "Riia 1, Tartu");

        WithVendor()
            .When(new UpdateVendor(Id(), VendorV, PostingGroup: EstonianPostingGroups.Foreign, PaymentTermsDays: Optional.Of(30), RegistrationNumber: Optional.Of(""), VatNumber: Optional.Of(" "), Address: Optional.Of("Riia 1, Tartu")))
            .ThenState(V, v2);
    }

    [Fact]
    public void P9_an_update_that_changes_nothing_is_accepted_and_saves_nothing()
    {
        var result = WithVendor()
            .When(new UpdateVendor(Id(), VendorV, Name: VendorVName, PaymentTermsDays: Optional.Of(14)))
            .ThenState(V, StateV(1));

        AssertNothingSaved(result);
        Assert.Single(Versions(result.Kernel));
    }

    [Fact]
    public void P9_an_update_from_a_stale_form_is_refused_with_a_version_conflict() =>
        WithVendor()
            .GivenExecuted(new UpdateVendor(Id(), VendorV, Name: "First edit"))
            .When(new UpdateVendor(Id(), VendorV, Name: "Second edit", ExpectedVersion: 1))
            .ThenRefused(PurchaseErrors.VendorVersionConflict, "expectedVersion");

    [Fact]
    public void P9_an_update_naming_the_current_version_is_accepted() =>
        WithVendor()
            .When(new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ", ExpectedVersion: 1))
            .ThenState(V, StateV(2, name: "Renamed OÜ"));

    [Fact]
    public void P9_updating_a_vendor_that_does_not_exist_is_refused_suggesting_its_creation()
    {
        var result = WithPack()
            .When(new UpdateVendor(Id(), VendorV, Name: "Ghost"))
            .ThenRefused(PurchaseErrors.VendorNotFound, "vendorId");

        Assert.Equal("vendor.create", Error(result, PurchaseErrors.VendorNotFound).Suggestion?.Command);
    }

    [Theory]
    [InlineData(" ", PurchaseErrors.VendorNameRequired, "name")]
    public void P9_an_update_with_a_blank_name_is_refused(string name, string code, string field) =>
        WithVendor().When(new UpdateVendor(Id(), VendorV, Name: name)).ThenRefused(code, field);

    [Fact]
    public void P9_an_update_to_a_vendor_posting_group_that_does_not_exist_is_refused() =>
        WithVendor()
            .When(new UpdateVendor(Id(), VendorV, PostingGroup: "NOSUCH"))
            .ThenRefused(PurchaseErrors.VendorPostingGroupNotFound, "postingGroup");

    [Fact]
    public void P9_an_update_with_payment_terms_outside_0_to_999_is_refused() =>
        WithVendor()
            .When(new UpdateVendor(Id(), VendorV, PaymentTermsDays: Optional.Of(-5)))
            .ThenRefused(PurchaseErrors.VendorPaymentTermsInvalid, "paymentTermsDays");

    [Fact]
    public async Task P9_history_shows_both_versions_with_actor_time_command_before_and_after()
    {
        // [SCENARIO] P9 / P56: the History tab answers who changed what and when; here an agent renames for the user.
        var clock = new TestClock(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));
        var kernel = NewKernel(clock);
        var create = NewVendor();
        var rename = new UpdateVendor(Id(), VendorV, Name: "Kontoritarbed ja Paber OÜ");
        Run(kernel, TestContexts.Default, create);
        clock.Now = new DateTimeOffset(2026, 11, 5, 15, 30, 0, TimeSpan.Zero);
        Run(kernel, TestContexts.AgentForUser, rename);

        var history = await kernel.Explainer().GetHistoryAsync(TestContexts.Default, new HistoryRequest(V), Ct);

        Assert.Equal(2L, history.Version);
        Assert.Equal(new[] { "vendor.create", "vendor.update" }, history.Changes.Select(c => c.CommandName).ToArray());
        var change = history.Changes[1];
        Assert.Equal(rename.CommandId, change.CommandId);
        Assert.Equal(TestContexts.AgentForUser.Actor, change.Actor);
        Assert.Equal(TestContexts.AgentForUser.OnBehalfOf, change.OnBehalfOf);
        Assert.Equal(new DateTimeOffset(2026, 11, 5, 15, 30, 0, TimeSpan.Zero), change.At);
        Assert.Equal(Json(StateV(1)), Json(change.Before));
        Assert.Equal(Json(StateV(2, name: "Kontoritarbed ja Paber OÜ")), Json(change.After));
        Assert.Contains(new FieldChange("name", VendorVName, "Kontoritarbed ja Paber OÜ"), change.Fields);
        Assert.Empty(change.Events);
    }

    // --- vendor.restore-version (P10) --------------------------------------------------------------

    [Fact]
    public void P10_restoring_version_1_of_a_version_2_vendor_makes_version_3_equal_to_version_1()
    {
        var kernel = NewKernel(null, NewVendor(), new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ", VatNumber: Optional.Of("")));
        var restore = new RestoreVendorVersion(Id(), VendorV, 1);

        var result = Run(kernel, TestContexts.Default, restore);

        Assert.Equal(Json(new[] { new SavedRecord(V, 3, StateV(3)) }), Json(result.Records));
        Assert.Empty(result.Events);
        Assert.Equal(Json(StateV(3)), Json(kernel.State<VendorState>(V)));
        var versions = Versions(kernel);
        Assert.Equal(new long[] { 1, 2, 3 }, versions.Select(v => v.Version).ToArray());
        Assert.Equal(Json(StateV(2, name: "Renamed OÜ", vat: null)), Json(versions[1].State));
        Assert.Equal(restore.CommandId, versions[2].CommandId);
    }

    [Fact]
    public void P10_restore_is_simulatable_and_names_the_version_it_looked_at() =>
        WithVendor()
            .GivenExecuted(new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ"))
            .When(new RestoreVendorVersion(Id(), VendorV, 1, ExpectedVersion: 2))
            .ThenState(V, StateV(3));

    [Fact]
    public void P10_restoring_from_a_stale_view_is_refused_with_a_version_conflict() =>
        WithVendor()
            .GivenExecuted(new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ"))
            .When(new RestoreVendorVersion(Id(), VendorV, 1, ExpectedVersion: 1))
            .ThenRefused(PurchaseErrors.VendorVersionConflict, "expectedVersion");

    [Fact]
    public void P10_restoring_the_current_data_saves_nothing() =>
        AssertNothingSaved(
            WithVendor()
                .GivenExecuted(new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ"))
                .When(new RestoreVendorVersion(Id(), VendorV, 2)));

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(3L)]
    public void P10_restoring_a_version_that_does_not_exist_is_refused(long version) =>
        WithVendor()
            .GivenExecuted(new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ"))
            .When(new RestoreVendorVersion(Id(), VendorV, version))
            .ThenRefused(PurchaseErrors.VendorVersionNotFound, "version");

    [Fact]
    public void P10_restoring_a_vendor_that_does_not_exist_is_refused() =>
        WithPack()
            .When(new RestoreVendorVersion(Id(), VendorV, 1))
            .ThenRefused(PurchaseErrors.VendorNotFound, "vendorId");

    [Fact]
    public void P10_the_kernels_generic_restore_is_refused_for_vendors()
    {
        // [SCENARIO] P10: record.restore-version would save the old state as stored - with its old version number and
        // its old bank accounts (P19). Vendors are set back with vendor.restore-version only.
        var result = WithVendor()
            .GivenExecuted(new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ"))
            .When(new RestoreRecordVersion(Id(), V.ToString(), 1))
            .ThenRefused(PurchaseErrors.VendorRestoreThroughVendorCommand, "record");

        Assert.Equal("vendor.restore-version", Error(result, PurchaseErrors.VendorRestoreThroughVendorCommand).Suggestion?.Command);
    }

    // --- slice-1-hardening review M2: vendor.update has customer.update's Optional semantics ---------------

    [Fact]
    public void M2_null_clears_registration_vat_and_address_and_null_payment_terms_return_to_14_days() =>
        WithVendor()
            .GivenExecuted(new UpdateVendor(Id(), VendorV, PaymentTermsDays: Optional.Of(30)))
            .When(new UpdateVendor(Id(), VendorV, PaymentTermsDays: Optional.Clear<int?>(), RegistrationNumber: Optional.Clear<string?>(), VatNumber: Optional.Clear<string?>(), Address: Optional.Clear<string?>()))
            .ThenState(V, StateV(3, terms: 14, reg: null, vat: null, address: null));

    [Fact]
    public void M2_members_left_out_keep_their_values() =>
        WithVendor()
            .GivenExecuted(new UpdateVendor(Id(), VendorV, PaymentTermsDays: Optional.Of(30)))
            .When(new UpdateVendor(Id(), VendorV, Name: "Kontoritarbed Grupp OÜ"))
            .ThenState(V, StateV(3, name: "Kontoritarbed Grupp OÜ", terms: 30));
}
