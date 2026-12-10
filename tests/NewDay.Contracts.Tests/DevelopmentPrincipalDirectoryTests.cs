using Microsoft.Extensions.Hosting;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// ADR 0009 item 1: without identity, the development stand-in of <see cref="IPrincipalDirectory"/> names the
/// development caller's person and agent - in Development and Testing only. Anywhere else it finds nobody, so a
/// server that forgot to install identity names no one rather than inventing people.
/// </summary>
public sealed class DevelopmentPrincipalDirectoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Caller DevPerson() => new(
        new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor(DevelopmentCallerContext.PersonId, ActorKind.Person)),
        new HashSet<string>(StringComparer.Ordinal));

    private static DevelopmentPrincipalDirectory StandIn(string environment) => new(new FakeHostEnvironment(environment));

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task The_development_person_is_a_person(string environment)
    {
        // [SCENARIO] ADR 0009 item 1: local runs show the dev caller by a name, so the web app's principal lookup
        // works without identity. Kind "person" is the actor kind history writes for it; a person acts for nobody.
        var person = await StandIn(environment).FindAsync(DevPerson(), DevelopmentCallerContext.PersonId, Ct);

        Assert.NotNull(person);
        Assert.Equal(DevelopmentCallerContext.PersonId, person.Id);
        Assert.Equal("person", person.Kind);
        Assert.False(string.IsNullOrWhiteSpace(person.Name), "The development person needs a display name.");
        Assert.Null(person.OnBehalfOf);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task The_development_agent_is_an_agent_acting_for_the_development_person(string environment)
    {
        // [SCENARIO] ADR 0009 item 1: the MCP caller of local runs is the dev agent acting for the dev person, so
        // the UI can read "Agent · ... for ...".
        var directory = StandIn(environment);
        var person = await directory.FindAsync(DevPerson(), DevelopmentCallerContext.PersonId, Ct);

        var agent = await directory.FindAsync(DevPerson(), DevelopmentCallerContext.AgentId, Ct);

        Assert.NotNull(agent);
        Assert.NotNull(person);
        Assert.Equal(DevelopmentCallerContext.AgentId, agent.Id);
        Assert.Equal("agent", agent.Kind);
        Assert.False(string.IsNullOrWhiteSpace(agent.Name), "The development agent needs a display name.");
        Assert.NotNull(agent.OnBehalfOf);
        Assert.Equal(DevelopmentCallerContext.PersonId, agent.OnBehalfOf.Id);
        Assert.Equal("person", agent.OnBehalfOf.Kind);
        Assert.Equal(person.Name, agent.OnBehalfOf.Name);
        Assert.Equal(person.Email, agent.OnBehalfOf.Email);
    }

    [Theory]
    [InlineData("someone-else")]
    [InlineData("00000000-0000-4000-8000-0000000000ff")]
    [InlineData("")]
    public async Task Any_other_id_is_not_found(string id)
    {
        // [SCENARIO] ADR 0009 item 1: the stand-in knows exactly the two development principals; any other id is
        // nobody (the endpoint answers 404), never a made-up person.
        Assert.Null(await StandIn(Environments.Development).FindAsync(DevPerson(), id, Ct));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Outside_development_and_testing_it_finds_nobody(string environment)
    {
        // [SCENARIO] ADR 0009 item 1: fail closed. A server that did not install identity must not name the dev
        // person or agent in a real environment.
        var directory = StandIn(environment);

        Assert.Null(await directory.FindAsync(DevPerson(), DevelopmentCallerContext.PersonId, Ct));
        Assert.Null(await directory.FindAsync(DevPerson(), DevelopmentCallerContext.AgentId, Ct));
    }
}
