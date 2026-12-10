using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// The gateway runs a plan made of one <see cref="ICreatesCompany"/> command in the new company's own
/// context (ADR 0005 item 1, issue #194 item 15), also with the development stand-ins whose caller company
/// is fixed: creating another company no longer fails company.context-mismatch, and it opens its periods
/// in the same plan. A longer plan keeps the caller's context, because its other steps were authorized
/// for the caller's company.
/// </summary>
public sealed class CompanyCreateContextTests
{
    private static JsonObject CreateCompany(Guid commandId, Guid companyId) => new()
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

    private static async Task<WebApplication> StartFinanceAsync(IKernel kernel)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new FinanceModule()]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(kernel);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    [Fact]
    public async Task Company_create_for_another_company_runs_in_that_companys_context_and_opens_its_periods()
    {
        // [SCENARIO] The development caller works in company …d0c1; creating company X used to be refused
        // company.context-mismatch. Now the single-command plan runs in X's context: X exists, has twelve
        // open periods, and its audit record is X's.
        var inner = new InMemoryKernel(new FinanceModule());
        var kernel = new SpyKernel(inner);
        await using var app = await StartFinanceAsync(kernel);
        using var client = app.GetTestClient();
        var commandId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        Assert.NotEqual(DevelopmentCallerContext.Company.Value, companyId);

        using var response = await PostAsync(client, "/commands/company.create", CreateCompany(commandId, companyId));

        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"company.create must execute (200); got {response.StatusCode}: {body}");
        var result = await ResultAsync(response);
        Assert.True(result.Committed && result.Succeeded, $"The plan must commit; got {body}");
        Assert.Equal(13, result.Steps.Count);

        var company = new CompanyId(companyId);
        Assert.Equal(company, Assert.Single(kernel.Calls).Context.Company);
        Assert.NotNull(inner.State<CompanyState>(FinanceStreams.Company(company)));
        var calendar = inner.State<PeriodCalendar>(Periods.Calendar(company));
        Assert.NotNull(calendar);
        Assert.Equal(12, calendar.Periods.Count);
        Assert.All(calendar.Periods, p => Assert.Equal(PeriodStatus.Open, p.Status));
        Assert.Equal(company, Assert.Single(inner.Audit, a => a.CommandId == commandId).Company);
    }

    [Fact]
    public async Task A_plan_of_several_steps_with_company_create_keeps_the_callers_context()
    {
        // [SCENARIO] Only a plan that is the one creating command switches context; in a longer plan every
        // other step was authorized for the caller's own company, so the plan runs there (and finance then
        // refuses creating a different company from inside another one).
        var kernel = new SpyKernel(new InMemoryKernel(new FinanceModule()));
        await using var app = await StartFinanceAsync(kernel);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/plans", Payloads.Plan(
            Payloads.Step("company.create", CreateCompany(Guid.NewGuid(), Guid.NewGuid())),
            Payloads.Step("account.create", new JsonObject { ["commandId"] = Guid.NewGuid(), ["no"] = "1000", ["name"] = "Cash", ["category"] = "asset" })));

        var call = Assert.Single(kernel.Calls);
        Assert.Equal(DevelopmentCallerContext.Company, call.Context.Company);
        Assert.Equal(2, call.Plan.Commands.Count);
        Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
    }
}
