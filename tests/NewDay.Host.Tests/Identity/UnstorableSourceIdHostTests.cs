using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// docs/specs/provenance-and-activity-log.md PV110 (#1062) on the real host and PostgreSQL, with every shipped module: an id that no
/// stored record can have names nothing, whichever way its record type reads an id. It is never a server error. Needs Docker.
/// </summary>
public sealed class UnstorableSourceIdHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    // Some record types part an id at a colon. The character is escaped, so the id as sent does not hold it.
    private static readonly string[] Ids = ["%00", "A%00:L1", "A:%00"];

    /// <summary>A company has one record of this type, and every id names it (#745).</summary>
    private const string OnePerCompany = "project-billing-settings";

    [Fact]
    public async Task PV110_an_id_that_no_record_can_have_names_nothing_for_every_kind_of_source_and_in_the_activity_log()
    {
        // [SCENARIO] PV110
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        await GivenAsync(KernelOf(host), Demo, global::NewDay.Localization.EE.EstonianDemoCompany.Plan(Demo, 2026));
        var token = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var catalog = host.App.Services.GetRequiredService<ModuleCatalog>();
        var wrong = new List<string>();

        foreach (var id in Ids)
        {
            foreach (var kind in ProvenanceEnvelope.Kinds(catalog).Where(k => k != DemoSources.Kind && k != OnePerCompany))
            {
                using var response = await SimulateAsync(host, kind, id, token);
                var body = await response.Content.ReadAsStringAsync(Ct);
                var error = response.StatusCode == HttpStatusCode.BadRequest
                    ? JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options)?.Errors?.SingleOrDefault()
                    : null;
                if ((error?.Code, error?.Field) != (ProvenanceErrorCodes.UnknownSource, "provenance.sources[0].id"))
                {
                    wrong.Add($"source {kind} {id}: {(int)response.StatusCode} {body[..Math.Min(body.Length, 100)]}");
                }
            }

            foreach (var entity in catalog.RecordReads.Select(r => r.Entity).Where(e => e != OnePerCompany))
            {
                using var response = await GetAsync(host, "/queries/activity.list?record=" + Uri.EscapeDataString(entity + "/" + id), token, DemoId);
                var body = await response.Content.ReadAsStringAsync(Ct);
                if (response.StatusCode != HttpStatusCode.OK || JsonNode.Parse(body) is not JsonArray { Count: 0 })
                {
                    wrong.Add($"activity {entity} {id}: {(int)response.StatusCode} {body[..Math.Min(body.Length, 100)]}");
                }
            }
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    private static async Task<HttpResponseMessage> SimulateAsync(IdentityTestHost host, string kind, string id, string token)
    {
        var body = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["customerId"] = Guid.NewGuid(),
            ["name"] = "Saare Kala OÜ",
            ["postingGroup"] = "DOMESTIC",
            ["vatTreatment"] = "domestic",
            ["provenance"] = new JsonObject
            {
                ["reason"] = "Based on the cited record",
                ["sources"] = new JsonArray(new JsonObject { ["kind"] = kind, ["id"] = id }),
            },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/customer.create/simulate") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }
}
