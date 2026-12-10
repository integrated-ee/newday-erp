using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Host.Tests.Identity;

/// <summary>Givens shared by the identity module's scenario and property tests (docs/specs/slice-2/identity.md).</summary>
internal static class IdentityGivens
{
    /// <summary>Identity commands are tenant-level: they run with an empty company id (ADR 0003 item 6).</summary>
    public static readonly CommandContext Tenant = TestContexts.Default with { Company = new CompanyId(Guid.Empty) };

    public static readonly Guid C1 = new("00000000-0000-4000-8000-0000000000c1");
    public static readonly Guid C2 = new("00000000-0000-4000-8000-0000000000c2");

    /// <summary>Mari's invitation (spec I6).</summary>
    public static readonly Guid I = new("00000000-0000-4000-8000-00000000a001");

    /// <summary>Mari's person id once she accepted (spec I13).</summary>
    public static readonly Guid P = new("00000000-0000-4000-8000-00000000b001");

    /// <summary>Another person.</summary>
    public static readonly Guid Q = new("00000000-0000-4000-8000-00000000b002");

    public const string MariEmail = "mari.maasikas@example.com";

    /// <summary>An Entra issuer: it names the Entra tenant (tid).</summary>
    public const string EntraIssuer = "https://login.microsoftonline.com/5b1f0f0e-1111-4c4c-9d9d-0123456789ab/v2.0";

    /// <summary>Mari's Entra object id (oid): the immutable subject.</summary>
    public const string MariOid = "8e0c2f6e-2222-4a4a-8b8b-0123456789ab";

    public static readonly LinkedIdentity MariIdentity = new(EntraIssuer, MariOid);

    public static readonly DateOnly Nov10 = new(2026, 11, 10);
    public static readonly DateOnly Nov13 = new(2026, 11, 13);

    public static Guid NewId() => Guid.NewGuid();

    /// <summary>Permission sets Everything [*] and Bookkeeping [customer.*, sales.*]; roles Admin [Everything] and Accountant [Bookkeeping].</summary>
    public static Command[] RolesAndSets() =>
    [
        new DefinePermissionSet(NewId(), "Everything", ["*"]),
        new DefinePermissionSet(NewId(), "Bookkeeping", ["customer.*", "sales.*"]),
        new DefineRole(NewId(), "Admin", ["Everything"]),
        new DefineRole(NewId(), "Accountant", ["Bookkeeping"]),
    ];

    /// <summary>Spec I6: Mari invited as Accountant for C1, expiring 13 Nov.</summary>
    public static InvitePerson InviteMari(Guid? invitation = null, string email = "  Mari.Maasikas@Example.COM ", IReadOnlyList<RoleGrant>? roles = null, string? displayName = "Mari Maasikas", string? linkKeyHash = null, DateOnly? expiresOn = null) =>
        new(NewId(), invitation ?? I, email, expiresOn ?? Nov13, roles ?? [new RoleGrant("Accountant", [C1])], displayName, linkKeyHash);

    /// <summary>Spec I13: Mari accepts invitation <paramref name="invitation"/> with her verified Entra email.</summary>
    public static AcceptInvitation AcceptMari(Guid? invitation = null, Guid? person = null, string email = "Mari.Maasikas@example.com", bool verified = true, DateOnly? on = null, string? displayName = "Mari M", string? linkKey = null, LinkedIdentity? identity = null) =>
        new(NewId(), invitation ?? I, person ?? P, (identity ?? MariIdentity).Issuer, (identity ?? MariIdentity).Subject, email, verified, on ?? Nov10, displayName, linkKey);

    /// <summary>A scenario of the identity module in the tenant context, with roles and sets defined and <paramref name="more"/> executed.</summary>
    public static Scenario With(params Command[] more) =>
        Scenario.For(new IdentityModule()).As(Tenant).GivenExecuted([.. RolesAndSets(), .. more]);

    /// <summary>The invite link key hash: base64url without padding of SHA-256 over the key's UTF-8 bytes (spec, section 3).</summary>
    public static string LinkKeyHash(string key) =>
        Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>How many versions a record has.</summary>
    public static int Versions(ScenarioResult result, StreamId record) => result.Kernel.RecordVersions.Count(v => v.Record == record);

    /// <summary>Mari's invitation I as invited in I6 (no acceptance yet).</summary>
    public static InvitationState MariInvitation(InvitationStatus status = InvitationStatus.Pending) =>
        new(I, MariEmail, "Mari Maasikas", Nov13, [new RoleGrant("Accountant", [C1])], status, null);
}
