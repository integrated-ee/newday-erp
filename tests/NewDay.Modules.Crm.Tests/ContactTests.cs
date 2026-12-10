using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R1–R9: contacts are versioned master-data records (ADR 0006), companies and persons, a person may
/// belong to a company contact, and a contact may be linked to a customer or a vendor by party id. Every
/// accepted change saves the whole record as a new version; a change that changes nothing saves nothing;
/// set-back is a command that adds a version; record changes publish no events.
/// </summary>
public sealed class ContactTests
{
    private static readonly StreamId K = CrmStreams.Contact(Company, ContactK);
    private static readonly StreamId P = CrmStreams.Contact(Company, PersonP);

    private static ContactState KState(long version, string? phone = "+372 600 0000", IReadOnlyList<PartyRef>? parties = null, string name = "Põhja Puit OÜ") =>
        new(ContactK, ContactKind.Company, name, null, null, "info@pohjapuit.ee", phone, "10000002", "Pärnu mnt 10, Tallinn", parties ?? [], version);

    private static ContactState PState(long version, Guid? company = null) =>
        new(PersonP, ContactKind.Person, "Mari Maasikas", company ?? ContactK, "CFO", "mari@pohjapuit.ee", "+372 5000 0000", null, null, [], version);

    private static void AssertSavedOnly(ScenarioResult result, StreamId record, long version, ContactState state)
    {
        Assert.True(result.Executed.Succeeded, $"The plan must succeed: {Json(result.Executed.Errors)}");
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(record, saved.Record);
        Assert.Equal(version, saved.Version);
        JsonEqual(state, saved.State);
        Assert.Empty(result.Executed.Events);
        Assert.Empty(result.Executed.JournalEntries);
    }

    private static void AssertNothingSaved(ScenarioResult result)
    {
        Assert.True(result.Executed.Succeeded, $"The plan must succeed: {Json(result.Executed.Errors)}");
        Assert.Empty(result.Executed.Records);
        Assert.Empty(result.Executed.Events);
    }

    // --- R1, R2: create ----------------------------------------------------------------------------

    [Fact]
    public void R1_a_company_contact_is_version_1_of_its_record_and_publishes_no_events()
    {
        // [SCENARIO] R1: kind company, the texts as given, no parties; the record's change log has one row
        // tied to the creating command, so history and restore-version can find it.
        var create = NewCompanyContact();

        var result = WithCustomer().When(create).ThenState(K, KState(1));

        AssertSavedOnly(result, K, 1, KState(1));
        var stored = Assert.Single(Versions(result.Kernel, K));
        Assert.Equal(create.CommandId, stored.CommandId);
    }

    [Fact]
    public void R2_a_person_belongs_to_a_company_contact()
    {
        // [SCENARIO] R2: the person's record names the company contact; the company's record is not changed.
        var result = WithCustomer().GivenExecuted(NewCompanyContact()).When(NewPerson()).ThenState(P, PState(1));

        AssertSavedOnly(result, P, 1, PState(1));
        Assert.Equal(1L, result.Kernel.Load(K).Version);
    }

    [Fact]
    public void A_person_without_a_company_is_a_contact_of_its_own()
    {
        var create = new CreateContact(Id(), PersonP, ContactKind.Person, "Jaan Tamm", Email: "jaan@example.com");

        WithCustomer().When(create).ThenState(P, new ContactState(PersonP, ContactKind.Person, "Jaan Tamm", null, null, "jaan@example.com", null, null, null, [], 1));
    }

    [Fact]
    public void Blank_optional_texts_are_stored_as_null()
    {
        // [SCENARIO] An empty or whitespace text means "none": the record must not carry a value that looks
        // present but prints as nothing.
        var create = new CreateContact(Id(), ContactK, ContactKind.Company, "Põhja Puit OÜ", null, null, "  ", "", "   ", null);

        WithCustomer().When(create).ThenState(K, new ContactState(ContactK, ContactKind.Company, "Põhja Puit OÜ", null, null, null, null, null, null, [], 1));
    }

    // --- R3–R5: refusals ---------------------------------------------------------------------------

    [Fact]
    public void R3_a_person_of_a_company_contact_that_does_not_exist_is_refused()
    {
        var result = WithCustomer().When(NewPerson(companyContactId: Guid.NewGuid())).ThenRefused(CrmErrors.ContactCompanyNotFound, "companyContactId");

        Assert.Null(result.Kernel.State<ContactState>(P));
    }

    [Fact]
    public void R3_a_person_cannot_belong_to_another_person()
    {
        var other = Guid.NewGuid();

        WithCustomer()
            .GivenExecuted(new CreateContact(Id(), other, ContactKind.Person, "Jaan Tamm"))
            .When(NewPerson(companyContactId: other))
            .ThenRefused(CrmErrors.ContactNotACompany, "companyContactId");
    }

    [Fact]
    public void R4_a_company_contact_cannot_belong_to_a_company() =>
        WithCustomer()
            .GivenExecuted(NewCompanyContact())
            .When(new CreateContact(Id(), Guid.NewGuid(), ContactKind.Company, "Tütar OÜ", ContactK))
            .ThenRefused(CrmErrors.ContactCompanyForPersonsOnly, "companyContactId");

    [Fact]
    public void R4_a_person_has_no_registration_number() =>
        WithCustomer()
            .When(new CreateContact(Id(), PersonP, ContactKind.Person, "Mari Maasikas", RegistrationNumber: "49001010000"))
            .ThenRefused(CrmErrors.ContactRegistrationNumberForCompaniesOnly, "registrationNumber");

    [Fact]
    public void R5_a_contact_without_a_name_is_refused_on_the_name_field() =>
        WithCustomer().When(NewCompanyContact(name: "  ")).ThenRefused(CrmErrors.ContactNameRequired, "name");

    [Fact]
    public void R5_an_empty_contact_id_is_refused() =>
        WithCustomer().When(NewCompanyContact(contactId: Guid.Empty)).ThenRefused(CrmErrors.ContactIdRequired, "contactId");

    [Fact]
    public void R5_a_contact_id_already_used_is_refused_and_the_first_contact_is_unchanged()
    {
        var result = WithCustomer()
            .GivenExecuted(NewCompanyContact())
            .When(NewCompanyContact(name: "Somebody Else OÜ"))
            .ThenRefused(CrmErrors.ContactExists, "contactId");

        JsonEqual(KState(1), result.Kernel.State<ContactState>(K));
    }

    [Fact]
    public void R5_an_email_without_an_at_sign_is_refused() =>
        WithCustomer()
            .When(new CreateContact(Id(), ContactK, ContactKind.Company, "Põhja Puit OÜ", Email: "info.pohjapuit.ee"))
            .ThenRefused(CrmErrors.ContactEmailInvalid, "email");

    [Fact]
    public void A_retried_create_with_the_same_command_id_creates_nothing_new()
    {
        // [SCENARIO] K2 for contacts: the caller chose the id and reuses the command id on retries.
        var create = NewCompanyContact();
        var kernel = NewKernel(create);

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(create));

        Assert.True(again.Duplicate);
        Assert.Single(Versions(kernel, K));
    }

    // --- R6: update and history --------------------------------------------------------------------

    [Fact]
    public void R6_an_update_saves_version_2_with_the_whole_new_state()
    {
        var result = WithContacts()
            .When(new UpdateContact(Id(), ContactK, Phone: Optional.Of("+372 611 1111")))
            .ThenState(K, KState(2, phone: "+372 611 1111"));

        AssertSavedOnly(result, K, 2, KState(2, phone: "+372 611 1111"));
    }

    [Fact]
    public void R6_an_update_that_changes_nothing_saves_nothing()
    {
        var result = WithContacts().When(new UpdateContact(Id(), ContactK, Name: "Põhja Puit OÜ", Phone: Optional.Of("+372 600 0000")));

        AssertNothingSaved(result);
        Assert.Equal(1L, result.Kernel.Load(K).Version);
    }

    [Fact]
    public void R6_an_empty_text_clears_an_optional_field_and_null_keeps_it() =>
        WithContacts()
            .When(new UpdateContact(Id(), ContactK, Phone: Optional.Of("")))
            .ThenState(K, KState(2, phone: null));

    [Fact]
    public void R6_an_empty_company_id_takes_a_person_out_of_its_company() =>
        WithContacts()
            .When(new UpdateContact(Id(), PersonP, CompanyContactId: Optional.Of(Guid.Empty)))
            .ThenState(P, new ContactState(PersonP, ContactKind.Person, "Mari Maasikas", null, "CFO", "mari@pohjapuit.ee", "+372 5000 0000", null, null, [], 2));

    [Fact]
    public void R6_a_person_can_move_to_another_company_contact()
    {
        var other = Guid.NewGuid();

        WithContacts()
            .GivenExecuted(NewCompanyContact(other, "Lõuna Puit OÜ"))
            .When(new UpdateContact(Id(), PersonP, CompanyContactId: Optional.Of(other)))
            .ThenState(P, PState(2, other));
    }

    [Fact]
    public void R6_an_update_with_a_stale_expected_version_is_refused() =>
        WithContacts()
            .GivenExecuted(new UpdateContact(Id(), ContactK, Phone: Optional.Of("+372 611 1111")))
            .When(new UpdateContact(Id(), ContactK, Phone: Optional.Of("+372 622 2222"), ExpectedVersion: 1))
            .ThenRefused(CrmErrors.ContactVersionConflict, "expectedVersion");

    [Fact]
    public void R6_an_update_of_an_unknown_contact_is_refused() =>
        WithCustomer().When(new UpdateContact(Id(), Guid.NewGuid(), Phone: Optional.Of("1"))).ThenRefused(CrmErrors.ContactNotFound, "contactId");

    [Fact]
    public void R6_an_update_to_an_empty_name_is_refused() =>
        WithContacts().When(new UpdateContact(Id(), ContactK, Name: " ")).ThenRefused(CrmErrors.ContactNameRequired, "name");

    [Fact]
    public async Task R6_the_history_shows_actor_command_before_and_after()
    {
        // [SCENARIO] R6 / U3: the History tab answers who changed what and when, from the change log.
        var clock = new TestClock(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));
        var kernel = NewKernel(clock, NewCompanyContact());
        clock.Now = new DateTimeOffset(2026, 11, 6, 14, 30, 0, TimeSpan.Zero);
        var update = new UpdateContact(Id(), ContactK, Phone: Optional.Of("+372 611 1111"));
        Run(kernel, TestContexts.AgentForUser, update);

        var history = await kernel.Explainer().GetHistoryAsync(TestContexts.Default, new HistoryRequest(K), Ct);

        Assert.Equal(2, history.Changes.Count);
        var change = history.Changes[1];
        Assert.Equal(update.CommandId, change.CommandId);
        Assert.Equal("contact.update", change.CommandName);
        Assert.Equal(new Actor("test-agent", ActorKind.Agent), change.Actor);
        Assert.Equal(new Actor(TestUser, ActorKind.Person), change.OnBehalfOf);
        Assert.Equal(clock.Now, change.At);
        Assert.Contains(new FieldChange("phone", "+372 600 0000", "+372 611 1111"), change.Fields);
        JsonEqual(KState(1), change.Before);
        JsonEqual(KState(2, phone: "+372 611 1111"), change.After);
        Assert.Equal("contact.create", history.Changes[0].CommandName);
    }

    // --- R7: restore -------------------------------------------------------------------------------

    [Fact]
    public void R7_restore_version_1_saves_version_3_equal_to_version_1()
    {
        var result = WithContacts()
            .GivenExecuted(new UpdateContact(Id(), ContactK, Phone: Optional.Of("+372 611 1111")))
            .When(new RestoreContactVersion(Id(), ContactK, 1))
            .ThenState(K, KState(3));

        AssertSavedOnly(result, K, 3, KState(3));
        Assert.Equal(3, Versions(result.Kernel, K).Length);
    }

    [Fact]
    public void R7_restoring_a_version_that_does_not_exist_is_refused() =>
        WithContacts().When(new RestoreContactVersion(Id(), ContactK, 7)).ThenRefused(CrmErrors.ContactVersionNotFound, "version");

    [Fact]
    public void R7_the_generic_record_restore_is_refused_for_contacts() =>
        // A generic restore would save the old version number inside the state (ContactState.Version).
        WithContacts()
            .GivenExecuted(new UpdateContact(Id(), ContactK, Phone: Optional.Of("+372 611 1111")))
            .When(new RestoreRecordVersion(Id(), K.ToString(), 1))
            .ThenRefused(CrmErrors.ContactRestoreThroughContactCommand);

    // --- R8, R9: party links -----------------------------------------------------------------------

    [Fact]
    public void R8_a_contact_is_linked_to_a_customer_by_party_id()
    {
        var customer = new PartyRef(CrmPartyKinds.Customer, CustomerC.ToString("D"));

        var result = WithContacts()
            .When(new LinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, CustomerC))
            .ThenState(K, KState(2, parties: [customer]));

        AssertSavedOnly(result, K, 2, KState(2, parties: [customer]));
        // The same party ref journal lines carry, so a contact leads to the customer's balance.
        Assert.Equal(SalesStreams.Party(CustomerC), customer);
    }

    [Fact]
    public void R8_linking_a_party_already_linked_saves_nothing()
    {
        var result = WithContacts()
            .GivenExecuted(new LinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, CustomerC))
            .When(new LinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, CustomerC));

        AssertNothingSaved(result);
    }

    [Fact]
    public void R8_a_link_to_a_customer_that_does_not_exist_is_refused() =>
        WithContacts()
            .When(new LinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, Guid.NewGuid()))
            .ThenRefused(SalesErrors.CustomerNotFound, "partyId");

    [Fact]
    public void R8_an_unknown_party_kind_is_refused() =>
        WithContacts()
            .When(new LinkContactParty(Id(), ContactK, "employee", Guid.NewGuid()))
            .ThenRefused(CrmErrors.ContactPartyKindUnknown, "partyKind");

    [Fact]
    public void R8_a_vendor_is_linked_by_id_without_a_check()
    {
        // [SCENARIO] R8, open question 3: vendors are built by another stream at the same time.
        var vendor = Guid.NewGuid();

        WithContacts()
            .When(new LinkContactParty(Id(), ContactK, CrmPartyKinds.Vendor, vendor))
            .ThenState(K, KState(2, parties: [new PartyRef(CrmPartyKinds.Vendor, vendor.ToString("D"))]));
    }

    [Fact]
    public void R8_links_keep_their_order()
    {
        var vendor = Guid.NewGuid();

        WithContacts()
            .GivenExecuted(new LinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, CustomerC))
            .When(new LinkContactParty(Id(), ContactK, CrmPartyKinds.Vendor, vendor))
            .ThenState(K, KState(3, parties: [new PartyRef(CrmPartyKinds.Customer, CustomerC.ToString("D")), new PartyRef(CrmPartyKinds.Vendor, vendor.ToString("D"))]));
    }

    [Fact]
    public void R8_a_link_on_an_unknown_contact_is_refused() =>
        WithCustomer()
            .When(new LinkContactParty(Id(), Guid.NewGuid(), CrmPartyKinds.Customer, CustomerC))
            .ThenRefused(CrmErrors.ContactNotFound, "contactId");

    [Fact]
    public void R9_unlinking_removes_the_party()
    {
        var result = WithContacts()
            .GivenExecuted(new LinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, CustomerC))
            .When(new UnlinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, CustomerC))
            .ThenState(K, KState(3));

        AssertSavedOnly(result, K, 3, KState(3));
    }

    [Fact]
    public void R9_unlinking_a_party_that_is_not_linked_is_refused() =>
        WithContacts()
            .When(new UnlinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, CustomerC))
            .ThenRefused(CrmErrors.ContactPartyNotLinked, "partyId");

    // --- slice-1-hardening review M2: contact.update has customer.update's Optional semantics -------------

    [Fact]
    public void M2_null_clears_optional_fields_and_left_out_keeps_them() =>
        WithContacts()
            .When(new UpdateContact(Id(), PersonP, CompanyContactId: Optional.Clear<Guid?>(), JobTitle: Optional.Clear<string?>(), Phone: Optional.Clear<string?>()))
            .ThenState(P, new ContactState(PersonP, ContactKind.Person, "Mari Maasikas", null, null, "mari@pohjapuit.ee", null, null, null, [], 2));

    [Fact]
    public void M2_a_name_only_change_keeps_every_other_field() =>
        WithContacts()
            .When(new UpdateContact(Id(), ContactK, Name: "Põhja Puit AS"))
            .ThenState(K, KState(2, name: "Põhja Puit AS"));
}
