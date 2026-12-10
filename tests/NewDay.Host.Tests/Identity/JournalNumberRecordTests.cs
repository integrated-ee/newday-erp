using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Review of #363 on the real host with identity, the shipped distribution and the PostgreSQL kernel: a record route keeps
/// <c>%2F</c> encoded, so a document numbered with a '/' (and a space) in its series prefix is asked for as
/// <c>2026%2FGJ 1</c>. <c>GET /records/…</c> must still answer the record's id as its number, because the web app
/// prefills the record's commands (<c>$self</c>) with that id: Reverse from the journal's record and Credit from the
/// invoice's record must name a document that exists. Needs Docker.
/// </summary>
public sealed class JournalNumberRecordTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string JournalPrefix = "2026/GJ ";

    private const string FirstJournal = JournalPrefix + "1";

    private const string InvoicePrefix = "2026/A ";

    private const string FirstInvoice = InvoicePrefix + "1";

    /// <summary>The accountant's scopes for posting journals and sales documents.</summary>
    private const string Scopes = "openid customer.write sales.post ledger.post";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c2");

    [Fact]
    public async Task A_journal_and_an_invoice_numbered_with_a_slash_answer_their_number_as_id_and_their_record_actions_commit()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        var kernel = KernelOf(host);
        await GivenAsync(
            kernel,
            Demo,
            new NewDay.Modules.Finance.CreateCompany(Guid.NewGuid(), Demo, EstonianDemoCompany.Name, "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)));
        await GivenAsync(kernel, Demo, new DefineNumberSeries(Guid.NewGuid(), "GJ", JournalPrefix, 0));
        await GivenAsync(kernel, Demo, new DefineNumberSeries(Guid.NewGuid(), SalesNumberSeries.Invoice, InvoicePrefix, 0));
        await GivenAsync(kernel, Demo, new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode));
        await GivenAsync(kernel, Demo, Customer(CustomerC, "Acme OÜ", "10000002"));
        await GivenAsync(kernel, Demo, V1Invoice(CustomerC));
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();

        // A general journal is posted by a person (month-end G52), so over REST.
        await PostCommandAsync(host, accountant, "journal.post", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["postingDate"] = "2026-11-30",
            ["description"] = "November rent accrual",
            ["lines"] = new JsonArray(
                new JsonObject { ["account"] = "4100", ["amount"] = 500.00m },
                new JsonObject { ["account"] = "2000", ["amount"] = -500.00m }),
        }, DemoId);

        var journal = Obj(await OkAsync(host, "/records/general-journal/" + Uri.EscapeDataString(FirstJournal), accountant, DemoId));
        Assert.Equal(FirstJournal, Str(journal["id"]));
        Assert.Equal(FirstJournal, Str(Obj(journal["values"])["number"]));

        // Reverse as the record's action prefills it: journalNo = the record's id.
        await PostCommandAsync(host, accountant, "journal.reverse", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["journalNo"] = Str(journal["id"]),
            ["postingDate"] = "2026-11-30",
        }, DemoId);
        var reversed = Obj(Obj(await OkAsync(host, "/records/general-journal/" + Uri.EscapeDataString(FirstJournal), accountant, DemoId))["values"]);
        Assert.Equal("reversed", Str(reversed["status"]));

        // Credit as the invoice's record prefills it: invoiceNo = the record's id.
        var invoice = Obj(await OkAsync(host, "/records/sales-invoice/" + Uri.EscapeDataString(FirstInvoice), accountant, DemoId));
        Assert.Equal(FirstInvoice, Str(invoice["id"]));
        await PostCommandAsync(host, accountant, "sales.post-credit-memo", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["invoiceNo"] = Str(invoice["id"]),
            ["postingDate"] = "2026-11-06",
        }, DemoId);
        Assert.Equal("credited", Str(Obj(Obj(await OkAsync(host, "/records/sales-invoice/" + Uri.EscapeDataString(FirstInvoice), accountant, DemoId))["values"])["status"]));
    }
}
