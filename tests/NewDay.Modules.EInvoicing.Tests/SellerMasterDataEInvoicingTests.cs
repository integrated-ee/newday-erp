using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Platform;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>Remembers the company accounts (mailboxes) the inbound worker polls with.</summary>
internal sealed class AccountRecordingChannel : IEInvoiceChannel
{
    public List<EInvoiceChannelAccount> Fetched { get; } = [];

    public string Code => FakeChannel.ChannelCode;

    public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) =>
        Task.FromResult(EInvoiceSendResult.Ok("msg-1"));

    public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) =>
        Task.FromResult<EInvoiceDeliveryReport?>(null);

    public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default)
    {
        Fetched.Add(account);
        return Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([]);
    }
}

/// <summary>
/// Spec docs/specs/slice-4/seller-master-data.md §4 (SM30–SM33, decision 9): e-invoices name the seller as posted from
/// the issue snapshot (which now comes from the finance company details), fall back to today's finance seller only when
/// the posting had no details, and the channel account carries the finance registration and VAT numbers.
/// </summary>
public sealed class SellerMasterDataEInvoicingTests
{
    /// <summary>"The company moves" with a new legal name and registration number (SM30, SM33).</summary>
    private static SetCompanyDetails Moved() =>
        new(Id(), "Demo Grupp OÜ", "87654321", "EE777777777", new PostalAddress("Pärnu mnt 22", PostalCode: "10141", City: "Tallinn"), BankAccounts: [Iban]);

    [Fact]
    public void SM30_the_seller_of_an_e_invoice_is_as_posted_whatever_the_finance_details_say_today()
    {
        // [SCENARIO] SM30
        var result = WithCompany().As(TestContexts.SignedInNow).GivenExecuted(SetUp(), Si1(), Moved()).When(Send());

        var model = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice;
        Assert.Equal(Json(Seller()), Json(model.Seller));
        Assert.Equal(Json(Si1Model().PaymentAccounts), Json(model.PaymentAccounts));
        var events = Json(result.Executed.Events);
        Assert.DoesNotContain("87654321", events, StringComparison.Ordinal);
        Assert.DoesNotContain("Demo Grupp", events, StringComparison.Ordinal);
        Assert.DoesNotContain("Pärnu mnt 22", events, StringComparison.Ordinal);
    }

    [Fact]
    public void SM31_an_invoice_posted_before_any_details_is_refused_suggesting_company_set_details()
    {
        // [SCENARIO] SM31 (amends N14)
        var result = Scenario.For(AllModules()).As(TestContexts.SignedInNow)
            .GivenExecuted(NewCompany(), ApplyPack(), BankLhv(), NewCustomer(), SetUp(), Si1())
            .When(Send());

        result.ThenRefused(EInvoiceErrors.BusinessRule, "invoice.seller.address");
        var error = Assert.Single(result.Executed.Errors, e => e.Rule == "BR-08");
        Assert.Equal("company.set-details", error.Suggestion?.Command);
    }

    [Fact]
    public void SM32_once_details_are_set_such_an_invoice_is_sent_with_todays_finance_seller()
    {
        // [SCENARIO] SM32 (N35): the snapshot has no details version, so the current finance seller is used.
        var result = Scenario.For(AllModules()).As(TestContexts.SignedInNow)
            .GivenExecuted(NewCompany(), ApplyPack(), BankLhv(), NewCustomer(), SetUp(), Si1(), Profile())
            .When(Send());

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var model = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice;
        Assert.Equal(Json(Seller()), Json(model.Seller));
        Assert.Equal(Json(Si1Model().PaymentAccounts), Json(model.PaymentAccounts));
        Assert.Null(result.Kernel.State<DocumentIssued>(DocumentStreams.Issued(Company, DocumentTypes.SalesInvoice, "SI-1"))!.Seller.ProfileVersion);
    }

    [Fact]
    public async Task SM33_the_channel_account_carries_the_finance_registration_and_vat_numbers()
    {
        // [SCENARIO] SM33: without details the company's registration number and no VAT number; with details theirs.
        var clock = new TestClock(Start);
        var without = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        Given(without, Person, NewCompany(), ApplyPack(), SetUp());
        var with = NewKernel(clock, SetUp(), Moved());

        var accountWithout = await PolledAccountAsync(without, clock);
        var accountWith = await PolledAccountAsync(with, clock);

        Assert.Equal(new EInvoiceChannelAccount(Tenant, Company, CompanyRegNo, null), accountWithout);
        Assert.Equal(new EInvoiceChannelAccount(Tenant, Company, "87654321", "EE777777777"), accountWith);
    }

    private static async Task<EInvoiceChannelAccount> PolledAccountAsync(InMemoryKernel kernel, TestClock clock)
    {
        var channel = new AccountRecordingChannel();
        var worker = new EInvoiceInboundWorker(kernel, kernel, new ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [channel], Tenant, clock);
        await worker.PollAsync(Company, Ct);
        return Assert.Single(channel.Fetched);
    }
}
