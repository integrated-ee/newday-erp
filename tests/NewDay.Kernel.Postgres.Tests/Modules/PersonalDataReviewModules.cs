namespace NewDay.Kernel.Postgres.Tests;

// Toy types for the personal-data scenarios added after the code review of #51 (spec personal-data PD57, PD58): a record
// whose personal text belongs to an optional subject (a Guid? subject member), like a project entry whose resource is
// optional (ProjectEntryState.ResourceName).

/// <summary>A visit: the visitor may be a registered person (then the name is that person's data) or nobody known.</summary>
public sealed record PdVisit(
    Guid VisitId,
    Guid? PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? VisitorName,
    string Segment);

/// <summary>Records a visit, by a person or by nobody known.</summary>
[ContractName("pd-visit.record")]
public sealed record RecordVisit(
    Guid CommandId,
    Guid VisitId,
    Guid? PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string? VisitorName) : Command(CommandId);

/// <summary>The visits toy module; install it next to <see cref="PdModule"/> (which knows the people).</summary>
public sealed class PdVisitModule : IModule
{
    public const string VisitCategory = "pd-visit.visit";

    public string Name => "pd-visit";

    public static StreamId Visit(Guid id) => StreamId.For(VisitCategory, id);

    public void Register(IModuleBuilder builder) =>
        builder
            .Record<PdVisit>(VisitCategory)
            .Handle<RecordVisit>((c, _) => Decision.Save(Visit(c.VisitId), new PdVisit(c.VisitId, c.PersonId, c.VisitorName, PdData.Segment)));
}
