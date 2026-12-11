using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Projects;

/// <summary>
/// Creates a resource (spec services J6–J7): a person who records time, with a calendar for capacity, an optional link
/// to the person's sign-in, and a unit cost and unit price (base currency, up to 6 decimals) that apply on every day
/// until a dated price (<see cref="SetResourcePrice"/>) takes over. A versioned record (<see cref="ProjectStreams.Resource"/>).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ResourceId">The new resource's id; not empty.</param>
/// <param name="Name">The name, e.g. the person's name; required.</param>
/// <param name="UnitCost">The cost of one hour.</param>
/// <param name="UnitPrice">The sales price of one hour.</param>
/// <param name="CalendarCode">The working calendar; must exist.</param>
/// <param name="UserId">The sign-in user who is this resource, or null.</param>
/// <param name="RoleCode">The resource's role, or null; must exist (spec invoice-line-person-names decision 5).</param>
/// <param name="PostingGroup">The resource's posting group, or null; must exist (spec posting-groups-setup PG10).</param>
[ContractName("resource.create")]
[ConsequenceClass(ConsequenceClass.Price)]
[Keywords("en", "new resource")]
[Keywords("et", "uus ressurss")]
[Label("en", "Create resource")]
[Label("et", "Loo ressurss")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateResource(
    Guid CommandId,
    [Label("en", "Resource"), Label("et", "Ressurss"), NewId] Guid ResourceId,
    [PersonalData("resource", nameof(ResourceId))] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6), Money] decimal UnitCost,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6), Money] decimal UnitPrice,
    [Label("en", "Calendar"), Label("et", "Kalender"), Reference(FinanceReadNames.Calendar)] string CalendarCode,
    [Label("en", "User"), Label("et", "Kasutaja")] string? UserId = null,
    [Label("en", "Role"), Label("et", "Roll"), Reference(ProjectReadNames.ResourceRole)] string? RoleCode = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp"), Reference(FinanceReadNames.ResourcePostingGroup)] string? PostingGroup = null) : Command(CommandId);

/// <summary>
/// Changes a resource (spec services J9). Left out (or null) keeps a member, except <paramref name="UserId"/>, which an
/// explicit null clears. Prices change with <see cref="SetResourcePrice"/>. An update that changes nothing saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ResourceId">The resource.</param>
/// <param name="Name">The new name; null keeps it.</param>
/// <param name="CalendarCode">The new calendar; null keeps it.</param>
/// <param name="UserId">Left out keeps the user; null clears it.</param>
/// <param name="Blocked">True blocks new entries; null keeps it.</param>
/// <param name="ExpectedVersion">The version the caller looked at; null skips the check.</param>
/// <param name="RoleCode">The new role: left out keeps it, an explicit null clears it; must exist.</param>
/// <param name="PostingGroup">The new resource posting group: left out keeps it, an explicit null clears it; must exist.</param>
[ContractName("resource.update")]
[Label("en", "Change resource")]
[Label("et", "Muuda ressurssi")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateResource(
    Guid CommandId,
    [Label("en", "Resource"), Label("et", "Ressurss"), Reference(ProjectReadNames.Resource)] Guid ResourceId,
    [PersonalData("resource", nameof(ResourceId))] [Label("en", "Name"), Label("et", "Nimi")] string? Name = null,
    [Label("en", "Calendar"), Label("et", "Kalender"), Reference(FinanceReadNames.Calendar)] string? CalendarCode = null,
    [Label("en", "User"), Label("et", "Kasutaja")] Optional<string?>? UserId = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool? Blocked = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null,
    [Label("en", "Role"), Label("et", "Roll"), Reference(ProjectReadNames.ResourceRole)] Optional<string?>? RoleCode = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp"), Reference(FinanceReadNames.ResourcePostingGroup)] Optional<string?>? PostingGroup = null) : Command(CommandId);

/// <summary>
/// Sets a resource's unit cost and unit price from a date on (spec services J8): adds a dated price row, or replaces the
/// row of that date. Entries take the row with the latest valid-from on or before their date, else the creation row.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ResourceId">The resource.</param>
/// <param name="ValidFrom">The first day the prices apply.</param>
/// <param name="UnitCost">The cost of one hour.</param>
/// <param name="UnitPrice">The sales price of one hour.</param>
[ContractName("resource.set-price")]
[ConsequenceClass(ConsequenceClass.Price)]
[Label("en", "Set resource price")]
[Label("et", "Määra ressursi hind")]
public sealed record SetResourcePrice(
    Guid CommandId,
    [Label("en", "Resource"), Label("et", "Ressurss"), Reference(ProjectReadNames.Resource)] Guid ResourceId,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6), Money] decimal UnitCost,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6), Money] decimal UnitPrice) : Command(CommandId);

/// <summary>One row of a resource's price list.</summary>
/// <param name="ValidFrom">The first day it applies; null for the creation row, which applies before every dated row.</param>
/// <param name="UnitCost">The cost of one hour.</param>
/// <param name="UnitPrice">The sales price of one hour.</param>
public sealed record ResourcePrice(DateOnly? ValidFrom, decimal UnitCost, decimal UnitPrice);

/// <summary>A resource (record <see cref="ProjectStreams.Resource"/>).</summary>
/// <param name="ResourceId">The id.</param>
/// <param name="Name">The name.</param>
/// <param name="CalendarCode">The working calendar.</param>
/// <param name="UserId">The sign-in user, or null.</param>
/// <param name="Blocked">True when no new entries are accepted.</param>
/// <param name="Prices">The creation row first, then the dated rows in date order.</param>
/// <param name="Version">The record version, from 1.</param>
/// <param name="RoleCode">The resource's role (spec invoice-line-person-names decision 5), or null.</param>
/// <param name="PostingGroup">The resource's posting group (spec posting-groups-setup PG10), or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ResourceState(
    Guid ResourceId,
    [PersonalData("resource", nameof(ResourceId))] string Name,
    string CalendarCode,
    string? UserId,
    bool Blocked,
    IReadOnlyList<ResourcePrice> Prices,
    long Version,
    string? RoleCode = null,
    string? PostingGroup = null);
