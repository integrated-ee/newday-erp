namespace NewDay.Kernel.Postgres.Tests;

// The toy module of docs/specs/slice-4/personal-data.md, section "Test data": people and contacts (versioned records
// with personal data, master key), sales to people (an event whose name and billing snapshot are document data, a
// receivable line whose party is the person and whose text names no one), payments, a projection, a keyed sync
// projection, a list index by name prefix and an asynchronous read model. Segment is not personal data: the scans'
// control value.

/// <summary>A person: a versioned record.</summary>
public sealed record PdPerson(
    Guid PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string Name,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? Email,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? Phone,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? Address,
    string Segment,
    long Version,
    bool NaturalPerson = true);

/// <summary>A contact: another kind of subject, linked to the people it is.</summary>
public sealed record PdContact(
    Guid ContactId,
    [PersonalData(PdModule.ContactKind, nameof(ContactId))] string Name,
    [PersonalData(PdModule.ContactKind, nameof(ContactId))] string? Email,
    IReadOnlyList<Guid> People,
    bool NaturalPerson = true);

/// <summary>The person as a sale prints it (like a posted invoice's party snapshot).</summary>
public sealed record PdSnapshot(string Name, string? Address, long Version);

[ContractName("pd-test.register")]
public sealed record RegisterPerson(
    Guid CommandId,
    Guid PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string Name,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? Email,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? Phone,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? Address,
    string Segment,
    bool NaturalPerson = true) : Command(CommandId);

[ContractName("pd-test.register-contact")]
public sealed record RegisterContact(
    Guid CommandId,
    Guid ContactId,
    [PersonalData(PdModule.ContactKind, nameof(ContactId))] string Name,
    [PersonalData(PdModule.ContactKind, nameof(ContactId))] string? Email,
    IReadOnlyList<Guid> People) : Command(CommandId);

[ContractName("pd-test.change-email")]
public sealed record ChangePersonEmail(
    Guid CommandId,
    Guid PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? Email) : Command(CommandId);

/// <summary>Posts a sale to a person: the event names the person, the receivable line's party is the person.</summary>
[ContractName("pd-test.post-sale")]
public sealed record PostPersonSale(Guid CommandId, Guid PersonId, string SaleNo, DateOnly Date, decimal Amount) : Command(CommandId);

/// <summary>Like <see cref="PostPersonSale"/>, but the receivable line's text names the person (a module bug, PD10).</summary>
[ContractName("pd-test.post-sale-named")]
public sealed record PostPersonSaleNamed(Guid CommandId, Guid PersonId, string SaleNo, DateOnly Date, decimal Amount) : Command(CommandId);

/// <summary>Receives a payment from a person: 1000 debit, 1200 credit to the person's party.</summary>
[ContractName("pd-test.receive-payment")]
public sealed record ReceivePersonPayment(Guid CommandId, Guid PersonId, string PaymentNo, DateOnly Date, decimal Amount) : Command(CommandId);

/// <summary>
/// Which warning <see cref="RegisterPersonWarned"/> adds (spec command-warnings CW14–CW16): each built by the handler from
/// the person's own sealed values, so the command carries no plaintext beyond its sealed members.
/// </summary>
public enum PdWarnMode
{
    /// <summary>Arg <c>name</c> = the name (CW14): refused.</summary>
    NameArg,

    /// <summary>Message "Saved {name}." and no args (CW15): refused.</summary>
    NameInMessage,

    /// <summary>Message "A large amount 1500.", args <c>amount</c> "1500" and <c>partyId</c> (CW16): committed, digits are not compared.</summary>
    NumbersOnly,

    /// <summary>Arg <c>note</c> = "Dear {name}!": the name as whole words inside other text: refused.</summary>
    Greeting,

    /// <summary>Arg <c>note</c> = "{name}x": the name, but not as whole words: committed.</summary>
    Suffixed,

    /// <summary>Arg <c>postalCode</c> = the address (a postal code without a letter): committed.</summary>
    PostalCode,

    /// <summary>Arg <c>phone</c> = the phone (no letter): committed.</summary>
    Phone,
}

/// <summary>Registers a person (like <see cref="RegisterPerson"/>) and warns as <see cref="Mode"/> says (spec command-warnings CW14–CW17).</summary>
[ContractName("pd-test.register-warned")]
public sealed record RegisterPersonWarned(
    Guid CommandId,
    Guid PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string Name,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? Phone,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? Address,
    PdWarnMode Mode) : Command(CommandId);

/// <summary>A command that names no person.</summary>
[ContractName("pd-test.note-segment")]
public sealed record NoteSegment(Guid CommandId, string Segment) : Command(CommandId);

[ContractName("pd-test.sale-posted")]
public sealed record PersonSalePosted(
    string SaleNo,
    Guid PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId), Document = true)] string PersonName,
    [PersonalData(PdModule.PersonKind, nameof(PersonId), Document = true)] PdSnapshot Billing,
    DateOnly Date,
    decimal Amount) : Event;

[ContractName("pd-test.payment-received")]
public sealed record PersonPaymentReceived(string PaymentNo, Guid PersonId, DateOnly Date, decimal Amount) : Event;

[ContractName("pd-test.segment-noted")]
public sealed record SegmentNoted(string Segment) : Event;

/// <summary>The state of a sale stream.</summary>
public sealed record PdSale(string SaleNo, Guid PersonId, [PersonalData(PdModule.PersonKind, nameof(PersonId), Document = true)] string PersonName, decimal Amount);

/// <summary>A person's sales total (keyed sync projection by person).</summary>
public sealed record PdTotals(Guid PersonId, [PersonalData(PdModule.PersonKind, nameof(PersonId), Document = true)] string PersonName, decimal Total, int Count);

/// <summary>A row of the sales list (asynchronous read model by sale number).</summary>
public sealed record PdSaleRow(string SaleNo, Guid PersonId, [PersonalData(PdModule.PersonKind, nameof(PersonId), Document = true)] string PersonName, decimal Amount);

/// <summary>The toy retention rule: kept until 31 December of the record's year plus 7 years.</summary>
public sealed class PdRetention : IProvider<RetentionRequest, DateOnly>
{
    public DateOnly Provide(RetentionRequest request, IReadContext reads) => new DateOnly(request.RecordDate.Year, 12, 31).AddYears(7);
}

/// <summary>The toy module's answer about its subjects: natural person or not, and a contact's linked people.</summary>
public sealed class PdSubjects : IChainedProvider<PersonalDataSubject, PersonalDataSubjectFacts?>
{
    public PersonalDataSubjectFacts? Provide(PersonalDataSubject request, PersonalDataSubjectFacts? previous, IReadContext reads) => request.Kind switch
    {
        PdModule.PersonKind => reads.Get<PdPerson>(PdModule.Person(request.Id)) is { } p ? new PersonalDataSubjectFacts(p.NaturalPerson, []) : previous,
        PdModule.ContactKind => reads.Get<PdContact>(PdModule.Contact(request.Id)) is { } c
            ? new PersonalDataSubjectFacts(c.NaturalPerson, [.. c.People.Select(PdModule.Subject)])
            : previous,
        _ => previous,
    };
}

/// <summary>The personal-data toy module.</summary>
/// <param name="withRetention">False to install no retention provider (PD22).</param>
public sealed class PdModule(bool withRetention = true) : IModule
{
    public const string PersonKind = "pd-person";

    public const string ContactKind = "pd-contact";

    public const string PersonCategory = "pd-test.person";

    public const string ContactCategory = "pd-test.contact";

    public const string SaleCategory = "pd-test.sale";

    public const string TotalsCategory = "pd-test.totals";

    public const string ByName = "pd-test.people-by-name";

    public const string SalesList = "pd-test.sales-list";

    public static readonly Currency Eur = new("EUR", 2);

    public static readonly StreamId Segments = StreamId.For("pd-test.segments", "all");

    public string Name => "pd-test";

    public static StreamId Person(Guid id) => StreamId.For(PersonCategory, id);

    public static StreamId Contact(Guid id) => StreamId.For(ContactCategory, id);

    public static StreamId Sale(string no) => StreamId.For(SaleCategory, no);

    public static StreamId Payment(string no) => StreamId.For("pd-test.payment", no);

    public static StreamId Totals(Guid id) => StreamId.For(TotalsCategory, id);

    public static PartyRef Party(Guid id) => new(PersonKind, id.ToString("D"));

    public static PersonalDataSubject Subject(Guid id) => new(PersonKind, id);

    public static PersonalDataSubject ContactSubject(Guid id) => new(ContactKind, id);

    public void Register(IModuleBuilder builder)
    {
        builder
            .Event<PersonSalePosted>()
            .Event<PersonPaymentReceived>()
            .Event<SegmentNoted>()
            .Record<PdPerson>(PersonCategory)
            .Record<PdContact>(ContactCategory)
            .Projection<PdSale>(SaleCategory, (state, e) => e is PersonSalePosted s ? new PdSale(s.SaleNo, s.PersonId, s.PersonName, s.Amount) : state)
            .Projection<PersonPaymentReceived>("pd-test.payment", (state, e) => e as PersonPaymentReceived ?? state)
            .Projection<SegmentNoted>("pd-test.segments", (state, e) => e as SegmentNoted ?? state)
            .SyncProjection<PersonSalePosted, PdTotals>(
                TotalsCategory,
                e => e.PersonId.ToString("D"),
                (row, e) => new PdTotals(e.PersonId, e.PersonName, (row?.Total ?? 0m) + e.Amount, (row?.Count ?? 0) + 1))
            .ListIndex<PdPerson>(ByName, PersonCategory, (_, p) => [new ListIndexEntry("all", PersonalDataSortKey.Prefix(p.Name))])
            .ReadModel<PdSaleRow>(SalesList, 1, (recorded, rows) =>
            {
                if (recorded.Event is PersonSalePosted s)
                {
                    rows.Put(s.SaleNo, new PdSaleRow(s.SaleNo, s.PersonId, s.PersonName, s.Amount));
                }
            })
            .Handle<RegisterPerson>(RegisterOne)
            .Handle<RegisterContact>((c, _) => Decision.Save(Contact(c.ContactId), new PdContact(c.ContactId, c.Name, c.Email, c.People)))
            .Handle<ChangePersonEmail>(ChangeEmail)
            .Handle<PostPersonSale>((c, reads) => PostSale(c.PersonId, c.SaleNo, c.Date, c.Amount, named: false, reads))
            .Handle<PostPersonSaleNamed>((c, reads) => PostSale(c.PersonId, c.SaleNo, c.Date, c.Amount, named: true, reads))
            .Handle<ReceivePersonPayment>(ReceivePayment)
            .Handle<NoteSegment>((c, _) => Decision.Emit(Segments, new SegmentNoted(c.Segment)))
            .Handle<RegisterPersonWarned>(RegisterWarned)
            .Provide(PersonalDataSlots.Subjects, new PdSubjects());
        if (withRetention)
        {
            builder.Provide(PersonalDataSlots.Retention, new PdRetention());
        }
    }

    private static Decision RegisterOne(RegisterPerson c, IReadContext reads) =>
        reads.Get<PdPerson>(Person(c.PersonId)) is not null
            ? Decision.Refuse(new TypedError("pd-test.person-exists", "The person exists.", "personId", "person-unique"))
            : Decision.Save(Person(c.PersonId), new PdPerson(c.PersonId, c.Name, c.Email, c.Phone, c.Address, c.Segment, 1, c.NaturalPerson));

    /// <summary>The warning code of <see cref="RegisterPersonWarned"/>.</summary>
    public const string WarnedCode = "pd-test.person-warned";

    private static Decision RegisterWarned(RegisterPersonWarned c, IReadContext reads)
    {
        if (reads.Get<PdPerson>(Person(c.PersonId)) is not null)
        {
            return Decision.Refuse(new TypedError("pd-test.person-exists", "The person exists.", "personId", "person-unique"));
        }

        var warning = c.Mode switch
        {
            PdWarnMode.NameArg => new TypedError(WarnedCode, "A person was saved.", "name", "warned", args: ErrorArgs.Of(("name", c.Name))),
            PdWarnMode.NameInMessage => new TypedError(WarnedCode, $"Saved {c.Name}.", "name", "warned"),
            PdWarnMode.NumbersOnly => new TypedError(WarnedCode, "A large amount 1500.", "name", "warned", args: ErrorArgs.Of(("amount", "1500"), ("partyId", c.PersonId.ToString("D")))),
            PdWarnMode.Greeting => new TypedError(WarnedCode, "A person was saved.", "name", "warned", args: ErrorArgs.Of(("note", $"Dear {c.Name}!"))),
            PdWarnMode.Suffixed => new TypedError(WarnedCode, "A person was saved.", "name", "warned", args: ErrorArgs.Of(("note", c.Name + "x"))),
            PdWarnMode.PostalCode => new TypedError(WarnedCode, "A person was saved.", "address", "warned", args: ErrorArgs.Of(("postalCode", c.Address))),
            _ => new TypedError(WarnedCode, "A person was saved.", "phone", "warned", args: ErrorArgs.Of(("phone", c.Phone))),
        };
        return Decision.Save(Person(c.PersonId), new PdPerson(c.PersonId, c.Name, null, c.Phone, c.Address, "SEGMENT-W", 1)).AndWarn(warning);
    }

    private static Decision ChangeEmail(ChangePersonEmail c, IReadContext reads) =>
        reads.Get<PdPerson>(Person(c.PersonId)) is { } person
            ? Decision.Save(Person(c.PersonId), person with { Email = c.Email, Version = person.Version + 1 })
            : Decision.Refuse(NotFound());

    private static Decision PostSale(Guid personId, string saleNo, DateOnly date, decimal amount, bool named, IReadContext reads)
    {
        if (reads.Get<PdPerson>(Person(personId)) is not { } person)
        {
            return Decision.Refuse(NotFound());
        }

        var entry = new JournalEntry(
            date,
            [
                new JournalLine("1200", new Money(amount, Eur), Dimensions.None, Description: named ? $"{saleNo} {person.Name}" : saleNo, Party: Party(personId)),
                new JournalLine("3000", new Money(-amount, Eur), Dimensions.None, Description: $"{saleNo} Sales"),
            ],
            saleNo);
        return Decision
            .Emit(Sale(saleNo), new PersonSalePosted(saleNo, personId, person.Name, new PdSnapshot(person.Name, person.Address, person.Version), date, amount))
            .AndPost(entry);
    }

    private static Decision ReceivePayment(ReceivePersonPayment c, IReadContext reads)
    {
        if (reads.Get<PdPerson>(Person(c.PersonId)) is null)
        {
            return Decision.Refuse(NotFound());
        }

        var entry = new JournalEntry(
            c.Date,
            [
                new JournalLine("1000", new Money(c.Amount, Eur), Dimensions.None, Description: c.PaymentNo),
                new JournalLine("1200", new Money(-c.Amount, Eur), Dimensions.None, Description: c.PaymentNo, Party: Party(c.PersonId)),
            ],
            c.PaymentNo);
        return Decision.Emit(Payment(c.PaymentNo), new PersonPaymentReceived(c.PaymentNo, c.PersonId, c.Date, c.Amount)).AndPost(entry);
    }

    private static TypedError NotFound() => new("pd-test.person-not-found", "No such person.", "personId", "person-exists");
}

/// <summary>A module that lists people under their full upper-cased name: a list index holding personal data (PD10).</summary>
public sealed class PdLeakyIndexModule : IModule
{
    public string Name => "pd-leak";

    public void Register(IModuleBuilder builder) =>
        builder.ListIndex<PdPerson>("pd-leak.people-by-full-name", PdModule.PersonCategory, (_, p) => [new ListIndexEntry("all", p.Name.ToUpperInvariant())]);
}
