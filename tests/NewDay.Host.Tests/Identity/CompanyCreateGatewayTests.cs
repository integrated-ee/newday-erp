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
/// Gateway decision for ADR 0005 item 1 (issue #194 item 15): company.create sent through REST on its own
/// runs in the new company's context (it is an <see cref="ICreatesCompany"/>), so the company's first fiscal
/// year and its twelve periods open in the same atomic plan, and a new company has a posting-date check from
/// its first posting. Authorization stays tenant-wide. Real identity and the PostgreSQL kernel; needs Docker.
/// </summary>
public sealed class CompanyCreateGatewayTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject CreateCompanyPayload(Guid commandId, Guid companyId) => new()
    {
        ["commandId"] = commandId,
        ["companyId"] = companyId,
        ["name"] = "New Co",
        ["registrationNo"] = "87654321",
        ["baseCurrency"] = "EUR",
        ["country"] = "XX",
        ["fiscalYearStart"] = "2026-01-01",
        ["baseCurrencyDecimals"] = 2,
    };

    [Fact]
    public async Task Company_create_over_rest_without_a_company_header_opens_the_new_companys_twelve_periods_in_the_same_plan()
    {
        // [SCENARIO] S1 through the gateway: the admin (tenant-wide setup.admin, no X-Company-Id) creates a
        // company; the committed plan is company.create plus twelve period.open steps, the new company's
        // calendar holds twelve open months, and the audit puts the command in the new company.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync());
        var token = await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin");
        var commandId = Guid.NewGuid();
        var companyId = Guid.NewGuid();

        using var response = await PostAsync(host, "/commands/company.create", CreateCompanyPayload(commandId, companyId), token.RequireAccessToken());

        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"company.create must execute (200); got {response.StatusCode}: {body}");
        var result = JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");
        Assert.True(result.Committed && result.Succeeded, $"The plan must commit; got {body}");
        Assert.Equal(13, result.Steps.Count);
        Assert.Equal("company.create", result.Steps[0].Command);
        Assert.Equal(commandId, result.Steps[0].CommandId);
        Assert.All(result.Steps.Skip(1), s => Assert.Equal("period.open", s.Command));

        var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
        var company = new CompanyId(companyId);
        var calendar = await kernel.StateAsync<PeriodCalendar>(Periods.Calendar(company), Ct);
        Assert.NotNull(calendar);
        Assert.Equal(12, calendar.Periods.Count);
        Assert.All(calendar.Periods, p => Assert.Equal(PeriodStatus.Open, p.Status));
        Assert.Equal(new DateOnly(2026, 1, 1), calendar.Periods[0].Start);
        Assert.Equal(new DateOnly(2026, 12, 31), calendar.Periods[^1].End);
        Assert.NotNull(await kernel.StateAsync<CompanyState>(FinanceStreams.Company(company), Ct));

        var audit = Assert.Single(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [commandId], Ct));
        Assert.Equal(company, audit.Company);
        Assert.Equal("company.create", audit.CommandName);
        Assert.Equal(new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), audit.Actor);
        var periodAudit = Assert.Single(await kernel.FindAuditAsync(
            new TenantId(DevTenant.TenantId), [FiscalYears.OpenPeriodCommandId(new TenantId(DevTenant.TenantId), company, new DateOnly(2026, 11, 1))], Ct));
        Assert.Equal(company, periodAudit.Company);
    }

    private static async Task<HttpResponseMessage> PostAsync(IdentityTestHost host, string path, JsonObject json, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await host.Client.SendAsync(request, Ct);
    }
}
