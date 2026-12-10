using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.ToyCustomerModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #29 versioned master data on both kernels: a record is a table with a change log, not an event
/// stream. Every save is a new version with the command that made it; history lists who changed what;
/// set-back is a command that adds a version (design rule 4: corrections by new commands, history kept).
/// Spec slice 1, section 4: C1, C2, C4.
/// </summary>
public abstract class MasterDataScenarios(IKernelFactory factory)
{
    /// <summary>The kernels' clock: whole microseconds, so PostgreSQL keeps it exactly.</summary>
    public static readonly DateTimeOffset Clock = HistoryScenarios.Clock;

    private static readonly ToyCustomer V1 = new("Acme Ltd", "EE100", 14);
    private static readonly ToyCustomer V2 = V1 with { Name = "Acme Group Ltd" };

    private static readonly StreamId K1 = Customer("K1");

    private static Guid Id() => Guid.NewGuid();

    private Task<IKernelUnderTest> StartAsync() => factory.StartAsync(PartTwoModules.All());

    private static CreateToyCustomer CreateK1() => new(Id(), "K1", V1.Name, V1.VatNo, V1.PaymentDays);

    private static UpdateToyCustomer RenameK1() => new(Id(), "K1", V2.Name, V2.VatNo, V2.PaymentDays);

    private static Task<string> StateAsync(IKernelUnderTest kernel) =>
        PartTwoCanon.StateAsync(kernel, [K1, Customer("K2"), Customer("NOPE")]);

    // ---- C1, C2, C4 ------------------------------------------------------------------------------

    [Fact]
    public async Task C1_creating_a_customer_saves_version_1_with_the_command_that_made_it()
    {
        // [SCENARIO] C1: a create is the record's version 1. The step result says so (the caller and
        // an agent see the version they made), a later read returns the state, and the change log holds
        // exactly one version, tied to the creating command and stamped with the kernel's clock.
        await using var kernel = await StartAsync();
        var create = CreateK1();

        var result = await kernel.ExecuteAsync(create);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([new SavedRecord(K1, 1, V1)], Assert.Single(result.Steps).Records);
        Assert.Equal([new SavedRecord(K1, 1, V1)], result.Records);
        Assert.Empty(result.Events);
        Assert.Equal(V1, await kernel.StateAsync<ToyCustomer>(K1));
        Assert.Equal(1, (await kernel.LoadAsync(K1)).Version);

        var stored = Assert.Single(await kernel.RecordVersionsAsync(K1));
        Assert.Equal(new StoredRecordVersion(K1, 1, V1, create.CommandId, Clock), stored);
    }

    [Fact]
    public async Task C1_a_handler_reads_the_saved_record_and_a_second_create_is_refused()
    {
        // [SCENARIO] C1: handlers read the current version with Get, like any state. Creating K1 twice
        // must be refused by the module (it saw version 1), and the refusal writes nothing.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(CreateK1());
        var before = await StateAsync(kernel);

        var again = await kernel.ExecuteAsync(CreateK1());

        Assert.False(again.Committed);
        Assert.Equal(Exists, Assert.Single(again.Errors).Code);
        Assert.Equal(before, await StateAsync(kernel));
    }

    [Fact]
    public async Task C3_like_a_customer_without_a_name_is_refused_with_the_field_and_nothing_is_saved()
    {
        // [SCENARIO] C3 (toy analogue of customer.name-required): a module refusal on a record command is
        // an ordinary typed error with its field; no version is written.
        await using var kernel = await StartAsync();
        var before = await StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new CreateToyCustomer(Id(), "K1", "  ", null, 14));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((NameRequired, "name"), (error.Code, error.Field));
        Assert.Empty(result.Records);
        Assert.Equal(before, await StateAsync(kernel));
        Assert.Empty(await kernel.RecordVersionsAsync(K1));
    }

    [Fact]
    public async Task Updating_a_customer_that_does_not_exist_is_refused_by_the_module()
    {
        // [SCENARIO] #29: Get returns null for a record with no versions, so the module refuses with its
        // own not-found error rather than saving a "version 1" through an update.
        await using var kernel = await StartAsync();

        var result = await kernel.ExecuteAsync(RenameK1());

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((NotFound, "customerNo"), (error.Code, error.Field));
        Assert.Empty(await kernel.RecordVersionsAsync(K1));
    }

    [Fact]
    public async Task C2_a_name_change_is_version_2_and_history_shows_actor_time_command_before_after_and_the_changed_field()
    {
        // [SCENARIO] C2: the History tab (U3) and agents read who changed what from the change log: the
        // second change goes from version 1 to 2, by the agent acting for the user, at the kernel's
        // commit time, by toy-customer.update, with the state before and after and only "name" changed.
        // Records have no events, so Events is empty. The reason is free text: only with IncludeFreeText.
        await using var kernel = await StartAsync();
        var create = CreateK1();
        var rename = RenameK1();
        await kernel.GivenAsync(create);
        var agent = TestContexts.AgentForUser with { Provenance = new Provenance("Name changed in the business register") };

        var result = await kernel.ExecuteAsync(agent, rename);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([new SavedRecord(K1, 2, V2)], result.Records);
        Assert.Equal(2, (await kernel.LoadAsync(K1)).Version);

        var history = await kernel.RecordHistoryAsync(K1, includeFreeText: true);
        Assert.Equal(K1, history.Record);
        Assert.Equal(2L, history.Version);
        Assert.Equal(2, history.Changes.Count);

        var created = history.Changes[0];
        Assert.Equal((0L, 1L), (created.FromVersion, created.ToVersion));
        Assert.Equal(create.CommandId, created.CommandId);
        Assert.Equal("toy-customer.create", created.CommandName);
        Assert.Equal(Ctx.Actor, created.Actor);
        Assert.Null(created.Before);
        Assert.Equal(V1, created.After);
        Assert.Empty(created.Events);

        var renamed = history.Changes[1];
        Assert.Equal((1L, 2L), (renamed.FromVersion, renamed.ToVersion));
        Assert.Equal(rename.CommandId, renamed.CommandId);
        Assert.Equal("toy-customer.update", renamed.CommandName);
        Assert.Equal(agent.Actor, renamed.Actor);
        Assert.Equal(agent.OnBehalfOf, renamed.OnBehalfOf);
        Assert.Equal("Name changed in the business register", renamed.Reason);
        Assert.Equal(Clock, renamed.At);
        Assert.Empty(renamed.Events);
        Assert.Equal(V1, renamed.Before);
        Assert.Equal(V2, renamed.After);
        Assert.Equal([new FieldChange("name", "Acme Ltd", "Acme Group Ltd")], renamed.Fields);

        var withoutFreeText = await kernel.RecordHistoryAsync(K1);
        Assert.All(withoutFreeText.Changes, c => Assert.Null(c.Reason));
    }

    [Fact]
    public async Task C4_record_restore_version_to_1_saves_version_3_equal_to_version_1_and_keeps_the_history()
    {
        // [SCENARIO] C4: master data is set back by a command, never by rewriting history. The kernel's
        // generic record.restore-version saves version 1's state as version 3; versions 1 and 2 stay;
        // the history's third change is named record.restore-version and goes back from V2 to V1.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(CreateK1(), RenameK1());
        var restore = new RestoreRecordVersion(Id(), "toy-customer/K1", 1);

        var result = await kernel.ExecuteAsync(restore);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([new SavedRecord(K1, 3, V1)], result.Records);
        Assert.Equal(new StreamSnapshot(V1, 3), await kernel.LoadAsync(K1));
        var versions = await kernel.RecordVersionsAsync(K1);
        Assert.Equal([1L, 2L, 3L], versions.Select(v => v.Version));
        Assert.Equal([V1, V2, V1], versions.Select(v => v.State));
        Assert.Equal(restore.CommandId, versions[2].CommandId);

        var history = await kernel.RecordHistoryAsync(K1);
        Assert.Equal(3, history.Changes.Count);
        var restored = history.Changes[2];
        Assert.Equal((2L, 3L), (restored.FromVersion, restored.ToVersion));
        Assert.Equal("record.restore-version", restored.CommandName);
        Assert.Equal(restore.CommandId, restored.CommandId);
        Assert.Equal(V2, restored.Before);
        Assert.Equal(V1, restored.After);
        Assert.Equal([new FieldChange("name", "Acme Group Ltd", "Acme Ltd")], restored.Fields);
    }

    [Fact]
    public async Task C4_the_modules_own_restore_command_built_on_MasterData_Restore_does_the_same()
    {
        // [SCENARIO] C4 through customer.restore-version: a module's own set-back (so it can add
        // validators and its own contract) must behave exactly like the kernel's: version 3 = version 1,
        // history of three changes, the third named after the module's command.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(CreateK1(), RenameK1());
        var restore = new RestoreToyCustomerVersion(Id(), "K1", 1);

        var result = await kernel.ExecuteAsync(restore);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([new SavedRecord(K1, 3, V1)], result.Records);
        Assert.Equal(new StreamSnapshot(V1, 3), await kernel.LoadAsync(K1));
        var history = await kernel.RecordHistoryAsync(K1);
        Assert.Equal(["toy-customer.create", "toy-customer.update", "toy-customer.restore-version"], history.Changes.Select(c => c.CommandName));
        Assert.Equal(V1, history.Changes[2].After);
    }

    [Fact]
    public async Task Restoring_the_current_version_still_adds_a_version_so_the_set_back_shows_in_the_history()
    {
        // [SCENARIO] #29 (MasterData.Restore contract): a set-back is an act someone did; even when the
        // state does not change it is recorded as a new version with the command, and no field changed.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(CreateK1(), RenameK1());

        var result = await kernel.ExecuteAsync(new RestoreRecordVersion(Id(), "toy-customer/K1", 2));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([new SavedRecord(K1, 3, V2)], result.Records);
        var history = await kernel.RecordHistoryAsync(K1);
        Assert.Equal(3, history.Changes.Count);
        Assert.Empty(history.Changes[2].Fields);
    }

    // ---- set-back errors -----------------------------------------------------------------------

    [Theory]
    [InlineData(9)]
    [InlineData(4)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Restoring_a_version_the_record_does_not_have_is_refused_version_not_found_on_field_version(long version)
    {
        // [SCENARIO] #29: K1 has versions 1 to 3; 4 and 9 do not exist yet, 0 and negatives never do.
        // The caller (often an agent) needs the field to correct its command; nothing is written.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(CreateK1(), RenameK1(), new RestoreRecordVersion(Id(), "toy-customer/K1", 1));
        var before = await StateAsync(kernel);

        var viaKernel = await kernel.ExecuteAsync(new RestoreRecordVersion(Id(), "toy-customer/K1", version));
        var viaModule = await kernel.ExecuteAsync(new RestoreToyCustomerVersion(Id(), "K1", version));

        foreach (var result in new[] { viaKernel, viaModule })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((RecordErrorCodes.VersionNotFound, "version"), (error.Code, error.Field));
            Assert.Empty(result.Records);
        }

        Assert.Equal(before, await StateAsync(kernel));
    }

    [Fact]
    public async Task Restoring_a_record_that_has_no_versions_is_refused_not_found_on_field_record()
    {
        // [SCENARIO] #29: there is nothing to set back; record.not-found (field record) on both the
        // kernel's command and the module's own, and nothing is written.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(CreateK1());
        var before = await StateAsync(kernel);

        var viaKernel = await kernel.ExecuteAsync(new RestoreRecordVersion(Id(), "toy-customer/NOPE", 1));
        var viaModule = await kernel.ExecuteAsync(new RestoreToyCustomerVersion(Id(), "NOPE", 1));

        foreach (var result in new[] { viaKernel, viaModule })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((RecordErrorCodes.NotFound, "record"), (error.Code, error.Field));
        }

        Assert.Equal(before, await StateAsync(kernel));
    }

    [Theory]
    [InlineData("toy.account/A")]
    [InlineData("toy-credit.used/A")]
    [InlineData("toy-unknown/K1")]
    [InlineData("nonsense")]
    [InlineData("toy-customer/")]
    [InlineData("/K1")]
    [InlineData("Toy-Customer/K1")]
    [InlineData("")]
    public async Task Restoring_text_that_is_not_a_record_is_refused_not_a_record_on_field_record(string record)
    {
        // [SCENARIO] #29: record.restore-version takes the record as text from callers (REST, MCP, an
        // agent). An event stream, a sync projection row, an unregistered category or text that is not
        // category/key must come back as a typed error the caller can act on, not an exception, and
        // write nothing.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), CreateK1());
        var before = await StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new RestoreRecordVersion(Id(), record, 1));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((RecordErrorCodes.NotARecord, "record"), (error.Code, error.Field));
        Assert.Equal(before, await StateAsync(kernel));
    }

    // ---- wrong stream kind -----------------------------------------------------------------------

    public static TheoryData<string> Misuses => ["emit-into-record", "save-into-event-stream", "save-wrong-type", "emit-into-sync-row", "save-into-sync-row"];

    private static Command Misuse(string kind) => kind switch
    {
        "emit-into-record" => new EmitIntoRecord(Id(), "K1"),
        "save-into-event-stream" => new SaveIntoEventStreamCategory(Id(), "A"),
        "save-wrong-type" => new SaveWrongStateType(Id(), "K1"),
        "emit-into-sync-row" => new EmitIntoSyncRow(Id(), "A"),
        "save-into-sync-row" => new SaveIntoSyncRow(Id(), "A"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory]
    [MemberData(nameof(Misuses))]
    public async Task A_decision_writing_a_record_or_sync_row_the_wrong_way_is_refused_wrong_stream_kind_and_the_plan_writes_nothing(string kind)
    {
        // [SCENARIO] #28/#29: records are written only by saves of their registered type, sync rows only
        // by the kernel's fold, event streams only by events. A module that crosses those lines would
        // fork state from its change log or its event log (replay would no longer rebuild it), so the
        // kernel refuses kernel.wrong-stream-kind, and the valid step before it in the plan rolls back too.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Alice"), new IssueInvoice(Id(), "A", 10m), CreateK1());
        var before = await StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new CreateToyCustomer(Id(), "K2", "Beta", null, 7), Misuse(kind));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.WrongStreamKind, Assert.Single(result.Errors).Code);
        Assert.Equal(before, await StateAsync(kernel));
        Assert.Empty(await kernel.RecordVersionsAsync(Customer("K2")));
    }

    // ---- simulate, idempotency, plans ------------------------------------------------------------

    [Fact]
    public async Task Simulating_a_save_previews_the_version_it_would_get_and_writes_nothing()
    {
        // [SCENARIO] #30/K3 for records: a simulation shows the version number and state a commit would
        // save now (create: 1, update: 2), and leaves the change log and the current version untouched.
        await using var kernel = await StartAsync();
        var created = await kernel.SimulateAsync(CreateK1());
        Assert.Equal([new SavedRecord(K1, 1, V1)], created.Records);
        Assert.Empty(await kernel.RecordVersionsAsync(K1));
        Assert.Null(await kernel.StateAsync<ToyCustomer>(K1));

        await kernel.GivenAsync(CreateK1());
        var before = await StateAsync(kernel);

        var updated = await kernel.SimulateAsync(RenameK1());

        Assert.Equal(ExecutionMode.Simulate, updated.Mode);
        Assert.False(updated.Committed);
        Assert.Equal([new SavedRecord(K1, 2, V2)], updated.Records);
        Assert.Equal(before, await StateAsync(kernel));
        Assert.Equal(new StreamSnapshot(V1, 1), await kernel.LoadAsync(K1));
    }

    [Fact]
    public async Task A_retried_save_returns_the_stored_result_as_a_duplicate_with_the_same_records_and_saves_no_second_version()
    {
        // [SCENARIO] #29 + idempotency: a lost reply makes callers retry; the retry must return what the
        // first call saved (version 2, not a new version 3) and must not add a version.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(CreateK1());
        var rename = RenameK1();
        var first = await kernel.ExecuteAsync(rename);
        var state = await StateAsync(kernel);

        var retry = await kernel.ExecuteAsync(rename);

        Assert.True(retry.Duplicate, "The retry must be recognised as a duplicate.");
        Assert.True(retry.Committed);
        Assert.Equal(Canon.Json(first.Records), Canon.Json(retry.Records));
        Assert.Equal(PartTwoCanon.Steps(first), PartTwoCanon.Steps(retry));
        Assert.Equal(2, Assert.Single(retry.Records).Version);
        Assert.Equal(state, await StateAsync(kernel));
    }

    [Fact]
    public async Task A_plan_create_then_update_commits_versions_1_and_2_and_the_later_step_sees_the_earlier_save()
    {
        // [SCENARIO] #29 + plans: an agent's "create customer, then change it" commits atomically; the
        // update step reads the create's save (it would otherwise be refused not-found), and two relative
        // changes in one plan compound (14 + 5 + 7 = 26), so each step saw the previous step's version.
        await using var kernel = await StartAsync();
        var create = CreateK1();
        var rename = RenameK1();
        var extend5 = new ExtendPaymentDays(Id(), "K1", 5);
        var extend7 = new ExtendPaymentDays(Id(), "K1", 7);
        var v3 = V2 with { PaymentDays = 19 };
        var v4 = V2 with { PaymentDays = 26 };

        var result = await kernel.ExecuteAsync(create, rename, extend5, extend7);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(
            [new SavedRecord(K1, 1, V1), new SavedRecord(K1, 2, V2), new SavedRecord(K1, 3, v3), new SavedRecord(K1, 4, v4)],
            result.Records);
        Assert.Equal([1, 1, 1, 1], result.Steps.Select(s => s.Records.Count));
        var versions = await kernel.RecordVersionsAsync(K1);
        Assert.Equal(
            [create.CommandId, rename.CommandId, extend5.CommandId, extend7.CommandId],
            versions.Select(v => v.CommandId));
        Assert.Equal([V1, V2, v3, v4], versions.Select(v => v.State));
        Assert.Equal(new StreamSnapshot(v4, 4), await kernel.LoadAsync(K1));
    }

    [Fact]
    public async Task A_plan_that_saves_then_is_refused_at_a_later_step_saves_no_version()
    {
        // [SCENARIO] #29 + atomic plans: a refusal anywhere rolls back every save of the plan.
        await using var kernel = await StartAsync();
        var before = await StateAsync(kernel);

        var result = await kernel.ExecuteAsync(CreateK1(), new UpdateToyCustomer(Id(), "K1", "", null, 1));

        Assert.False(result.Committed);
        Assert.Equal(NameRequired, Assert.Single(result.Errors).Code);
        Assert.Equal(before, await StateAsync(kernel));
        Assert.Empty(await kernel.RecordVersionsAsync(K1));
    }

    [Fact]
    public async Task Streams_equal_the_rebuild_and_a_records_row_is_its_latest_version()
    {
        // [SCENARIO] K10 for records: the stream table's row of a record is its latest version (state
        // and version number), and rebuilding from the logs gives the same rows.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(CreateK1(), RenameK1(), new RestoreRecordVersion(Id(), "toy-customer/K1", 1), new CreateToyCustomer(Id(), "K2", "Beta", null, 7));

        var streams = await kernel.StreamsAsync();

        Assert.Equal(new StreamSnapshot(V1, 3), streams[K1]);
        Assert.Equal(new StreamSnapshot(new ToyCustomer("Beta", null, 7), 1), streams[Customer("K2")]);
        Assert.Equal(Canon.Streams(streams), Canon.Streams(await kernel.ReplayAsync()));
        var versions = (await kernel.RecordVersionsAsync(K1)).Concat(await kernel.RecordVersionsAsync(Customer("K2")));
        Assert.Equal(Canon.Streams(streams), Canon.Streams(KernelRebuild.Streams(kernel.Catalog, await kernel.LogAsync(), versions)));
    }
}

public sealed class InMemoryMasterDataScenarios() : MasterDataScenarios(new InMemoryKernelFactory(new FixedTime(MasterDataScenarios.Clock)));

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresMasterDataScenarios(PostgresServer server)
    : MasterDataScenarios(new PostgresKernelFactory(server, new PostgresKernelOptions { Time = new FixedTime(MasterDataScenarios.Clock) }));
