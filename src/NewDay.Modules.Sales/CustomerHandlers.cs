using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// Handlers of customers. A customer is a versioned master-data record (ADR 0006, master data): every
/// save is a new version in the kernel's change log, which is its history and what
/// <c>customer.restore-version</c> reads back.
/// </summary>
internal static class CustomerHandlers
{
    private const int MaxPaymentTermsDays = 999;

    /// <summary>
    /// Refuses the kernel's generic <c>record.restore-version</c> for customers: it saves the old state as stored,
    /// so the customer's <see cref="CustomerState.Version"/> would fall behind the record version.
    /// </summary>
    internal sealed class GenericRestoreGuard : ICommandValidator<RestoreRecordVersion>
    {
        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return command.Record is { } record && record.StartsWith(SalesStreams.CustomerCategory + "/", StringComparison.Ordinal)
                ?
                [
                    new TypedError(
                        SalesErrors.CustomerRestoreThroughCustomerCommand,
                        "Customers are set back with customer.restore-version.",
                        "record",
                        "customer-restore-command",
                        new SuggestedCommand(SalesRules.Name<RestoreCustomerVersion>(), "Restore the customer version with the customer's own command.")),
                ]
                : [];
        }
    }

    public static Decision Create(CreateCustomer c, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (c.CustomerId == Guid.Empty)
        {
            errors.Add(new TypedError(SalesErrors.CustomerIdRequired, "The new customer needs an id.", "customerId", "id-required"));
        }

        if (string.IsNullOrWhiteSpace(c.Name))
        {
            errors.Add(NameRequired());
        }

        var paymentTerms = c.PaymentTermsDays ?? SalesDefaults.PaymentTermsDays;
        CheckPaymentTerms(paymentTerms, errors);
        CheckPostingGroup(company, c.PostingGroup, reads, errors);
        var treatment = c.VatTreatment;
        if (treatment is null)
        {
            // Decision 5 (T34): no silent domestic; a domestic default would charge VAT to a party nobody looked at.
            errors.Add(new TypedError(
                SalesErrors.CustomerVatTreatmentRequired,
                "The new customer needs a VAT treatment: domestic, eu or non-eu.",
                "vatTreatment",
                "vat-treatment-required",
                new SuggestedCommand(SalesRules.Name<CreateCustomer>(), "Create the customer with its VAT treatment: domestic, eu (with its VAT number) or non-eu.")));
        }
        else
        {
            CheckVatTreatment(treatment.Value, Text(c.VatNumber), SalesRules.Name<CreateCustomer>(), errors);
        }

        // Spec slice-4/parties decisions 2 and 3: contact details, the core's shape rule, then the country's format rule.
        var (email, phone, country, language) = PartyDetails.CheckContact(Codes, c.Email, c.Phone, c.CountryCode, c.LanguageCode, reads, errors);

        // Spec registration-normalisation decision 1: every check and the stored value see the localization's form.
        var registration = PartyDetails.RegistrationNumberForm(Codes, country, c.RegistrationNumber, reads, errors, askSlot: !errors.Any(e => e.Field == "countryCode"));
        if (PartyDetails.CheckNumberShape(Codes, registration, c.VatNumber, errors) && !errors.Any(e => e.Field == "countryCode"))
        {
            PartyDetails.CheckNumberFormats(Codes, country, registration, Text(c.VatNumber), gaveRegistration: true, gaveVat: true, changedCountry: true, reads, errors);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = SalesStreams.Customer(company, c.CustomerId);
        if (reads.Get<CustomerState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.CustomerExists,
                $"Customer {c.CustomerId:D} already exists.",
                "customerId",
                "customer-unique",
                new SuggestedCommand(SalesRules.Name<UpdateCustomer>(), "Change the existing customer instead.")));
        }

        // Only a person puts a treatment in effect (vat-treatment-person-only decision 4): anyone else's create stores the
        // stated treatment as a proposal, and the customer has none in effect until a person accepts it.
        var byPerson = IsPerson(reads);
        var state = new CustomerState(
            c.CustomerId, c.Name, c.PostingGroup, paymentTerms, registration, Text(c.VatNumber), Text(c.Address), 1, byPerson ? treatment : null, byPerson ? null : treatment)
        {
            NaturalPerson = c.NaturalPerson,
            Email = email,
            Phone = phone,
            ContactName = PartyDetails.Trimmed(c.ContactName),
            PostalCode = PartyDetails.Trimmed(c.PostalCode),
            City = PartyDetails.Trimmed(c.City),
            Street2 = PartyDetails.Trimmed(c.Street2),
            Region = PartyDetails.Trimmed(c.Region),
            CountryCode = country,
            LanguageCode = language,

            // The kernel validated the values and filled the defaults before this handler (spec slice-4/custom-fields).
            Custom = CustomFields.OrNull(c.Custom),
        };

        // Decision 4: other customers with these numbers are named in warnings; the customer is saved all the same.
        var warnings = Duplicates(c.CustomerId, state.NaturalPerson, state.RegistrationNumber, state.VatNumber, reads);

        // Decision 1: the number comes from series C, drawn by the kernel (gapless, previewed by a simulation).
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company, SalesNumberSeries.CustomerKind, SalesNumberSeries.Customer, SalesRules.Name<CreateCustomer>(), null, null, null, null, null));
        return Decision.WithNumber(series, no =>
            warnings.Aggregate(
                Decision.Save(stream, state with { Number = no.Value }),
                (d, w) => d.AndWarn(w)));
    }

    public static Decision Update(UpdateCustomer c, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = SalesStreams.Customer(company, c.CustomerId);
        var state = reads.Get<CustomerState>(stream);
        if (state is null)
        {
            return Decision.Refuse(SalesRules.CustomerNotFound(c.CustomerId, "customerId"));
        }

        var errors = new List<TypedError>();
        if (c.Name is not null && string.IsNullOrWhiteSpace(c.Name))
        {
            errors.Add(NameRequired());
        }

        var paymentTerms = c.PaymentTermsDays is { } terms ? terms.Value ?? SalesDefaults.PaymentTermsDays : state.PaymentTermsDays;
        if (c.PaymentTermsDays is not null)
        {
            CheckPaymentTerms(paymentTerms, errors);
        }

        if (c.PostingGroup is not null && c.PostingGroup != state.PostingGroup)
        {
            CheckPostingGroup(company, c.PostingGroup, reads, errors);
        }

        CheckVersion(state, c.ExpectedVersion, errors);
        var treatment = c.VatTreatment ?? state.VatTreatment;
        var vatNumberAfter = c.VatNumber is { } givenVatNumber ? Text(givenVatNumber.Value) : state.VatNumber;
        if (treatment is { } after)
        {
            CheckVatTreatment(after, vatNumberAfter, SalesRules.Name<UpdateCustomer>(), errors);
        }

        // Spec slice-4/parties decisions 2 and 3: what the update gives is checked as a create checks it.
        var (email, phone, country, language) = PartyDetails.CheckContact(Codes, c.Email?.Value, c.Phone?.Value, c.CountryCode?.Value, c.LanguageCode?.Value, reads, errors, storedCountry: state.CountryCode);
        var countryAfter = c.CountryCode is not null ? country : state.CountryCode;

        // Spec registration-normalisation decision 1: a given number is asked in the form of the country after the update;
        // an update that changes only the country asks again with the stored number, and its answer is checked and stored.
        var countryRefused = errors.Any(e => e.Field == "countryCode");
        var givenRegistration = c.RegistrationNumber is { } given ? PartyDetails.RegistrationNumberForm(Codes, countryAfter, given.Value, reads, errors, askSlot: !countryRefused) : null;
        var registrationAfter = c.RegistrationNumber is not null
            ? givenRegistration
            : countryAfter != state.CountryCode && !countryRefused
                ? PartyDetails.RegistrationNumberForNewCountry(Codes, countryAfter, state.RegistrationNumber, reads, errors, SalesRules.Name<UpdateCustomer>())
                : state.RegistrationNumber;
        if (PartyDetails.CheckNumberShape(Codes, givenRegistration, c.VatNumber?.Value, errors)
            && (c.RegistrationNumber is not null || c.VatNumber is not null || c.CountryCode is not null)
            && !errors.Any(e => e.Field == "countryCode"))
        {
            PartyDetails.CheckNumberFormats(
                Codes, countryAfter, registrationAfter, vatNumberAfter, c.RegistrationNumber is not null, c.VatNumber is not null, countryAfter != state.CountryCode, reads, errors,
                PartyDetails.CorrectRegistrationWithCountry(SalesRules.Name<UpdateCustomer>()));
        }

        if (state.Blocked && c.Blocked == false && !IsPerson(reads))
        {
            // Spec slice-4/parties decision 2 (review of #248): unblocking lets invoices flow again, a person's decision.
            errors.Add(new TypedError(
                SalesErrors.CustomerUnblockNeedsPerson,
                FormattableString.Invariant($"Only a signed-in person can unblock customer {state.CustomerId:D}."),
                "blocked",
                "person-required"));
        }

        if (treatment != state.VatTreatment && !IsPerson(reads))
        {
            // Decision 3: the whole update is refused, so the agent sends its other changes again without the treatment.
            errors.Add(NeedsPerson(
                FormattableString.Invariant($"Only a signed-in person can change the VAT treatment of customer {state.CustomerId:D}; propose it instead."),
                "vatTreatment"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var next = state with
        {
            Name = c.Name ?? state.Name,
            VatTreatment = treatment,
            PostingGroup = c.PostingGroup ?? state.PostingGroup,
            PaymentTermsDays = paymentTerms,

            // Left out keeps; given as null or blank clears (slice-1-hardening H8-H10).
            RegistrationNumber = registrationAfter,
            VatNumber = c.VatNumber is { } vatNumber ? Text(vatNumber.Value) : state.VatNumber,
            Address = c.Address is { } address ? Text(address.Value) : state.Address,
            NaturalPerson = c.NaturalPerson is { } naturalPerson ? naturalPerson.Value : state.NaturalPerson,
            Email = c.Email is not null ? email : state.Email,
            Phone = c.Phone is not null ? phone : state.Phone,
            ContactName = c.ContactName is { } contact ? PartyDetails.Trimmed(contact.Value) : state.ContactName,
            PostalCode = c.PostalCode is { } postalCode ? PartyDetails.Trimmed(postalCode.Value) : state.PostalCode,
            City = c.City is { } city ? PartyDetails.Trimmed(city.Value) : state.City,
            Street2 = c.Street2 is { } street2 ? PartyDetails.Trimmed(street2.Value) : state.Street2,
            Region = c.Region is { } region ? PartyDetails.Trimmed(region.Value) : state.Region,
            CountryCode = countryAfter,
            LanguageCode = c.LanguageCode is not null ? language : state.LanguageCode,
            Blocked = c.Blocked ?? state.Blocked,

            // A key given sets, null clears, left out keeps (spec slice-4/custom-fields decision 8).
            Custom = CustomFields.Apply(state.Custom, c.Custom),
        };

        if (next == state)
        {
            return Decision.None;
        }

        // Decision 4: a number changed to another comparison key is checked against the other customers. A change of
        // naturalPerson alone re-keys the index but warns nothing of its own (spec personal-data decision 12 (w), PD77).
        var warnings = Duplicates(
            state.CustomerId,
            next.NaturalPerson,
            PartyDetails.Key(next.RegistrationNumber) != PartyDetails.Key(state.RegistrationNumber) ? next.RegistrationNumber : null,
            PartyDetails.Key(next.VatNumber) != PartyDetails.Key(state.VatNumber) ? next.VatNumber : null,
            reads);
        var decision = Decision.Save(stream, next with { Version = state.Version + 1 });
        return warnings.Aggregate(decision, (d, w) => d.AndWarn(w));
    }

    public static Decision Restore(RestoreCustomerVersion c, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
        }

        var stream = SalesStreams.Customer(reads.Context.Company, c.CustomerId);
        var state = reads.Get<CustomerState>(stream);
        if (state is null)
        {
            return Decision.Refuse(SalesRules.CustomerNotFound(c.CustomerId, "customerId"));
        }

        var errors = new List<TypedError>();
        CheckVersion(state, c.ExpectedVersion, errors);
        var old = c.Version >= 1 && c.Version <= state.Version
            ? reads.GetVersion<CustomerState>(stream, c.Version)
            : null;
        if (old is null)
        {
            errors.Add(new TypedError(
                SalesErrors.CustomerVersionNotFound,
                FormattableString.Invariant($"Customer {c.CustomerId:D} has versions 1 to {state.Version}, not {c.Version}."),
                "version",
                "version-exists"));
        }
        else if (old.VatTreatment is null && state.VatTreatment is not null)
        {
            // Decision 5: a version stored before treatments existed would take the treatment away again, and the
            // customer's lines without a category would be refused (decision 11).
            errors.Add(new TypedError(
                SalesErrors.CustomerVatTreatmentRequired,
                FormattableString.Invariant($"Version {c.Version} of customer {c.CustomerId:D} has no VAT treatment; restoring it would remove the customer's treatment."),
                "version",
                "restore-keeps-vat-treatment",
                new SuggestedCommand(SalesRules.Name<UpdateCustomer>(), "Change the fields of that version with customer.update instead, keeping the VAT treatment.")));
        }
        else if (old.VatTreatment != state.VatTreatment && !IsPerson(reads))
        {
            // Decision 3: restoring a version with another treatment is a change of the treatment in effect.
            errors.Add(NeedsPerson(
                FormattableString.Invariant($"Version {c.Version} of customer {c.CustomerId:D} has another VAT treatment; only a signed-in person can restore it. Propose the treatment instead."),
                "version"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // A restore keeps the current proposal: it never brings an old one back nor drops one (decision 8). It keeps the
        // number (it never changes) and the blocked flag (spec slice-4/parties decision 7), and runs no format check and
        // gives no duplicate warning; the index follows the numbers it brings back.
        var next = old! with { Version = state.Version, PendingVatTreatment = state.PendingVatTreatment, Number = state.Number, Blocked = state.Blocked };
        if (next == state)
        {
            return Decision.None;
        }

        // The old data as a new version: the kernel's change log keeps every version (design rule 4).
        return Decision.Save(stream, next with { Version = state.Version + 1 });
    }

    /// <summary>The customer codes of the shared party rules (spec slice-4/parties).</summary>
    internal static readonly PartyFieldCodes Codes = new(
        SalesStreams.CustomerPartyKind,
        "customerId",
        SalesErrors.CustomerInvalidEmail,
        SalesErrors.CustomerInvalidPhone,
        SalesErrors.CustomerInvalidCountryCode,
        SalesErrors.CustomerInvalidLanguageCode,
        SalesErrors.CustomerInvalidRegistrationNumber,
        SalesErrors.CustomerInvalidVatNumber,
        SalesErrors.CustomerRegistrationNumberTooLong,
        SalesErrors.CustomerVatNumberTooLong,
        SalesErrors.CustomerDuplicateRegistrationNumber,
        SalesErrors.CustomerDuplicateVatNumber);

    /// <summary>
    /// The duplicate warnings of a customer that will have <paramref name="registrationNumber"/> and
    /// <paramref name="vatNumber"/> (null: not checked): the other customers with the same comparison key now. A natural person
    /// (<paramref name="naturalPerson"/> true) gets none and is never named in one: its numbers are not indexed, and no
    /// row of them is read (spec slice-4/personal-data decision 12 (w)).
    /// </summary>
    private static IReadOnlyList<TypedError> Duplicates(Guid self, bool? naturalPerson, string? registrationNumber, string? vatNumber, IReadContext reads)
    {
        if (naturalPerson == true)
        {
            return [];
        }

        var company = reads.Context.Company;
        (string? Number, string? Value)? Current(Guid id, Func<CustomerState, string?> number) =>
            reads.Get<CustomerState>(SalesStreams.Customer(company, id)) is { NaturalPerson: not true } other ? (other.Number, number(other)) : null;

        return PartyDetails.DuplicateWarnings(
            Codes,
            PartyNumberIndex.Holders(SalesStreams.CustomerNumberIndexCategory, PartyNumber.RegistrationNumber, PartyDetails.Key(registrationNumber), self, id => Current(id, o => o.RegistrationNumber), reads),
            PartyNumberIndex.Holders(SalesStreams.CustomerNumberIndexCategory, PartyNumber.VatNumber, PartyDetails.Key(vatNumber), self, id => Current(id, o => o.VatNumber), reads));
    }

    /// <summary>True when the command's actor is a signed-in person (from the authenticated session; never the payload).</summary>
    internal static bool IsPerson(IReadContext reads) => reads.Context.Actor.Kind == ActorKind.Person;

    /// <summary>
    /// The refusal of a change of the treatment in effect by anything but a person (vat-treatment-person-only decisions 3
    /// and 6): on update and restore it names the field and suggests the proposal; on accept it has neither, since only
    /// a person can resolve it.
    /// </summary>
    internal static TypedError NeedsPerson(string message, string? field, bool suggestPropose = true) => new(
        SalesErrors.CustomerVatTreatmentNeedsPerson,
        message,
        field,
        "person-required",
        suggestPropose
            ? new SuggestedCommand(SalesRules.Name<ProposeCustomerVatTreatment>(), "Propose the VAT treatment; it takes effect once a person accepts it.")
            : null);

    /// <summary>Optional text as stored: blank becomes null.</summary>
    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static TypedError NameRequired() =>
        new(SalesErrors.CustomerNameRequired, "The customer needs a name.", "name", "name-required");

    private static void CheckPaymentTerms(int days, List<TypedError> errors)
    {
        if (days is < 0 or > MaxPaymentTermsDays)
        {
            errors.Add(new TypedError(
                SalesErrors.CustomerPaymentTermsInvalid,
                FormattableString.Invariant($"Payment terms must be 0 to {MaxPaymentTermsDays} days; got {days}."),
                "paymentTermsDays",
                "payment-terms-range"));
        }
    }

    private static void CheckPostingGroup(CompanyId company, string? code, IReadContext reads, List<TypedError> errors)
    {
        var exists = FinanceCodes.IsValid(code)
            && reads.Use<CustomerPostingGroupState, bool>(FinanceStreams.CustomerPostingGroup(company, code!), s => s is not null);
        if (!exists)
        {
            errors.Add(new TypedError(
                SalesErrors.CustomerPostingGroupNotFound,
                string.IsNullOrWhiteSpace(code) ? "The customer needs a posting group." : $"Customer posting group '{code}' does not exist.",
                "postingGroup",
                "posting-group-exists",
                new SuggestedCommand(SalesRules.Name<CreateCustomerPostingGroup>(), string.IsNullOrWhiteSpace(code) ? "Pick an existing customer posting group, or create one." : $"Create customer posting group {code} first, or pick an existing one.")));
        }
    }

    /// <summary>
    /// An EU treatment zero-rates or reverse-charges, which needs the customer's VAT number (spec vat-from-item T5, T6).
    /// <paramref name="onFields"/> false (an acceptance, which has neither member) gives the errors no field.
    /// </summary>
    internal static void CheckVatTreatment(PartyVatTreatment treatment, string? vatNumber, string suggested, List<TypedError> errors, bool onFields = true)
    {
        if (!Enum.IsDefined(treatment))
        {
            errors.Add(new TypedError(FinanceErrors.TaxTreatmentInvalid, "The VAT treatment must be domestic, eu or non-eu.", onFields ? "vatTreatment" : null, "vat-treatment-defined"));
        }
        else if (treatment == PartyVatTreatment.Eu && vatNumber is null)
        {
            errors.Add(new TypedError(
                SalesErrors.CustomerVatNumberRequired,
                "A customer with the EU VAT treatment needs a VAT number: its invoices are zero-rated or reverse-charged on that number.",
                onFields ? "vatNumber" : null,
                "eu-treatment-vat-number",
                new SuggestedCommand(suggested, "Give the customer's VAT number, or choose another VAT treatment.")));
        }
    }

    internal static void CheckVersion(CustomerState state, long? expected, List<TypedError> errors)
    {
        if (expected is { } version && version != state.Version)
        {
            errors.Add(new TypedError(
                SalesErrors.CustomerVersionConflict,
                FormattableString.Invariant($"Customer {state.CustomerId:D} is at version {state.Version}, not {version}; reload it and apply the change again."),
                "expectedVersion",
                "version-current"));
        }
    }
}
