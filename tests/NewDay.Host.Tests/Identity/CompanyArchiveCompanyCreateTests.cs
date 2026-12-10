using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/company-archive.md CA22a (#699), beside <see cref="CompanyCreateGatewayTests"/>: <c>company.create</c>
/// over REST runs in the new company's context whatever the caller's <c>X-Company-Id</c> names (none, another company, or
/// already the id being created): the first fiscal year and its twelve periods open in the same plan, the audit puts the
/// command in the new company, and the same command again is a duplicate. Real identity and the PostgreSQL kernel; needs
/// Docker.
/// </summary>
public sealed class CompanyArchiveCompanyCreateTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly Guid Other = new("0d000000-0000-4000-8000-0000000009b9");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject Payload(Guid commandId, Guid companyId) => new()
    {
        ["commandId"] = commandId,
        ["companyId"] = companyId,
        ["name"] = "New Co",
        ["registrationNo"] = "87654321",
        ["baseCurrency"] = "EUR",
        ["country"] = "XX",
        ["fiscalYearStart"] = "2026-01-01",
        ["baseCurrencyDecimals"] = 2,
        ["provenance"] = new JsonObject { ["reason"] = "A new company" },
    };

    private static async Task<(HttpStatusCode Status, string Body)> PostAsync(IdentityTestHost host, string token, JsonObject body, string? company)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/company.create") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (company is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        using var response = await host.Client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static CommandResult Result(string body) => JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options)!;

    [Theory]
    [InlineData("none")]
    [InlineData("another company")]
    [InlineData("the new company")]
    public async Task CA22a_company_create_opens_the_new_companys_year_whatever_the_header_names_and_the_retry_is_a_duplicate(string header)
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync());
        var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
        var token = (await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin")).RequireAccessToken();
        var other = await PostAsync(host, token, Payload(Guid.NewGuid(), Other), null);
        Assert.True(other.Status == HttpStatusCode.OK, $"Test setup: the other company must be created; got {(int)other.Status}: {other.Body}");
        var (commandId, companyId) = (Guid.NewGuid(), Guid.NewGuid());
        var named = header switch
        {
            "none" => null,
            "another company" => Other.ToString("D"),
            _ => companyId.ToString("D"),
        };

        var first = await PostAsync(host, token, Payload(commandId, companyId), named);
        var again = await PostAsync(host, token, Payload(commandId, companyId), named);

        Assert.True(first.Status == HttpStatusCode.OK, $"company.create must execute (200); got {(int)first.Status}: {first.Body}");
        var result = Result(first.Body);
        Assert.True(result.Committed && result.Succeeded && !result.Duplicate, first.Body);
        Assert.Equal(13, result.Steps.Count);
        Assert.Equal(("company.create", commandId), (result.Steps[0].Command, result.Steps[0].CommandId));
        Assert.All(result.Steps.Skip(1), s => Assert.Equal("period.open", s.Command));

        var company = new CompanyId(companyId);
        var calendar = await kernel.StateAsync<PeriodCalendar>(Periods.Calendar(company), Ct);
        Assert.NotNull(calendar);
        Assert.Equal(12, calendar.Periods.Count);
        Assert.All(calendar.Periods, p => Assert.Equal(PeriodStatus.Open, p.Status));
        Assert.Equal(company, Assert.Single(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [commandId], Ct)).Company);

        Assert.True(again.Status == HttpStatusCode.OK, $"The retry must answer 200 as a duplicate; got {(int)again.Status}: {again.Body}");
        var retry = Result(again.Body);
        Assert.True(retry.Committed && retry.Duplicate, again.Body);
        Assert.Single(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [commandId], Ct));
    }
}
