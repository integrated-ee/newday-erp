using NewDay.Kernel;

namespace NewDay.Modules.Crm;

/// <summary>
/// Handlers of contacts (spec R1–R9). A contact is a versioned master-data record like a customer (ADR 0006,
/// ADR 0007 item 2): every save is a new version in the kernel's change log, which is its history and what
/// <c>contact.restore-version</c> reads back. Contact changes publish no events.
/// </summary>
internal static class ContactHandlers
{
    /// <summary>
    /// Refuses the kernel's generic <c>record.restore-version</c> for contacts: it saves the old state as stored,
    /// so the contact's <see cref="ContactState.Version"/> would fall behind the record version.
    /// </summary>
    internal sealed class GenericRestoreGuard : ICommandValidator<RestoreRecordVersion>
    {
        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return command.Record is { } record && record.StartsWith(CrmStreams.ContactCategory + "/", StringComparison.Ordinal)
                ?
                [
                    new TypedError(
                        CrmErrors.ContactRestoreThroughContactCommand,
                        "Contacts are set back with contact.restore-version.",
                        "record",
                        "contact-restore-command",
                        new SuggestedCommand(CrmRules.Name<RestoreContactVersion>(), "Restore the contact version with the contact's own command.")),
                ]
                : [];
        }
    }

    public static Decision Create(CreateContact c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (c.ContactId == Guid.Empty)
        {
            errors.Add(new TypedError(CrmErrors.ContactIdRequired, "The new contact needs an id.", "contactId", "id-required"));
        }

        if (string.IsNullOrWhiteSpace(c.Name))
        {
            errors.Add(NameRequired());
        }

        CheckEmail(c.Email, errors);
        var company = c.CompanyContactId is { } id && id != Guid.Empty ? id : (Guid?)null;
        CheckKindFields(c.Kind, company, c.RegistrationNumber, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = CrmStreams.Contact(reads.Context.Company, c.ContactId);
        if (reads.Get<ContactState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                CrmErrors.ContactExists,
                $"Contact {c.ContactId:D} already exists.",
                "contactId",
                "contact-unique",
                new SuggestedCommand(CrmRules.Name<UpdateContact>(), "Change the existing contact instead.")));
        }

        var state = new ContactState(
            c.ContactId,
            c.Kind,
            c.Name,
            company,
            CrmRules.Text(c.JobTitle),
            CrmRules.Text(c.Email),
            CrmRules.Text(c.Phone),
            CrmRules.Text(c.RegistrationNumber),
            CrmRules.Text(c.Address),
            [],
            1);
        return Decision.Save(stream, state);
    }

    public static Decision Update(UpdateContact c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        var stream = CrmStreams.Contact(reads.Context.Company, c.ContactId);
        var state = reads.Get<ContactState>(stream);
        if (state is null)
        {
            return Decision.Refuse(CrmRules.ContactNotFound(c.ContactId, "contactId"));
        }

        var errors = new List<TypedError>();
        if (c.Name is not null && string.IsNullOrWhiteSpace(c.Name))
        {
            errors.Add(NameRequired());
        }

        // Left out keeps; given as null or blank clears (slice-1-hardening decision 1).
        CheckEmail(c.Email?.Value, errors);
        var company = c.CompanyContactId switch
        {
            null => state.CompanyContactId,
            { Value: { } id } when id != Guid.Empty => id,
            _ => null,
        };
        var registration = c.RegistrationNumber is { } given ? CrmRules.Text(given.Value) : state.RegistrationNumber;

        // Only what the command changes is checked again, so a contact saved under older rules can still be edited.
        CheckKindFields(
            state.Kind,
            company != state.CompanyContactId ? company : null,
            registration != state.RegistrationNumber ? registration : null,
            reads,
            errors);
        CheckVersion(state, c.ExpectedVersion, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var next = state with
        {
            Name = c.Name ?? state.Name,
            CompanyContactId = company,
            JobTitle = c.JobTitle is { } jobTitle ? CrmRules.Text(jobTitle.Value) : state.JobTitle,
            Email = c.Email is { } email ? CrmRules.Text(email.Value) : state.Email,
            Phone = c.Phone is { } phone ? CrmRules.Text(phone.Value) : state.Phone,
            RegistrationNumber = registration,
            Address = c.Address is { } address ? CrmRules.Text(address.Value) : state.Address,
        };

        return SaveIfChanged(stream, state, next);
    }

    public static Decision Restore(RestoreContactVersion c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        var stream = CrmStreams.Contact(reads.Context.Company, c.ContactId);
        var state = reads.Get<ContactState>(stream);
        if (state is null)
        {
            return Decision.Refuse(CrmRules.ContactNotFound(c.ContactId, "contactId"));
        }

        var errors = new List<TypedError>();
        CheckVersion(state, c.ExpectedVersion, errors);
        var old = c.Version >= 1 && c.Version <= state.Version
            ? reads.GetVersion<ContactState>(stream, c.Version)
            : null;
        if (old is null)
        {
            errors.Add(new TypedError(
                CrmErrors.ContactVersionNotFound,
                FormattableString.Invariant($"Contact {c.ContactId:D} has versions 1 to {state.Version}, not {c.Version}."),
                "version",
                "version-exists"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // The old data as a new version: the kernel's change log keeps every version (design rule 4).
        return SaveIfChanged(stream, state, old! with { Version = state.Version });
    }

    public static Decision Link(LinkContactParty c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        var (stream, state, party, errors) = Party(c.ContactId, c.PartyKind, c.PartyId, reads);
        if (party is { Kind: CrmPartyKinds.Customer } && CrmRules.Customer(c.PartyId, reads) is null)
        {
            errors.Add(CrmRules.CustomerNotFound(c.PartyId, "partyId"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // Linking a party already linked saves nothing (spec R8). Vendors are linked by id (open question 3).
        return state!.Parties.Contains(party!)
            ? Decision.None
            : Decision.Save(stream, state with { Parties = [.. state.Parties, party!], Version = state.Version + 1 });
    }

    public static Decision Unlink(UnlinkContactParty c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        var (stream, state, party, errors) = Party(c.ContactId, c.PartyKind, c.PartyId, reads);
        if (state is not null && party is not null && !state.Parties.Contains(party))
        {
            errors.Add(new TypedError(
                CrmErrors.ContactPartyNotLinked,
                $"Contact {c.ContactId:D} is not linked to {party}.",
                "partyId",
                "party-linked"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Save(stream, state! with { Parties = [.. state.Parties.Where(p => p != party)], Version = state.Version + 1 });
    }

    /// <summary>The contact and the party of a link or unlink, with the errors of both.</summary>
    private static (StreamId Stream, ContactState? State, PartyRef? Party, List<TypedError> Errors) Party(Guid contactId, string? kind, Guid partyId, IReadContext reads)
    {
        var errors = new List<TypedError>();
        var stream = CrmStreams.Contact(reads.Context.Company, contactId);
        var state = reads.Get<ContactState>(stream);
        if (state is null)
        {
            errors.Add(CrmRules.ContactNotFound(contactId, "contactId"));
        }

        PartyRef? party = null;
        if (kind is CrmPartyKinds.Customer or CrmPartyKinds.Vendor)
        {
            party = new PartyRef(kind, partyId.ToString("D"));
        }
        else
        {
            errors.Add(new TypedError(
                CrmErrors.ContactPartyKindUnknown,
                $"Party kind '{kind}' is not '{CrmPartyKinds.Customer}' or '{CrmPartyKinds.Vendor}'.",
                "partyKind",
                "party-kind-known"));
        }

        return (stream, state, party, errors);
    }

    /// <summary>Saves <paramref name="next"/> as the next version unless its content equals <paramref name="state"/>'s.</summary>
    private static Decision SaveIfChanged(StreamId stream, ContactState state, ContactState next) =>
        next with { Parties = state.Parties } == state && CrmRules.Same(next.Parties, state.Parties)
            ? Decision.None
            : Decision.Save(stream, next with { Version = state.Version + 1 });

    private static TypedError NameRequired() =>
        new(CrmErrors.ContactNameRequired, "The contact needs a name.", "name", "name-required");

    private static void CheckEmail(string? email, List<TypedError> errors)
    {
        if (!string.IsNullOrWhiteSpace(email) && !email.Contains('@', StringComparison.Ordinal))
        {
            errors.Add(new TypedError(CrmErrors.ContactEmailInvalid, $"Email address '{email}' has no '@'.", "email", "email-has-at"));
        }
    }

    /// <summary>A company has no company contact; a person has no registration number; a person's company contact is a company.</summary>
    private static void CheckKindFields(ContactKind kind, Guid? companyContactId, string? registrationNumber, IReadContext reads, List<TypedError> errors)
    {
        if (kind == ContactKind.Company && companyContactId is not null)
        {
            errors.Add(new TypedError(
                CrmErrors.ContactCompanyForPersonsOnly,
                "Only a person belongs to a company contact.",
                "companyContactId",
                "company-for-persons-only"));
        }

        if (kind == ContactKind.Person && !string.IsNullOrWhiteSpace(registrationNumber))
        {
            errors.Add(new TypedError(
                CrmErrors.ContactRegistrationNumberForCompaniesOnly,
                "Only a company contact has a registration number.",
                "registrationNumber",
                "registration-number-for-companies-only"));
        }

        if (kind == ContactKind.Person && companyContactId is { } id)
        {
            var company = CrmRules.Contact(id, reads);
            if (company is null)
            {
                errors.Add(new TypedError(
                    CrmErrors.ContactCompanyNotFound,
                    $"Company contact {id:D} does not exist.",
                    "companyContactId",
                    "company-contact-exists",
                    new SuggestedCommand(CrmRules.Name<CreateContact>(), "Create the company contact first.")));
            }
            else if (company.Kind != ContactKind.Company)
            {
                errors.Add(new TypedError(
                    CrmErrors.ContactNotACompany,
                    $"Contact {id:D} ({company.Name}) is a person, not a company.",
                    "companyContactId",
                    "company-contact-is-company"));
            }
        }
    }

    private static void CheckVersion(ContactState state, long? expected, List<TypedError> errors)
    {
        if (expected is { } version && version != state.Version)
        {
            errors.Add(new TypedError(
                CrmErrors.ContactVersionConflict,
                FormattableString.Invariant($"Contact {state.ContactId:D} is at version {state.Version}, not {version}; reload it and apply the change again."),
                "expectedVersion",
                "version-current"));
        }
    }
}
