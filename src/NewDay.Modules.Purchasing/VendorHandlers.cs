using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// Handlers of vendors, built like customers (ADR 0007 item 2): a vendor is a versioned master-data record whose
/// every save is a version in the kernel's change log. Bank accounts never change directly (spec purchases P11–P20):
/// <c>vendor.create</c> and <c>vendor.request-bank-account-change</c> only propose a list, which becomes the pending
/// change; only <c>vendor.confirm-bank-account-change</c> run by a person signed in now makes it the vendor's bank
/// accounts. The kernel refuses anyone else for that command, the callback phone and the callback, before these handlers
/// run (<see cref="RequiresSignedInPersonAttribute"/>, #859): an agent, a plugin or the system never makes a bank account
/// take effect, whatever it read and whoever it acts for (#60). Provenance never decides (design rule 7): the actor does.
/// </summary>
internal static class VendorHandlers
{
    private const int MaxPaymentTermsDays = 999;

    /// <summary>
    /// Refuses the kernel's generic <c>record.restore-version</c> for vendors: it saves the old state as stored, with its
    /// old version number and, worse, its old bank accounts, which no person confirmed (spec purchases P10, P19).
    /// </summary>
    internal sealed class GenericRestoreGuard : ICommandValidator<RestoreRecordVersion>
    {
        // The bank control record, the phone setter and the IBAN index are four-eyes data: setting one back could revive
        // an old callback or phone, or make the index disagree with the vendors. They change only through their commands.
        private static readonly string[] FourEyesCategories =
            [PurchaseStreams.VendorBankAccountControlCategory, PurchaseStreams.VendorCallbackPhoneSetterCategory, PurchaseStreams.VendorIbanCategory];

        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            if (command.Record is not { } record)
            {
                return [];
            }

            if (record.StartsWith(PurchaseStreams.VendorCategory + "/", StringComparison.Ordinal))
            {
                return
                [
                    new TypedError(
                        PurchaseErrors.VendorRestoreThroughVendorCommand,
                        "Vendors are set back with vendor.restore-version, which keeps the bank accounts as they are.",
                        "record",
                        "vendor-restore-command",
                        new SuggestedCommand(PurchaseRules.Name<RestoreVendorVersion>(), "Restore the vendor version with the vendor's own command.")),
                ];
            }

            return FourEyesCategories.Any(c => record.StartsWith(c + "/", StringComparison.Ordinal))
                ?
                [
                    new TypedError(
                        PurchaseErrors.VendorRestoreThroughVendorCommand,
                        "A vendor's callback phone, its callbacks and the index of bank accounts in effect are never set back to an earlier version; they change only through vendor.set-callback-phone, vendor.record-bank-account-callback and the bank account change commands.",
                        "record",
                        "vendor-four-eyes-data-not-restored",
                        new SuggestedCommand(PurchaseRules.Name<SetVendorCallbackPhone>(), "Put the right callback phone on file with its own command.")),
                ]
                : [];
        }
    }

    public static Decision Create(CreateVendor c, IReadContext reads)
    {
        if (!PurchaseRules.CompanyExists(reads))
        {
            return Decision.Refuse(PurchaseRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (c.VendorId == Guid.Empty)
        {
            errors.Add(new TypedError(PurchaseErrors.VendorIdRequired, "The new vendor needs an id.", "vendorId", "id-required"));
        }

        if (string.IsNullOrWhiteSpace(c.Name))
        {
            errors.Add(NameRequired());
        }

        var paymentTerms = c.PaymentTermsDays ?? PurchaseDefaults.PaymentTermsDays;
        CheckPaymentTerms(paymentTerms, errors);
        CheckPostingGroup(company, c.PostingGroup, reads, errors);
        var (accounts, accountErrors) = BankAccounts.Normalize(c.BankAccounts);
        errors.AddRange(accountErrors);
        var treatment = c.VatTreatment;
        if (treatment is null)
        {
            // Decision 5 (T34): no silent domestic; reverse charge or input VAT would be guessed for a vendor nobody looked at.
            errors.Add(new TypedError(
                PurchaseErrors.VendorVatTreatmentRequired,
                "The new vendor needs a VAT treatment: domestic, eu or non-eu.",
                "vatTreatment",
                "vat-treatment-required",
                new SuggestedCommand(PurchaseRules.Name<CreateVendor>(), "Create the vendor with its VAT treatment: domestic, eu (with its VAT number) or non-eu.")));
        }
        else
        {
            CheckVatTreatment(treatment.Value, Text(c.VatNumber), PurchaseRules.Name<CreateVendor>(), errors);
        }

        // Spec slice-4/parties decisions 2 and 3: contact details, the core's shape rule, then the country's format rule.
        var (email, phone, country, language) = PartyDetails.CheckContact(Codes, c.Email, c.Phone, c.CountryCode, c.LanguageCode, reads, errors, VendorPhone);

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

        var stream = PurchaseStreams.Vendor(company, c.VendorId);
        if (reads.Get<VendorState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.VendorExists,
                $"Vendor {c.VendorId:D} already exists.",
                "vendorId",
                "vendor-unique",
                new SuggestedCommand(PurchaseRules.Name<UpdateVendor>(), "Change the existing vendor instead.")));
        }

        // Even a new vendor's first bank account is only proposed (P11): an agent creating a vendor from an e-invoice
        // must not make it payable to the IBAN in that e-invoice.
        // Likewise only a person puts a VAT treatment in effect (vat-treatment-person-only decision 4): anyone else's
        // create stores the stated treatment as a proposal.
        var byPerson = IsPerson(reads);
        var state = new VendorState(
            c.VendorId,
            c.Name,
            c.PostingGroup,
            paymentTerms,
            registration,
            Text(c.VatNumber),
            Text(c.Address),
            [],
            accounts.Count > 0 ? accounts : null,
            1,
            byPerson ? treatment : null,
            byPerson ? null : treatment)
        {
            NaturalPerson = c.NaturalPerson,
            Email = email,
            Phone = phone,
            ContactName = PartyDetails.Trimmed(c.ContactName),
            PostalCode = PartyDetails.Trimmed(c.PostalCode),
            City = PartyDetails.Trimmed(c.City),
            CountryCode = country,
            LanguageCode = language,

            // The kernel validated the values and filled the defaults before this handler (spec slice-4/custom-fields).
            Custom = CustomFields.OrNull(c.Custom),
        };

        // The creator of a vendor with bank accounts requested that change (spec bank B95): the four-eyes data starts here.
        var control = state.PendingBankAccounts is null
            ? null
            : new VendorBankAccountControlState(c.VendorId, Control(company, c.VendorId, reads)?.CallbackPhone, new VendorPendingChangeControl(reads.Context.Actor, 1, []));

        // Decision 4: other vendors with these numbers are named in warnings; the vendor is saved all the same.
        var warnings = Duplicates(c.VendorId, state.NaturalPerson, state.RegistrationNumber, state.VatNumber, reads);

        // Decision 1: the number comes from series V, drawn by the kernel (gapless, previewed by a simulation).
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company, PurchaseNumberSeries.VendorKind, PurchaseNumberSeries.Vendor, PurchaseRules.Name<CreateVendor>(), null, null, null, null, null));
        return Decision.WithNumber(series, no =>
        {
            var decision = Decision.Save(stream, state with { Number = no.Value });
            if (control is not null)
            {
                decision = decision.AndSave(PurchaseStreams.VendorBankAccountControl(company, c.VendorId), control);
            }

            return warnings.Aggregate(decision, (d, w) => d.AndWarn(w));
        });
    }

    public static Decision Update(UpdateVendor c, IReadContext reads)
    {
        var (state, stream, refusal) = Current(c.VendorId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        if (c.Name is not null && string.IsNullOrWhiteSpace(c.Name))
        {
            errors.Add(NameRequired());
        }

        var paymentTerms = c.PaymentTermsDays is { } terms ? terms.Value ?? PurchaseDefaults.PaymentTermsDays : state.PaymentTermsDays;
        if (c.PaymentTermsDays is not null)
        {
            CheckPaymentTerms(paymentTerms, errors);
        }

        if (c.PostingGroup is not null && c.PostingGroup != state.PostingGroup)
        {
            CheckPostingGroup(reads.Context.Company, c.PostingGroup, reads, errors);
        }

        CheckVersion(state, c.ExpectedVersion, errors);
        var treatment = c.VatTreatment ?? state.VatTreatment;
        var vatNumberAfter = c.VatNumber is { } givenVatNumber ? Text(givenVatNumber.Value) : state.VatNumber;
        if (treatment is { } after)
        {
            CheckVatTreatment(after, vatNumberAfter, PurchaseRules.Name<UpdateVendor>(), errors);
        }

        // Spec slice-4/parties decisions 2 and 3: what the update gives is checked as a create checks it.
        var (email, phone, country, language) = PartyDetails.CheckContact(Codes, c.Email?.Value, c.Phone?.Value, c.CountryCode?.Value, c.LanguageCode?.Value, reads, errors, VendorPhone, state.CountryCode);
        var countryAfter = c.CountryCode is not null ? country : state.CountryCode;

        // Spec registration-normalisation decision 1: a given number is asked in the form of the country after the update;
        // an update that changes only the country asks again with the stored number, and its answer is checked and stored.
        var countryRefused = errors.Any(e => e.Field == "countryCode");
        var givenRegistration = c.RegistrationNumber is { } given ? PartyDetails.RegistrationNumberForm(Codes, countryAfter, given.Value, reads, errors, askSlot: !countryRefused) : null;
        var registrationAfter = c.RegistrationNumber is not null
            ? givenRegistration
            : countryAfter != state.CountryCode && !countryRefused
                ? PartyDetails.RegistrationNumberForNewCountry(Codes, countryAfter, state.RegistrationNumber, reads, errors, PurchaseRules.Name<UpdateVendor>())
                : state.RegistrationNumber;
        if (PartyDetails.CheckNumberShape(Codes, givenRegistration, c.VatNumber?.Value, errors)
            && (c.RegistrationNumber is not null || c.VatNumber is not null || c.CountryCode is not null)
            && !errors.Any(e => e.Field == "countryCode"))
        {
            PartyDetails.CheckNumberFormats(
                Codes, countryAfter, registrationAfter, vatNumberAfter, c.RegistrationNumber is not null, c.VatNumber is not null, countryAfter != state.CountryCode, reads, errors,
                PartyDetails.CorrectRegistrationWithCountry(PurchaseRules.Name<UpdateVendor>()));
        }

        if (state.Blocked && c.Blocked == false && !IsPerson(reads))
        {
            // Spec slice-4/parties decision 2 (review of #248): unblocking lets invoices flow again, a person's decision.
            errors.Add(new TypedError(
                PurchaseErrors.VendorUnblockNeedsPerson,
                FormattableString.Invariant($"Only a signed-in person can unblock vendor {state.VendorId:D}."),
                "blocked",
                "person-required"));
        }

        if (treatment != state.VatTreatment && !IsPerson(reads))
        {
            // Decision 3: the whole update is refused, so the agent sends its other changes again without the treatment.
            errors.Add(NeedsPerson(
                FormattableString.Invariant($"Only a signed-in person can change the VAT treatment of vendor {state.VendorId:D}; propose it instead."),
                "vatTreatment"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // Bank accounts and the pending change are not fields of an update (P19).
        var next = state with
        {
            Name = c.Name ?? state.Name,
            VatTreatment = treatment,
            PostingGroup = c.PostingGroup ?? state.PostingGroup,
            PaymentTermsDays = paymentTerms,

            // Left out keeps; given as null or blank clears (slice-1-hardening decision 1).
            RegistrationNumber = registrationAfter,
            VatNumber = c.VatNumber is { } vatNumber ? Text(vatNumber.Value) : state.VatNumber,
            Address = c.Address is { } address ? Text(address.Value) : state.Address,
            NaturalPerson = c.NaturalPerson is { } naturalPerson ? naturalPerson.Value : state.NaturalPerson,
            Email = c.Email is not null ? email : state.Email,
            Phone = c.Phone is not null ? phone : state.Phone,
            ContactName = c.ContactName is { } contact ? PartyDetails.Trimmed(contact.Value) : state.ContactName,
            PostalCode = c.PostalCode is { } postalCode ? PartyDetails.Trimmed(postalCode.Value) : state.PostalCode,
            City = c.City is { } city ? PartyDetails.Trimmed(city.Value) : state.City,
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

        // Decision 4: a number changed to another comparison key is checked against the other vendors. A change of
        // naturalPerson alone re-keys the index but warns nothing of its own (spec personal-data decision 12 (w), PD77).
        var warnings = Duplicates(
            state.VendorId,
            next.NaturalPerson,
            PartyDetails.Key(next.RegistrationNumber) != PartyDetails.Key(state.RegistrationNumber) ? next.RegistrationNumber : null,
            PartyDetails.Key(next.VatNumber) != PartyDetails.Key(state.VatNumber) ? next.VatNumber : null,
            reads);
        var decision = Decision.Save(stream, next with { Version = state.Version + 1 });
        return warnings.Aggregate(decision, (d, w) => d.AndWarn(w));
    }

    public static Decision Restore(RestoreVendorVersion c, IReadContext reads)
    {
        var (state, stream, refusal) = Current(c.VendorId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        CheckVersion(state, c.ExpectedVersion, errors);
        var old = c.Version >= 1 && c.Version <= state.Version ? reads.GetVersion<VendorState>(stream, c.Version) : null;
        if (old is null)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorVersionNotFound,
                FormattableString.Invariant($"Vendor {c.VendorId:D} has versions 1 to {state.Version}, not {c.Version}."),
                "version",
                "version-exists"));
        }
        else if (old.VatTreatment is null && state.VatTreatment is not null)
        {
            // Decision 5: a version stored before treatments existed would take the treatment away again, and the
            // vendor's lines without a category would be refused (decision 11).
            errors.Add(new TypedError(
                PurchaseErrors.VendorVatTreatmentRequired,
                FormattableString.Invariant($"Version {c.Version} of vendor {c.VendorId:D} has no VAT treatment; restoring it would remove the vendor's treatment."),
                "version",
                "restore-keeps-vat-treatment",
                new SuggestedCommand(PurchaseRules.Name<UpdateVendor>(), "Change the fields of that version with vendor.update instead, keeping the VAT treatment.")));
        }
        else if (old.VatTreatment != state.VatTreatment && !IsPerson(reads))
        {
            // Decision 3: restoring a version with another treatment is a change of the treatment in effect.
            errors.Add(NeedsPerson(
                FormattableString.Invariant($"Version {c.Version} of vendor {c.VendorId:D} has another VAT treatment; only a signed-in person can restore it. Propose the treatment instead."),
                "version"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // The old master data as a new version (design rule 4), but never the old bank accounts or pending change:
        // bringing back an old account would be a bank account change no person confirmed (P19). Nor the old VAT treatment
        // proposal (vat-treatment-person-only decision 8).
        var next = old! with
        {
            Version = state.Version,
            BankAccounts = state.BankAccounts,
            PendingBankAccounts = state.PendingBankAccounts,
            PendingVatTreatment = state.PendingVatTreatment,

            // The number never changes and a restore never blocks or unblocks (spec slice-4/parties decision 7).
            Number = state.Number,
            Blocked = state.Blocked,
        };
        return next == state
            ? Decision.None
            : Decision.Save(stream, next with { Version = state.Version + 1 });
    }

    public static Decision RequestBankAccountChange(RequestVendorBankAccountChange c, IReadContext reads)
    {
        var (state, stream, refusal) = Current(c.VendorId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        CheckVersion(state, c.ExpectedVersion, errors);
        if (c.BankAccounts is null)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorBankAccountsRequired,
                "A bank account change names the vendor's bank accounts as they should be; an empty list removes them all.",
                "bankAccounts",
                "bank-accounts-required"));
        }

        var (accounts, accountErrors) = BankAccounts.Normalize(c.BankAccounts);
        errors.AddRange(accountErrors);
        if (state.PendingBankAccounts is not null)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorBankAccountChangePending,
                $"Vendor {state.VendorId:D} already has a bank account change waiting for confirmation.",
                "vendorId",
                "one-pending-change",
                new SuggestedCommand(PurchaseRules.Name<RejectVendorBankAccountChange>(), "Reject the pending change first, or have a person confirm it.")));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // Asking for the accounts already in effect changes nothing (P20).
        if (BankAccounts.Same(accounts, state.BankAccounts))
        {
            return Decision.None;
        }

        // Every change is called back on its own (spec bank B94): the four-eyes data starts afresh with its requester.
        var company = reads.Context.Company;
        var version = state.Version + 1;
        return Decision
            .Save(stream, state with { PendingBankAccounts = accounts, Version = version })
            .AndSave(
                PurchaseStreams.VendorBankAccountControl(company, state.VendorId),
                new VendorBankAccountControlState(state.VendorId, Control(company, state.VendorId, reads)?.CallbackPhone, new VendorPendingChangeControl(reads.Context.Actor, version, [])));
    }

    public static Decision ConfirmBankAccountChange(ConfirmVendorBankAccountChange c, IReadContext reads)
    {
        var (state, stream, refusal) = Current(c.VendorId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        CheckVersion(state, c.ExpectedVersion, errors);
        if (state.PendingBankAccounts is null)
        {
            errors.Add(NothingPending(state.VendorId));
        }

        var company = reads.Context.Company;
        var control = Control(company, state.VendorId, reads);
        if (errors.Count == 0)
        {
            CheckFourEyes(state.VendorId, control, reads, errors);
            if (errors.Count == 0
                && reads.Get<VendorCallbackPhoneSetterState>(PurchaseStreams.VendorCallbackPhoneSetter(company, state.VendorId)) is { } setter
                && setter.SetBy.Id == reads.Context.Actor.Id
                && SecondPerson.IsRequired(reads, company))
            {
                errors.Add(new TypedError(
                    PurchaseErrors.VendorFourEyesSamePerson,
                    "The person who put the callback phone on file cannot also confirm a bank account change; another person confirms.",
                    "vendorId",
                    "four-eyes-callback-phone"));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var decision = Decision
            .Save(stream, state with { BankAccounts = state.PendingBankAccounts!, PendingBankAccounts = null, Version = state.Version + 1 })
            .AndSave(PurchaseStreams.VendorBankAccountControl(company, state.VendorId), control! with { Pending = null });
        return IndexInEffect(company, state.VendorId, state.BankAccounts, state.PendingBankAccounts!, decision, reads);
    }

    public static Decision RejectBankAccountChange(RejectVendorBankAccountChange c, IReadContext reads)
    {
        var (state, stream, refusal) = Current(c.VendorId, reads);
        if (state is null)
        {
            return refusal!;
        }

        var errors = new List<TypedError>();
        CheckVersion(state, c.ExpectedVersion, errors);
        if (state.PendingBankAccounts is null)
        {
            errors.Add(NothingPending(state.VendorId));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var company = reads.Context.Company;
        var decision = Decision.Save(stream, state with { PendingBankAccounts = null, Version = state.Version + 1 });
        return Control(company, state.VendorId, reads) is { Pending: not null } control
            ? decision.AndSave(PurchaseStreams.VendorBankAccountControl(company, state.VendorId), control with { Pending = null })
            : decision;
    }

    public static Decision SetCallbackPhone(SetVendorCallbackPhone c, IReadContext reads)
    {
        var (state, _, refusal) = Current(c.VendorId, reads);
        if (state is null)
        {
            return refusal!;
        }

        // "Call us on ..." read from an e-mail must never become the number that confirms a bank change (B80): the kernel
        // refuses anyone but a person signed in now before this runs (#859).
        var errors = new List<TypedError>();
        var phone = string.IsNullOrWhiteSpace(c.Phone) ? null : Phones.Normalize(c.Phone);
        if (c.Phone is not null && !string.IsNullOrWhiteSpace(c.Phone) && phone is null)
        {
            errors.Add(PhoneInvalid(c.Phone, "phone"));
        }

        var company = reads.Context.Company;
        var record = PurchaseStreams.VendorBankAccountControl(company, state.VendorId);
        var existing = reads.Get<VendorBankAccountControlState>(record);
        if (c.ExpectedVersion is { } expected && !IsCurrentVersion(record, existing is not null, expected, reads))
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorVersionConflict,
                FormattableString.Invariant($"The callback phone record of vendor {state.VendorId:D} is not at version {expected}; reload it and look at it again."),
                "expectedVersion",
                "version-current"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // The same number again (or clearing what is not there) saves nothing.
        if (existing?.CallbackPhone == phone)
        {
            return Decision.None;
        }

        // While a change is pending, the number it is called back on stays as it is (orchestrator decision on #215
        // review): one insider could otherwise put a number they control on file and have the change "confirmed" there.
        // Putting the first number on file is allowed, or a vendor created with bank accounts could never be called back.
        if (state.PendingBankAccounts is not null && existing?.CallbackPhone is not null)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.VendorCallbackPhoneLockedWhilePending,
                $"Vendor {state.VendorId:D} has a bank account change waiting for confirmation; its callback phone cannot change until the change is confirmed or rejected.",
                "phone",
                "callback-phone-fixed-while-pending",
                new SuggestedCommand(PurchaseRules.Name<RejectVendorBankAccountChange>(), "Reject the pending change, change the phone, then request the change again.")));
        }

        // The first number put on file while a change is pending is the number that change is called back on: the person
        // who requested it may not choose it (orchestrator decision on the #215 re-review), unless the company needs no second
        // person (spec second-person-setting); whoever does is then warned where the number must come from (decision 10).
        var alone = state.PendingBankAccounts is not null && !SecondPerson.IsRequired(reads, company);
        if (!alone && state.PendingBankAccounts is not null && existing?.Pending is { } pending && pending.RequestedBy.Id == reads.Context.Actor.Id)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.VendorFourEyesSamePerson,
                "The person who requested the pending bank account change cannot also put the number it is called back on on file; another person does.",
                "phone",
                "four-eyes-requester-phone"));
        }

        var decision = Decision
            .Save(record, (existing ?? new VendorBankAccountControlState(state.VendorId, null, null)) with { CallbackPhone = phone })
            .AndSave(PurchaseStreams.VendorCallbackPhoneSetter(company, state.VendorId), new VendorCallbackPhoneSetterState(state.VendorId, reads.Context.Actor));
        return alone
            ? decision.AndWarn(new TypedError(PurchaseErrors.VendorCallbackPhoneSamePerson, "Use a number from your own records, not from the request or the invoice."))
            : decision;
    }

    /// <summary>True when the record's current version is <paramref name="expected"/> (0: the record does not exist yet).</summary>
    private static bool IsCurrentVersion(StreamId record, bool exists, long expected, IReadContext reads) =>
        expected <= 0
            ? !exists
            : exists && reads.GetVersion<VendorBankAccountControlState>(record, expected) is not null
                && reads.GetVersion<VendorBankAccountControlState>(record, expected + 1) is null;

    public static Decision RecordCallback(RecordVendorBankAccountCallback c, IReadContext reads)
    {
        var (state, _, refusal) = Current(c.VendorId, reads);
        if (state is null)
        {
            return refusal!;
        }

        // The caller is the person who called the vendor: the kernel refuses anyone but a person signed in now (#859).
        var errors = new List<TypedError>();
        CheckVersion(state, c.ExpectedVersion, errors);
        var company = reads.Context.Company;
        var control = Control(company, state.VendorId, reads);
        if (state.PendingBankAccounts is null)
        {
            errors.Add(NothingPending(state.VendorId));
        }
        else if (control?.Pending is null)
        {
            // A change made pending before the four-eyes control existed has no known requester.
            errors.Add(new TypedError(
                PurchaseErrors.VendorNoPendingBankAccountChange,
                $"The pending bank account change of vendor {state.VendorId:D} has no recorded requester; reject it and request it again.",
                "vendorId",
                "change-pending",
                new SuggestedCommand(PurchaseRules.Name<RejectVendorBankAccountChange>(), "Reject the change and request it again, so it can be called back.")));
        }

        var called = Phones.Normalize(c.PhoneNumber);
        if (control?.CallbackPhone is null || called != control.CallbackPhone)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorCallbackNumberNotOnFile,
                control?.CallbackPhone is null
                    ? $"Vendor {state.VendorId:D} has no callback phone on file; a person puts one on file first."
                    : $"'{c.PhoneNumber}' is not the callback phone on file for vendor {state.VendorId:D}; call the number on file.",
                "phoneNumber",
                "callback-number-on-file",
                new SuggestedCommand(PurchaseRules.Name<SetVendorCallbackPhone>(), "Put the vendor's callback phone on file (a number from your own records, not from the request).")));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var callback = new VendorBankAccountCallback(reads.Context.Actor, called!, c.CalledAt.ToUniversalTime(), c.Outcome, Text(c.ContactName)?.Trim());
        var pending = control!.Pending!;
        return Decision.Save(
            PurchaseStreams.VendorBankAccountControl(company, state.VendorId),
            control with { Pending = pending with { Callbacks = [.. pending.Callbacks, callback] } });
    }

    /// <summary>
    /// The four-eyes rules of a confirmation (spec bank B84–B91): a callback was recorded for the change, the latest one
    /// confirmed it, it was to the number still on file, and the confirmer is neither the requester nor the caller. Only the
    /// last of these goes when the company needs no second person (spec second-person-setting); the callback always stays.
    /// </summary>
    private static void CheckFourEyes(Guid vendorId, VendorBankAccountControlState? control, IReadContext reads, List<TypedError> errors)
    {
        var confirmer = reads.Context.Actor;
        var last = control?.Pending?.Callbacks is { Count: > 0 } callbacks ? callbacks[^1] : null;
        if (last is null)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorCallbackRequired,
                $"Nobody has recorded a callback to vendor {vendorId:D} about this change; call the vendor back on the number on file first.",
                "vendorId",
                "callback-required",
                new SuggestedCommand(PurchaseRules.Name<RecordVendorBankAccountCallback>(), "Call the vendor on the callback phone on file and record what they said.")));
            return;
        }

        if (last.Outcome != CallbackOutcome.Confirmed)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorCallbackNotConfirmed,
                $"The latest callback to vendor {vendorId:D} did not confirm the change ({last.Outcome}).",
                "vendorId",
                "callback-confirmed",
                new SuggestedCommand(PurchaseRules.Name<RejectVendorBankAccountChange>(), "Reject the change, or call the vendor back again.")));
        }

        if (last.PhoneNumber != control!.CallbackPhone)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorCallbackNumberNotOnFile,
                $"The callback to vendor {vendorId:D} went to a number that is no longer on file; call the number on file.",
                "vendorId",
                "callback-number-on-file",
                new SuggestedCommand(PurchaseRules.Name<RecordVendorBankAccountCallback>(), "Call the vendor on the callback phone now on file and record it.")));
        }

        var pending = control.Pending!;
        var requested = pending.RequestedBy.Id == confirmer.Id;
        if ((!requested && last.RecordedBy.Id != confirmer.Id) || !SecondPerson.IsRequired(reads, reads.Context.Company))
        {
            return;
        }

        if (requested)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorFourEyesSamePerson,
                "The person who requested a bank account change cannot also confirm it; another person confirms.",
                "vendorId",
                "four-eyes-requester"));
        }
        else
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorFourEyesSamePerson,
                "The person who called the vendor back cannot also confirm the change; another person confirms.",
                "vendorId",
                "four-eyes-callback"));
        }
    }

    /// <summary>
    /// Adds to <paramref name="decision"/> the index rows of the IBANs whose vendors change when the accounts in effect go
    /// from <paramref name="before"/> to <paramref name="after"/>, in IBAN order.
    /// </summary>
    private static Decision IndexInEffect(CompanyId company, Guid vendorId, IReadOnlyList<VendorBankAccount> before, IReadOnlyList<VendorBankAccount> after, Decision decision, IReadContext reads)
    {
        var old = before.Select(a => a.Iban).ToHashSet(StringComparer.Ordinal);
        var now = after.Select(a => a.Iban).ToHashSet(StringComparer.Ordinal);
        foreach (var iban in old.Union(now).Where(i => old.Contains(i) != now.Contains(i)).Order(StringComparer.Ordinal))
        {
            var row = PurchaseStreams.VendorIban(company, iban);
            var vendors = reads.Get<VendorIbanIndexState>(row)?.Vendors ?? [];
            decision = decision.AndSave(row, new VendorIbanIndexState(iban, now.Contains(iban) ? [.. vendors.Where(v => v != vendorId), vendorId] : [.. vendors.Where(v => v != vendorId)]));
        }

        return decision;
    }

    /// <summary>The vendor's bank control record, or null when none was saved yet.</summary>
    private static VendorBankAccountControlState? Control(CompanyId company, Guid vendorId, IReadContext reads) =>
        reads.Get<VendorBankAccountControlState>(PurchaseStreams.VendorBankAccountControl(company, vendorId));

    /// <summary>A vendor's phone keeps the one vendor phone rule, the callback phone's (spec slice-4/parties decision 2, review of #248).</summary>
    private static TypedError? VendorPhone(string phone) => Phones.Normalize(phone) is null ? PhoneInvalid(phone, "phone") : null;

    private static TypedError PhoneInvalid(string phone, string field) => new(
        PurchaseErrors.VendorPhoneInvalid,
        $"'{phone}' is not a phone number: an optional '+' and 7 to 15 digits (spaces, dashes and brackets are ignored).",
        field,
        "phone-valid");

    /// <summary>The vendor codes of the shared party rules (spec slice-4/parties).</summary>
    internal static readonly PartyFieldCodes Codes = new(
        PurchaseStreams.VendorPartyKind,
        "vendorId",
        PurchaseErrors.VendorInvalidEmail,
        PurchaseErrors.VendorPhoneInvalid,
        PurchaseErrors.VendorInvalidCountryCode,
        PurchaseErrors.VendorInvalidLanguageCode,
        PurchaseErrors.VendorInvalidRegistrationNumber,
        PurchaseErrors.VendorInvalidVatNumber,
        PurchaseErrors.VendorRegistrationNumberTooLong,
        PurchaseErrors.VendorVatNumberTooLong,
        PurchaseErrors.VendorDuplicateRegistrationNumber,
        PurchaseErrors.VendorDuplicateVatNumber);

    /// <summary>
    /// The duplicate warnings of a vendor that will have <paramref name="registrationNumber"/> and
    /// <paramref name="vatNumber"/> (null: not checked): the other vendors with the same comparison key now. A natural person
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
        (string? Number, string? Value)? Current(Guid id, Func<VendorState, string?> number) =>
            reads.Get<VendorState>(PurchaseStreams.Vendor(company, id)) is { NaturalPerson: not true } other ? (other.Number, number(other)) : null;

        return PartyDetails.DuplicateWarnings(
            Codes,
            PartyNumberIndex.Holders(PurchaseStreams.VendorNumberIndexCategory, PartyNumber.RegistrationNumber, PartyDetails.Key(registrationNumber), self, id => Current(id, o => o.RegistrationNumber), reads),
            PartyNumberIndex.Holders(PurchaseStreams.VendorNumberIndexCategory, PartyNumber.VatNumber, PartyDetails.Key(vatNumber), self, id => Current(id, o => o.VatNumber), reads));
    }

    /// <summary>True when the command's actor is a signed-in person (from the authenticated session; never the payload).</summary>
    internal static bool IsPerson(IReadContext reads) => reads.Context.Actor.Kind == ActorKind.Person;

    /// <summary>
    /// The refusal of a change of the treatment in effect by anything but a person (vat-treatment-person-only decisions 3
    /// and 6): on update and restore it names the field and suggests the proposal; on accept it has neither, since only
    /// a person can resolve it.
    /// </summary>
    internal static TypedError NeedsPerson(string message, string? field, bool suggestPropose = true) => new(
        PurchaseErrors.VendorVatTreatmentNeedsPerson,
        message,
        field,
        "person-required",
        suggestPropose
            ? new SuggestedCommand(PurchaseRules.Name<ProposeVendorVatTreatment>(), "Propose the VAT treatment; it takes effect once a person accepts it.")
            : null);

    /// <summary>The vendor's current state and record, or the refusal when the company or the vendor does not exist.</summary>
    internal static (VendorState? State, StreamId Stream, Decision? Refusal) Current(Guid vendorId, IReadContext reads)
    {
        if (!PurchaseRules.CompanyExists(reads))
        {
            return (null, default, Decision.Refuse(PurchaseRules.CompanyNotFound()));
        }

        var stream = PurchaseStreams.Vendor(reads.Context.Company, vendorId);
        var state = reads.Get<VendorState>(stream);
        return state is null
            ? (null, stream, Decision.Refuse(PurchaseRules.VendorNotFound(vendorId, "vendorId")))
            : (state, stream, null);
    }

    /// <summary>Optional text as stored: blank becomes null.</summary>
    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static TypedError NameRequired() =>
        new(PurchaseErrors.VendorNameRequired, "The vendor needs a name.", "name", "name-required");

    private static TypedError NothingPending(Guid vendorId) => new(
        PurchaseErrors.VendorNoPendingBankAccountChange,
        $"Vendor {vendorId:D} has no bank account change waiting for confirmation.",
        "vendorId",
        "change-pending");

    private static void CheckPaymentTerms(int days, List<TypedError> errors)
    {
        if (days is < 0 or > MaxPaymentTermsDays)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorPaymentTermsInvalid,
                FormattableString.Invariant($"Payment terms must be 0 to {MaxPaymentTermsDays} days; got {days}."),
                "paymentTermsDays",
                "payment-terms-range"));
        }
    }

    private static void CheckPostingGroup(CompanyId company, string? code, IReadContext reads, List<TypedError> errors)
    {
        var exists = FinanceCodes.IsValid(code)
            && reads.Use<VendorPostingGroupState, bool>(FinanceStreams.VendorPostingGroup(company, code!), s => s is not null);
        if (!exists)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorPostingGroupNotFound,
                string.IsNullOrWhiteSpace(code) ? "The vendor needs a vendor posting group." : $"Vendor posting group '{code}' does not exist.",
                "postingGroup",
                "posting-group-exists",
                new SuggestedCommand(
                    PurchaseRules.Name<CreateVendorPostingGroup>(),
                    string.IsNullOrWhiteSpace(code) ? "Pick an existing vendor posting group, or create one." : $"Create vendor posting group {code} first, or pick an existing one.")));
        }
    }

    /// <summary>
    /// An EU treatment reverse-charges on the vendor's VAT number, so it needs one (spec vat-from-item T7).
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
                PurchaseErrors.VendorVatNumberRequired,
                "A vendor with the EU VAT treatment needs a VAT number: its invoices are reverse-charged on that number.",
                onFields ? "vatNumber" : null,
                "eu-treatment-vat-number",
                new SuggestedCommand(suggested, "Give the vendor's VAT number, or choose another VAT treatment.")));
        }
    }

    internal static void CheckVersion(VendorState state, long? expected, List<TypedError> errors)
    {
        if (expected is { } version && version != state.Version)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorVersionConflict,
                FormattableString.Invariant($"Vendor {state.VendorId:D} is at version {state.Version}, not {version}; reload it and look at it again."),
                "expectedVersion",
                "version-current"));
        }
    }
}
