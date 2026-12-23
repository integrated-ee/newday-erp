using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using NewDay.Host;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.TaxReturns;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #745 review M2: <c>tax-return-start</c> has a hybrid probe. A return whose first period was recorded is located from
/// its state row; a legacy company (created before first periods were recorded) has no row for a return its
/// localization defines, and the probe then falls back to the full read for a valid return code, a failing or throwing
/// read counting as "not located" (the rule provenance sources had before). On the real host with every shipped module:
/// citing <c>tax-return-start/KMD</c> of such a company as a provenance source is accepted, an unknown code is refused as
/// before, and the activity log's record filter by it answers (an empty page is fine).
/// </summary>
public sealed class TaxReturnStartProbeTests
{
    private const string Kmd = "KMD";

    private static readonly CompanyId Company = FakeCallerContext.Company;

    private static readonly CommandContext Person = new(FakeCallerContext.Tenant, Company, new Actor("person-3", ActorKind.Person));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StreamId StartStream(string returnCode) => StreamId.For(TaxReturnStreams.StartCategory, Company.Value.ToString("D") + ":" + returnCode);

    /// <summary>
    /// Old OÜ: its <c>company.created</c> was committed before this change (seeded, as the tax-return tests seed it), so no
    /// first period is recorded; fiscal years 2024-2027 and the Estonian pack, so KMD is a return its localization defines.
    /// </summary>
    private static InMemoryKernel LegacyCompany()
    {
        var kernel = new InMemoryKernel(global::NewDay.Server.Distribution.Modules().ToArray());
        kernel.Seed(FinanceStreams.Company(Company), new CompanyCreated(Company.Value, "Old OÜ", "12345679", "EUR", 2, "EE", new DateOnly(2024, 1, 1)));
        foreach (var command in Enumerable.Range(2024, 4).Select(y => (Command)new OpenFiscalYear(Guid.NewGuid(), new DateOnly(y, 1, 1)))
                     .Append(new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode)))
        {
            var result = kernel.Execute(Person, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Given {ContractNameAttribute.Of(command.GetType())} must commit: {KernelJson.Canonical(result.Errors)}");
        }

        return kernel;
    }

    private static RecordReadDefinition StartRecord(InMemoryKernel kernel) => Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == TaxReturnReadNames.Start);

    private static ReadScope Scope(InMemoryKernel kernel, ICommittedReads? committed) =>
        new(Person.Tenant, Company, kernel, kernel, kernel.Explainer()) { Committed = committed };

    /// <summary>The preconditions of the scenario: no state row for KMD's start, yet the full read finds the record.</summary>
    private static async Task<StreamId> AssertLegacyAsync(InMemoryKernel kernel)
    {
        Assert.Null(kernel.Load(StartStream(Kmd)).State);
        var read = await StartRecord(kernel).Read(Scope(kernel, kernel), Kmd, Ct);
        Assert.True(read is not null, "The legacy company's KMD start is a record its read finds (through the localization).");
        return read.Stream;
    }

    private static async Task<WebApplication> StartHostAsync(InMemoryKernel kernel)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], global::NewDay.Server.Distribution.Modules().ToArray());
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => new Caller(Person, FakeCallerContext.Scopes())));
        builder.Services.AddSingleton<ICommandAccessPolicy>(new AllowOnlyPolicy(["customer.create"]));
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static JsonObject NewCustomer(string sourceId) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["customerId"] = Guid.NewGuid(),
        ["name"] = "Saare Kala OÜ",
        ["postingGroup"] = "DOMESTIC",
        ["vatTreatment"] = "domestic",
        ["provenance"] = new JsonObject
        {
            ["reason"] = "The return this customer's sales fall under",
            ["sources"] = new JsonArray(new JsonObject { ["kind"] = TaxReturnReadNames.Start, ["id"] = sourceId }),
        },
    };

    [Fact]
    public async Task A_legacy_companys_return_without_a_recorded_start_is_a_provenance_source_and_an_unknown_code_is_not()
    {
        // [SCENARIO] #745 review M2: Old OÜ, KMD defined by its localization, no first period recorded. Simulating a
        // command that cites tax-return-start/KMD is accepted (no provenance error); citing tax-return-start/NOPE is
        // refused provenance.unknown-source on provenance.sources[0].id, as before.
        var kernel = LegacyCompany();
        await AssertLegacyAsync(kernel);
        await using var app = await StartHostAsync(kernel);
        using var client = app.GetTestClient();

        using var accepted = await ToyHost.PostAsync(client, "/commands/customer.create/simulate", NewCustomer(Kmd));
        using var refused = await ToyHost.PostAsync(client, "/commands/customer.create/simulate", NewCustomer("NOPE"));

        var body = await accepted.Content.ReadAsStringAsync(Ct);
        Assert.True(accepted.StatusCode == HttpStatusCode.OK, $"Citing {TaxReturnReadNames.Start}/{Kmd} must be accepted; got {accepted.StatusCode}: {body}");
        Assert.DoesNotContain("provenance.", body, StringComparison.Ordinal);
        var error = await ToyHost.SingleErrorAsync(refused);
        Assert.Equal(("provenance.unknown-source", "provenance.sources[0].id"), (error.Code, error.Field));
    }

    [Fact]
    public async Task The_activity_log_filtered_by_a_legacy_companys_return_start_answers()
    {
        // [SCENARIO] #745 review M2: GET /queries/activity.list?record=tax-return-start/KMD on Old OÜ answers 200 with a list
        // (nothing changed the start, so an empty one is fine) rather than an error.
        var kernel = LegacyCompany();
        await AssertLegacyAsync(kernel);
        await using var app = await StartHostAsync(kernel);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync($"/queries/activity.list?record={Uri.EscapeDataString(TaxReturnReadNames.Start + "/" + Kmd)}", Ct);

        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"The activity filter by the record must answer; got {response.StatusCode}: {body}");
        Assert.All(Arr(JsonNode.Parse(body)), r => Assert.Equal(TaxReturnReadNames.Start + "/" + Kmd, Str(Obj(r)["record"])));
    }

    [Fact]
    public async Task The_probe_of_a_legacy_return_start_names_the_reads_stream_and_a_throwing_read_is_not_located()
    {
        // [SCENARIO] #745 review M2 at the registry: with committed reads, the probe names the stream the read names. With
        // committed reads that throw, the probe never throws: when the read then fails the record is not located (null),
        // otherwise the probe still agrees with it. An unknown return code is located nowhere.
        var kernel = LegacyCompany();
        var stream = await AssertLegacyAsync(kernel);
        var record = StartRecord(kernel);

        Assert.Equal(stream, await record.LocateAsync(Scope(kernel, kernel), Kmd, Ct));
        Assert.Null(await record.LocateAsync(Scope(kernel, kernel), "NOPE", Ct));

        var throwing = Scope(kernel, DispatchProxy.Create<ICommittedReads, FailingCommittedReads>());
        StreamId? expected;
        try
        {
            expected = (await record.Read(throwing, Kmd, Ct))?.Stream;
        }
#pragma warning disable CA1031 // Whatever the read fails with for a reason of its own, the probe must answer "not located" instead.
        catch (Exception)
#pragma warning restore CA1031
        {
            expected = null;
        }

        Assert.Equal(expected, await record.LocateAsync(throwing, Kmd, Ct));
    }

    /// <summary>Committed reads that fail on every call.</summary>
    public class FailingCommittedReads : DispatchProxy
    {
        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException("Committed reads are unavailable here.");
    }
}
