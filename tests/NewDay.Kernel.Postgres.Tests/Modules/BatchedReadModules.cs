namespace NewDay.Kernel.Postgres.Tests;

// Toy modules for #786 (the committed rows a plan folds are loaded together): a projection whose row key depends on a
// stream the command read, and rows holding personal texts that the folding event does not carry.

// ---- routes: the row key comes from a stream the command read -------------------------------------------------------

/// <summary>Points a route at a target; later shipments on the route count for that target.</summary>
[ContractName("toy-route.set")]
public sealed record SetRoute(Guid CommandId, string Route, string Target) : Command(CommandId);

/// <summary>Ships an amount on a route: reads the route and names its current target on the event.</summary>
[ContractName("toy-route.ship")]
public sealed record ShipOnRoute(Guid CommandId, string Source, string Route, decimal Amount) : Command(CommandId);

[ContractName("toy-route.was-set")]
public sealed record RouteWasSet(string Route, string Target) : Event;

[ContractName("toy-route.shipped")]
public sealed record ShippedOnRoute(string Source, string Target, decimal Amount) : Event;

/// <summary>Where a route points now.</summary>
public sealed record ToyRoute(string Target);

/// <summary>How many shipments a source made.</summary>
public sealed record ToyShipments(int Count);

/// <summary>What was shipped to a target (sync projection row <c>toy-route.total/{target}</c>).</summary>
public sealed record ToyTargetTotal(decimal Amount, int Shipments);

/// <summary>
/// Shipments fold into the row of the target their event names (a key from the event alone, not ADR 0045). The target
/// comes from the route's stream, so a changed route makes the same command key another row.
/// </summary>
public sealed class ToyRouteModule : IModule
{
    public const string TotalCategory = "toy-route.total";

    public string Name => "toy-route";

    public static StreamId Route(string route) => StreamId.For("toy-route.route", route);

    public static StreamId Shipments(string source) => StreamId.For("toy-route.shipments", source);

    public static StreamId Total(string target) => StreamId.For(TotalCategory, target);

    public void Register(IModuleBuilder builder) => builder
        .Event<RouteWasSet>()
        .Event<ShippedOnRoute>()
        .Projection<ToyRoute>("toy-route.route", (state, e) => e is RouteWasSet s ? new ToyRoute(s.Target) : state)
        .Projection<ToyShipments>("toy-route.shipments", (state, _) => new ToyShipments((state?.Count ?? 0) + 1))
        .SyncProjection<ShippedOnRoute, ToyTargetTotal>(
            TotalCategory,
            e => e.Target,
            (row, e) => new ToyTargetTotal((row?.Amount ?? 0m) + e.Amount, (row?.Shipments ?? 0) + 1))
        .Handle<SetRoute>((c, _) => Decision.Emit(Route(c.Route), new RouteWasSet(c.Route, c.Target)))
        .Handle<ShipOnRoute>((c, reads) => reads.Get<ToyRoute>(Route(c.Route)) is { } route
            ? Decision.Emit(Shipments(c.Source), new ShippedOnRoute(c.Source, route.Target, c.Amount))
            : Decision.Refuse(new TypedError("toy-route.no-route", "No such route.", "route", "route-exists")));
}

// ---- cards: rows that keep a personal text the folding event does not carry -----------------------------------------

/// <summary>Gives a person a card with their name.</summary>
[ContractName("pd-card.issue")]
public sealed record IssueCard(
    Guid CommandId,
    Guid PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string Name) : Command(CommandId);

/// <summary>Records that two people met; names them by id only.</summary>
[ContractName("pd-card.meet")]
public sealed record MeetPeople(Guid CommandId, Guid FirstId, Guid SecondId) : Command(CommandId);

/// <summary>Records that two people met, with their names.</summary>
[ContractName("pd-card.meet-named")]
public sealed record MeetPeopleNamed(
    Guid CommandId,
    Guid FirstId,
    [PersonalData(PdModule.PersonKind, nameof(FirstId))] string FirstName,
    Guid SecondId,
    [PersonalData(PdModule.PersonKind, nameof(SecondId))] string SecondName) : Command(CommandId);

[ContractName("pd-card.issued")]
public sealed record CardIssued(
    Guid PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string Name) : Event;

[ContractName("pd-card.met")]
public sealed record PeopleMet(Guid FirstId, Guid SecondId) : Event;

[ContractName("pd-card.met-named")]
public sealed record PeopleMetNamed(
    Guid FirstId,
    [PersonalData(PdModule.PersonKind, nameof(FirstId))] string FirstName,
    Guid SecondId,
    [PersonalData(PdModule.PersonKind, nameof(SecondId))] string SecondName) : Event;

public sealed record PdCardIssues(int Count);

public sealed record PdMeetings(int Count);

/// <summary>A person's card (sync projection row <c>pd-card.card/{person}</c>): a meeting only counts, so it writes back the name it read.</summary>
public sealed record PdCard(
    Guid PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string Name,
    int Meetings);

/// <summary>
/// Cards of people; install it next to <see cref="PdModule"/> (which knows the people). A meeting appends to one stream and
/// folds the cards of both people. Its event has no name, so the subjects' keys are needed only because the stored rows are
/// sealed; a row folded from a text that was not opened would keep that wrong text.
/// </summary>
public sealed class PdCardModule : IModule
{
    public const string CardCategory = "pd-card.card";

    public static readonly StreamId Meetings = StreamId.For("pd-card.meetings", "all");

    public string Name => "pd-card";

    public static StreamId Card(Guid person) => StreamId.For(CardCategory, person);

    public void Register(IModuleBuilder builder) => builder
        .Event<CardIssued>()
        .Event<PeopleMet>()
        .Event<PeopleMetNamed>()
        .Projection<PdCardIssues>("pd-card.issues", (state, _) => new PdCardIssues((state?.Count ?? 0) + 1))
        .Projection<PdMeetings>("pd-card.meetings", (state, _) => new PdMeetings((state?.Count ?? 0) + 1))
        .SyncProjectionByKeys<PdCard>(CardCategory, [typeof(CardIssued), typeof(PeopleMet), typeof(PeopleMetNamed)], (_, e) => Keys(e), Fold)
        .Handle<IssueCard>((c, _) => Decision.Emit(StreamId.For("pd-card.issues", c.PersonId), new CardIssued(c.PersonId, c.Name)))
        .Handle<MeetPeople>((c, _) => Decision.Emit(Meetings, new PeopleMet(c.FirstId, c.SecondId)))
        .Handle<MeetPeopleNamed>((c, _) => Decision.Emit(Meetings, new PeopleMetNamed(c.FirstId, c.FirstName, c.SecondId, c.SecondName)));

    private static IReadOnlyList<string> Keys(Event e) => e switch
    {
        CardIssued i => [i.PersonId.ToString("D")],
        PeopleMet m => [m.FirstId.ToString("D"), m.SecondId.ToString("D")],
        PeopleMetNamed m => [m.FirstId.ToString("D"), m.SecondId.ToString("D")],
        _ => [],
    };

    private static PdCard? Fold(string key, PdCard? row, Event e) => e is CardIssued i
        ? new PdCard(i.PersonId, i.Name, row?.Meetings ?? 0)
        : row is null ? null : row with { Meetings = row.Meetings + 1 };
}
