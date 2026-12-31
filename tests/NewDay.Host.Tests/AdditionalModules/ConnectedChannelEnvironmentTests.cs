using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Server;
using static NewDay.Host.Tests.AdditionalModules.AdditionalModulesKit;
using CreateCompany = NewDay.Modules.Finance.CreateCompany;
using CreateCustomer = NewDay.Modules.Sales.CreateCustomer;
using PostSalesInvoice = NewDay.Modules.Sales.PostSalesInvoice;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// ADR 0066 on the server that ships, started in Staging on a database of its own: a hoster's module connects a channel the
/// Estonian pack already describes and names its environment, which it learns in AddServices. A description that differs from
/// the connection still stops the start (ES29w9 of docs/specs/e-invoice-channel-seams.md). Needs Docker.
/// </summary>
public sealed class ConnectedChannelEnvironmentTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Iban = "EE382200221020145685";

    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADR_0066_the_server_starts_and_a_request_is_recorded_and_sent_in_the_modules_environment()
    {
        // [SCENARIO] ADR 0066 decisions 1 and 2, with ES61 and ES63 on the real server: the request says `test`, which only the
        // module's description can tell a handler, and the module's connection gets the file.
        var toy = new ToyOperatorModule { Extra = WithPdf };
        var company = new CompanyId(Guid.NewGuid());
        await using var app = ServerApp.Build(await SettingsAsync(EInvoiceEnvironments.Test), additional: [toy]);
        await app.StartAsync(Ct);
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        await SetUpAndSendAsync(kernel, company);
        var stream = EInvoicingStreams.Outbound(company, EInvoiceDocumentTypes.SalesInvoice, "SI-1");

        Assert.Equal(EInvoiceEnvironments.Test, Assert.Single((await kernel.ReadStreamAsync(Tenant, stream, Ct)).Select(e => e.Event).OfType<EInvoiceSendRequested>()).Environment);
        var sent = await SentAsync(kernel, stream);

        Assert.Equal((EInvoiceEnvironments.Test, "toy-SI-1"), (sent.Environment, sent.MessageId));
        var message = Assert.Single(toy.Connection!.Sent);
        Assert.Equal((company, "SI-1", EArveFormat.FormatCode), (message.Account.Company, message.DocumentNo, message.Format));
        var file = XDocument.Parse(Encoding.UTF8.GetString(message.Content.Span)).Root!;
        Assert.Equal(("YES", "T-SI-1"), (file.Element("Header")?.Element("Test")?.Value, file.Element("Invoice")?.Attribute("invoiceId")?.Value));
    }

    [Theory]
    [InlineData(EInvoiceEnvironments.Test, EInvoiceEnvironments.Live, true, EInvoiceEnvironments.Test)]
    [InlineData(EInvoiceEnvironments.Live, EInvoiceEnvironments.Test, true, EInvoiceEnvironments.Live)]
    [InlineData(EInvoiceEnvironments.Test, EInvoiceEnvironments.Test, false, EInvoiceEnvironments.Local)]
    public async Task ES29w9_a_description_that_differs_from_the_modules_connection_still_stops_the_start(string setting, string connection, bool describes, string described)
    {
        // [SCENARIO] ES29w9 with ADR 0066: the module contradicts itself, or it leaves the pack's `local` as it is.
        var toy = new ToyOperatorModule(connection, describes) { Extra = ServeInMemory };
        await using var app = ServerApp.Build(await SettingsAsync(setting, "--EInvoicing:AllowLive=true"), additional: [toy]);

        var failure = await Record.ExceptionAsync(() => app.StartAsync(Ct));

        var error = Assert.IsType<InvalidOperationException>(failure);
        Assert.Contains($"'{EstonianOperator.ChannelCode}'", error.Message, StringComparison.Ordinal);
        Assert.Contains($"'{described}'", error.Message, StringComparison.Ordinal);
        Assert.Contains($"'{connection}'", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, toy.Connection!.Calls);
    }

    private async Task<string[]> SettingsAsync(string environment, params string[] more) => Staging(
        await postgres.CreateDatabaseAsync(),
        [
            $"--{ToyOperatorModule.EnvironmentSetting}={environment}",
            $"--{EInvoicingServer.SubscriberIntervalKey}=00:00:00.200",
            "--Documents:PollInterval=00:00:00.200",
            $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-connected-channel-" + Guid.NewGuid().ToString("N"))}",
            .. more,
        ]);

    /// <summary>A server without a port, with a PDF renderer that needs no browser.</summary>
    private static void WithPdf(IServiceCollection services)
    {
        ServeInMemory(services);
        services.AddSingleton<IPdfRenderer>(new FakePdf());
    }

    /// <summary>A company with a bank account (e-arve needs one) set up for the operator; a person posts SI-1 and sends it.</summary>
    private static async Task SetUpAndSendAsync(PostgresKernel kernel, CompanyId company)
    {
        var customer = Guid.NewGuid();
        Command[] commands =
        [
            new CreateCompany(Guid.NewGuid(), company.Value, "Demo", "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV Pank", Iban, EstonianAccounts.Bank, null, "LHVBEE22"),
            new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
            new SetCompanyDetails(Guid.NewGuid(), "Demo", "12345678", "EE123456780", new PostalAddress("Harbour street 1", PostalCode: "10117", City: "Tallinn"), BankAccounts: [Iban]),
            new CreateCustomer(Guid.NewGuid(), customer, "Acme", EstonianPostingGroups.Domestic, 14, "10000001", Address: "Harbour street 2", VatTreatment: PartyVatTreatment.Domestic, CountryCode: "EE"),
            new SetUpEInvoicing(Guid.NewGuid(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false, Receive: false),
            new PostSalesInvoice(Guid.NewGuid(), customer, new DateOnly(2026, 11, 5), [new SalesLine("Consulting", 1m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]),
            new SendEInvoice(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, "SI-1"),
        ];
        foreach (var command in commands)
        {
            var person = new CommandContext(Tenant, company, new Actor("test-user", ActorKind.Person), Provenance: new Provenance(TestContexts.Reason), SignedInAt: DateTimeOffset.UtcNow);
            var given = await kernel.ExecuteAsync(person, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(given.Errors)}");
        }
    }

    private static async Task<EInvoiceSent> SentAsync(PostgresKernel kernel, StreamId stream)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(90);
        while (true)
        {
            var events = (await kernel.ReadStreamAsync(Tenant, stream, Ct)).Select(e => e.Event).ToArray();
            if (events.OfType<EInvoiceSent>().SingleOrDefault() is { } sent)
            {
                return sent;
            }

            Assert.True(DateTimeOffset.UtcNow < until, $"SI-1 was not sent in time: {string.Join(", ", events.Select(KernelJson.Canonical))}");
            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        }
    }

    private sealed class FakePdf : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RenderedPdf("%PDF-1.7 fake"u8.ToArray(), "fake 1.0"));
    }
}
