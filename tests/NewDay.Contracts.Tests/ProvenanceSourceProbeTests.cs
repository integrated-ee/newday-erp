using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #745, the provenance half: a command citing <c>{entity}/{id}</c> as a source is accepted when the record exists in
/// the caller's company and refused as before (<c>provenance.unknown-source</c> on <c>provenance.sources[i].id</c>) when
/// it does not, and the record's full read never runs: the envelope asks the record registry's existence probe
/// (<see cref="RecordReadDefinition.LocateAsync"/>), which reads the state row only. The toy record's read throws and
/// counts its calls, so a full read fails the test. In memory here; the probe itself runs on both kernels
/// (NewDay.Kernel.Postgres.Tests RecordProbeScenarios).
/// </summary>
public sealed class ProvenanceSourceProbeTests
{
    private static readonly CommandContext CompanyA = TestContexts.Default;

    private static readonly CommandContext CompanyB = TestContexts.Default with { Company = new CompanyId(new Guid("0b0b0b0b-0000-4000-8000-00000000000b")) };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record World(InMemoryKernel Kernel, SourceProbeModule Toy, ContractSet Contracts);

    private static World Given(params (CommandContext Context, Command Command)[] givens)
    {
        var toy = new SourceProbeModule();
        var kernel = new InMemoryKernel(toy);
        foreach (var (context, command) in givens)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed, "Given " + command.GetType().Name + " must commit.");
        }

        return new World(kernel, toy, ContractSet.Generate(kernel.Catalog));
    }

    private static ReadScope Scope(World world, CommandContext context) =>
        new(context.Tenant, context.Company, world.Kernel, world.Kernel, world.Kernel.Explainer());

    private static JsonElement Envelope(params (string Kind, string Id)[] sources) =>
        JsonSerializer.SerializeToElement(new JsonObject
        {
            ["reason"] = "Based on the cited records",
            ["sources"] = new JsonArray([.. sources.Select(s => (JsonNode)new JsonObject { ["kind"] = s.Kind, ["id"] = s.Id })]),
        });

    private static Task<(Provenance? Provenance, TypedError[] Errors)> ReadAsync(World world, CommandContext caller, params (string Kind, string Id)[] sources) =>
        ProvenanceEnvelope.ReadAsync(Envelope(sources), world.Contracts, Scope(world, caller), world.Kernel.Catalog, demoAllowed: false, Ct);

    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public async Task A_source_naming_an_existing_record_is_accepted_without_running_the_records_read()
    {
        // [SCENARIO] #745: X-1 exists in A; A cites probe-thing/X-1. Accepted, the source kept as sent, never vouched; the
        // read (which would throw) never runs.
        var world = Given((CompanyA, new SaveSourceThing(Id(), "X-1", "First")));

        var (provenance, errors) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, "X-1"));

        Assert.Empty(errors);
        Assert.NotNull(provenance);
        Assert.Equal([new SourceReference(SourceProbeModule.Entity, "X-1")], provenance.Sources);
        Assert.False(provenance.Vouched);
        Assert.Equal(0, world.Toy.ReadCalls);
    }

    [Fact]
    public async Task A_source_naming_a_missing_record_is_refused_as_before_without_running_the_records_read()
    {
        // [SCENARIO] #745 / PV9: nothing under X-404 (X-1 exists, so the category is not empty). Refused with the same
        // typed error as before: provenance.unknown-source on provenance.sources[0].id; no provenance.
        var world = Given((CompanyA, new SaveSourceThing(Id(), "X-1", "First")));

        var (provenance, errors) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, "X-404"));

        Assert.Null(provenance);
        var error = Assert.Single(errors);
        Assert.Equal(("provenance.unknown-source", "provenance.sources[0].id"), (error.Code, error.Field));
        Assert.Equal(0, world.Toy.ReadCalls);
    }

    [Fact]
    public async Task Another_companys_record_is_refused_exactly_as_a_missing_one_by_id_and_by_stream_key()
    {
        // [SCENARIO] #745 isolation / PV10: B-1 exists only in company B. From A, citing B-1, or B's stream key form of it,
        // is refused with the same code, field and rule as a record that exists nowhere, and the message does not reveal
        // B's record; the read never runs.
        var world = Given((CompanyB, new SaveSourceThing(Id(), "B-1", "Bravo secret")));

        var (_, missing) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, "Z-9"));
        var (byId, byIdErrors) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, "B-1"));
        var (byKey, byKeyErrors) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, CompanyB.Company.Value.ToString("D") + ":B-1"));

        var reference = Assert.Single(missing);
        foreach (var (provenance, errors) in new[] { (byId, byIdErrors), (byKey, byKeyErrors) })
        {
            Assert.Null(provenance);
            var error = Assert.Single(errors);
            Assert.Equal((reference.Code, reference.Field, reference.Rule), (error.Code, error.Field, error.Rule));
            Assert.DoesNotContain("Bravo", error.Message, StringComparison.Ordinal);
        }

        Assert.Equal(0, world.Toy.ReadCalls);
    }

    [Fact]
    public async Task Company_b_cites_its_own_record_and_company_a_cannot_cite_it()
    {
        // [SCENARIO] #745 isolation, both directions: the same id X-1 exists in A and B with different names; each
        // company's citation is accepted in its own scope, and A's Y-1 is refused from B.
        var world = Given(
            (CompanyA, new SaveSourceThing(Id(), "X-1", "A's")),
            (CompanyA, new SaveSourceThing(Id(), "Y-1", "A's only")),
            (CompanyB, new SaveSourceThing(Id(), "X-1", "B's")));

        var (fromA, aErrors) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, "X-1"));
        var (fromB, bErrors) = await ReadAsync(world, CompanyB, (SourceProbeModule.Entity, "X-1"));
        var (yFromB, yErrors) = await ReadAsync(world, CompanyB, (SourceProbeModule.Entity, "Y-1"));

        Assert.Empty(aErrors);
        Assert.Empty(bErrors);
        Assert.NotNull(fromA);
        Assert.NotNull(fromB);
        Assert.Null(yFromB);
        Assert.Equal("provenance.unknown-source", Assert.Single(yErrors).Code);
        Assert.Equal(0, world.Toy.ReadCalls);
    }

    [Fact]
    public async Task An_archived_record_is_still_a_source_as_before()
    {
        // [SCENARIO] #745 "archived records behave as today": a record read returns an archived (discarded) record while
        // its state row exists, so citing it is accepted, as it was; the read never runs.
        var world = Given(
            (CompanyA, new SaveSourceThing(Id(), "X-1", "First")),
            (CompanyA, new ArchiveSourceThing(Id(), "X-1")));

        var (provenance, errors) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, "X-1"));

        Assert.Empty(errors);
        Assert.Equal([new SourceReference(SourceProbeModule.Entity, "X-1")], provenance?.Sources);
        Assert.Equal(0, world.Toy.ReadCalls);
    }

    [Fact]
    public async Task A_record_type_with_its_own_locate_is_checked_through_it()
    {
        // [SCENARIO] #745: probe-alias keys records by the upper-cased code; "a-1" is found through the type's declared
        // Locate (as its read would find it), "a-2" is refused; the read never runs. The envelope goes through the
        // registry, it does not build the key form itself.
        var world = Given((CompanyA, new SaveSourceAlias(Id(), "A-1", "Alias")));

        var (found, foundErrors) = await ReadAsync(world, CompanyA, (SourceProbeModule.AliasEntity, "a-1"));
        var (_, missingErrors) = await ReadAsync(world, CompanyA, (SourceProbeModule.AliasEntity, "a-2"));

        Assert.Empty(foundErrors);
        Assert.Equal([new SourceReference(SourceProbeModule.AliasEntity, "a-1")], found?.Sources);
        Assert.Equal(("provenance.unknown-source", "provenance.sources[0].id"), (Assert.Single(missingErrors).Code, Assert.Single(missingErrors).Field));
        Assert.True(world.Toy.AliasLocateCalls >= 2, "Both citations are checked through the declared Locate.");
        Assert.Equal(0, world.Toy.ReadCalls);
    }

    [Fact]
    public async Task Each_source_is_checked_and_only_the_missing_one_is_refused_at_its_index()
    {
        // [SCENARIO] #745 / PV9 with several sources: X-1 exists, X-404 does not, Y-1 exists. One error, on sources[1].id.
        var world = Given(
            (CompanyA, new SaveSourceThing(Id(), "X-1", "First")),
            (CompanyA, new SaveSourceThing(Id(), "Y-1", "Second")));

        var (provenance, errors) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, "X-1"), (SourceProbeModule.Entity, "X-404"), (SourceProbeModule.Entity, "Y-1"));

        Assert.Null(provenance);
        var error = Assert.Single(errors);
        Assert.Equal(("provenance.unknown-source", "provenance.sources[1].id"), (error.Code, error.Field));
        Assert.Equal(0, world.Toy.ReadCalls);
    }

    [Fact]
    public async Task A_guid_shaped_free_form_id_cited_in_upper_case_is_refused_as_its_read_finds_nothing()
    {
        // [SCENARIO] #745 review M1: probe-thing keys ids as sent and does not say GuidIds (like planning-proposal-set). A
        // record saved under a lower-case GUID is a source by that id; the upper-case spelling names no record (the read
        // finds none), so it is refused as before: the probe does not normalise GUIDs for such a type.
        var lower = Guid.NewGuid().ToString("D");
        var world = Given((CompanyA, new SaveSourceThing(Id(), lower, "Free-form")));

        var (accepted, acceptedErrors) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, lower));
        var (refused, refusedErrors) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, lower.ToUpperInvariant()));

        Assert.Empty(acceptedErrors);
        Assert.NotNull(accepted);
        Assert.Null(refused);
        var error = Assert.Single(refusedErrors);
        Assert.Equal(("provenance.unknown-source", "provenance.sources[0].id"), (error.Code, error.Field));
        Assert.Equal(0, world.Toy.ReadCalls);
    }

    [Fact]
    public async Task A_number_with_reserved_characters_is_found_by_the_number_as_its_read_finds_it()
    {
        // [SCENARIO] #745: the stream key holds the number escaped; the source names the number itself.
        const string number = "T/2026 1%";
        var world = Given((CompanyA, new SaveSourceThing(Id(), number, "Reserved characters")));

        var (provenance, errors) = await ReadAsync(world, CompanyA, (SourceProbeModule.Entity, number));

        Assert.Empty(errors);
        Assert.Equal([new SourceReference(SourceProbeModule.Entity, number)], provenance?.Sources);
        Assert.Equal(0, world.Toy.ReadCalls);
    }
}

// ---- the toy record module ------------------------------------------------------------------------------

[ContractName("source-probe.save")]
public sealed record SaveSourceThing(Guid CommandId, string Id, string Name) : Command(CommandId);

[ContractName("source-probe.archive")]
public sealed record ArchiveSourceThing(Guid CommandId, string Id) : Command(CommandId);

[ContractName("source-probe.save-alias")]
public sealed record SaveSourceAlias(Guid CommandId, string Code, string Name) : Command(CommandId);

[ContractName("source-probe.saved")]
public sealed record SourceThingSaved(string Id, string Name) : Event;

[ContractName("source-probe.archived")]
public sealed record SourceThingArchived(string Id) : Event;

[ContractName("source-probe.alias-saved")]
public sealed record SourceAliasSaved(string Code, string Name) : Event;

public sealed record SourceThing(string Id, string Name, bool Archived);

public sealed record SourceAlias(string Code, string Name);

public sealed record SourceThingView(string Id, string Name, bool Archived);

public sealed record SourceAliasView(string Code, string Name);

/// <summary>
/// #745's toy records for the provenance check: "probe-thing" ids are the stream key form
/// (<c>{company}:{id escaped}</c>); "probe-alias" keys by the upper-cased code and declares its own Locate. Both reads
/// count their calls and throw while <see cref="ReadThrows"/> is true (the default).
/// </summary>
public sealed class SourceProbeModule : IModule
{
    public const string Category = "source-probe.thing";

    public const string AliasCategory = "source-probe.alias";

    public const string Entity = "probe-thing";

    public const string AliasEntity = "probe-alias";

    private int _reads;

    private int _locates;

    public string Name => "source-probe";

    public int ReadCalls => Volatile.Read(ref _reads);

    public int AliasLocateCalls => Volatile.Read(ref _locates);

    public bool ReadThrows { get; set; } = true;

    public static StreamId Thing(CompanyId company, string id) => StreamId.For(Category, company.Value.ToString("D") + ":" + Uri.EscapeDataString(id));

    public static StreamId Alias(CompanyId company, string code) => StreamId.For(AliasCategory, company.Value.ToString("D") + ":" + code.ToUpperInvariant());

    public void Register(IModuleBuilder builder) => builder
        .Event<SourceThingSaved>()
        .Event<SourceThingArchived>()
        .Event<SourceAliasSaved>()
        .Projection<SourceThing>(Category, (state, e) => e switch
        {
            SourceThingSaved s => new SourceThing(s.Id, s.Name, state?.Archived ?? false),
            SourceThingArchived => state is null ? null : state with { Archived = true },
            _ => state,
        })
        .Projection<SourceAlias>(AliasCategory, (state, e) => e is SourceAliasSaved s ? new SourceAlias(s.Code.ToUpperInvariant(), s.Name) : state)
        .Handle<SaveSourceThing>((c, reads) => Decision.Emit(Thing(reads.Context.Company, c.Id), new SourceThingSaved(c.Id, c.Name)))
        .Handle<ArchiveSourceThing>((c, reads) => Decision.Emit(Thing(reads.Context.Company, c.Id), new SourceThingArchived(c.Id)))
        .Handle<SaveSourceAlias>((c, reads) => Decision.Emit(Alias(reads.Context.Company, c.Code), new SourceAliasSaved(c.Code, c.Name)))
        .RecordRead(RecordReadDefinition.For<SourceThingView>(Entity, Category, ReadThingAsync) with { TitleField = "name" })
        .RecordRead(RecordReadDefinition.For<SourceAliasView>(AliasEntity, AliasCategory, ReadAliasAsync) with { TitleField = "name", Locate = LocateAliasAsync });

    private async Task<RecordSnapshot?> ReadThingAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        Ran();
        var stream = Thing(scope.Company, id);
        return await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: SourceThing thing } row
            ? new RecordSnapshot(stream, row.Version, new SourceThingView(thing.Id, thing.Name, thing.Archived))
            : null;
    }

    private async Task<RecordSnapshot?> ReadAliasAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        Ran();
        var stream = Alias(scope.Company, id);
        return await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: SourceAlias alias } row
            ? new RecordSnapshot(stream, row.Version, new SourceAliasView(alias.Code, alias.Name))
            : null;
    }

    private async Task<StreamId?> LocateAliasAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _locates);
        var stream = Alias(scope.Company, id);
        return await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is not null ? stream : null;
    }

    private void Ran()
    {
        Interlocked.Increment(ref _reads);
        if (ReadThrows)
        {
            throw new InvalidOperationException("The full record read ran; a provenance source check must answer from the state row alone (#745).");
        }
    }
}
