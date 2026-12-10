using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using NewDay.Platform;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Shared givens of the documents spec (docs/specs/slice-2/documents.md): company "Demo OÜ" (12345678, EUR, EE,
/// fiscal year from 1 Jan 2026), the Estonian pack, customer C "Acme OÜ" with every optional text, and SI-1 = spec V1.
/// Every command runs in <see cref="TestContexts.Default"/>.
/// </summary>
public static class DocumentsTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public static readonly TenantId Tenant = TestContexts.Default.Tenant;

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");

    public static readonly Guid CustomerD = new("00000000-0000-4000-8000-00000000c0d1");

    public const string CustomerName = "Acme OÜ";

    public const string CustomerRegNo = "10000001";

    public const string CustomerVatNo = "EE100000001";

    public const string CustomerAddress = "Tartu mnt 1, Tallinn";

    public const string CompanyName = "Demo OÜ";

    public const string CompanyRegNo = "12345678";

    public const string CompanyAddress = "Narva mnt 5, 10117 Tallinn";

    public const string CompanyVatNo = "EE123456780";

    /// <summary>A valid IBAN (ISO 13616 check digits 38).</summary>
    public const string Iban = "EE382200221020145685";

    /// <summary>The IBAN of bank account WEST (spec seller-master-data test data; the moved company's account).</summary>
    public const string WestIban = "GB82WEST12345698765432";

    public static readonly DateOnly Nov5 = new(2026, 11, 5);

    public static readonly DateOnly Nov6 = new(2026, 11, 6);

    public static readonly DateOnly Nov19 = new(2026, 11, 19);

    /// <summary>A fixed render time for engine tests.</summary>
    public static readonly DateTimeOffset RenderTime = new(2026, 11, 5, 9, 30, 0, TimeSpan.Zero);

    /// <summary>The modules of a sales company with documents, in hook order.</summary>
    public static IModule[] AllModules() =>
        [new FinanceModule(), new SalesModule(), new PaymentsModule(), new BankModule(), new DocumentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    /// <summary>SI-1's payment reference under the Estonian pack's EE-731 scheme (payments spec Y61).</summary>
    public const string Si1PaymentReference = "13";

    /// <summary>"C moves" (party-snapshot spec): C's name, VAT number and address change after posting (record version 2).</summary>
    public static UpdateCustomer CustomerMoves() => new(Id(), CustomerC, Name: "Acme Group OÜ", VatNumber: Optional.Of("EE199999999"), Address: Optional.Of("Narva mnt 5, Tartu"));

    /// <summary>The payment reference of a posted document's open item, as the worker reads it; null without one.</summary>
    public static string? PaymentReferenceOf(InMemoryKernel kernel, string documentNo) =>
        kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, documentNo))?.Item.PaymentReference;

    public static Guid Id() => Guid.NewGuid();

    public static CreateCompany NewCompany(string country = "EE") =>
        new(Id(), Company.Value, CompanyName, CompanyRegNo, "EUR", country, new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack() => new(Id(), EstonianLocalizationModule.PackCode);

    public static CreateCustomer NewCustomer(Guid? customerId = null, string name = CustomerName) =>
        new(Id(), customerId ?? CustomerC, name, EstonianPostingGroups.Domestic, 14, CustomerRegNo, CustomerVatNo, CustomerAddress, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    /// <summary>The document profile: since #282 only the default language (spec seller-master-data decision 7).</summary>
    public static SetCompanyDocumentProfile Profile(string defaultLanguage = DocumentLanguages.Et) => new(Id(), defaultLanguage);

    /// <summary>Bank account LHV "LHV Pank" (bank spec B1), the one D1 prints.</summary>
    public static CreateBankAccount BankLhv() => new(Id(), "LHV", "LHV Pank", Iban, EstonianAccounts.Bank, null, "LHVBEE22");

    /// <summary>Bank account WEST "Westbank", the one "the company moves" prints.</summary>
    public static CreateBankAccount BankWest() => new(Id(), "WEST", "Westbank", WestIban, EstonianAccounts.Bank, null, "WESTGB22");

    /// <summary>The company's address of D1 (spec seller-master-data): one line "Narva mnt 5, 10117 Tallinn".</summary>
    public static PostalAddress SellerAddress() => new("Narva mnt 5", PostalCode: "10117", City: "Tallinn");

    /// <summary>D1 (spec seller-master-data): the seller documents printed from the profile before #282, now finance company details.</summary>
    public static SetCompanyDetails Seller() =>
        new(Id(), CompanyName, CompanyRegNo, CompanyVatNo, SellerAddress(), "arved@demo.ee", "+372 600 0000", "demo.ee", [Iban]);

    /// <summary>The seller's setup: bank accounts LHV and WEST, the document profile in <paramref name="defaultLanguage"/> and D1.</summary>
    public static Command[] SellerSetup(string defaultLanguage = DocumentLanguages.Et) => [BankLhv(), BankWest(), Profile(defaultLanguage), Seller()];

    /// <summary>A document profile as stored before #282, with the legacy seller fields (D1's values).</summary>
    public static CompanyDocumentProfile LegacyProfile() =>
        new(DocumentLanguages.Et, CompanyAddress, CompanyVatNo, "arved@demo.ee", "+372 600 0000", "demo.ee", [new CompanyBankAccount(Iban, "LHV Pank", "LHVBEE22")], 1);

    public static SalesLine Line(decimal quantity, decimal unitPrice, string description = "Consulting", string taxCategory = EstonianTaxCategories.Standard) =>
        new(description, quantity, unitPrice, EstonianPostingGroups.Services, taxCategory);

    /// <summary>Spec V1: 3 × 100.00 and 1 × 50.00 at 24%, to C on 5 Nov 2026.</summary>
    public static PostSalesInvoice V1Invoice() => new(Id(), CustomerC, Nov5, [Line(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Travel")]);

    public static PostSalesCreditMemo CreditMemo(string invoiceNo, DateOnly date) => new(Id(), invoiceNo, date);

    /// <summary>A kernel with the company, the pack, customer C and <see cref="SellerSetup"/>; then <paramref name="more"/>, each its own plan.</summary>
    public static InMemoryKernel NewKernel(TimeProvider? time = null, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), time);
        Given(kernel, [NewCompany(), ApplyPack(), NewCustomer(), .. SellerSetup(), .. more]);
        return kernel;
    }

    /// <summary>A scenario with the company, the pack, customer C and <see cref="SellerSetup"/>.</summary>
    public static Scenario WithCompany() => Scenario.For(AllModules()).GivenExecutedAs(TestContexts.SignedInNow, [NewCompany(), ApplyPack(), NewCustomer(), .. SellerSetup()]);

    public static void Given(InMemoryKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            // A person signed in just now by the kernel's clock: seller and bank account changes need a recent sign-in (#282 review).
            var result = kernel.Execute(TestContexts.SignedIn(kernel.UtcNow), CommandPlan.Of(command));
            Assert.True(
                result.Committed && result.Succeeded,
                $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    public static ExecutionResult Run(InMemoryKernel kernel, Command command) => kernel.Execute(TestContexts.SignedIn(kernel.UtcNow), CommandPlan.Of(command));

    /// <summary>The single recorded event of a type with the given predicate.</summary>
    public static RecordedEvent LoggedEvent<TEvent>(InMemoryKernel kernel, Func<TEvent, bool>? where = null)
        where TEvent : Event =>
        Assert.Single(kernel.Log, e => e.Event is TEvent t && (where?.Invoke(t) ?? true));

    public static string Json(object? value) => KernelJson.Canonical(value);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Lowercase hex SHA-256 of bytes.</summary>
    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>The spec's content hash of rendered HTML, computed here independently of <see cref="RenderedHtml.ContentSha256"/>.</summary>
    public static string HtmlHash(RenderedHtml html) =>
        Sha256(Encoding.UTF8.GetBytes(html.Html + "\0" + (html.HeaderHtml ?? "") + "\0" + (html.FooterHtml ?? "")));

    /// <summary>The record stream text of a posted invoice, as attachments name it.</summary>
    public static string InvoiceRecord(string number) => SalesStreams.Invoice(Company, number).ToString();

    /// <summary>The record stream text of a posted credit memo.</summary>
    public static string CreditMemoRecord(string number) => SalesStreams.CreditMemo(Company, number).ToString();

    /// <summary>A simple valid invoice template using the given body.</summary>
    public static DefineDocumentTemplate Template(string code, string body, string language = DocumentLanguages.En, string documentType = DocumentTypes.SalesInvoice, string? header = null, string? footer = null) =>
        new(Id(), code, documentType, language, "Plain " + code, body, header, footer);

    /// <summary>A body that prints the number and the customer's name.</summary>
    public const string PlainBody = "<h1>{{ document.number }}</h1><p>{{ document.customer.name }}</p>";

    /// <summary>
    /// The visible text of HTML: tags removed, entities decoded, every run of whitespace (including U+00A0) made one
    /// space. For content assertions that must not depend on markup.
    /// </summary>
    public static string Text(string html)
    {
        var noStyle = Regex.Replace(html, "<(style|script)[^>]*>.*?</\\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        var noTags = Regex.Replace(noStyle, "<[^>]+>", " ");
        var decoded = WebUtility.HtmlDecode(noTags);
        return Regex.Replace(decoded, "[\\s\\u00A0]+", " ").Trim();
    }

    /// <summary>The fixed SI-1 model of the engine tests (spec D10's values), built by hand, not by the builder: C's snapshot of record version 1 and payment reference 13.</summary>
    public static SalesInvoiceDocument V1Model(string description1 = "Consulting") => new(
        DocumentContract.Version,
        "SI-1",
        Nov5,
        Nov5,
        Nov5,
        null,
        Nov19,
        "EUR",
        "EUR",
        1m,
        null,
        Si1PaymentReference,
        new DocumentCompany(CompanyName, CompanyRegNo, CompanyVatNo, CompanyAddress, "arved@demo.ee", "+372 600 0000", "demo.ee", [new DocumentBankAccount(Iban, "LHV Pank", "LHVBEE22")]),
        new DocumentParty(CustomerC, CustomerName, CustomerRegNo, CustomerVatNo, CustomerAddress, 1),
        [
            new DocumentLine(1, description1, 3m, 100.00m, 300.00m, EstonianTaxCategories.Standard, 24m, 72.00m),
            new DocumentLine(2, "Travel", 1m, 50.00m, 50.00m, EstonianTaxCategories.Standard, 24m, 12.00m),
        ],
        [new DocumentTaxLine(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, 24m, 350.00m, 84.00m, 84.00m, null)],
        new DocumentTotals(350.00m, 84.00m, 434.00m, 84.00m, 434.00m),
        []);

    /// <summary>
    /// The fixed SC-1 model (credits SI-1 in full on 6 Nov): SI-1's snapshot, and negative amounts as printed
    /// (quantities, line amounts and tax, tax bases and amounts, totals; unit prices and rates stay positive).
    /// </summary>
    public static SalesCreditMemoDocument V1CreditMemoModel()
    {
        var invoice = V1Model();
        return new SalesCreditMemoDocument(
            DocumentContract.Version, "SC-1", Nov6, Nov6, Nov6, "SI-1", Nov5, "EUR", "EUR", 1m,
            invoice.Company,
            invoice.Customer,
            [
                new DocumentLine(1, "Consulting", -3m, 100.00m, -300.00m, EstonianTaxCategories.Standard, 24m, -72.00m),
                new DocumentLine(2, "Travel", -1m, 50.00m, -50.00m, EstonianTaxCategories.Standard, 24m, -12.00m),
            ],
            [new DocumentTaxLine(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, 24m, -350.00m, -84.00m, -84.00m, null)],
            new DocumentTotals(-350.00m, -84.00m, -434.00m, -84.00m, -434.00m),
            []);
    }

    public static RenderSettings Settings(string language = DocumentLanguages.En, bool draft = false) => new(language, RenderTime, draft);

    /// <summary>Renders and fails the test unless the template rendered.</summary>
    public static RenderedHtml RenderOk(TemplateContent content, IDocumentModel model, RenderSettings settings)
    {
        var result = DocumentTemplateEngine.Render(content, model, settings);
        Assert.True(result.Succeeded, "The template must render, but got " + Json(result.Errors));
        return result.Html!;
    }

    /// <summary>The neutral system template of a document type (the documents module's own).</summary>
    public static SystemTemplate Neutral(string documentType) =>
        Assert.Single(new DocumentsModule().SystemTemplates(), t => t.DocumentType == documentType && t.Language == DocumentLanguages.En && t.Country is null);
}

/// <summary>
/// A PDF renderer for tests: returns "%PDF-1.7 fake" plus the SHA-256 of the page HTML, so the bytes depend only on
/// the HTML; records every HTML it got. <see cref="Unavailable"/> makes it throw like an unreachable Gotenberg.
/// </summary>
public sealed class FakePdfRenderer : IPdfRenderer
{
    public const string Version = "fake 1.0";

    private readonly ConcurrentQueue<RenderedHtml> _calls = new();

    public bool Unavailable { get; set; }

    public IReadOnlyList<RenderedHtml> Calls => [.. _calls];

    public static byte[] PdfOf(string html) =>
        Encoding.ASCII.GetBytes("%PDF-1.7 fake " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html))));

    public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (Unavailable)
        {
            throw new PdfRendererUnavailableException("The fake renderer is down.");
        }

        _calls.Enqueue(html);
        return Task.FromResult(new RenderedPdf(PdfOf(html.Html), Version));
    }
}

/// <summary>An <see cref="IBlobStore"/> in memory that counts writes, for content-store and worker tests.</summary>
public sealed class MemoryBlobStore : IBlobStore
{
    private readonly ConcurrentDictionary<BlobKey, byte[]> _blobs = new();
    private int _puts;

    public int Puts => _puts;

    public IReadOnlyDictionary<BlobKey, byte[]> Blobs => _blobs;

    /// <summary>Changes stored bytes behind the store's back (a damaged or tampered blob).</summary>
    public void Tamper(BlobKey key, byte[] bytes) => _blobs[key] = bytes;

    public async Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        _blobs[key] = buffer.ToArray();
        Interlocked.Increment(ref _puts);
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

/// <summary>A worker over an in-memory kernel with a fake renderer and a memory blob store.</summary>
public sealed class WorkerRig
{
    public WorkerRig(InMemoryKernel kernel, IReadOnlyList<SystemTemplate>? systemTemplates = null)
    {
        Kernel = kernel;
        Content = new ContentStore(Blobs);
        Worker = new DocumentRenderWorker(kernel, kernel, Pdf, Content, systemTemplates ?? TemplateSelector.SystemTemplatesOf(DocumentsTestData.AllModules()), DocumentsTestData.Tenant);
    }

    public InMemoryKernel Kernel { get; }

    public FakePdfRenderer Pdf { get; } = new();

    public MemoryBlobStore Blobs { get; } = new();

    public ContentStore Content { get; }

    public DocumentRenderWorker Worker { get; }

    /// <summary>Hands every logged event from position <paramref name="from"/> on to the worker, in order, as the subscriber would.</summary>
    public async Task<IReadOnlyList<RenderOutcome>> DeliverFromAsync(int from)
    {
        var outcomes = new List<RenderOutcome>();
        foreach (var recorded in Kernel.Log.Skip(from).ToArray())
        {
            outcomes.Add(await Worker.HandleAsync(recorded, DocumentsTestData.Ct));
        }

        return outcomes;
    }

    /// <summary>Delivers every event logged so far.</summary>
    public Task<IReadOnlyList<RenderOutcome>> DeliverAllAsync() => DeliverFromAsync(0);
}

/// <summary>A clock the test moves by hand, for commit times.</summary>
/// <param name="start">The first time.</param>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Golden files (spec D39): approved HTML under Golden/, compared byte for byte.</summary>
public static class Golden
{
    /// <summary>Set to 1 to write <c>{name}.received.html</c> next to a missing or different golden file, for review and renaming.</summary>
    public const string AcceptVariable = "NEWDAY_ACCEPT_GOLDEN";

    /// <summary>Fails unless <paramref name="actual"/> equals the golden file <paramref name="name"/> (e.g. <c>system.sales-invoice.en.html</c>).</summary>
    public static void AssertMatches(string name, string actual, string sourceFolder)
    {
        var path = Path.Combine(sourceFolder, "Golden", name);
        var expected = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        if (expected == actual)
        {
            return;
        }

        if (Environment.GetEnvironmentVariable(AcceptVariable) == "1")
        {
            File.WriteAllText(Path.ChangeExtension(path, ".received.html"), actual, new UTF8Encoding(false));
        }

        Assert.Fail(expected is null
            ? $"Golden file {path} is missing. Run with {AcceptVariable}=1, review {Path.GetFileName(Path.ChangeExtension(path, ".received.html"))} and rename it."
            : $"Rendered HTML differs from {path}. If the change is intended, run with {AcceptVariable}=1 and review the .received.html.");
    }

    /// <summary>The source folder of the calling test file's project (where Golden/ lives).</summary>
    public static string SourceFolder([System.Runtime.CompilerServices.CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
}
