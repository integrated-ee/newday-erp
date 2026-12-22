using System.Net;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Modules.TaxReturns;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// The points the erratum of 22 Dec 2026 to docs/specs/standard-reports.md settles for the VAT reconciliation's route (#95):
/// a date that is missing or not a date is <c>contract.invalid-payload</c> on that parameter, over REST and through the
/// tool, <c>from</c> and <c>to</c> answer the request, and the module's cap is the period page's too. On the books of
/// <see cref="VatReconciliationHost"/>. Needs Docker.
/// </summary>
public sealed class VatReconciliationRequestTests(VatReconciliationHost books) : IClassFixture<VatReconciliationHost>
{
    private const string Tool = "get_vat_reconciliation";

    [Theory]
    [InlineData(null, "2026-12-31", "from", "from is required, as yyyy-MM-dd.")]
    [InlineData("2026-11-01", null, "to", "to is required, as yyyy-MM-dd.")]
    [InlineData(null, null, "from", "from is required, as yyyy-MM-dd.")]
    [InlineData("", "2026-12-31", "from", "from is required, as yyyy-MM-dd.")]
    [InlineData("2026-11-31", "2026-12-31", "from", "from is a date as yyyy-MM-dd.")]
    [InlineData("2026-11-01", "31.12.2026", "to", "to is a date as yyyy-MM-dd.")]
    [InlineData("2026-11-01", "2026-12-31T00:00:00", "to", "to is a date as yyyy-MM-dd.")]
    public async Task A_date_that_is_missing_or_not_a_date_is_an_invalid_payload_on_that_parameter(string? from, string? to, string field, string message)
    {
        var dates = new[] { (Name: "from", Value: from), (Name: "to", Value: to) }.Where(d => d.Value is not null).ToArray();
        var path = "/vat/reconciliation/KMD?" + string.Join('&', dates.Select(d => $"{d.Name}={Uri.EscapeDataString(d.Value!)}"));
        var arguments = new JsonObject { ["returnCode"] = "KMD" };
        foreach (var (name, value) in dates)
        {
            arguments[name] = value;
        }

        using var rest = await GetAsync(books.Host, path, books.Reader, DemoId);
        await using var mcp = await McpAgentSession.ConnectAsync(
            books.Host, (await books.Host.SignInMcpAsync(DevTenant.Accountant, VatReconciliationHost.ReaderScopes)).RequireAccessToken());
        var error = await ErrorAsync(rest, HttpStatusCode.BadRequest);

        Assert.Equal((ContractErrorCodes.InvalidPayload, field, "report-request", message), (error.Code, error.Field, error.Rule, error.Message));
        await McpAgentSession.AssertSameRefusalAsync(rest, await McpAgentSession.CallAsync(mcp, Tool, arguments), Tool);
    }

    [Fact]
    public async Task An_unknown_return_with_a_range_that_is_not_valid_is_404()
    {
        // The return is checked first: a caller who names one the company does not file learns that, not the range's problem.
        var error = await RefusedAsync(books.Host, "/vat/reconciliation/KMDX?from=2026-12-31&to=2026-11-01", books.Reader, DemoId, HttpStatusCode.NotFound);

        Assert.Equal((TaxReturnErrors.ReturnUnknown, "returnCode"), (error.Code, error.Field));
    }

    [Fact]
    public async Task From_and_to_answer_the_request_and_a_range_without_a_period_answers_empty_lists_and_does_not_reconcile()
    {
        var november = Obj(await OkAsync(books.Host, "/vat/reconciliation/KMD?from=2026-10-15&to=2026-11-20", books.Reader, DemoId));
        var none = Obj(await OkAsync(books.Host, "/vat/reconciliation/KMD?from=2026-11-02&to=2026-11-30", books.Reader, DemoId));

        Assert.Equal(("2026-10-15", "2026-11-20"), (Str(november["from"]), Str(november["to"])));
        Assert.Equal("2026-11-01", Str(Obj(Assert.Single(Arr(november["periods"])))["start"]));
        Assert.Equal(("2026-11-02", "2026-11-30"), (Str(none["from"]), Str(none["to"])));
        Assert.All(["periods", "totals", "accounts"], list => Assert.Empty(Arr(none[list])));
        Assert.False(none["reconciles"]!.GetValue<bool>());
        var warning = Obj(Assert.Single(Arr(none["warnings"])));
        Assert.Equal(
            (TaxReturnErrors.ReconciliationNoPeriod, "periods", "range-has-period"),
            (Str(warning["code"]), Str(warning["field"]), Str(warning["rule"])));
    }

    [Fact]
    public async Task The_modules_cap_is_the_period_pages_too()
    {
        // November's page scans SI-11's, PI-11's and GJ-1's lines and the settlement's two: with a cap of one line it has no
        // ledger side and says so, as the range does (SR64).
        await using var capped = await IdentityTestHost.StartOnDatabaseAsync(
            books.Database, modules: VatReconciliationHost.Modules(new TaxReturnsModule(new TaxReturnReadOptions { MaxLedgerLines = 1 })));
        var token = (await capped.SignInWebAsync(DevTenant.Accountant, VatReconciliationHost.ReaderScopes)).RequireAccessToken();
        const string page = "/vat/periods/KMD/2026-11-01";

        var usual = Obj(Obj(await OkAsync(books.Host, page, books.Reader, DemoId))["preview"]);
        var lowered = Obj(Obj(await OkAsync(capped, page, token, DemoId))["preview"]);

        static bool[] LedgerKnown(JsonObject preview) => [.. Arr(preview["reconciliation"]).Select(c => Obj(c)["ledgerKnown"]!.GetValue<bool>())];
        static string[] Codes(JsonObject preview) => [.. Arr(preview["warnings"]).Select(w => Str(Obj(w)["code"]) ?? "")];
        Assert.Equal([true, true], LedgerKnown(usual));
        Assert.DoesNotContain(TaxReturnErrors.ReconciliationUnavailable, Codes(usual));
        Assert.Equal([false, false], LedgerKnown(lowered));
        Assert.Contains(TaxReturnErrors.ReconciliationUnavailable, Codes(lowered));
    }
}
