using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.DemoData;

/// <summary>
/// The principals the in-process targets act as (docs/specs/demo-data.md 1.4, 1.5). They are the dev identity seed's:
/// the owner and the accountant are its persons, the agent is the principal of the dev client <c>newday-demo-data</c>.
/// </summary>
public static class DemoActors
{
    /// <summary>The agent principal's fixed id; <c>DevTenant.DemoDataAgentId</c> once D1 part 2 adds it to the seed.</summary>
    public static Guid AgentId { get; } = new("0d000000-0000-4000-8000-0000000000b2");

    /// <summary>The owner: <c>new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person)</c>.</summary>
    public static Actor Owner { get; } = new(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person);

    /// <summary>The accountant: <c>new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person)</c>.</summary>
    public static Actor Accountant { get; } = new(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person);

    /// <summary>The agent: <c>new Actor(AgentId.ToString("D"), ActorKind.Agent)</c>; it acts on behalf of <see cref="Accountant"/>.</summary>
    public static Actor Agent { get; } = new(AgentId.ToString("D"), ActorKind.Agent);

    /// <summary>The actor of a role.</summary>
    internal static Actor Of(DemoActorRole role) => role switch
    {
        DemoActorRole.Owner => Owner,
        DemoActorRole.Accountant => Accountant,
        _ => Agent,
    };
}
