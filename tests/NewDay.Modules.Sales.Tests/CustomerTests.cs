using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Slice 1 spec C1–C4: customers are versioned master-data records of the context's company (ADR 0006
/// items 1–6), not event streams. Every accepted change saves the whole record as a new version with
/// the command that made it; a change that changes nothing saves nothing; set-back is a command that
/// adds a version, so the change log is never rewritten (design rule 4). Record changes publish no events.
/// </summary>
public sealed class CustomerTests
{
    private const string Reg = "10000001";
    private const string Vat = "EE100000001";
    private const string Address = "Tartu mnt 1, Tallinn";

    private static readonly StreamId C = SalesStreams.Customer(Company, CustomerC);

    private static CustomerState StateV(long version, string name = CustomerName, string group = EstonianPostingGroups.Domestic, int terms = 14, string? reg = Reg, string? vat = Vat, string? address = Address) =>
        new(CustomerC, name, group, terms, reg, vat, address, version, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic, Number: "C-0001"); // Number: spec slice-4/parties P1 (#248)

    /// <summary>Every saved version of customer C, oldest first.</summary>
    private static StoredRecordVersion[] Versions(InMemoryKernel kernel) =>
        [.. kernel.RecordVersions.Where(v => v.Record == C).OrderBy(v => v.Version)];

    /// <summary>Fails unless the plan succeeded, saved exactly <paramref name="expected"/> and emitted no events.</summary>
    private static void AssertSaved(ScenarioResult result, params SavedRecord[] expected)
    {
        Assert.True(result.Executed.Succeeded, $"The plan must succeed: {Json(result.Executed.Errors)}");
        Assert.Equal(expected, result.Executed.Records);
        Assert.Empty(result.Executed.Events);
    }

    /// <summary>Fails unless the plan succeeded but saved nothing (an accepted no-op).</summary>
    private static void AssertNothingSaved(ScenarioResult result)
    {
        Assert.True(result.Executed.Succeeded, $"The plan must succeed: {Json(result.Executed.Errors)}");
        Assert.Empty(result.Executed.Records);
        Assert.Empty(result.Executed.Events);
    }

    // --- customer.create (C1, C3) ------------------------------------------------------------------

    [Fact]
    public void C1_creating_a_customer_saves_version_1_with_the_command_that_made_it()
    {
        // [SCENARIO] C1: the create is the record's version 1, visible in the step result, as the current
        // state (whose Version is the kernel's record version) and as the one row of the change log, tied
        // to the creating command, so a later restore-version 1 and the history can find it.
        var create = NewCustomer();

        var result = WithPack().When(create).ThenState(C, StateV(1));

        AssertSaved(result, new SavedRecord(C, 1, StateV(1)));
        Assert.Equal(1L, result.Kernel.Load(C).Version);
        var stored = Assert.Single(Versions(result.Kernel));
        Assert.Equal(1L, stored.Version);
        Assert.Equal(StateV(1), stored.State);
        Assert.Equal(create.CommandId, stored.CommandId);
    }

    [Fact]
    public void Blank_optional_texts_are_stored_as_null()
    {
        // [SCENARIO] An empty or whitespace registration number, VAT number or address means "none": the
        // record must not carry a value that looks present but prints as nothing.
        var result = WithPack()
            .When(new CreateCustomer(Id(), CustomerC, CustomerName, EstonianPostingGroups.Domestic, 14, "   ", "", null, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic))
            .ThenState(C, StateV(1, reg: null, vat: null, address: null));

        AssertSaved(result, new SavedRecord(C, 1, StateV(1, reg: null, vat: null, address: null)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    public void Payment_terms_from_0_to_999_days_are_accepted(int days) =>
        // [SCENARIO] 0 means due on the document date; 999 is the upper bound of the contract.
        WithPack()
            .When(NewCustomer(paymentTermsDays: days))
            .ThenState(SalesStreams.Customer(Company, CustomerC), StateV(1, terms: days));

    [Fact]
    public void C3_a_customer_without_a_name_is_refused_on_the_name_field()
    {
        // [SCENARIO] C3: refused customer.name-required on field "name"; nothing is created.
        var result = WithPack()
            .When(NewCustomer(name: "  "))
            .ThenRefused(SalesErrors.CustomerNameRequired, "name");

        Assert.Null(result.Kernel.State<CustomerState>(SalesStreams.Customer(Company, CustomerC)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1000)]
    public void Payment_terms_outside_0_to_999_days_are_refused(int days) =>
        WithPack()
            .When(NewCustomer(paymentTermsDays: days))
            .ThenRefused(SalesErrors.CustomerPaymentTermsInvalid, "paymentTermsDays");

    // --- payment terms default (ADR 0009 item 6) ---------------------------------------------------

    [Fact]
    public void The_default_payment_terms_are_14_days()
    {
        // [SCENARIO] ADR 0009 item 6: 14 days is the slice spec's C1 value and the usual Estonian term; the
        // constant is what a later sales setup record will default to.
        Assert.Equal(14, SalesDefaults.PaymentTermsDays);

        // The field's help text (UI and MCP) states the same default; attributes cannot interpolate the constant.
        var parameter = typeof(CreateCustomer).GetConstructors().Single().GetParameters().Single(p => p.Name == nameof(CreateCustomer.PaymentTermsDays));
        var hints = parameter.GetCustomAttributes(typeof(HintAttribute), false).Cast<HintAttribute>().ToArray();
        Assert.Equal(2, hints.Length);
        Assert.All(hints, h => Assert.Contains(SalesDefaults.PaymentTermsDays.ToString(System.Globalization.CultureInfo.InvariantCulture), h.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void A_customer_created_without_payment_terms_gets_the_default_14_days()
    {
        // [SCENARIO] ADR 0009 item 6: an empty field has an obvious, safe meaning, so a first-time user is not
        // stopped by it; left out, the customer gets 14 days - not 0, which would make every invoice due at once.
        var create = new CreateCustomer(Id(), CustomerC, CustomerName, EstonianPostingGroups.Domestic, RegistrationNumber: Reg, VatNumber: Vat, Address: Address, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

        var result = WithPack().When(create).ThenState(C, StateV(1, terms: SalesDefaults.PaymentTermsDays));

        AssertSaved(result, new SavedRecord(C, 1, StateV(1, terms: 14)));
    }

    [Fact]
    public void Null_payment_terms_on_create_mean_the_default_14_days()
    {
        // [SCENARIO] ADR 0009 item 6: JSON null (a cleared form field) is the same as leaving the member out.
        WithPack()
            .When(new CreateCustomer(Id(), CustomerC, CustomerName, EstonianPostingGroups.Domestic, PaymentTermsDays: null, Reg, Vat, Address, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic))
            .ThenState(C, StateV(1, terms: 14));
    }

    [Fact]
    public void Explicit_zero_payment_terms_stay_zero_and_are_not_replaced_by_the_default()
    {
        // [SCENARIO] ADR 0009 item 6: 0 is a real choice (due on the document date), distinct from "not given".
        WithPack()
            .When(new CreateCustomer(Id(), CustomerC, CustomerName, EstonianPostingGroups.Domestic, PaymentTermsDays: 0, Reg, Vat, Address, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic))
            .ThenState(C, StateV(1, terms: 0));
    }

    [Fact]
    public void An_invoice_to_a_customer_created_without_terms_is_due_14_days_later()
    {
        // [SCENARIO] The default is the customer's real terms, not a display value: SI-1 on 5 Nov is due 19 Nov.
        var result = WithPack()
            .GivenExecuted(new CreateCustomer(Id(), CustomerC, CustomerName, EstonianPostingGroups.Domestic, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic))
            .When(V1Invoice());

        Assert.Equal(new DateOnly(2026, 11, 19), Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event).DueDate);
    }

    [Fact]
    public void Updating_without_payment_terms_keeps_the_customers_terms_and_does_not_reset_them_to_the_default()
    {
        // [SCENARIO] ADR 0009 item 6 changes customer.create only: on update payment terms left out keep the value
        // (slice-1-hardening H10; null now clears them to 14, H9), so a customer on 30 days stays on 30 days when
        // only the name changes.
        var v3 = StateV(3, name: "Acme Group OÜ", terms: 30);

        WithCustomer()
            .GivenExecuted(new UpdateCustomer(Id(), CustomerC, PaymentTermsDays: Optional.Of(30)))
            .When(new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"))
            .ThenState(C, v3);
    }

    [Theory]
    [InlineData("NOSUCH")]
    [InlineData("domestic")]
    [InlineData("")]
    public void A_posting_group_that_does_not_exist_is_refused_with_the_command_that_creates_it(string group)
    {
        // [SCENARIO] The posting group decides the receivables account; a customer in a group that does
        // not exist could never be invoiced. The fix is to create the group.
        var result = WithPack()
            .When(NewCustomer(postingGroup: group))
            .ThenRefused(SalesErrors.CustomerPostingGroupNotFound, "postingGroup");

        Assert.Equal("posting.create-customer-group", Error(result, SalesErrors.CustomerPostingGroupNotFound).Suggestion?.Command);
    }

    [Fact]
    public void An_empty_customer_id_is_refused()
    {
        // [SCENARIO] The caller chooses the id (it is the idempotent subject); an empty one would make
        // every caller collide on the same customer.
        WithPack()
            .When(NewCustomer(customerId: Guid.Empty))
            .ThenRefused(SalesErrors.CustomerIdRequired, "customerId");
    }

    [Fact]
    public void Every_field_error_of_a_create_is_reported_together()
    {
        // [SCENARIO] U7: the form shows every wrong field at once, not one per attempt.
        WithPack()
            .When(new CreateCustomer(Id(), Guid.Empty, "", "NOSUCH", 1000, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic))
            .ThenRefused(SalesErrors.CustomerIdRequired, "customerId")
            .ThenRefused(SalesErrors.CustomerNameRequired, "name")
            .ThenRefused(SalesErrors.CustomerPaymentTermsInvalid, "paymentTermsDays")
            .ThenRefused(SalesErrors.CustomerPostingGroupNotFound, "postingGroup");
    }

    [Fact]
    public void Creating_a_customer_whose_id_exists_is_refused_suggesting_an_update()
    {
        // [SCENARIO] A second create with another command id must not overwrite the customer; changing
        // it is customer.update.
        var result = WithCustomer()
            .When(NewCustomer(name: "Other Ltd"))
            .ThenRefused(SalesErrors.CustomerExists, "customerId");

        Assert.Equal("customer.update", Error(result, SalesErrors.CustomerExists).Suggestion?.Command);
    }

    [Fact]
    public void A_customer_of_a_company_that_does_not_exist_is_refused()
    {
        // [SCENARIO] Every command runs in the context's company; master data cannot be created for a
        // company that was never set up.
        Scenario.For(AllModules())
            .When(NewCustomer())
            .ThenRefused(FinanceErrors.CompanyNotFound);
    }

    // --- customer.update (C2) ----------------------------------------------------------------------

    [Fact]
    public void C2_an_update_saves_version_2_with_the_whole_record_and_keeps_version_1()
    {
        // [SCENARIO] C2: the update saves the whole new state as version 2 (fields left null keep their
        // value); version 1 stays in the change log unchanged, so it can be shown and restored.
        var v2 = StateV(2, name: "Acme Group OÜ");
        var rename = new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ");

        var result = WithCustomer().When(rename).ThenState(C, v2);

        AssertSaved(result, new SavedRecord(C, 2, v2));
        Assert.Equal(2L, result.Kernel.Load(C).Version);
        var versions = Versions(result.Kernel);
        Assert.Equal(new long[] { 1, 2 }, versions.Select(v => v.Version).ToArray());
        Assert.Equal(StateV(1), versions[0].State);
        Assert.Equal(v2, versions[1].State);
        Assert.Equal(rename.CommandId, versions[1].CommandId);
    }

    [Fact]
    public void An_update_changes_every_given_field_and_an_empty_text_clears_an_optional_field()
    {
        // [SCENARIO] Null keeps, empty clears: a form that blanks the VAT number must be able to remove it.
        var v2 = StateV(2, group: EstonianPostingGroups.Foreign, terms: 30, reg: null, vat: null, address: "Narva mnt 5, Tartu");

        var result = WithCustomer()
            .When(new UpdateCustomer(Id(), CustomerC, PostingGroup: EstonianPostingGroups.Foreign, PaymentTermsDays: Optional.Of(30), RegistrationNumber: Optional.Of(""), VatNumber: Optional.Of(" "), Address: Optional.Of("Narva mnt 5, Tartu")))
            .ThenState(C, v2);

        AssertSaved(result, new SavedRecord(C, 2, v2));
    }

    [Fact]
    public void An_update_that_changes_nothing_is_accepted_and_saves_nothing()
    {
        // [SCENARIO] Saving an unchanged form must not create a version that differs from nothing.
        var result = WithCustomer()
            .When(new UpdateCustomer(Id(), CustomerC, Name: CustomerName, PaymentTermsDays: Optional.Of(14)))
            .ThenState(C, StateV(1));

        AssertNothingSaved(result);
        Assert.Single(Versions(result.Kernel));
        Assert.Equal(1L, result.Kernel.Load(C).Version);
    }

    [Fact]
    public void An_update_with_a_blank_name_is_refused_on_the_name_field() =>
        WithCustomer()
            .When(new UpdateCustomer(Id(), CustomerC, Name: " "))
            .ThenRefused(SalesErrors.CustomerNameRequired, "name");

    [Fact]
    public void An_update_to_a_posting_group_that_does_not_exist_is_refused() =>
        WithCustomer()
            .When(new UpdateCustomer(Id(), CustomerC, PostingGroup: "NOSUCH"))
            .ThenRefused(SalesErrors.CustomerPostingGroupNotFound, "postingGroup");

    [Fact]
    public void An_update_with_payment_terms_outside_0_to_999_is_refused() =>
        WithCustomer()
            .When(new UpdateCustomer(Id(), CustomerC, PaymentTermsDays: Optional.Of(1000)))
            .ThenRefused(SalesErrors.CustomerPaymentTermsInvalid, "paymentTermsDays");

    [Fact]
    public void Updating_a_customer_that_does_not_exist_is_refused_suggesting_its_creation()
    {
        var result = WithPack()
            .When(new UpdateCustomer(Id(), CustomerC, Name: "Ghost"))
            .ThenRefused(SalesErrors.CustomerNotFound, "customerId");

        Assert.Equal("customer.create", Error(result, SalesErrors.CustomerNotFound).Suggestion?.Command);
    }

    [Fact]
    public void An_update_from_a_stale_form_is_refused_with_a_version_conflict()
    {
        // [SCENARIO] Two people edit version 1; the second save must not silently overwrite the first.
        WithCustomer()
            .GivenExecuted(new UpdateCustomer(Id(), CustomerC, Name: "First edit"))
            .When(new UpdateCustomer(Id(), CustomerC, Name: "Second edit", ExpectedVersion: 1))
            .ThenRefused(SalesErrors.CustomerVersionConflict, "expectedVersion");
    }

    [Fact]
    public void An_update_naming_the_current_version_is_accepted() =>
        AssertSaved(
            WithCustomer()
                .When(new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ", ExpectedVersion: 1))
                .ThenState(C, StateV(2, name: "Acme Group OÜ")),
            new SavedRecord(C, 2, StateV(2, name: "Acme Group OÜ")));

    [Fact]
    public async Task C2_history_shows_both_versions_with_actor_time_command_before_and_after()
    {
        // [SCENARIO] C2 / U3: the History tab answers who changed what and when. The rename is done by an
        // agent for the user, so the change names both.
        var clock = new TestClock(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));
        var kernel = NewKernel(clock);
        var create = NewCustomer();
        var rename = new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ");
        Run(kernel, TestContexts.Default, create);
        clock.Now = new DateTimeOffset(2026, 11, 5, 15, 30, 0, TimeSpan.Zero);
        Run(kernel, TestContexts.AgentForUser, rename);

        var history = await kernel.Explainer().GetHistoryAsync(TestContexts.Default, new HistoryRequest(SalesStreams.Customer(Company, CustomerC)), Ct);

        Assert.Equal(2L, history.Version);
        Assert.Equal(2, history.Changes.Count);
        Assert.Equal(create.CommandId, history.Changes[0].CommandId);
        Assert.Equal("customer.create", history.Changes[0].CommandName);
        var change = history.Changes[1];
        Assert.Equal(1L, change.FromVersion);
        Assert.Equal(2L, change.ToVersion);
        Assert.Equal(rename.CommandId, change.CommandId);
        Assert.Equal("customer.update", change.CommandName);
        Assert.Equal(TestContexts.AgentForUser.Actor, change.Actor);
        Assert.Equal(TestContexts.AgentForUser.OnBehalfOf, change.OnBehalfOf);
        Assert.Equal(new DateTimeOffset(2026, 11, 5, 15, 30, 0, TimeSpan.Zero), change.At);
        Assert.Equal(Json(StateV(1)), Json(change.Before));
        Assert.Equal(Json(StateV(2, name: "Acme Group OÜ")), Json(change.After));
        Assert.Contains(new FieldChange("name", CustomerName, "Acme Group OÜ"), change.Fields);
        Assert.Empty(change.Events); // a record's history comes from its change log, not from events (ADR 0006 item 6)
    }

    // --- customer.restore-version (C4) -------------------------------------------------------------

    [Fact]
    public async Task C4_restoring_version_1_of_a_version_2_customer_makes_version_3_equal_to_version_1_and_keeps_history()
    {
        // [SCENARIO] C4: master data is set back by a command, never by rewriting history. Version 3 has
        // version 1's data, says where it came from, and is saved as version row 3.
        var kernel = NewKernel(null, NewCustomer(), new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ", VatNumber: Optional.Of("")));

        var restore = new RestoreCustomerVersion(Id(), CustomerC, 1);

        var result = Run(kernel, TestContexts.Default, restore);

        Assert.Equal([new SavedRecord(C, 3, StateV(3))], result.Records);
        Assert.Empty(result.Events);
        Assert.Equal(StateV(3), kernel.State<CustomerState>(C));
        Assert.Equal(3L, kernel.Load(C).Version);
        var versions = Versions(kernel);
        Assert.Equal(new long[] { 1, 2, 3 }, versions.Select(v => v.Version).ToArray());
        Assert.Equal(StateV(1), versions[0].State); // the old versions are kept, never rewritten
        Assert.Equal(StateV(2, name: "Acme Group OÜ", vat: null), versions[1].State);
        Assert.Equal(Assert.IsType<CustomerState>(versions[0].State) with { Version = 3 }, versions[2].State);
        Assert.Equal(restore.CommandId, versions[2].CommandId);

        var history = await kernel.Explainer().GetHistoryAsync(TestContexts.Default, new HistoryRequest(C), Ct);
        Assert.Equal(3L, history.Version);
        Assert.Equal(3, history.Changes.Count);
        Assert.Equal(new[] { "customer.create", "customer.update", "customer.restore-version" }, history.Changes.Select(c => c.CommandName).ToArray());
        Assert.Contains(new FieldChange("name", "Acme Group OÜ", CustomerName), history.Changes[2].Fields);
        Assert.Contains(new FieldChange("vatNumber", null, Vat), history.Changes[2].Fields);
    }

    [Fact]
    public void C4_restore_is_simulatable_and_saves_version_3() =>
        // [SCENARIO] The same through the DSL, which also proves simulate equals execute for a restore.
        AssertSaved(
            WithCustomer()
                .GivenExecuted(new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"))
                .When(new RestoreCustomerVersion(Id(), CustomerC, 1, ExpectedVersion: 2))
                .ThenState(C, StateV(3)),
            new SavedRecord(C, 3, StateV(3)));

    [Fact]
    public void Restoring_the_current_version_saves_nothing()
    {
        // [SCENARIO] Restoring what is already there is not a change, so it is not a new version.
        var result = WithCustomer()
            .GivenExecuted(new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"))
            .When(new RestoreCustomerVersion(Id(), CustomerC, 2))
            .ThenState(C, StateV(2, name: "Acme Group OÜ"));

        AssertNothingSaved(result);
        Assert.Equal(2, Versions(result.Kernel).Length);
    }

    [Fact]
    public void Restoring_an_old_version_whose_data_equals_the_current_data_saves_nothing()
    {
        // [SCENARIO] Version 3 renamed the customer back to version 1's data; restoring 1 changes nothing.
        var result = WithCustomer()
            .GivenExecuted(
                new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"),
                new UpdateCustomer(Id(), CustomerC, Name: CustomerName))
            .When(new RestoreCustomerVersion(Id(), CustomerC, 1))
            .ThenState(C, StateV(3));

        AssertNothingSaved(result);
        Assert.Equal(3, Versions(result.Kernel).Length);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(3L)]
    public void Restoring_a_version_that_does_not_exist_is_refused(long version) =>
        // [SCENARIO] The customer is at version 2: only versions 1 and 2 exist.
        WithCustomer()
            .GivenExecuted(new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"))
            .When(new RestoreCustomerVersion(Id(), CustomerC, version))
            .ThenRefused(SalesErrors.CustomerVersionNotFound, "version");

    [Fact]
    public void Restoring_a_version_of_a_customer_that_does_not_exist_is_refused() =>
        WithPack()
            .When(new RestoreCustomerVersion(Id(), CustomerC, 1))
            .ThenRefused(SalesErrors.CustomerNotFound, "customerId");

    [Fact]
    public void Restoring_from_a_stale_view_is_refused_with_a_version_conflict() =>
        // [SCENARIO] The caller looked at version 1, but someone saved version 2 since.
        WithCustomer()
            .GivenExecuted(new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"))
            .When(new RestoreCustomerVersion(Id(), CustomerC, 1, ExpectedVersion: 1))
            .ThenRefused(SalesErrors.CustomerVersionConflict, "expectedVersion");
}
