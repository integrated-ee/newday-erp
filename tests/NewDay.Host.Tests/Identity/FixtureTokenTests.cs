using System.Net;
using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// The class fixtures' sign-in (#568): <see cref="FixtureToken"/> signs in again once its token is older than its max age,
/// and the token it then hands out authenticates. A normal run never gets that old, so the clock here is moved by hand.
/// Needs Docker.
/// </summary>
public sealed class FixtureTokenTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scope = "openid customer.write";

    [Fact]
    public async Task A_token_older_than_the_max_age_is_signed_in_again_and_the_new_one_authenticates()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        var token = await FixtureToken.SignInAsync(host, DevTenant.Accountant, Scope, clock, FixtureToken.MaxAge);

        // Younger than the max age: the same token, no new sign-in.
        var first = token.Value;
        clock.Advance(FixtureToken.MaxAge - TimeSpan.FromSeconds(1));
        Assert.Equal((first, 1), (token.Value, token.SignIns));

        // Older: signed in again, and the refreshed token is accepted by the API.
        clock.Advance(TimeSpan.FromSeconds(2));
        var refreshed = token.Value;
        Assert.Equal(2, token.SignIns);
        using (var me = await host.GetAsync(IdentityPaths.Me, refreshed))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }

        // Its age counts from the new sign-in: no third sign-in right after.
        Assert.Equal((refreshed, 2), (token.Value, token.SignIns));
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
