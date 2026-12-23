using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Platform;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Shared givens of the e-invoicing spec (docs/specs/slice-3/e-invoicing.md, "Test data"): company "Demo OÜ"
/// (12345678, EUR, EE) with the Estonian pack and document profile, customer C "Acme OÜ", vendor V "Kontoritarbed OÜ",
/// SI-1 (documents spec V1) and D1 (vendor V's invoice A-1001 as an e-invoice). The core scenarios send and receive
/// through the test channel <c>fake</c> in the test format <c>test-json</c> (<see cref="TestProvidersModule"/>), which
/// proves the framework needs no country module; EE and EU are installed too because the company's tax setup comes
/// from the Estonian pack.
/// </summary>
public static class EInvoicingTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public static readonly TenantId Tenant = TestContexts.Default.Tenant;

    public static readonly CommandContext Person = TestContexts.Default;

    public static readonly CommandContext Agent = TestContexts.AgentForUser;

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000000ec0c1");

    public static readonly Guid CustomerB = new("00000000-0000-4000-8000-0000000ec0b1");

    public static readonly Guid CustomerEu = new("00000000-0000-4000-8000-0000000ec0e1");

    public static readonly Guid VendorV = new("00000000-0000-4000-8000-0000000ef0f1");

    public static readonly Guid VendorW = new("00000000-0000-4000-8000-0000000ef0f2");

    public static readonly Guid VendorX = new("00000000-0000-4000-8000-0000000ef0f3");

    public const string CompanyName = "Demo OÜ";

    public const string CompanyRegNo = "12345678";

    public const string CompanyVatNo = "EE123456780";

    public const string CompanyAddress = "Narva mnt 5, 10117 Tallinn";

    public const string CustomerName = "Acme OÜ";

    public const string CustomerRegNo = "10000001";

    public const string CustomerVatNo = "EE100000001";

    public const string CustomerAddress = "Tartu mnt 1, Tallinn";

    public const string VendorVName = "Kontoritarbed OÜ";

    public const string VendorVReg = "10000002";

    public const string VendorVVat = "EE100000002";

    public const string VendorVAddress = "Pärnu mnt 10, Tallinn";

    /// <summary>The company's IBAN (ISO 13616 check digits 38).</summary>
    public const string Iban = "EE382200221020145685";

    /// <summary>Vendor V's IBAN on D1.</summary>
    public const string VendorIban = "EE471000001020145685";

    public const string Bic = "LHVBEE22";

    public static readonly DateOnly Nov1 = new(2026, 11, 1);

    public static readonly DateOnly Nov3 = new(2026, 11, 3);

    public static readonly DateOnly Nov5 = new(2026, 11, 5);

    public static readonly DateOnly Nov6 = new(2026, 11, 6);

    public static readonly DateOnly Nov17 = new(2026, 11, 17);

    public static readonly DateOnly Nov19 = new(2026, 11, 19);

    public static readonly DateTimeOffset Start = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

    public const string Si = EInvoiceDocumentTypes.SalesInvoice;

    public const string Sc = EInvoiceDocumentTypes.SalesCreditMemo;

    /// <summary>The fixed id of D1 when it is received by a direct <c>e-invoice.receive</c> (not by the worker).</summary>
    public static readonly Guid D1Id = new("00000000-0000-4000-8000-0000000ed001");

    /// <summary>The modules: the sales and purchasing company, documents, e-invoicing, the test providers and the country packs, in hook order.</summary>
    public static IModule[] AllModules(TestJsonFormat? format = null, string environment = EInvoiceEnvironments.Local) =>
    [
        new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new BankModule(), new DocumentsModule(),
        new EInvoicingModule(), new TestProvidersModule(format ?? new TestJsonFormat(), environment), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    public static Guid Id() => Guid.NewGuid();

    public static CreateCompany NewCompany() => new(Id(), Company.Value, CompanyName, CompanyRegNo, "EUR", "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack() => new(Id(), EstonianLocalizationModule.PackCode);

    /// <summary>
    /// The seller: since #282 the finance company details (spec seller-master-data D1), printing bank account LHV
    /// (<see cref="BankLhv"/>, which must exist first).
    /// </summary>
    public static SetCompanyDetails Profile() =>
        new(Id(), CompanyName, CompanyRegNo, CompanyVatNo, new PostalAddress("Narva mnt 5", PostalCode: "10117", City: "Tallinn"), "arved@demo.ee", "+372 600 0000", "demo.ee", [Iban]);

    /// <summary>The company bank account LHV "LHV Pank" the seller prints (bank spec B1).</summary>
    public static CreateBankAccount BankLhv() => new(Id(), "LHV", "LHV Pank", Iban, EstonianAccounts.Bank, null, Bic);

    /// <summary>The document profile: only the default language since #282.</summary>
    public static SetCompanyDocumentProfile DocumentProfile() => new(Id(), DocumentLanguages.Et);

    public static CreateCustomer NewCustomer() =>
        new(Id(), CustomerC, CustomerName, EstonianPostingGroups.Domestic, 14, CustomerRegNo, CustomerVatNo, CustomerAddress, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    /// <summary>Customer B "Beta AS" with a name only.</summary>
    public static CreateCustomer NewCustomerB() => new(Id(), CustomerB, "Beta AS", EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    /// <summary>An EU customer with an address but neither a registration nor a VAT number (BR-AE-02).</summary>
    public static CreateCustomer NewCustomerEuWithoutIds() => new(Id(), CustomerEu, "Gamma GmbH", EstonianPostingGroups.EuropeanUnion, 14, null, null, "Hauptstr. 1, Berlin", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.NonEu);

    public static CreateVendor NewVendorV() => new(Id(), VendorV, VendorVName, EstonianPostingGroups.Domestic, 14, VendorVReg, VendorVVat, VendorVAddress, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    /// <summary>Vendor W "Cloudware Ltd": EU, VAT number only.</summary>
    public static CreateVendor NewVendorW() => new(Id(), VendorW, "Cloudware Ltd", EstonianPostingGroups.EuropeanUnion, 30, null, "IE6388047V", "1 Dock Road, Dublin", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Eu);

    /// <summary>The C moves of the party-snapshot spec: name, VAT number and address change after posting.</summary>
    public static UpdateCustomer CustomerMoves() => new(Id(), CustomerC, Name: "Acme Group OÜ", VatNumber: Optional.Of("EE199999999"), Address: Optional.Of("Narva mnt 5, Tartu"));

    public static SetUpEInvoicing SetUp(bool autoSend = false, bool receive = true) => new(Id(), FakeChannel.ChannelCode, TestJsonFormat.FormatCode, autoSend, receive);

    public static SalesLine Line(decimal quantity, decimal unitPrice, string description = "Consulting", string taxCategory = EstonianTaxCategories.Standard) =>
        new(description, quantity, unitPrice, EstonianPostingGroups.Services, taxCategory);

    /// <summary>SI-1: 3 × 100.00 "Consulting" + 1 × 50.00 "Travel" at 24% to C on 5 Nov 2026.</summary>
    public static PostSalesInvoice Si1() => new(Id(), CustomerC, Nov5, [Line(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Travel")]);

    public static PostSalesCreditMemo CreditSi1() => new(Id(), "SI-1", Nov6);

    public static SendEInvoice Send(string number = "SI-1", string type = Si, string? reason = null) => new(Id(), type, number, reason);

    /// <summary>The company set up with the pack, profile, customer C and vendor V; then <paramref name="more"/>, each as its own plan by a person.</summary>
    public static Command[] Basics(params Command[] more) => [NewCompany(), ApplyPack(), BankLhv(), DocumentProfile(), Profile(), NewCustomer(), NewVendorV(), .. more];

    /// <summary>A kernel with <see cref="Basics"/>; then <paramref name="more"/>.</summary>
    public static InMemoryKernel NewKernel(TimeProvider? time, params Command[] more) => NewKernel(time, null, more);

    /// <summary>A kernel with <see cref="Basics"/> and a given test format; then <paramref name="more"/>.</summary>
    public static InMemoryKernel NewKernel(TimeProvider? time, TestJsonFormat? format, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules(format)), time);
        Given(kernel, Person, Basics(more));
        return kernel;
    }

    /// <summary>A scenario with <see cref="Basics"/>.</summary>
    public static Scenario WithCompany(TestJsonFormat? format = null) => Scenario.For(AllModules(format)).GivenExecutedAs(TestContexts.SignedInNow, Basics());

    public static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(SignIn(kernel, context), CommandPlan.Of(command));
            Assert.True(
                result.Committed && result.Succeeded,
                $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    public static ExecutionResult Run(InMemoryKernel kernel, Command command, CommandContext? context = null) =>
        kernel.Execute(SignIn(kernel, context ?? Person), CommandPlan.Of(command));

    /// <summary>A person without a sign-in time is taken as signed in now by the kernel's clock (#282 review: seller and bank account changes need a recent sign-in).</summary>
    public static CommandContext SignIn(InMemoryKernel kernel, CommandContext context) =>
        context.Actor.Kind == ActorKind.Person && context.SignedInAt is null ? context with { SignedInAt = kernel.UtcNow } : context;

    public static ExecutionResult RunOk(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var result = Run(kernel, command, context);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    public static string Json(object? value) => KernelJson.Canonical(value);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static TypedError Error(ExecutionResult result, string code) => Assert.Single(result.Errors, e => e.Code == code);

    public static T OneEvent<T>(ExecutionResult result)
        where T : Event => Assert.Single(result.Events.Select(e => e.Event).OfType<T>());

    public static IReadOnlyList<T> Logged<T>(InMemoryKernel kernel)
        where T : Event => [.. kernel.Log.Select(e => e.Event).OfType<T>()];

    public static RecordedEvent LoggedEvent<T>(InMemoryKernel kernel, Func<T, bool>? where = null)
        where T : Event => Assert.Single(kernel.Log, e => e.Event is T t && (where?.Invoke(t) ?? true));

    public static StreamId Outbound(string number = "SI-1", string type = Si) => EInvoicingStreams.Outbound(Company, type, number);

    public static StreamId Inbound(Guid id) => EInvoicingStreams.Inbound(Company, id);

    public static OutboundEInvoiceState? OutboundState(InMemoryKernel kernel, string number = "SI-1", string type = Si) =>
        kernel.State<OutboundEInvoiceState>(Outbound(number, type));

    public static InboundEInvoiceState? InboundState(InMemoryKernel kernel, Guid id) => kernel.State<InboundEInvoiceState>(Inbound(id));

    // ---- The expected models -------------------------------------------------------------------------------------

    public static EInvoiceParty Seller() =>
        new(CompanyName, CompanyRegNo, CompanyVatNo, new EInvoiceAddress(CompanyAddress, null, null, "EE"), new EInvoiceElectronicAddress("0191", CompanyRegNo));

    public static EInvoiceParty Buyer() =>
        new(CustomerName, CustomerRegNo, CustomerVatNo, new EInvoiceAddress(CustomerAddress, null, null, "EE"), new EInvoiceElectronicAddress("0191", CustomerRegNo));

    /// <summary>Spec N4: the model of SI-1 (with the Estonian pack's electronic addresses, N11).</summary>
    public static EInvoice Si1Model() => new(
        EInvoiceKind.Invoice,
        "SI-1",
        Nov5,
        Nov19,
        null,
        "EUR",
        null,
        null,
        "13",
        null,
        Seller(),
        Buyer(),
        [new EInvoicePaymentAccount(Iban, Bic, null)],
        [
            new EInvoiceLine("1", "Consulting", 3m, "C62", 100.00m, 300.00m, new EInvoiceVatCategory("S", 24m)),
            new EInvoiceLine("2", "Travel", 1m, "C62", 50.00m, 50.00m, new EInvoiceVatCategory("S", 24m)),
        ],
        [new EInvoiceVatBreakdown("S", 24m, 350.00m, 84.00m, null, null)],
        new EInvoiceTotals(350.00m, 0m, 0m, 350.00m, 84.00m, null, 434.00m, 0m, 0m, 434.00m),
        []);

    /// <summary>
    /// Spec N8: the model of SC-1 crediting SI-1 on 6 Nov: positive amounts, SI-1 as preceding invoice, and the seller's
    /// account like SI-1's (e-invoice-channel-seams decision 30, #339: a credit note carries the seller's accounts).
    /// </summary>
    public static EInvoice Sc1Model() => Si1Model() with
    {
        Kind = EInvoiceKind.CreditNote,
        Number = "SC-1",
        IssueDate = Nov6,
        DueDate = null,
        PaymentReference = null,
        PrecedingInvoice = new EInvoicePrecedingInvoice("SI-1", Nov5),
    };

    /// <summary>D1: vendor V's invoice A-1001 to Demo OÜ, 2 × 150.00 "Paper" + 1 × 40.00 "Courier" at S 24%.</summary>
    public static EInvoice D1(string number = "A-1001", string? sellerReg = VendorVReg, string? sellerVat = VendorVVat, decimal? total = null) => new(
        EInvoiceKind.Invoice,
        number,
        Nov3,
        Nov17,
        null,
        "EUR",
        null,
        null,
        "1234561",
        null,
        new EInvoiceParty(VendorVName, sellerReg, sellerVat, new EInvoiceAddress(VendorVAddress, null, null, "EE"), null),
        new EInvoiceParty(CompanyName, CompanyRegNo, CompanyVatNo, new EInvoiceAddress(CompanyAddress, null, null, "EE"), null),
        [new EInvoicePaymentAccount(VendorIban, null, null)],
        [
            new EInvoiceLine("1", "Paper", 2m, "C62", 150.00m, 300.00m, new EInvoiceVatCategory("S", 24m)),
            new EInvoiceLine("2", "Courier", 1m, "C62", 40.00m, 40.00m, new EInvoiceVatCategory("S", 24m)),
        ],
        [new EInvoiceVatBreakdown("S", 24m, 340.00m, 81.60m, null, null)],
        new EInvoiceTotals(340.00m, 0m, 0m, 340.00m, 81.60m, null, total ?? 421.60m, 0m, 0m, total ?? 421.60m),
        []);

    /// <summary>The bytes of a model in the test format.</summary>
    public static byte[] Bytes(EInvoice invoice, string fileId = "d1") => new TestJsonFormat().Serialize(invoice, new EInvoiceSerializeContext(fileId, Nov3));

    /// <summary>A direct <c>e-invoice.receive</c> of a model, as the worker would issue it.</summary>
    public static ReceiveEInvoice Receive(EInvoice? invoice, Guid? inboundId = null, Guid? vendorId = null, string? sha = null, string messageId = "m-1", IReadOnlyList<EInvoiceProblem>? problems = null)
    {
        var bytes = invoice is null ? Encoding.UTF8.GetBytes("garbage " + messageId) : Bytes(invoice, messageId);
        return new ReceiveEInvoice(
            Id(),
            inboundId ?? Id(),
            FakeChannel.ChannelCode,
            messageId,
            sha ?? Sha256(bytes),
            bytes.Length,
            invoice is null ? null : TestJsonFormat.FormatCode,
            invoice,
            problems ?? (invoice is null ? [new EInvoiceProblem(EInvoiceErrors.UnknownFormat, "No format recognizes the file.")] : []),
            VendorId: vendorId);
    }

    /// <summary>The purchase invoice that books D1 (purchases P21's lines), linked to the inbound e-invoice.</summary>
    public static PostPurchaseInvoice BookD1(Guid inboundId, Guid? vendor = null, string number = "A-1001", PurchaseLine[]? lines = null, string? currency = null) =>
        new(
            Id(),
            vendor ?? VendorV,
            number,
            Nov3,
            Nov5,
            lines ?? [new PurchaseLine("Paper", 2m, 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard), new PurchaseLine("Courier", 1m, 40.00m, "4100", EstonianTaxCategories.Standard)],
            DueDate: Nov17,
            Currency: currency,
            InboundEInvoiceId: inboundId);
}

/// <summary>
/// The test format <c>test-json</c> (spec "Test data"): the model as JSON in an envelope <c>{"testJson":1,...}</c>.
/// Its own rule TEST-01 refuses invoice numbers longer than <see cref="MaxNumberLength"/> (spec N19). Unlike the real
/// formats it keeps notes on parse, so the core test of N44 proves the receive handler drops them itself.
/// </summary>
public sealed class TestJsonFormat(int maxNumberLength = 10) : IEInvoiceFormat
{
    public const string FormatCode = "test-json";

    private static readonly byte[] Marker = Encoding.UTF8.GetBytes("{\"testJson\":");

    public int MaxNumberLength => maxNumberLength;

    public string Code => FormatCode;

    public string MediaType => "application/json";

    public string FileExtension => ".json";

    public bool Recognizes(ReadOnlySpan<byte> content) => content.StartsWith(Marker);

    public IReadOnlyList<TypedError> Validate(EInvoice invoice) =>
        invoice.Number.Length > maxNumberLength
            ? [new TypedError(EInvoiceErrors.BusinessRule, $"The test format takes numbers of at most {maxNumberLength} characters.", "invoice.number", "TEST-01")]
            : [];

    public byte[] Serialize(EInvoice invoice, EInvoiceSerializeContext context) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Envelope(1, context.FileId, context.FileDate, invoice), KernelJson.Options));

    public EInvoiceParseResult Parse(ReadOnlyMemory<byte> content)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(content.Span, KernelJson.Options);
            return envelope?.Invoice is { } invoice
                ? new EInvoiceParseResult(invoice, [])
                : new EInvoiceParseResult(null, [new EInvoiceProblem(EInvoiceErrors.FieldInvalid, "No invoice in the envelope.")]);
        }
        catch (JsonException e)
        {
            return new EInvoiceParseResult(null, [new EInvoiceProblem(EInvoiceErrors.FieldInvalid, e.Message)]);
        }
    }

    private sealed record Envelope(int TestJson, string FileId, DateOnly FileDate, EInvoice Invoice);
}

/// <summary>
/// The test channel <c>fake</c>: records every call, answers "already sent" to a repeated message key, rejects on
/// demand, reports statuses the test sets, knows receivers by registration number (or name when there is none) and
/// holds an inbox that it lists on every fetch (like a channel without "mark as read").
/// </summary>
public sealed class FakeChannel : IEInvoiceChannel
{
    public const string ChannelCode = "fake";

    private readonly ConcurrentQueue<EInvoiceOutboundMessage> _sends = new();
    private readonly ConcurrentDictionary<Guid, string> _accepted = new();
    private int _fetches;
    private int _receiverChecks;

    public static EInvoiceChannelInfo Info { get; } = new(ChannelCode, [TestJsonFormat.FormatCode], Sends: true, Receives: true) { Environment = EInvoiceEnvironments.Local };

    public string Code => ChannelCode;

    public bool Unavailable { get; set; }

    /// <summary>When it returns a problem, the send is refused with it.</summary>
    public Func<EInvoiceOutboundMessage, EInvoiceProblem?>? Reject { get; set; }

    /// <summary>Registration numbers (or names, for parties without one) of receivers.</summary>
    public HashSet<string> Receivers { get; } = new(StringComparer.Ordinal) { EInvoicingTestData.CustomerRegNo };

    public ConcurrentDictionary<string, EInvoiceDeliveryReport?> Statuses { get; } = new(StringComparer.Ordinal);

    public List<EInvoiceInboundMessage> Inbox { get; } = [];

    public IReadOnlyList<EInvoiceOutboundMessage> Sends => [.. _sends];

    public int Fetches => _fetches;

    public int ReceiverChecks => _receiverChecks;

    public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (Unavailable)
        {
            throw new EInvoiceChannelUnavailableException("The fake channel is down.");
        }

        _sends.Enqueue(message);
        if (Reject?.Invoke(message) is { } problem)
        {
            return Task.FromResult(EInvoiceSendResult.Refused(problem));
        }

        if (_accepted.TryGetValue(message.MessageKey, out var existing))
        {
            return Task.FromResult(EInvoiceSendResult.Ok(existing, alreadySent: true));
        }

        var id = _accepted.GetOrAdd(message.MessageKey, _ => "msg-" + (_accepted.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Task.FromResult(EInvoiceSendResult.Ok(id));
    }

    public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default)
    {
        if (Unavailable)
        {
            throw new EInvoiceChannelUnavailableException("The fake channel is down.");
        }

        return Task.FromResult(Statuses.TryGetValue(messageId, out var report) ? report : null);
    }

    public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(buyer);
        if (Unavailable)
        {
            throw new EInvoiceChannelUnavailableException("The fake channel is down.");
        }

        Interlocked.Increment(ref _receiverChecks);
        return Task.FromResult(Receivers.Contains(buyer.RegistrationNumber ?? buyer.Name));
    }

    public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default)
    {
        if (Unavailable)
        {
            throw new EInvoiceChannelUnavailableException("The fake channel is down.");
        }

        Interlocked.Increment(ref _fetches);
        return Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([.. Inbox]);
    }
}

/// <summary>Offers the test format and the test channel the way a localization module offers its own.</summary>
public sealed class TestProvidersModule(TestJsonFormat format, string environment = EInvoiceEnvironments.Local) : IModule, IEInvoiceProviderSource
{
    public string Name => "test.e-invoicing-providers";

    public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

    public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [format];

    public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() => [FakeChannel.Info with { Environment = environment }];
}

/// <summary>A PDF renderer for tests: <c>%PDF-1.7 fake</c> plus the SHA-256 of the HTML.</summary>
public sealed class FakePdfRenderer : IPdfRenderer
{
    public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(html);
        return Task.FromResult(new RenderedPdf(
            Encoding.ASCII.GetBytes("%PDF-1.7 fake " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)))),
            "fake 1.0"));
    }
}

/// <summary>An <see cref="IBlobStore"/> in memory.</summary>
public sealed class MemoryBlobStore : IBlobStore
{
    private readonly ConcurrentDictionary<BlobKey, byte[]> _blobs = new();

    public IReadOnlyDictionary<BlobKey, byte[]> Blobs => _blobs;

    public async Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        _blobs[key] = buffer.ToArray();
    }

    public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream?>(_blobs.TryGetValue(key, out var bytes) ? new MemoryStream(bytes, writable: false) : null);

    public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => Task.FromResult(_blobs.ContainsKey(key));

    public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default)
    {
        _blobs.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

/// <summary>A clock the test moves by hand.</summary>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>A kernel that refuses (throws) the next <paramref name="failures"/> executions, as a crash between the channel call and the record would.</summary>
public sealed class CrashingKernel(IKernel inner, int failures = 1) : IKernel
{
    private int _left = failures;

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        Interlocked.Decrement(ref _left) >= 0
            ? throw new IOException("The connection to the database was lost.")
            : inner.ExecuteAsync(context, plan, cancellationToken);
}

/// <summary>
/// The workers over an in-memory kernel: the documents render worker (fake PDF renderer), the e-invoicing outbound and
/// inbound workers with the fake channel, one memory content store, and a hand-moved clock.
/// </summary>
public sealed class EInvoicingRig
{
    /// <param name="kernel">The tenant's kernel (the in-memory kernel holds one tenant).</param>
    /// <param name="clock">The clock.</param>
    /// <param name="outboundKernel">The kernel the outbound worker executes on; null for <paramref name="kernel"/>.</param>
    /// <param name="options">The outbound worker's settings.</param>
    /// <param name="tenant">The tenant the workers run for; null for <see cref="EInvoicingTestData.Tenant"/>.</param>
    /// <param name="channel">The channel; pass one channel to several rigs to share it between tenants, as the host does.</param>
    public EInvoicingRig(InMemoryKernel kernel, TestClock clock, IKernel? outboundKernel = null, EInvoiceWorkerOptions? options = null, TenantId? tenant = null, FakeChannel? channel = null)
    {
        Kernel = kernel;
        Clock = clock;
        Tenant = tenant ?? EInvoicingTestData.Tenant;
        Channel = channel ?? new FakeChannel();
        Content = new ContentStore(Blobs);
        var modules = EInvoicingTestData.AllModules();
        Providers = EInvoiceProviders.Of(modules);
        Render = new DocumentRenderWorker(kernel, kernel, new FakePdfRenderer(), Content, TemplateSelector.SystemTemplatesOf(modules), Tenant);
        Outbound = new EInvoiceOutboundWorker(outboundKernel ?? kernel, kernel, Content, Providers, [Channel], Tenant, options);
        Inbound = new EInvoiceInboundWorker(kernel, kernel, Content, Providers, [Channel], Tenant, clock);
    }

    public InMemoryKernel Kernel { get; }

    public TestClock Clock { get; }

    public TenantId Tenant { get; }

    public FakeChannel Channel { get; }

    public MemoryBlobStore Blobs { get; } = new();

    public ContentStore Content { get; }

    public EInvoiceProviderSet Providers { get; }

    public DocumentRenderWorker Render { get; }

    public EInvoiceOutboundWorker Outbound { get; }

    public EInvoiceInboundWorker Inbound { get; }

    /// <summary>A rig over a fresh kernel with <see cref="EInvoicingTestData.Basics"/> and then <paramref name="more"/>.</summary>
    public static EInvoicingRig Create(params Command[] more)
    {
        var clock = new TestClock(EInvoicingTestData.Start);
        return new EInvoicingRig(EInvoicingTestData.NewKernel(clock, more), clock);
    }

    /// <summary>Renders every posted document logged from <paramref name="from"/> on, as the render subscriber would.</summary>
    public async Task RenderFromAsync(int from = 0)
    {
        foreach (var recorded in Kernel.Log.Skip(from).ToArray())
        {
            await Render.HandleAsync(recorded, EInvoicingTestData.Ct);
        }
    }

    /// <summary>Hands every logged event from <paramref name="from"/> on to the outbound worker, in order.</summary>
    public async Task<IReadOnlyList<EInvoiceOutcome>> DeliverFromAsync(int from)
    {
        var outcomes = new List<EInvoiceOutcome>();
        foreach (var recorded in Kernel.Log.Skip(from).ToArray())
        {
            outcomes.Add(await Outbound.HandleAsync(recorded, EInvoicingTestData.Ct));
        }

        return outcomes;
    }

    /// <summary>The one logged event of a type, as committed.</summary>
    public RecordedEvent Logged<T>(Func<T, bool>? where = null)
        where T : Event => EInvoicingTestData.LoggedEvent(Kernel, where);
}
