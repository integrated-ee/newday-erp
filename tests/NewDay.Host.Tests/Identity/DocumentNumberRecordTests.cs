using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// ADR 0008 item 5 on the real host with identity and the PostgreSQL kernel: a record id is a document's number,
/// and a number is whatever the company's series prefix makes it. The demo company here defines its own invoice
/// series <c>SI</c> with prefix <c>"2026/A "</c> before the Estonian pack is applied (the pack skips a record that
/// exists, ADR 0005), so the first invoice is <c>"2026/A 1"</c>: a '/' that is a path separator in a URL and a space
/// that must be escaped. Such an invoice must still open, list and be credited. Needs Docker.
/// </summary>
public sealed class DocumentNumberRecordTests(Postgres postgres) : IClassFixture<Postgres>
{
    /// <summary>A prefix with a '/' and a space, as a company numbering invoices per year and register would use.</summary>
    private const string Prefix = "2026/A ";

    /// <summary>The first invoice drawn from the series (width 0, so no padding).</summary>
    private const string FirstInvoice = Prefix + "1";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");

    [Fact]
    public async Task An_invoice_number_with_a_slash_and_a_space_opens_as_a_record_by_its_escaped_number()
    {
        // [SCENARIO] ADR 0008 item 5: GET /records/sales-invoice/{id} takes the document's number. Numbers come from
        // the company's own series, and Estonian companies commonly number per year and register ("2026/A 1"). A
        // client escapes the number as one path segment; the server must give back that invoice, not 404 because the
        // '/' split the route or the space was not decoded.
        var (host, accountant) = await StartWithSlashedSeriesAsync();
        await using (host)
        {
            var record = Obj(await OkAsync(host, "/records/sales-invoice/" + Uri.EscapeDataString(FirstInvoice), accountant, DemoId));

            Assert.Equal("sales-invoice", Str(record["entity"]));
            Assert.Equal(FirstInvoice, Str(Obj(record["values"])["number"]));
        }
    }

    [Fact]
    public async Task An_invoice_number_with_a_slash_and_a_space_opens_by_its_stream_key()
    {
        // [SCENARIO] ADR 0008 item 5: the company-prefixed stream key ({company}:{number}, as explain's event streams
        // carry it) is accepted as a record id too, so a person can open a document straight from an explain answer.
        // The stream key holds the number escaped as a URI data string, so that key - escaped once more as the route
        // segment - must open the same invoice "2026/A 1".
        var (host, accountant) = await StartWithSlashedSeriesAsync();
        await using (host)
        {
            var streamKey = DemoId + ":" + Uri.EscapeDataString(FirstInvoice);

            var record = Obj(await OkAsync(host, "/records/sales-invoice/" + Uri.EscapeDataString(streamKey), accountant, DemoId));

            Assert.Equal(FirstInvoice, Str(Obj(record["values"])["number"]));
        }
    }

    [Fact]
    public async Task An_invoice_number_with_a_slash_and_a_space_lists_by_its_number_and_can_be_credited()
    {
        // [SCENARIO] ADR 0008 items 5/6 with spec V4: the invoice list's row id is the number the record route takes,
        // unescaped (the client escapes it when it opens the row). Crediting names the invoice by that same number
        // (sales.post-credit-memo invoiceNo); it must commit, and the invoice then reads "credited" - otherwise a
        // company with such a series could post invoices it can never correct.
        var (host, accountant) = await StartWithSlashedSeriesAsync();
        await using (host)
        {
            var rows = await OkAsync(host, "/queries/sales.invoice-list", accountant, DemoId);
            var row = Find(rows, "number", FirstInvoice);
            Assert.True(Str(row["id"]) == FirstInvoice, $"The invoice list's row id must be the plain number \"{FirstInvoice}\"; got \"{Str(row["id"])}\".");

            var credit = new JsonObject
            {
                ["commandId"] = Guid.NewGuid(),
                ["invoiceNo"] = FirstInvoice,
                ["postingDate"] = "2026-11-06",
            };
            await PostCommandAsync(host, accountant, "sales.post-credit-memo", credit, DemoId);

            var values = Obj(Obj(await OkAsync(host, "/records/sales-invoice/" + Uri.EscapeDataString(FirstInvoice), accountant, DemoId))["values"]);
            Assert.True(Str(values["status"]) == "credited", $"After its credit memo posts, invoice \"{FirstInvoice}\" must read status \"credited\"; got \"{Str(values["status"])}\".");
        }
    }

    /// <summary>
    /// The host on a fresh database with the demo company built by hand: created (2026 open), invoice series SI
    /// defined with prefix <see cref="Prefix"/>, then the Estonian pack applied (it skips the existing SI), customer C,
    /// and one spec V1 invoice to C, which draws <see cref="FirstInvoice"/>. Returns the accountant's token.
    /// </summary>
    private async Task<(IdentityTestHost Host, string Accountant)> StartWithSlashedSeriesAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(
                kernel,
                Demo,
                new NewDay.Modules.Finance.CreateCompany(Guid.NewGuid(), Demo, EstonianDemoCompany.Name, "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)));
            await GivenAsync(kernel, Demo, new DefineNumberSeries(Guid.NewGuid(), SalesNumberSeries.Invoice, Prefix, 0));
            await GivenAsync(kernel, Demo, new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode));
            await GivenAsync(kernel, Demo, Customer(CustomerC, "Acme OÜ", "10000001"));
            await GivenAsync(kernel, Demo, V1Invoice(CustomerC));

            var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
            return (host, accountant);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }
}
