using System.Net;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// docs/specs/list-usability-2.md LV39 (#364) on the real host with identity and PostgreSQL: the people list searched by
/// name and e-mail, filtered by status (active, invited, revoked) and sorted by name or e-mail. Needs Docker.
/// </summary>
public sealed class ListUsabilityPeopleRestTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid identity.admin";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task InviteAsync(IdentityTestHost host, string token)
    {
        var body = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["invitationId"] = Guid.NewGuid(),
            ["email"] = "invitee@example.com",
            ["expiresOn"] = EntraHost.Today.AddDays(7).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["roles"] = new JsonArray(new JsonObject { ["role"] = "Accountant" }),
            ["displayName"] = "In Vitee",
        };
        using var response = await host.PostCommandAsync("/commands/identity.invite-person", token, body: body.ToJsonString());
        var text = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"identity.invite-person must execute (200); got {response.StatusCode}: {text}");
    }

    private static async Task<string?[]> EmailsAsync(IdentityTestHost host, string token, string parameters) =>
        ReadSurface.Column(await ReadSurface.OkAsync(host, "/queries/" + IdentityReadNames.People + "?" + parameters, token, ReadSurface.DemoId), "email");

    [Fact]
    public async Task LV39_people_by_search_status_and_sort()
    {
        // [SCENARIO] LV39: admin and accountant (active) and an invitee (invited).
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await InviteAsync(host, admin);

        var all = await EmailsAsync(host, admin, "limit=100");
        Assert.Contains("invitee@example.com", all);
        Assert.Equal([DevTenant.Accountant], await EmailsAsync(host, admin, "q=accountant"));
        Assert.Equal(["invitee@example.com"], await EmailsAsync(host, admin, "q=vitee"));
        Assert.Equal(["invitee@example.com"], await EmailsAsync(host, admin, "status=invited"));
        Assert.Empty(await EmailsAsync(host, admin, "status=revoked"));
        Assert.Equal(all.Where(e => e != "invitee@example.com").Order(StringComparer.Ordinal), (await EmailsAsync(host, admin, "status=active")).Order(StringComparer.Ordinal));
        Assert.Equal(all.OrderByDescending(e => e!.ToUpperInvariant(), StringComparer.Ordinal), await EmailsAsync(host, admin, "sort=-email"));

        var refused = await ReadSurface.RefusedAsync(host, "/queries/" + IdentityReadNames.People + "?status=member", admin, ReadSurface.DemoId, HttpStatusCode.BadRequest);
        Assert.Equal((ContractErrorCodes.QueryInvalidFilter, "status"), (refused.Code, refused.Field));
    }

    /// <summary>The cursor as text and each of its segments read as base64url, so an encoded value is found too.</summary>
    private static IEnumerable<string> Readings(string cursor)
    {
        yield return cursor;
        yield return Uri.UnescapeDataString(cursor);
        foreach (var part in cursor.Split('.', '~', ':', '|').Append(cursor))
        {
            var candidate = part.Replace('-', '+').Replace('_', '/');
            candidate = candidate.PadRight(candidate.Length + ((4 - (candidate.Length % 4)) % 4), '=');
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(candidate);
            }
            catch (FormatException)
            {
                continue;
            }

            yield return System.Text.Encoding.UTF8.GetString(bytes);
            yield return System.Text.Encoding.Latin1.GetString(bytes);
        }
    }

    [Fact]
    public async Task LV75_a_people_cursor_sorted_by_email_holds_no_email_or_name()
    {
        // [SCENARIO] LV75 (re-review m3): identity.people?sort=-email&limit=1 answers with X-Next-After; neither the header
        // nor any decoding of it holds an e-mail address or a person's name, only the last row's key.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await InviteAsync(host, admin);
        var rows = ReadSurface.Arr(await ReadSurface.OkAsync(host, "/queries/" + IdentityReadNames.People + "?limit=100", admin, ReadSurface.DemoId));
        var secrets = rows.SelectMany(r => new[] { ReadSurface.Str(r!["email"]), ReadSurface.Str(r!["name"]) }).OfType<string>().ToArray();
        Assert.Contains("invitee@example.com", secrets);

        foreach (var sort in new[] { "-email", "email", "name", "-name" })
        {
            using var response = await ReadSurface.GetAsync(host, "/queries/" + IdentityReadNames.People + "?limit=1&sort=" + sort, admin, ReadSurface.DemoId);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var cursor = Assert.Single(response.Headers.GetValues(ReadPaths.NextPageHeader));
            foreach (var reading in Readings(cursor))
            {
                Assert.DoesNotContain("@", reading, StringComparison.Ordinal);
                foreach (var secret in secrets)
                {
                    Assert.DoesNotContain(secret, reading, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain(secret.Split('@')[0], reading, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }
}
