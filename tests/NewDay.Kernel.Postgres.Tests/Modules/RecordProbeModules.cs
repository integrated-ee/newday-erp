namespace NewDay.Kernel.Postgres.Tests;

// #745: a toy record type whose full read is expensive (here: it counts its calls and, by default, throws), so a test
// can prove that an existence check (a provenance source, the activity log's record filter) answers from the state row
// alone. "probe-thing" keeps its ids in the stream key form ({company}:{id escaped as a URI data string}), as the real
// document and master-data records do; "probe-alias" keys its records by the upper-cased code, so its ids are not the
// key form and it declares its own RecordReadDefinition.Locate. "probe-free" keys free-form (GUID-shaped) ids as sent;
// "probe-guid" keys a GUID in "D" format, takes any spelling of it and says so with GuidIds (#745 review M1).

[ContractName("probe-toy.save")]
public sealed record SaveProbeThing(Guid CommandId, string Id, string Name) : Command(CommandId);

[ContractName("probe-toy.archive")]
public sealed record ArchiveProbeThing(Guid CommandId, string Id) : Command(CommandId);

[ContractName("probe-toy.save-alias")]
public sealed record SaveProbeAlias(Guid CommandId, string Code, string Name) : Command(CommandId);

/// <summary>#745 review M1: a record whose id is free-form text keyed as sent, here GUID-shaped (like a proposal set's).</summary>
[ContractName("probe-toy.save-free")]
public sealed record SaveProbeFree(Guid CommandId, string Id, string Name) : Command(CommandId);

/// <summary>#745 review M1: a record keyed by a GUID whose read takes any spelling of it (like a customer).</summary>
[ContractName("probe-toy.save-guid")]
public sealed record SaveProbeGuid(Guid CommandId, Guid Id, string Name) : Command(CommandId);

[ContractName("probe-toy.free-saved")]
public sealed record ProbeFreeSaved(string Id, string Name) : Event;

[ContractName("probe-toy.guid-saved")]
public sealed record ProbeGuidSaved(Guid Id, string Name) : Event;

public sealed record ProbeFree(string Id, string Name);

public sealed record ProbeGuid(Guid Id, string Name);

public sealed record ProbeFreeView(string Id, string Name);

public sealed record ProbeGuidView(Guid Id, string Name);

[ContractName("probe-toy.saved")]
public sealed record ProbeThingSaved(string Id, string Name) : Event;

[ContractName("probe-toy.archived")]
public sealed record ProbeThingArchived(string Id) : Event;

[ContractName("probe-toy.alias-saved")]
public sealed record ProbeAliasSaved(string Code, string Name) : Event;

public sealed record ProbeThing(string Id, string Name, bool Archived);

public sealed record ProbeAlias(string Code, string Name);

public sealed record ProbeThingView(string Id, string Name, bool Archived);

public sealed record ProbeAliasView(string Code, string Name);

/// <summary>
/// The toy record module of #745. <see cref="ReadCalls"/> counts the record reads' calls; while <see cref="ReadThrows"/>
/// is true (the default) a read throws, so any full read a probe makes fails the test. With it false the reads answer
/// as the real ones do (a record with a state row is found, archived or not) and serve as the oracle the probe must agree
/// with.
/// </summary>
public sealed class ProbeToyModule : IModule
{
    public const string Category = "probe-toy.thing";

    public const string AliasCategory = "probe-toy.alias";

    public const string Entity = "probe-thing";

    public const string AliasEntity = "probe-alias";

    public const string FreeCategory = "probe-toy.free";

    public const string GuidCategory = "probe-toy.guid";

    public const string FreeEntity = "probe-free";

    public const string GuidEntity = "probe-guid";

    public const string NotFound = "probe-toy.not-found";

    private int _reads;

    private int _locates;

    public string Name => "probe-toy";

    /// <summary>Calls of either record read since the module was built.</summary>
    public int ReadCalls => Volatile.Read(ref _reads);

    /// <summary>Calls of the alias record's declared <see cref="RecordReadDefinition.Locate"/>.</summary>
    public int AliasLocateCalls => Volatile.Read(ref _locates);

    /// <summary>True: a record read throws (the default). False: it answers like a real read (the oracle).</summary>
    public bool ReadThrows { get; set; } = true;

    public static StreamId Thing(CompanyId company, string id) => StreamId.For(Category, company.Value.ToString("D") + ":" + Uri.EscapeDataString(id));

    public static StreamId Alias(CompanyId company, string code) => StreamId.For(AliasCategory, company.Value.ToString("D") + ":" + code.ToUpperInvariant());

    /// <summary>A free-form record: the id as sent, never normalised.</summary>
    public static StreamId Free(CompanyId company, string id) => StreamId.For(FreeCategory, company.Value.ToString("D") + ":" + id);

    /// <summary>A GUID record: the GUID in "D" format.</summary>
    public static StreamId GuidRecord(CompanyId company, Guid id) => StreamId.For(GuidCategory, company.Value.ToString("D") + ":" + id.ToString("D"));

    public void Register(IModuleBuilder builder) => builder
        .Event<ProbeThingSaved>()
        .Event<ProbeThingArchived>()
        .Event<ProbeAliasSaved>()
        .Event<ProbeFreeSaved>()
        .Event<ProbeGuidSaved>()
        .Projection<ProbeFree>(FreeCategory, (state, e) => e is ProbeFreeSaved s ? new ProbeFree(s.Id, s.Name) : state)
        .Projection<ProbeGuid>(GuidCategory, (state, e) => e is ProbeGuidSaved s ? new ProbeGuid(s.Id, s.Name) : state)
        .Handle<SaveProbeFree>((c, reads) => Decision.Emit(Free(reads.Context.Company, c.Id), new ProbeFreeSaved(c.Id, c.Name)))
        .Handle<SaveProbeGuid>((c, reads) => Decision.Emit(GuidRecord(reads.Context.Company, c.Id), new ProbeGuidSaved(c.Id, c.Name)))
        .RecordRead(RecordReadDefinition.For<ProbeFreeView>(FreeEntity, FreeCategory, ReadFreeAsync) with { TitleField = "name" })
        .RecordRead(RecordReadDefinition.For<ProbeGuidView>(GuidEntity, GuidCategory, ReadGuidAsync) with { TitleField = "name", GuidIds = true })
        .Projection<ProbeThing>(Category, (state, e) => e switch
        {
            ProbeThingSaved s => new ProbeThing(s.Id, s.Name, state?.Archived ?? false),
            ProbeThingArchived => state is null ? null : state with { Archived = true },
            _ => state,
        })
        .Projection<ProbeAlias>(AliasCategory, (state, e) => e is ProbeAliasSaved s ? new ProbeAlias(s.Code.ToUpperInvariant(), s.Name) : state)
        .Handle<SaveProbeThing>((c, reads) => Decision.Emit(Thing(reads.Context.Company, c.Id), new ProbeThingSaved(c.Id, c.Name)))
        .Handle<ArchiveProbeThing>((c, reads) => reads.Get<ProbeThing>(Thing(reads.Context.Company, c.Id)) is null
            ? Decision.Refuse(new TypedError(NotFound, $"Thing {c.Id} does not exist.", "id", "thing-exists"))
            : Decision.Emit(Thing(reads.Context.Company, c.Id), new ProbeThingArchived(c.Id)))
        .Handle<SaveProbeAlias>((c, reads) => Decision.Emit(Alias(reads.Context.Company, c.Code), new ProbeAliasSaved(c.Code, c.Name)))
        .RecordRead(RecordReadDefinition.For<ProbeThingView>(Entity, Category, ReadThingAsync) with { TitleField = "name" })
        .RecordRead(RecordReadDefinition.For<ProbeAliasView>(AliasEntity, AliasCategory, ReadAliasAsync) with { TitleField = "name", Locate = LocateAliasAsync });

    private async Task<RecordSnapshot?> ReadThingAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        Ran();
        var stream = Thing(scope.Company, id);
        return await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: ProbeThing thing } row
            ? new RecordSnapshot(stream, row.Version, new ProbeThingView(thing.Id, thing.Name, thing.Archived))
            : null;
    }

    private async Task<RecordSnapshot?> ReadAliasAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        Ran();
        var stream = Alias(scope.Company, id);
        return await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: ProbeAlias alias } row
            ? new RecordSnapshot(stream, row.Version, new ProbeAliasView(alias.Code, alias.Name))
            : null;
    }

    private async Task<RecordSnapshot?> ReadFreeAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        Ran();
        if (string.IsNullOrWhiteSpace(id) || id.Contains('/', StringComparison.Ordinal))
        {
            return null;
        }

        var stream = Free(scope.Company, id);
        return await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: ProbeFree free } row
            ? new RecordSnapshot(stream, row.Version, new ProbeFreeView(free.Id, free.Name))
            : null;
    }

    private async Task<RecordSnapshot?> ReadGuidAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        Ran();
        if (!Guid.TryParse(id, out var guid))
        {
            return null;
        }

        var stream = GuidRecord(scope.Company, guid);
        return await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: ProbeGuid record } row
            ? new RecordSnapshot(stream, row.Version, new ProbeGuidView(record.Id, record.Name))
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
            throw new InvalidOperationException("The full record read ran; an existence check must answer from the state row alone (#745).");
        }
    }
}
