using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A clock the personal-data tests move by hand (retention is decided by the kernel's clock).</summary>
public sealed class PdClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = PdData.Nov5;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>The test data of spec personal-data, section "Test data".</summary>
public static class PdData
{
    public static readonly DateTimeOffset Nov5 = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A day inside S-1's retention (it runs until 31 Dec 2033).</summary>
    public static readonly DateTimeOffset InRetention = new(2027, 2, 1, 9, 0, 0, TimeSpan.Zero);

    /// <summary>The last day of S-1's retention, late in the day.</summary>
    public static readonly DateTimeOffset LastRetentionDay = new(2033, 12, 31, 22, 0, 0, TimeSpan.Zero);

    /// <summary>The first day S-1 no longer has to be kept.</summary>
    public static readonly DateTimeOffset ErasureDay = new(2034, 1, 1, 9, 0, 0, TimeSpan.Zero);

    public static readonly Guid P = new("00000000-0000-4000-8000-000000000d01");

    public static readonly Guid Q = new("00000000-0000-4000-8000-000000000d02");

    /// <summary>A person with a non-ASCII name and address, for the scans.</summary>
    public static readonly Guid N = new("00000000-0000-4000-8000-000000000d03");

    /// <summary>A contact that is the same human as P.</summary>
    public static readonly Guid C = new("00000000-0000-4000-8000-000000000c01");

    public const string PName = "Mari Maasikas";
    public const string PEmail = "mari.maasikas@example.test";
    public const string PNewEmail = "mari.m@example.test";
    public const string PPhone = "5555 0101";
    public const string PAddress = "Kase 1, Tartu";

    public const string QName = "Jaan Tamm";
    public const string QEmail = "jaan.tamm@example.test";
    public const string QPhone = "5555 0202";
    public const string QAddress = "Vahtra 2, Tallinn";

    public const string NName = "Õie Õunapuu";
    public const string NEmail = "oie.ounapuu@example.test";
    public const string NAddress = "Pärnu mnt 7, Pärnu";

    /// <summary>Not personal data: stays readable everywhere, the scans' control value.</summary>
    public const string Segment = "SEGMENT-SENTINEL-7Q";

    public static readonly DateOnly S1Date = new(2026, 11, 5);

    public static Guid Id() => Guid.NewGuid();

    public static RegisterPerson RegisterP(Guid? commandId = null, string segment = Segment) => new(commandId ?? Id(), P, PName, PEmail, PPhone, PAddress, segment);

    public static RegisterPerson RegisterQ(Guid? commandId = null) => new(commandId ?? Id(), Q, QName, QEmail, QPhone, QAddress, Segment);

    public static RegisterPerson RegisterN() => new(Id(), N, NName, NEmail, null, NAddress, Segment);

    public static PostPersonSale SaleS1(Guid? commandId = null) => new(commandId ?? Id(), P, "S-1", S1Date, 100.00m);

    /// <summary>P pays S-1 in full, so P's balance is zero.</summary>
    public static ReceivePersonPayment PayS1() => new(Id(), P, "PAY-1", new DateOnly(2026, 11, 20), 100.00m);

    public static PostPersonSale SaleQ(string no, DateOnly date) => new(Id(), Q, no, date, 50.00m);

    public static PersonalDataSubjectRef Ref(Guid person) => new(PdModule.PersonKind, person);

    public static ErasePersonalData Erase(Guid person, Guid? commandId = null, DateOnly? on = null) => new(commandId ?? Id(), [Ref(person)], on);

    /// <summary>A person signed in at the clock's present (step-up satisfied).</summary>
    public static CommandContext Person(PdClock clock) => Ctx with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now };

    /// <summary>P's personal values: none may survive P's full erasure anywhere.</summary>
    public static readonly string[] PValues = [PName, PEmail, PNewEmail, PPhone, PAddress];
}

/// <summary>A kernel of the personal-data scenarios with what the tests inspect next to it.</summary>
public sealed class PdKernel(
    IKernelUnderTest under,
    InMemoryPersonalDataErasureLog? log,
    Func<PersonalDataSubject, PersonalDataKeyKind, Task<PersonalDataKeyStatus>> keyStatus,
    Func<string, Task<PdSaleRow?>> saleRow) : IAsyncDisposable
{
    public IKernelUnderTest Under => under;

    public IKernel Kernel => under.Kernel;

    public InMemoryPersonalDataErasureLog? Log => log;

    public IPersonalDataExport Export => (IPersonalDataExport)under.Kernel;

    public IPersonalDataMaintenance Maintenance => (IPersonalDataMaintenance)under.Kernel;

    public IStateStore States => (IStateStore)under.Kernel;

    public Task<PersonalDataKeyStatus> KeyStatusAsync(Guid person, PersonalDataKeyKind kind = PersonalDataKeyKind.Master) => keyStatus(PdModule.Subject(person), kind);

    public Task<PersonalDataKeyStatus> KeyStatusAsync(PersonalDataSubject subject, PersonalDataKeyKind kind) => keyStatus(subject, kind);

    /// <summary>A row of the sales list, current (the PostgreSQL projector catches up first).</summary>
    public Task<PdSaleRow?> SaleRowAsync(string saleNo) => saleRow(saleNo);

    public ValueTask DisposeAsync() => under.DisposeAsync();
}

/// <summary>Starts a fresh kernel (a new tenant) with the personal-data toy module.</summary>
public interface IPdKernelFactory
{
    /// <param name="clock">The kernel's clock.</param>
    /// <param name="withRetention">False to install no retention provider.</param>
    /// <param name="withLog">False to give the kernel no erasure log.</param>
    /// <param name="leakyIndex">True to install <see cref="PdLeakyIndexModule"/> too.</param>
    Task<PdKernel> StartAsync(PdClock clock, bool withRetention = true, bool withLog = true, bool leakyIndex = false);
}

public sealed class InMemoryPdKernelFactory : IPdKernelFactory
{
    public Task<PdKernel> StartAsync(PdClock clock, bool withRetention = true, bool withLog = true, bool leakyIndex = false)
    {
        var keys = new InMemoryPersonalDataKeyStore();
        var log = withLog ? new InMemoryPersonalDataErasureLog() : null;
        IModule[] modules = leakyIndex ? [new PdModule(withRetention), new PdLeakyIndexModule()] : [new PdModule(withRetention)];
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), clock, keys, log);
        return Task.FromResult(new PdKernel(
            new InMemoryUnderTest(kernel),
            log,
            (subject, kind) => keys.StatusAsync(Ctx.Tenant, subject, kind, Ct),
            no => kernel.GetAsync<PdSaleRow>(PdModule.SalesList, no, Ct)));
    }
}

public sealed class PostgresPdKernelFactory(PostgresServer server) : IPdKernelFactory
{
    public async Task<PdKernel> StartAsync(PdClock clock, bool withRetention = true, bool withLog = true, bool leakyIndex = false)
    {
        var connectionString = await server.CreateDatabaseAsync();
        var log = withLog ? new InMemoryPersonalDataErasureLog() : null;
        IModule[] modules = leakyIndex ? [new PdModule(withRetention), new PdLeakyIndexModule()] : [new PdModule(withRetention)];
        var kernel = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = clock, ErasureLog = log }, Ct);
        return new PdKernel(
            new PostgresUnderTest(kernel, connectionString),
            log,
            async (subject, kind) => await (await PostgresPersonalDataKeyStore.CreateAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString), Ct)).StatusAsync(Ctx.Tenant, subject, kind, Ct),
            async no =>
            {
                await kernel.ReadModels.CatchUpAsync(Ct);
                return await kernel.ReadModels.GetAsync<PdSaleRow>(PdModule.SalesList, no, Ct);
            });
    }
}

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md on both kernels: sealed personal data reads back as written; ledger texts and
/// list indexes hold none; every step naming a subject reads its subject stream; <c>person-data.erase</c> is refused for
/// anyone but a recently signed-in person, for unknown, erased and legal-person subjects, with an open balance, without
/// a log or a retention provider; it shreds both keys after retention, or the master key and restricts the document data
/// during it (the document key is shredded when retention ends); afterwards every value reads as the placeholder while
/// other subjects, the ledger and replay stay as they were; export and resolution of subjects.
/// </summary>
public abstract class PersonalDataScenarios(IPdKernelFactory factory)
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private const PersonalDataKeyKind Master = PersonalDataKeyKind.Master;

    private const PersonalDataKeyKind Document = PersonalDataKeyKind.Document;

    private readonly PdClock _clock = new();

    private Task<PdKernel> StartAsync(bool withRetention = true, bool withLog = true, bool leakyIndex = false) => factory.StartAsync(_clock, withRetention, withLog, leakyIndex);

    /// <summary>P registered, P's e-mail changed (version 2), Q registered, S-1 posted to P and paid (balance zero); clock at 5 Nov 2026.</summary>
    private async Task<(PdKernel Kernel, Guid RegisterP)> GivenAsync(bool withRetention = true, bool withLog = true, bool paid = true)
    {
        _clock.Now = PdData.Nov5;
        var kernel = await StartAsync(withRetention, withLog);
        var registerP = PdData.Id();
        await kernel.Under.GivenAsync(PdData.RegisterP(registerP), new ChangePersonEmail(PdData.Id(), PdData.P, PdData.PNewEmail), PdData.RegisterQ(), PdData.SaleS1());
        if (paid)
        {
            await kernel.Under.GivenAsync(PdData.PayS1());
        }

        return (kernel, registerP);
    }

    private Task<ExecutionResult> EraseAsync(PdKernel kernel, params Guid[] people) =>
        kernel.Under.ExecuteAsync(PdData.Person(_clock), new ErasePersonalData(PdData.Id(), [.. people.Select(PdData.Ref)]));

    private static PdPerson PAsRegistered(long version) => new(PdData.P, PdData.PName, version == 1 ? PdData.PEmail : PdData.PNewEmail, PdData.PPhone, PdData.PAddress, PdData.Segment, version);

    private static PdPerson PErased(long version) => new(PdData.P, Erased, Erased, Erased, Erased, PdData.Segment, version);

    private static TypedError SingleError(ExecutionResult result)
    {
        Assert.False(result.Committed);
        return Assert.Single(result.Errors);
    }

    /// <summary>Canonical JSON with every JSON string that is one of P's values replaced by the placeholder.</summary>
    private static string WithPlaceholders(string json) =>
        PdData.PValues.Aggregate(json, (text, value) => text.Replace(Canon.Json(value), Canon.Json(Erased), StringComparison.Ordinal));

    private static string StreamsWithout(IReadOnlyDictionary<StreamId, StreamSnapshot> streams, string categoryPrefix) =>
        Canon.Streams(streams.Where(s => !s.Key.Category.StartsWith(categoryPrefix, StringComparison.Ordinal)).ToDictionary());

    private static async Task<(string SortKey, string Key, object State)[]> ByNameAsync(PdKernel kernel) =>
        [.. (await kernel.States.ListIndexAsync(Ctx.Tenant, new ListIndexRead(PdModule.ByName, "all", 10), Ct)).Select(r => (r.SortKey, r.Row.Stream.Key, r.Row.State))];

    // --- PD9-PD13: sealing, ledger texts, list indexes, keys, subject reads ------------------------

    [Fact]
    public async Task PD9_before_any_erasure_every_read_shows_the_values_as_written()
    {
        // [SCENARIO] PD9: states, record versions, events, audit commands, a retry's stored result, sync projection rows,
        // read-model rows read back as written; the list index holds only three-letter prefixes.
        var (kernel, registerP) = await GivenAsync();
        await using var _ = kernel;

        Assert.Equal(PAsRegistered(2), await kernel.Under.StateAsync<PdPerson>(PdModule.Person(PdData.P)));
        var versions = await kernel.Under.History.ReadRecordVersionsAsync(Ctx.Tenant, PdModule.Person(PdData.P), Ct);
        Assert.Equal([PAsRegistered(1), PAsRegistered(2)], versions.Select(v => (PdPerson)v.State));

        var sale = Assert.Single((await kernel.Under.LogAsync()).Select(e => e.Event).OfType<PersonSalePosted>());
        Assert.Equal(new PersonSalePosted("S-1", PdData.P, PdData.PName, new PdSnapshot(PdData.PName, PdData.PAddress, 2), PdData.S1Date, 100.00m), sale);
        Assert.Equal(PdData.RegisterP(registerP), Assert.Single(await kernel.Under.History.FindAuditAsync(Ctx.Tenant, [registerP], Ct)).Command);
        var retry = await kernel.Under.ExecuteAsync(PdData.RegisterP(registerP));
        Assert.True(retry.Duplicate);
        Assert.Equal(PdData.RegisterP(registerP), Assert.Single(retry.Steps).Command);
        Assert.Equal(new PdTotals(PdData.P, PdData.PName, 100.00m, 1), await kernel.Under.StateAsync<PdTotals>(PdModule.Totals(PdData.P)));
        Assert.Equal(new PdSaleRow("S-1", PdData.P, PdData.PName, 100.00m), await kernel.SaleRowAsync("S-1"));

        var byName = await ByNameAsync(kernel);
        Assert.Equal(
            [("JAA", PdData.Q.ToString("D")), ("MAR", PdData.P.ToString("D"))],
            byName.Select(r => (r.SortKey, r.Key)));
        Assert.Equal(PAsRegistered(2), byName[1].State);
    }

    [Fact]
    public async Task PD9_simulate_shows_the_same_values_as_execute()
    {
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync();
        await kernel.Under.GivenAsync(PdData.RegisterP());

        var sale = PdData.SaleS1();
        var simulated = await kernel.Under.SimulateAsync(sale);
        var executed = await kernel.Under.ExecuteAsync(sale);

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
        Assert.Contains(PdData.PName, Canon.Steps(executed), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PD10_ledger_texts_name_no_one_and_a_step_that_would_is_refused()
    {
        // [SCENARIO] PD10: S-1's lines read "S-1" (party pd-person:P) and "S-1 Sales"; a posting whose line text contains
        // the person's name is refused personal-data.in-ledger-text and writes nothing.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;

        var s1 = Assert.Single(await kernel.Under.JournalAsync(), j => j.Entry.DocumentNo == "S-1").Entry;
        Assert.Equal(new (string?, PartyRef?)[] { ("S-1", PdModule.Party(PdData.P)), ("S-1 Sales", null) }, s1.Lines.Select(l => (l.Description, l.Party)));

        var before = await Canon.StateAsync(kernel.Under);
        var named = await kernel.Under.ExecuteAsync(new PostPersonSaleNamed(PdData.Id(), PdData.Q, "S-5", new DateOnly(2026, 11, 7), 10m));
        Assert.Equal(PersonalDataErrorCodes.InLedgerText, SingleError(named).Code);
        Assert.Equal(before, await Canon.StateAsync(kernel.Under));
    }

    [Fact]
    public async Task PD10_a_list_index_entry_holding_more_than_a_prefix_of_personal_data_is_refused()
    {
        // [SCENARIO] PD10: with a module that lists people under their full name, registering a person is refused
        // personal-data.in-list-index; nothing is written.
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync(leakyIndex: true);

        var result = await kernel.Under.ExecuteAsync(PdData.RegisterP());

        Assert.Equal(PersonalDataErrorCodes.InListIndex, SingleError(result).Code);
        Assert.Null(await kernel.Under.StateAsync<PdPerson>(PdModule.Person(PdData.P)));
    }

    [Fact]
    public async Task PD12_keys_are_created_on_the_first_commit_that_seals_with_them_and_never_by_a_simulation()
    {
        // [SCENARIO] PD12: simulating P's registration creates no key; executing it creates P's master key only; a
        // simulated sale creates no document key; the executed sale does.
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync();

        Assert.True((await kernel.Under.SimulateAsync(PdData.RegisterP())).Succeeded);
        Assert.Equal((PersonalDataKeyStatus.None, PersonalDataKeyStatus.None), (await kernel.KeyStatusAsync(PdData.P, Master), await kernel.KeyStatusAsync(PdData.P, Document)));

        await kernel.Under.GivenAsync(PdData.RegisterP());
        Assert.Equal((PersonalDataKeyStatus.Active, PersonalDataKeyStatus.None), (await kernel.KeyStatusAsync(PdData.P, Master), await kernel.KeyStatusAsync(PdData.P, Document)));

        Assert.True((await kernel.Under.SimulateAsync(PdData.SaleS1())).Succeeded);
        Assert.Equal(PersonalDataKeyStatus.None, await kernel.KeyStatusAsync(PdData.P, Document));
        await kernel.Under.GivenAsync(PdData.SaleS1());
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.P, Document));
    }

    [Fact]
    public async Task PD13_every_step_that_seals_for_or_posts_to_a_subject_reads_the_subject_stream()
    {
        // [SCENARIO] PD13: the audit records of P's registration (seals for P), S-1 (seals for and posts to P) and the
        // payment (posts to P's party, seals nothing) each hold a version read of person-data.subject/pd-person:{P}; a
        // command that names nobody holds none.
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync();
        Command[] naming = [PdData.RegisterP(), PdData.SaleS1(), PdData.PayS1()];
        var segment = new NoteSegment(PdData.Id(), "RETAIL");
        await kernel.Under.GivenAsync([.. naming, segment]);

        var audits = await kernel.Under.History.FindAuditAsync(Ctx.Tenant, [.. naming.Select(c => c.CommandId), segment.CommandId], Ct);
        var subjectStream = PdModule.Subject(PdData.P).Stream;
        foreach (var command in naming)
        {
            var audit = Assert.Single(audits, a => a.CommandId == command.CommandId);
            Assert.Contains(audit.Reads, r => r.Kind == AuditReadKind.Version && r.Stream == subjectStream);
        }

        Assert.DoesNotContain(Assert.Single(audits, a => a.CommandId == segment.CommandId).Reads, r => r.Stream.Category == PersonalDataStreams.SubjectCategory);
    }

    // --- PD15-PD24: refusals ---------------------------------------------------------------------

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public async Task PD15_only_a_person_may_erase(ActorKind kind)
    {
        // [SCENARIO] PD15: an agent (even on a person's behalf), a plugin or the system is refused, in simulate too.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.ErasureDay;
        var context = PdData.Person(_clock) with { Actor = new Actor("actor-1", kind), OnBehalfOf = new Actor("dpo-1", ActorKind.Person) };

        var simulated = await kernel.Kernel.SimulateAsync(context, CommandPlan.Of(PdData.Erase(PdData.P)), Ct);
        var executed = await kernel.Under.ExecuteAsync(context, PdData.Erase(PdData.P));

        var error = SingleError(executed);
        Assert.Equal((PersonalDataErrorCodes.PersonRequired, "person-required"), (error.Code, error.Rule));
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.P));
    }

    [Fact]
    public async Task PD16_a_person_must_have_signed_in_within_15_minutes()
    {
        // [SCENARIO] PD16.
        Assert.True(RequiresRecentSignInAttribute.IsOn(typeof(ErasePersonalData)));
        Assert.True(RequiresRecentSignInAttribute.IsOn(typeof(ExportPersonalData)));
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.ErasureDay;

        var executed = await kernel.Under.ExecuteAsync(PdData.Person(_clock) with { SignedInAt = _clock.Now.AddMinutes(-16) }, PdData.Erase(PdData.P));

        Assert.Equal(KernelErrorCodes.RecentSignInRequired, SingleError(executed).Code);
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.P));
    }

    [Fact]
    public async Task PD17_a_kernel_without_an_erasure_log_refuses_to_erase()
    {
        // [SCENARIO] PD17.
        var (kernel, _) = await GivenAsync(withLog: false);
        await using var _k = kernel;
        _clock.Now = PdData.ErasureDay;

        Assert.Equal(PersonalDataErrorCodes.ErasureLogMissing, SingleError(await EraseAsync(kernel, PdData.P)).Code);
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.P));
    }

    [Fact]
    public async Task PD18_no_subjects_an_unknown_kind_or_a_subject_nothing_is_held_about_is_refused()
    {
        // [SCENARIO] PD18: errors name the subject's position in the list.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.ErasureDay;

        var none = SingleError(await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ErasePersonalData(PdData.Id(), [])));
        var unknownKind = SingleError(await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ErasePersonalData(PdData.Id(), [PdData.Ref(PdData.Q), new("unicorn", PdData.P)])));
        var unknownId = SingleError(await kernel.Under.ExecuteAsync(PdData.Person(_clock), PdData.Erase(Guid.NewGuid())));

        Assert.Equal((PersonalDataErrorCodes.NoSubjects, "subjects"), (none.Code, none.Field));
        Assert.Equal((PersonalDataErrorCodes.UnknownSubject, "subjects[1].kind"), (unknownKind.Code, unknownKind.Field));
        Assert.Equal((PersonalDataErrorCodes.UnknownSubject, "subjects[0].id"), (unknownId.Code, unknownId.Field));
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.Q));
    }

    [Fact]
    public async Task PD19_an_erased_subject_cannot_be_erased_again_by_a_new_command()
    {
        // [SCENARIO] PD19: also after a partial erasure (during retention).
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.InRetention;
        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);

        var again = SingleError(await EraseAsync(kernel, PdData.P));

        Assert.Equal((PersonalDataErrorCodes.AlreadyErased, "subjects[0].id"), (again.Code, again.Field));
    }

    [Fact]
    public async Task PD20_a_legal_person_is_not_erased()
    {
        // [SCENARIO] PD20: a subject its module reports as a legal person (a company) is refused legal-person.
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync();
        var company = Guid.NewGuid();
        await kernel.Under.GivenAsync(new RegisterPerson(PdData.Id(), company, "Acme OÜ", "info@acme.test", null, null, PdData.Segment, NaturalPerson: false));
        _clock.Now = PdData.ErasureDay;

        var error = SingleError(await EraseAsync(kernel, company));

        Assert.Equal((PersonalDataErrorCodes.LegalPerson, "subjects[0].id"), (error.Code, error.Field));
    }

    [Fact]
    public async Task PD21_a_subject_with_an_open_balance_is_not_erased()
    {
        // [SCENARIO] PD21: S-1 unpaid: open-balance with the balance at currency precision; paid, the erasure commits.
        var (kernel, _) = await GivenAsync(paid: false);
        await using var _k = kernel;
        _clock.Now = PdData.ErasureDay;

        var error = SingleError(await EraseAsync(kernel, PdData.P));
        Assert.Equal((PersonalDataErrorCodes.OpenBalance, "subjects[0].id"), (error.Code, error.Field));
        Assert.Equal("100.00", error.Args?["balance"]);

        await kernel.Under.GivenAsync(PdData.PayS1());
        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);
    }

    [Fact]
    public async Task PD22_without_a_retention_provider_a_subject_with_postings_is_not_erased_but_one_without_is()
    {
        // [SCENARIO] PD22.
        var (kernel, _) = await GivenAsync(withRetention: false);
        await using var _k = kernel;
        _clock.Now = new DateTimeOffset(2060, 1, 1, 9, 0, 0, TimeSpan.Zero);

        Assert.Equal(KernelErrorCodes.NoProvider, SingleError(await EraseAsync(kernel, PdData.P)).Code);
        Assert.True((await EraseAsync(kernel, PdData.Q)).Committed);
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.P));
        Assert.Equal(PersonalDataKeyStatus.Erased, await kernel.KeyStatusAsync(PdData.Q));
    }

    [Fact]
    public async Task PD23_the_kernels_clock_decides_the_day_whatever_the_caller_sends()
    {
        // [SCENARIO] PD23: at 1 Jan 2034 with On = 1 Jan 2020 sent, the command and the event carry 2034-01-01 and the
        // erasure is full (retention over), not partial as 2020 would make it.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.ErasureDay;

        var result = await kernel.Under.ExecuteAsync(PdData.Person(_clock), PdData.Erase(PdData.P, on: new DateOnly(2020, 1, 1)));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(new DateOnly(2034, 1, 1), Assert.IsType<ErasePersonalData>(Assert.Single(result.Steps).Command).On);
        Assert.Equal(new PersonalDataErased(PdModule.PersonKind, PdData.P, new DateOnly(2034, 1, 1), null), Assert.Single(result.Events).Event);
    }

    [Fact]
    public async Task PD24_simulate_shows_the_erasure_and_erases_nothing()
    {
        // [SCENARIO] PD24.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.ErasureDay;
        var erase = PdData.Erase(PdData.P);
        var logBefore = await kernel.Log!.ReadAsync(Ctx.Tenant, Ct);

        var simulated = await kernel.Kernel.SimulateAsync(PdData.Person(_clock), CommandPlan.Of(erase), Ct);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.Equal((PersonalDataKeyStatus.Active, PersonalDataKeyStatus.Active), (await kernel.KeyStatusAsync(PdData.P, Master), await kernel.KeyStatusAsync(PdData.P, Document)));
        Assert.Equal(logBefore, await kernel.Log!.ReadAsync(Ctx.Tenant, Ct));
        Assert.Equal(PAsRegistered(2), await kernel.Under.StateAsync<PdPerson>(PdModule.Person(PdData.P)));

        var executed = await kernel.Under.ExecuteAsync(PdData.Person(_clock), erase);
        Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
    }

    // --- PD25-PD34: the erasure ------------------------------------------------------------------

    [Fact]
    public async Task PD25_after_retention_the_erasure_shreds_both_keys_with_one_event_and_two_log_entries()
    {
        // [SCENARIO] PD25.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.ErasureDay;
        var erase = PdData.Erase(PdData.P);

        var result = await kernel.Under.ExecuteAsync(PdData.Person(_clock), erase);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        var emitted = Assert.Single(result.Events);
        Assert.Equal((PdModule.Subject(PdData.P).Stream, (Event)new PersonalDataErased(PdModule.PersonKind, PdData.P, new DateOnly(2034, 1, 1), null)), (emitted.Stream, emitted.Event));
        Assert.Empty(result.JournalEntries);
        Assert.Empty(result.Records);
        Assert.Empty(result.Numbers);
        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await kernel.KeyStatusAsync(PdData.P, Master), await kernel.KeyStatusAsync(PdData.P, Document)));
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.Q));
        var entries = await kernel.Log!.ReadAsync(Ctx.Tenant, Ct);
        Assert.Equal(
            [new PersonalDataErasure(Ctx.Tenant, PdModule.Subject(PdData.P), Master, erase.CommandId, PdData.ErasureDay), new PersonalDataErasure(Ctx.Tenant, PdModule.Subject(PdData.P), Document, erase.CommandId, PdData.ErasureDay)],
            entries.Select(e => e.Erasure));
        Assert.Equal(2, (await kernel.Under.History.ReadRecordVersionsAsync(Ctx.Tenant, PdModule.Person(PdData.P), Ct)).Count);
    }

    [Fact]
    public async Task PD26_during_retention_the_master_key_is_shredded_and_the_document_data_restricted()
    {
        // [SCENARIO] PD26: on 1 Feb 2027 (S-1 kept until 31 Dec 2033): event with RestrictedUntil 2033-12-31; master key
        // erased, document key kept; one log entry. P's record reads erased; the sale's name and snapshot (document data)
        // read erased too in every ordinary read; only an export that includes restricted data shows them.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.InRetention;
        var erase = PdData.Erase(PdData.P);

        var result = await kernel.Under.ExecuteAsync(PdData.Person(_clock), erase);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(new PersonalDataErased(PdModule.PersonKind, PdData.P, new DateOnly(2027, 2, 1), new DateOnly(2033, 12, 31)), Assert.Single(result.Events).Event);
        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Active), (await kernel.KeyStatusAsync(PdData.P, Master), await kernel.KeyStatusAsync(PdData.P, Document)));
        Assert.Equal([Master], (await kernel.Log!.ReadAsync(Ctx.Tenant, Ct)).Select(e => e.Erasure.Key));

        Assert.Equal(PErased(2), await kernel.Under.StateAsync<PdPerson>(PdModule.Person(PdData.P)));
        var sale = Assert.Single((await kernel.Under.LogAsync()).Select(e => e.Event).OfType<PersonSalePosted>());
        Assert.Equal(new PersonSalePosted("S-1", PdData.P, Erased, new PdSnapshot(Erased, Erased, 2), PdData.S1Date, 100.00m), sale);
        Assert.Equal(new PdSaleRow("S-1", PdData.P, Erased, 100.00m), await kernel.SaleRowAsync("S-1"));

        var p = PdModule.Subject(PdData.P);
        Assert.Empty((await kernel.Export.ExportPersonalDataAsync(Ctx.Tenant, [p], cancellationToken: Ct)).Items);
        var restricted = (await kernel.Export.ExportPersonalDataAsync(Ctx.Tenant, [p], includeRestricted: true, Ct)).Items;
        Assert.All(restricted, i => Assert.True(i.Restricted));
        Assert.Equal(
            new[] { ("billing.address", PdData.PAddress), ("billing.name", PdData.PName), ("personName", PdData.PName) },
            restricted.Where(i => i.Source == PersonalDataSources.Event).Select(i => (i.Member, i.Value)).Order());
        Assert.DoesNotContain(restricted, i => i.Value is PdData.PEmail or PdData.PNewEmail or PdData.PPhone);
    }

    [Fact]
    public async Task PD27_maintenance_shreds_the_document_key_the_day_after_retention_ends_and_only_then()
    {
        // [SCENARIO] PD27.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.InRetention;
        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);

        _clock.Now = PdData.LastRetentionDay;
        Assert.Equal(0, await kernel.Maintenance.RunPersonalDataMaintenanceAsync(Ct));
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.P, Document));

        _clock.Now = PdData.ErasureDay;
        Assert.Equal(1, await kernel.Maintenance.RunPersonalDataMaintenanceAsync(Ct));
        Assert.Equal(0, await kernel.Maintenance.RunPersonalDataMaintenanceAsync(Ct));

        Assert.Equal(PersonalDataKeyStatus.Erased, await kernel.KeyStatusAsync(PdData.P, Document));
        var shredded = Assert.Single(await kernel.Under.LogAsync(), e => e.Event is PersonalDataDocumentKeyShredded);
        Assert.Equal((PdModule.Subject(PdData.P).Stream, (Event)new PersonalDataDocumentKeyShredded(PdModule.PersonKind, PdData.P, new DateOnly(2034, 1, 1))), (shredded.Stream, shredded.Event));
        Assert.Equal([Master, Document], (await kernel.Log!.ReadAsync(Ctx.Tenant, Ct)).Select(e => e.Erasure.Key));
        Assert.Empty((await kernel.Export.ExportPersonalDataAsync(Ctx.Tenant, [PdModule.Subject(PdData.P)], includeRestricted: true, Ct)).Items);
    }

    [Fact]
    public async Task PD28_after_full_erasure_every_value_of_the_subject_reads_as_the_placeholder_everywhere()
    {
        // [SCENARIO] PD28: record state and every version, events, the audit command, sync projection row, sale state,
        // read-model row; list index re-derived: rows ("JAA", Q), ("[ER", P) with the erased state.
        var (kernel, registerP) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.ErasureDay;
        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);

        Assert.Equal(PErased(2), await kernel.Under.StateAsync<PdPerson>(PdModule.Person(PdData.P)));
        var versions = await kernel.Under.History.ReadRecordVersionsAsync(Ctx.Tenant, PdModule.Person(PdData.P), Ct);
        Assert.Equal([PErased(1), PErased(2)], versions.Select(v => (PdPerson)v.State));
        var sale = Assert.Single((await kernel.Under.LogAsync()).Select(e => e.Event).OfType<PersonSalePosted>());
        Assert.Equal(new PersonSalePosted("S-1", PdData.P, Erased, new PdSnapshot(Erased, Erased, 2), PdData.S1Date, 100.00m), sale);
        Assert.Equal(
            new RegisterPerson(registerP, PdData.P, Erased, Erased, Erased, Erased, PdData.Segment),
            Assert.Single(await kernel.Under.History.FindAuditAsync(Ctx.Tenant, [registerP], Ct)).Command);
        Assert.Equal(new PdTotals(PdData.P, Erased, 100.00m, 1), await kernel.Under.StateAsync<PdTotals>(PdModule.Totals(PdData.P)));
        Assert.Equal(new PdSale("S-1", PdData.P, Erased, 100.00m), await kernel.Under.StateAsync<PdSale>(PdModule.Sale("S-1")));
        Assert.Equal(new PdSaleRow("S-1", PdData.P, Erased, 100.00m), await kernel.SaleRowAsync("S-1"));

        var byName = await ByNameAsync(kernel);
        Assert.Equal([("JAA", PdData.Q.ToString("D")), ("[ER", PdData.P.ToString("D"))], byName.Select(r => (r.SortKey, r.Key)));
        Assert.Equal(PErased(2), byName[1].State);
    }

    [Fact]
    public async Task PD28_an_empty_value_stays_empty()
    {
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync();
        var r = Guid.NewGuid();
        await kernel.Under.GivenAsync(new RegisterPerson(PdData.Id(), r, "Ruth Rebane", null, null, null, PdData.Segment));
        _clock.Now = PdData.ErasureDay;

        Assert.True((await EraseAsync(kernel, r)).Committed);

        Assert.Equal(new PdPerson(r, Erased, null, null, null, PdData.Segment, 1), await kernel.Under.StateAsync<PdPerson>(PdModule.Person(r)));
    }

    [Fact]
    public async Task PD29_other_subjects_are_untouched()
    {
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        await kernel.Under.GivenAsync(PdData.SaleQ("S-2", new DateOnly(2026, 11, 6)));
        _clock.Now = PdData.ErasureDay;

        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);

        Assert.Equal(new PdPerson(PdData.Q, PdData.QName, PdData.QEmail, PdData.QPhone, PdData.QAddress, PdData.Segment, 1), await kernel.Under.StateAsync<PdPerson>(PdModule.Person(PdData.Q)));
        Assert.Equal(new PdSaleRow("S-2", PdData.Q, PdData.QName, 50.00m), await kernel.SaleRowAsync("S-2"));
        Assert.Equal((PersonalDataKeyStatus.Active, PersonalDataKeyStatus.Active), (await kernel.KeyStatusAsync(PdData.Q, Master), await kernel.KeyStatusAsync(PdData.Q, Document)));
    }

    [Fact]
    public async Task PD30_the_ledger_is_exactly_as_before_and_balanced()
    {
        // [SCENARIO] PD30: ledger texts hold no personal data, so the journal after erasure equals the journal before.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        await kernel.Under.GivenAsync(PdData.SaleQ("S-2", new DateOnly(2026, 11, 6)));
        var before = await kernel.Under.JournalAsync();
        _clock.Now = PdData.ErasureDay;

        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);

        var after = await kernel.Under.JournalAsync();
        Assert.Equal(Canon.Json(before.Select(j => new { j.CommandId, j.Entry })), Canon.Json(after.Select(j => new { j.CommandId, j.Entry })));
        Assert.All(after, j => Assert.Equal(0m, j.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
        Assert.Equal(Ledger.TrialBalance(before), Ledger.TrialBalance(after));
    }

    [Fact]
    public async Task PD31_replay_rebuilds_the_live_state_and_it_equals_the_state_before_with_placeholders()
    {
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        var before = await kernel.Under.StreamsAsync();
        _clock.Now = PdData.ErasureDay;

        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);

        var live = await kernel.Under.StreamsAsync();
        Assert.Equal(Canon.Streams(live), Canon.Streams(await kernel.Under.ReplayAsync()));
        Assert.Equal(WithPlaceholders(StreamsWithout(before, "person-data.")), StreamsWithout(live, "person-data."));
        Assert.DoesNotContain(PdData.PName, Canon.Streams(live), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PD33_nothing_new_naming_an_erased_subject_is_stored_but_other_commands_run()
    {
        // [SCENARIO] PD33: also after a partial erasure: a sale to P, a payment from P and a change of P's e-mail are
        // refused subject-erased and write nothing; a sale to Q and a command naming nobody commit.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.InRetention;
        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);
        var before = await Canon.StateAsync(kernel.Under);

        Command[] naming =
        [
            new PostPersonSale(PdData.Id(), PdData.P, "S-3", new DateOnly(2027, 2, 1), 10m),
            new ReceivePersonPayment(PdData.Id(), PdData.P, "PAY-3", new DateOnly(2027, 2, 1), 10m),
            new ChangePersonEmail(PdData.Id(), PdData.P, "new@example.test"),
        ];
        foreach (var command in naming)
        {
            Assert.Equal(PersonalDataErrorCodes.SubjectErased, SingleError(await kernel.Under.ExecuteAsync(command)).Code);
        }

        Assert.Equal(before, await Canon.StateAsync(kernel.Under));
        Assert.True((await kernel.Under.ExecuteAsync(PdData.SaleQ("S-4", new DateOnly(2027, 2, 1)))).Committed);
        Assert.True((await kernel.Under.ExecuteAsync(new NoteSegment(PdData.Id(), "RETAIL"))).Committed);
    }

    [Fact]
    public async Task PD34_a_retry_after_erasure_is_a_duplicate_only_when_its_non_personal_members_match()
    {
        // [SCENARIO] PD34: the same registration again returns the stored result with placeholders; the same command
        // id with another segment is refused kernel.command-id-reused; the erase command again is a duplicate.
        var (kernel, registerP) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.ErasureDay;
        var erase = PdData.Erase(PdData.P);
        var first = await kernel.Under.ExecuteAsync(PdData.Person(_clock), erase);
        Assert.True(first.Committed, Canon.Json(first.Errors));

        var same = await kernel.Under.ExecuteAsync(PdData.RegisterP(registerP));
        var different = await kernel.Under.ExecuteAsync(PdData.RegisterP(registerP, segment: "OTHER"));
        var eraseAgain = await kernel.Under.ExecuteAsync(PdData.Person(_clock), erase);

        Assert.True(same.Duplicate, Canon.Json(same.Errors));
        Assert.Equal(new RegisterPerson(registerP, PdData.P, Erased, Erased, Erased, Erased, PdData.Segment), Assert.Single(same.Steps).Command);
        Assert.Equal(KernelErrorCodes.CommandIdReused, SingleError(different).Code);
        Assert.True(eraseAgain.Duplicate);
        Assert.Equal(Canon.Steps(first), Canon.Steps(eraseAgain));
    }

    // --- PD42-PD44: export and resolution ----------------------------------------------------------

    [Fact]
    public async Task PD42_the_export_lists_every_value_held_about_the_subjects_and_nothing_about_others()
    {
        // [SCENARIO] PD42: P and contact C (the same human): both record versions, the commands, the sale event (document
        // data, not restricted yet), the reason of the commands (PD101); sorted by subject, source, location, version, member; nothing of Q.
        var (kernel, registerP) = await GivenAsync();
        await using var _k = kernel;
        await kernel.Under.GivenAsync(new RegisterContact(PdData.Id(), PdData.C, "Mari M.", PdData.PNewEmail, [PdData.P]));
        var p = PdModule.Subject(PdData.P);
        var c = PdModule.ContactSubject(PdData.C);

        var export = await kernel.Export.ExportPersonalDataAsync(Ctx.Tenant, [p, c], cancellationToken: Ct);

        Assert.Equal([p, c], export.Subjects);
        Assert.Equal(
            new[] { "Mari M.", PdData.PName, PdData.PEmail, PdData.PNewEmail, PdData.PPhone, PdData.PAddress, TestContexts.Reason }.Order(StringComparer.Ordinal),
            export.Items.Select(i => i.Value).Distinct().Order(StringComparer.Ordinal));
        var person = PdModule.Person(PdData.P).ToString();
        Assert.Contains(new PersonalDataItem(p, PersonalDataSources.Record, person, 1, PdModule.PersonCategory, "email", PdData.PEmail), export.Items);
        Assert.Contains(new PersonalDataItem(p, PersonalDataSources.Record, person, 2, PdModule.PersonCategory, "email", PdData.PNewEmail), export.Items);
        Assert.Contains(new PersonalDataItem(p, PersonalDataSources.Event, PdModule.Sale("S-1").ToString(), 1, "pd-test.sale-posted", "billing.address", PdData.PAddress), export.Items);
        Assert.Contains(new PersonalDataItem(p, PersonalDataSources.Command, registerP.ToString("D"), null, "pd-test.register", "phone", PdData.PPhone), export.Items);
        Assert.Contains(new PersonalDataItem(c, PersonalDataSources.Record, PdModule.Contact(PdData.C).ToString(), 1, PdModule.ContactCategory, "name", "Mari M."), export.Items);
        Assert.DoesNotContain(export.Items, i => i.Value is PdData.QName or PdData.QEmail or PdData.QPhone or PdData.QAddress);
        Assert.DoesNotContain(export.Items, i => i.Restricted);

        var sorted = export.Items
            .OrderBy(i => i.Subject.ToString(), StringComparer.Ordinal)
            .ThenBy(i => i.Source, StringComparer.Ordinal)
            .ThenBy(i => i.Location, StringComparer.Ordinal)
            .ThenBy(i => i.Version)
            .ThenBy(i => i.Member, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(sorted, export.Items);
    }

    [Fact]
    public async Task PD43_the_export_command_is_for_a_recently_signed_in_person_and_records_who_exported()
    {
        // [SCENARIO] PD43.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.InRetention;

        var agent = SingleError(await kernel.Under.ExecuteAsync(PdData.Person(_clock) with { Actor = new Actor("agent-1", ActorKind.Agent) }, new ExportPersonalData(PdData.Id(), [PdData.Ref(PdData.P)])));
        var exported = await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ExportPersonalData(PdData.Id(), [PdData.Ref(PdData.P)]));
        var unknown = SingleError(await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ExportPersonalData(PdData.Id(), [PdData.Ref(Guid.NewGuid())])));

        Assert.Equal(PersonalDataErrorCodes.PersonRequired, agent.Code);
        Assert.True(exported.Committed, Canon.Json(exported.Errors));
        var emitted = Assert.Single(exported.Events);
        Assert.Equal((PdModule.Subject(PdData.P).Stream, (Event)new PersonalDataExported(PdModule.PersonKind, PdData.P, new DateOnly(2027, 2, 1), false)), (emitted.Stream, emitted.Event));
        Assert.Equal((PersonalDataErrorCodes.UnknownSubject, "subjects[0].id"), (unknown.Code, unknown.Field));

        _clock.Now = PdData.ErasureDay;
        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);
        Assert.Equal(PersonalDataErrorCodes.AlreadyErased, SingleError(await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ExportPersonalData(PdData.Id(), [PdData.Ref(PdData.P)]))).Code);
    }

    [Fact]
    public async Task PD44_a_human_is_resolved_to_every_subject_they_are_and_erased_as_one()
    {
        // [SCENARIO] PD44: contact C has P's current e-mail and is linked to P. Looking up that e-mail (other case, spaces)
        // finds C and P; Q's phone finds Q only; an old e-mail finds nobody. Erasing [C, P] erases both in one command.
        var (kernel, _) = await GivenAsync();
        await using var _k = kernel;
        await kernel.Under.GivenAsync(new RegisterContact(PdData.Id(), PdData.C, "Mari M.", PdData.PNewEmail, [PdData.P]));

        Assert.Equal([PdModule.ContactSubject(PdData.C), PdModule.Subject(PdData.P)], await kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, "  MARI.M@Example.test ", Ct));
        Assert.Equal([PdModule.Subject(PdData.Q)], await kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, PdData.QPhone, Ct));
        Assert.Empty(await kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, PdData.PEmail, Ct));

        _clock.Now = PdData.ErasureDay;
        var result = await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ErasePersonalData(PdData.Id(), [new(PdModule.ContactKind, PdData.C), PdData.Ref(PdData.P)]));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(
            [PdModule.ContactSubject(PdData.C).Stream, PdModule.Subject(PdData.P).Stream],
            result.Events.Select(e => e.Stream));
        Assert.Equal(Erased, (await kernel.Under.StateAsync<PdContact>(PdModule.Contact(PdData.C)))?.Email);
        Assert.Equal(Erased, (await kernel.Under.StateAsync<PdPerson>(PdModule.Person(PdData.P)))?.Email);
    }
}

public sealed class InMemoryPersonalDataScenarios() : PersonalDataScenarios(new InMemoryPdKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPersonalDataScenarios(PostgresServer server) : PersonalDataScenarios(new PostgresPdKernelFactory(server));
