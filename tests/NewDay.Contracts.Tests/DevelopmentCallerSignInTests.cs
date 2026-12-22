using Microsoft.AspNetCore.Http;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Issue #813, the orchestrator's answer 5: the Development and Testing caller's REST person counts as signed in at the time
/// of the request, by the host's clock (set in the host, never in the kernel), so a local run without identity can still run
/// a command only a person signed in may run (a VAT filing); its MCP agent has no sign-in time.
/// </summary>
public sealed class DevelopmentCallerSignInTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task Over_rest_the_dev_person_is_signed_in_at_the_request_time_and_the_dev_agent_is_not(string environment)
    {
        // [SCENARIO] The dev person's sign-in time is the request time by the host's clock; the dev agent on MCP has none.
        var at = new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.Zero);
        var callers = new DevelopmentCallerContext(new FakeHostEnvironment(environment), new FixedClock(at));

        var person = await callers.ResolveAsync(new DefaultHttpContext(), ApiSurface.Rest, Ct);
        var agent = await callers.ResolveAsync(new DefaultHttpContext(), ApiSurface.Mcp, Ct);

        Assert.NotNull(person);
        Assert.Equal(at, person.Context.SignedInAt);
        Assert.True(RequiresSignedInPersonAttribute.IsSignedInPerson(person.Context));
        Assert.NotNull(agent);
        Assert.Null(agent.Context.SignedInAt);
    }

    [Fact]
    public async Task The_dev_persons_sign_in_time_follows_the_clock_from_request_to_request()
    {
        // Each request is a fresh sign-in: the time is read per request, not once when the caller context is made.
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.Zero));
        var callers = new DevelopmentCallerContext(new FakeHostEnvironment("Development"), clock);

        var first = await callers.ResolveAsync(new DefaultHttpContext(), ApiSurface.Rest, Ct);
        clock.Now = clock.Now.AddHours(2);
        var second = await callers.ResolveAsync(new DefaultHttpContext(), ApiSurface.Rest, Ct);

        Assert.Equal(new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.Zero), first?.Context.SignedInAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 11, 30, 0, TimeSpan.Zero), second?.Context.SignedInAt);
    }
}
