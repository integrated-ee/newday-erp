using Microsoft.EntityFrameworkCore;

namespace NewDay.Host.Identity;

/// <summary>
/// The identity store in PostgreSQL, schema <c>identity</c>: tenants, persons, memberships, permission
/// sets, roles, role assignments, agent principals and OAuth clients, plus OpenIddict's own tables
/// (applications, authorizations, tokens, scopes). It holds no business data. In Slice 1 the dev seed
/// writes these rows directly; membership and role changes become <c>identity.*</c> commands later (ADR 0003).
/// </summary>
/// <param name="options">The options.</param>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    /// <summary>The database schema.</summary>
    public const string Schema = "identity";

    /// <summary>Tenants.</summary>
    public DbSet<TenantRecord> Tenants => Set<TenantRecord>();

    /// <summary>Persons (one global identity each).</summary>
    public DbSet<PersonRecord> Persons => Set<PersonRecord>();

    /// <summary>A person's access to a tenant.</summary>
    public DbSet<MembershipRecord> Memberships => Set<MembershipRecord>();

    /// <summary>Permission sets: which commands they allow.</summary>
    public DbSet<PermissionSetRecord> PermissionSets => Set<PermissionSetRecord>();

    /// <summary>Roles: named bundles of permission sets.</summary>
    public DbSet<RoleRecord> Roles => Set<RoleRecord>();

    /// <summary>Role assignments: principal, role, companies, validity.</summary>
    public DbSet<RoleAssignmentRecord> RoleAssignments => Set<RoleAssignmentRecord>();

    /// <summary>Agent principals: an agent client acting for one owner.</summary>
    public DbSet<AgentPrincipalRecord> AgentPrincipals => Set<AgentPrincipalRecord>();

    /// <summary>What kind of principal an OAuth client signs in as.</summary>
    public DbSet<ClientRecord> Clients => Set<ClientRecord>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.UseOpenIddict();

        modelBuilder.Entity<TenantRecord>(e =>
        {
            e.ToTable("tenants");
            e.HasIndex(t => t.Slug).IsUnique();
        });
        modelBuilder.Entity<PersonRecord>(e =>
        {
            e.ToTable("persons");
            e.HasIndex(p => new { p.Issuer, p.Subject }).IsUnique();
        });
        modelBuilder.Entity<MembershipRecord>(e =>
        {
            e.ToTable("memberships");
            e.HasIndex(m => new { m.TenantId, m.PersonId }).IsUnique();
            e.Property(m => m.Status).HasConversion<string>();
        });
        modelBuilder.Entity<PermissionSetRecord>(e =>
        {
            e.ToTable("permission_sets");
            e.HasIndex(p => new { p.TenantId, p.Name }).IsUnique();
        });
        modelBuilder.Entity<RoleRecord>(e =>
        {
            e.ToTable("roles");
            e.HasIndex(r => new { r.TenantId, r.Name }).IsUnique();
        });
        modelBuilder.Entity<RoleAssignmentRecord>(e =>
        {
            e.ToTable("role_assignments");
            e.HasIndex(r => new { r.TenantId, r.PrincipalId });
        });
        modelBuilder.Entity<AgentPrincipalRecord>(e =>
        {
            e.ToTable("agent_principals");
            e.HasIndex(a => new { a.TenantId, a.ClientId, a.OwnerPersonId }).IsUnique();
        });
        modelBuilder.Entity<ClientRecord>(e =>
        {
            e.ToTable("clients");
            e.HasKey(c => c.ClientId);
            e.Property(c => c.Kind).HasConversion<string>();
        });
    }
}

/// <summary>A tenant: one customer contract.</summary>
public sealed class TenantRecord
{
    /// <summary>The tenant id.</summary>
    public Guid Id { get; set; }

    /// <summary>Unique slug, e.g. <c>dev</c>.</summary>
    public string Slug { get; set; } = "";

    /// <summary>Display name.</summary>
    public string Name { get; set; } = "";
}

/// <summary>A person: one human, keyed by issuer and the provider's immutable subject, never by email.</summary>
public sealed class PersonRecord
{
    /// <summary>The person id; the <c>sub</c> of their tokens.</summary>
    public Guid Id { get; set; }

    /// <summary>The identity provider (Entra later; <see cref="DevTenant.DevIssuer"/> for dev users).</summary>
    public string Issuer { get; set; } = "";

    /// <summary>The provider's immutable subject.</summary>
    public string Subject { get; set; } = "";

    /// <summary>Email, for display only.</summary>
    public string Email { get; set; } = "";

    /// <summary>Display name.</summary>
    public string DisplayName { get; set; } = "";
}

/// <summary>A person's access to one tenant.</summary>
public sealed class MembershipRecord
{
    /// <summary>The membership id.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The person.</summary>
    public Guid PersonId { get; set; }

    /// <summary>Status.</summary>
    public MembershipStatus Status { get; set; }

    /// <summary>First day of access.</summary>
    public DateOnly ValidFrom { get; set; }

    /// <summary>Last day of access, inclusive; null for open-ended.</summary>
    public DateOnly? ValidTo { get; set; }

    /// <summary>Who granted it.</summary>
    public string GrantedBy { get; set; } = "";
}

/// <summary>A permission set: the commands it allows, as <see cref="CommandPattern"/>s. Record conditions and field masks come later.</summary>
public sealed class PermissionSetRecord
{
    /// <summary>The id.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Unique name within the tenant.</summary>
    public string Name { get; set; } = "";

    /// <summary>Command patterns, e.g. <c>customer.*</c>.</summary>
    public List<string> Commands { get; set; } = [];

    /// <summary>Version, incremented on every change.</summary>
    public int Version { get; set; } = 1;
}

/// <summary>A role: a named bundle of permission sets, such as Accountant.</summary>
public sealed class RoleRecord
{
    /// <summary>The id.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Unique name within the tenant.</summary>
    public string Name { get; set; } = "";

    /// <summary>Names of the permission sets.</summary>
    public List<string> PermissionSets { get; set; } = [];
}

/// <summary>A role given to a principal (person, agent or service) for some or all companies.</summary>
public sealed class RoleAssignmentRecord
{
    /// <summary>The id.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The principal (person, agent or service principal id).</summary>
    public Guid PrincipalId { get; set; }

    /// <summary>The role's name.</summary>
    public string Role { get; set; } = "";

    /// <summary>The companies; null means every company of the tenant (needed for tenant-level commands).</summary>
    public List<Guid>? Companies { get; set; }

    /// <summary>First day.</summary>
    public DateOnly ValidFrom { get; set; }

    /// <summary>Last day, inclusive; null for open-ended.</summary>
    public DateOnly? ValidTo { get; set; }
}

/// <summary>
/// An agent principal: an agent client (e.g. an MCP client) acting for its owner. Its effective
/// permission is its own <see cref="Commands"/> intersected with the owner's current permissions.
/// </summary>
public sealed class AgentPrincipalRecord
{
    /// <summary>The id; the <c>sub</c> of its tokens.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The OAuth client.</summary>
    public string ClientId { get; set; } = "";

    /// <summary>The person who consented and owns it.</summary>
    public Guid OwnerPersonId { get; set; }

    /// <summary>Display name.</summary>
    public string DisplayName { get; set; } = "";

    /// <summary>The agent's own ceiling, as command patterns.</summary>
    public List<string> Commands { get; set; } = [];

    /// <summary>False when paused; a paused agent is refused everything.</summary>
    public bool Active { get; set; } = true;
}

/// <summary>What kind of principal an OAuth client's tokens represent.</summary>
public enum ClientKind
{
    /// <summary>A first-party app used by a person (the web app).</summary>
    Web,

    /// <summary>An agent client: each consenting person gets an agent principal.</summary>
    Agent,

    /// <summary>An integration with its own principal (client credentials).</summary>
    Service,
}

/// <summary>New Day's registration of an OAuth client (OpenIddict keeps the protocol settings).</summary>
public sealed class ClientRecord
{
    /// <summary>The OAuth client id.</summary>
    public string ClientId { get; set; } = "";

    /// <summary>The kind.</summary>
    public ClientKind Kind { get; set; }

    /// <summary>Display name.</summary>
    public string DisplayName { get; set; } = "";

    /// <summary>For a service client: its tenant.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>For a service client: its principal id (role assignments refer to it).</summary>
    public Guid? PrincipalId { get; set; }

    /// <summary>False when disabled.</summary>
    public bool Active { get; set; } = true;
}
