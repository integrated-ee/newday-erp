using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests.InvoiceDrafts;

/// <summary>
/// The givens of docs/specs/sales-invoice-drafts.md (#350): company EE with the Estonian pack, December 2026 and January
/// 2027 open, the clock on 21 Dec 2026, customers C "Test Customer One" and C2 "Test Customer Two" (domestic, 14 days),
/// content X (net 350.00) and draft D (content X, version 1, its id the saving command's id). Every run simulates before
/// it executes and compares the two (K3).
/// </summary>
internal static class DraftKit
{
    public static readonly Guid C1 = CustomerC;

    public static readonly Guid C2 = CustomerD;

    public const string NameOne = "Test Customer One";

    public const string NameTwo = "Test Customer Two";

    /// <summary>Draft D, and the id of the command that saves it.</summary>
    public static readonly Guid D = new("00000000-0000-4000-8000-0000003500d1");

    /// <summary>A second draft.</summary>
    public static readonly Guid E = new("00000000-0000-4000-8000-0000003500e1");

    public static readonly DateOnly Dec21 = new(2026, 12, 21);

    public static readonly DateOnly Dec22 = new(2026, 12, 22);

    public static TestClock Clock() => new(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));

    public static StreamId Stream(Guid draft) => SalesStreams.InvoiceDraft(Company, draft);

    public static StreamId SI(int no) => SalesStreams.Invoice(Company, "SI-" + no.ToString(CultureInfo.InvariantCulture));

    // --- Commands -----------------------------------------------------------------------------------------------------

    /// <summary>Company, pack, 2027 and both customers.</summary>
    public static Command[] Givens() => [NewCompany(), ApplyPack(), new OpenFiscalYear(Id(), new DateOnly(2027, 1, 1)), NewCustomer(name: NameOne), NewCustomer(C2, name: NameTwo)];

    public static InMemoryKernel DraftBooks(TestClock clock, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        Given(kernel, TestContexts.Default, [.. Givens(), .. more]);
        return kernel;
    }

    public static InMemoryKernel DraftBooks(params Command[] more) => DraftBooks(Clock(), more);

    public static SalesInvoiceDraftLine DLine(decimal? quantity = null, decimal? unitPrice = null, string? description = null) =>
        new(description, quantity, unitPrice, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

    /// <summary>The draft lines of content X: 3 × 100.00 "Consulting" and 1 × 50.00 "Travel", net 350.00.</summary>
    public static SalesInvoiceDraftLine[] XLines(decimal first = 3m) => [DLine(first, 100.00m, "Consulting"), DLine(1m, 50.00m, "Travel")];

    /// <summary>The same content as invoice lines.</summary>
    public static SalesLine[] XInvoiceLines(decimal first = 3m) => [Line(first, 100.00m, "Consulting"), Line(1m, 50.00m, "Travel")];

    /// <summary>Saves content X as a new draft under this id.</summary>
    public static SaveSalesInvoiceDraft SaveX(Guid? id = null, Guid? customer = null) => new(id ?? Id(), customer ?? C1, XLines());

    /// <summary>Saves draft D.</summary>
    public static SaveSalesInvoiceDraft SaveD() => SaveX(D);

    /// <summary>Changes a draft of content X: the whole content again, under a new command id.</summary>
    public static SaveSalesInvoiceDraft Resave(Guid draft, long? version, decimal first = 3m, Guid? customer = null) =>
        new(Id(), customer ?? C1, XLines(first), DraftId: draft, DraftVersion: version);

    public static DiscardSalesInvoiceDraft Discard(Guid draft, long? version = 1) => new(Id(), draft, version);

    /// <summary>"Post D" of the spec: content X on 22 Dec 2026 with the draft members.</summary>
    public static PostSalesInvoice PostX(Guid? draft = null, long? version = 1, decimal first = 3m, Guid? commandId = null, DateOnly? on = null) =>
        new(commandId ?? Id(), C1, on ?? Dec22, XInvoiceLines(first), DraftId: draft, DraftVersion: draft is null ? null : version);

    // --- Results ------------------------------------------------------------------------------------------------------

    public static SalesInvoiceDraftState StateOf(InMemoryKernel kernel, Guid draft)
    {
        var state = kernel.State<SalesInvoiceDraftState>(Stream(draft));
        Assert.True(state is not null, $"Draft {draft} must have a state.");
        return state;
    }

    public static long VersionOf(InMemoryKernel kernel, Guid draft) => kernel.Load(Stream(draft)).Version;

    /// <summary>The draft is open, at this version, with this net.</summary>
    public static void AssertOpen(InMemoryKernel kernel, Guid draft, long version = 1, decimal net = 350.00m)
    {
        var state = StateOf(kernel, draft);
        Assert.Equal((SalesInvoiceDraftStatus.Draft, (string?)null, net, version), (state.Status, state.InvoiceNo, state.Content.Net, VersionOf(kernel, draft)));
    }

    public static Event[] EventsOf(InMemoryKernel kernel, Guid draft) => [.. kernel.Log.Where(e => e.Stream == Stream(draft)).OrderBy(e => e.Version).Select(e => e.Event)];

    public static SalesInvoicePosted[] Invoices(InMemoryKernel kernel) => [.. kernel.Log.Select(e => e.Event).OfType<SalesInvoicePosted>()];

    /// <summary>The one saved event of a result, on the draft's stream.</summary>
    public static SalesInvoiceDraftSaved Saved(ExecutionResult result, Guid draft)
    {
        var emitted = Assert.Single(result.Events);
        Assert.Equal(Stream(draft), emitted.Stream);
        return Assert.IsType<SalesInvoiceDraftSaved>(emitted.Event);
    }

    /// <summary>The refusal is exactly this error with these args (a null value: the arg must be missing).</summary>
    public static TypedError OnlyArgs(IReadOnlyList<TypedError> errors, string code, string field, string rule, params (string Name, string? Value)[] args)
    {
        var error = Only(errors, code, field, rule);
        foreach (var (name, value) in args)
        {
            Assert.Equal(value, error.Args?.GetValueOrDefault(name));
        }

        return error;
    }

    public static TypedError Closed(IReadOnlyList<TypedError> errors, string status, string? invoiceNo = null) =>
        OnlyArgs(errors, SalesErrors.InvoiceDraftClosed, "draftId", "draft-open", ("status", status), ("invoiceNo", invoiceNo));

    public static TypedError Conflict(IReadOnlyList<TypedError> errors, long version) =>
        OnlyArgs(errors, SalesErrors.InvoiceDraftVersionConflict, "draftVersion", "draft-version-current", ("version", version.ToString(CultureInfo.InvariantCulture)));

    public static TypedError VersionRequired(IReadOnlyList<TypedError> errors) =>
        OnlyArgs(errors, SalesErrors.InvoiceDraftVersionRequired, "draftVersion", "draft-version-given");

    public static TypedError NotFound(IReadOnlyList<TypedError> errors) =>
        OnlyArgs(errors, SalesErrors.InvoiceDraftNotFound, "draftId", "draft-exists");

    // --- Reads --------------------------------------------------------------------------------------------------------

    public static ReadScope Scope(InMemoryKernel kernel, CompanyId? company = null) => new(TestContexts.Default.Tenant, company ?? Company, kernel, kernel, kernel.Explainer());

    /// <summary>The draft's record as the API writes it, or null; and its version.</summary>
    public static async Task<(JsonObject Values, long Version)?> FindRecordAsync(ReadScope scope, ModuleCatalog catalog, Guid draft)
    {
        var definition = Assert.Single(catalog.RecordReads, r => r.Entity == SalesReadNames.InvoiceDraft);
        var snapshot = await definition.Read(scope, draft.ToString("D"), Ct);
        return snapshot is null ? null : (JsonNode.Parse(KernelJson.Serialize(snapshot.Values))!.AsObject(), snapshot.Version);
    }

    public static async Task<(JsonObject Values, long Version)> RecordAsync(InMemoryKernel kernel, Guid draft)
    {
        var record = await FindRecordAsync(Scope(kernel), kernel.Catalog, draft);
        Assert.True(record is not null, $"Draft {draft} must have a record.");
        return record.Value;
    }

    /// <summary>The rows of the draft list as the API writes them, every page.</summary>
    public static async Task<JsonObject[]> ListAsync(ReadScope scope, ModuleCatalog catalog, QueryRequest? request = null)
    {
        var definition = Assert.Single(catalog.Queries, q => q.Name == SalesReadNames.InvoiceDraftList);
        var next = request ?? new QueryRequest(new Dictionary<string, string>(), null, 50);
        var rows = new List<JsonObject>();
        for (var guard = 0; guard < 1000; guard++)
        {
            var page = await definition.Read(scope, next, Ct);
            rows.AddRange(page.Rows.Select(r => JsonNode.Parse(KernelJson.Serialize(r))!.AsObject()));
            if (page.Next is null)
            {
                return [.. rows];
            }

            next = next with { After = page.Next };
        }

        throw new InvalidOperationException("The draft list did not end.");
    }

    public static Task<JsonObject[]> ListAsync(InMemoryKernel kernel, QueryRequest? request = null) => ListAsync(Scope(kernel), kernel.Catalog, request);

    public static async Task<Guid[]> ListedAsync(InMemoryKernel kernel, QueryRequest? request = null) =>
        [.. (await ListAsync(kernel, request)).Select(r => Guid.Parse(Text(r["id"])!))];

    public static string? Text(JsonNode? node) => node is null ? null : node.GetValue<string>();

    public static decimal? Dec(JsonNode? node) => node is null ? null : decimal.Parse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>A reference's id: written as the id itself or as <c>{ id, label }</c>.</summary>
    public static string? RefId(JsonNode? node) => node is JsonObject o ? Text(o["id"]) : Text(node);

    // --- Sending a record's content back ------------------------------------------------------------------------------

    private static readonly string[] ContentMembers = ["postingDate", "documentDate", "supplyDate", "dueDate", "currency", "reference", "quoteId", "issuedNo", "custom"];

    private static readonly string[] LineMembers = ["description", "quantity", "unitPrice", "productGroup", "taxCategory", "dimensions", "shipmentNo", "shipmentLineNo", "supplyDate"];

    /// <summary>The members a record's prefill sends: every content member of the draft, by name, its id and its version.</summary>
    private static JsonObject Content(JsonObject record, long version)
    {
        var body = new JsonObject
        {
            ["commandId"] = Guid.NewGuid().ToString("D"),
            ["customerId"] = RefId(record["customer"]),
            ["draftId"] = Text(record["id"]),
            ["draftVersion"] = version,
        };
        foreach (var member in ContentMembers)
        {
            Assert.True(record.ContainsKey(member), $"The record must have the member {member}.");
            body[member] = member == "quoteId" ? RefId(record[member]) : record[member]?.DeepClone();
        }

        var lines = new JsonArray();
        foreach (var line in record["lines"]!.AsArray())
        {
            var copy = new JsonObject();
            foreach (var member in LineMembers)
            {
                Assert.True(line!.AsObject().ContainsKey(member), $"A record line must have the member {member}.");
                copy[member] = line[member]?.DeepClone();
            }

            lines.Add((JsonNode)copy);
        }

        body["lines"] = lines;
        return body;
    }

    /// <summary>What the record returns, sent back in <c>sales.save-invoice-draft</c>.</summary>
    public static SaveSalesInvoiceDraft SaveBack(JsonObject record, long version) =>
        JsonSerializer.Deserialize<SaveSalesInvoiceDraft>(Content(record, version), KernelJson.Options)!;

    /// <summary>What the record returns, sent back in <c>sales.post-invoice</c>; a draft without a posting date gets <paramref name="on"/>.</summary>
    public static PostSalesInvoice PostBack(JsonObject record, long version, DateOnly on)
    {
        var body = Content(record, version);
        body["postingDate"] ??= on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return JsonSerializer.Deserialize<PostSalesInvoice>(body, KernelJson.Options)!;
    }

    // --- What a draft must not touch -----------------------------------------------------------------------------------

    /// <summary>Everything but the drafts' own streams: ledger, numbers and every other stream's version and state (DR101).</summary>
    public static string Outside(InMemoryKernel kernel) => Json(new
    {
        Journal = kernel.Journal.Count,
        Numbers = kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => n.Key + "#" + n.Value).ToArray(),
        Records = kernel.RecordVersions.Count,
        States = kernel.Streams().Where(s => s.Key.Category != SalesStreams.InvoiceDraftCategory)
            .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => s.Key + "@" + s.Value.Version + "=" + Json(s.Value.State)).ToArray(),
    });

    /// <summary>The distinct names a decided plan touches: streams read and written, records saved, series drawn from.</summary>
    public static HashSet<string> Names(ExecutionResult result)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in result.Steps)
        {
            names.UnionWith(step.Reads.Select(r => r is NumberRead n ? "series " + n.Series : r.Stream.ToString()));
            names.UnionWith(step.Events.Select(e => e.Stream.ToString()));
            names.UnionWith(step.Records.Select(r => r.Record.ToString()));
        }

        return names;
    }

    // --- Custom fields on the sales invoice ----------------------------------------------------------------------------

    public static AddCustomField InvoiceField(string name, bool required = false) =>
        Field(name, CustomFieldType.Text, InvoiceEntity) with { Required = required };
}
