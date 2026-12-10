using NewDay.Kernel;

namespace NewDay.Host.Identity;

/// <summary>A row of the people list: a member (active or revoked) or a pending invitation (spec I31).</summary>
/// <param name="Id">The person id, or the invitation id for an invitee.</param>
/// <param name="Name">The display name; for an invitee the invited name, else the email.</param>
/// <param name="Email">The email.</param>
/// <param name="Status"><c>active</c>, <c>revoked</c> or <c>invited</c>.</param>
/// <param name="Roles">The role names, joined by ", ".</param>
[Label("en", "People")]
[Label("et", "Inimesed")]
public sealed record PersonRow(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable, Sortable(SortOrder.Ascending)] string Name,
    [Label("en", "Email"), Label("et", "E-post"), Searchable, Sortable] string Email,
    [Label("en", "Status"), Label("et", "Olek"), Filter,
     Option("active", "en", "Active"), Option("active", "et", "Aktiivne"),
     Option("invited", "en", "Invited"), Option("invited", "et", "Kutsutud"),
     Option("revoked", "en", "Revoked"), Option("revoked", "et", "Eemaldatud")] string Status,
    [Label("en", "Roles"), Label("et", "Rollid")] string Roles);

/// <summary>The identity module's reads: the people list and its grid view.</summary>
internal static class IdentityReads
{
    private const int MaxRows = 10_000;

    /// <summary>The people grid: members and pending invitations.</summary>
    internal const string PeopleView = """
        {
          "id": "identity.people",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Inimesed", "en": "People" },
          "query": "identity.people",
          "section": { "id": "setup", "title": { "en": "Setup", "et": "Seadistus" }, "order": 90 },
          "navOrder": 90,
          "scope": "identity.admin",
          "columns": [
            { "field": "name" },
            { "field": "email" },
            { "field": "status" },
            { "field": "roles" }
          ],
          "filters": [
            { "field": "status" }
          ]
        }
        """;

    public static void Register(IModuleBuilder builder) =>
        builder
            .Query(QueryDefinition.For<PersonRow>(IdentityReadNames.People, "person", PeopleAsync))
            .Lookup(new LookupDefinition(KernelSlots.PersonLookup, PersonLookupAsync))
            .View(PeopleView);

    /// <summary>
    /// The person picker (<see cref="KernelSlots.PersonLookup"/>): the active members of the tenant with a role in the
    /// scope's company, id = the person id (an actor id), label = the display name, detail = the email. Another tenant's
    /// records stay out, as on the people list.
    /// </summary>
    private static async Task<IReadOnlyList<LookupOption>> PersonLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken)
    {
        var foreign = (await scope.AllStatesAsync(IdentityHandlers.OwnerCategory, "", MaxRows * 4, cancellationToken).ConfigureAwait(false))
            .Where(r => r.State is RecordOwnerState owner && owner.Tenant != scope.Tenant.Value)
            .Select(r => r.Stream.Key)
            .ToHashSet(StringComparer.Ordinal);
        var options = (await scope.AllStatesAsync(IdentityStreams.MembershipCategory, "", MaxRows, cancellationToken).ConfigureAwait(false))
            .Where(r => !foreign.Contains(r.Stream.Category + ":" + r.Stream.Key))
            .Select(r => r.State)
            .OfType<MembershipState>()
            .Where(m => m.Status == MemberStatus.Active && IdentityCompanyMembers.Covers(m, scope.Company.Value))
            .OrderBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(m => m.PersonId)
            .Select(m => new LookupOption(m.PersonId.ToString("D"), m.DisplayName, m.Email));
        return LookupDefinition.Match(options, text, limit);
    }

    /// <summary>
    /// Every member and pending invitation of the tenant. Identity records are tenant-level, so the request's
    /// company only gates who may read the list (any member with a role in it, spec open question 10).
    /// </summary>
    private static async Task<QueryPage> PeopleAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        // Another tenant's records in the same kernel database stay out (re-review of PR #261, major 2); a record
        // without an owner predates ownership and is this tenant's.
        var foreign = (await scope.AllStatesAsync(IdentityHandlers.OwnerCategory, "", MaxRows * 4, cancellationToken).ConfigureAwait(false))
            .Where(r => r.State is RecordOwnerState owner && owner.Tenant != scope.Tenant.Value)
            .Select(r => r.Stream.Key)
            .ToHashSet(StringComparer.Ordinal);
        bool Ours(StateRow row) => !foreign.Contains(row.Stream.Category + ":" + row.Stream.Key);

        var members = (await scope.AllStatesAsync(IdentityStreams.MembershipCategory, "", MaxRows, cancellationToken).ConfigureAwait(false))
            .Where(Ours)
            .Select(r => r.State)
            .OfType<MembershipState>()
            .Select(m => new PersonRow(
                m.PersonId.ToString("D"),
                m.DisplayName,
                m.Email,
                m.Status == MemberStatus.Active ? "active" : "revoked",
                RolesOf(m.Roles)));
        var invitees = (await scope.AllStatesAsync(IdentityStreams.InvitationCategory, "", MaxRows, cancellationToken).ConfigureAwait(false))
            .Where(Ours)
            .Select(r => r.State)
            .OfType<InvitationState>()
            .Where(i => i.Status == InvitationStatus.Pending)
            .Select(i => new PersonRow(i.InvitationId.ToString("D"), i.DisplayName ?? i.Email, i.Email, "invited", RolesOf(i.Roles)));
        // By name unless sorted, ties by id; searched (name, e-mail), filtered by status and paged in memory
        // (docs/specs/list-usability-2.md LV39).
        return ListPaging.Page(scope, members.Concat(invitees), request);
    }

    private static string RolesOf(IEnumerable<RoleGrant> roles) => string.Join(", ", roles.Select(r => r.Role));
}
