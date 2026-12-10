using System.Diagnostics;
using System.Globalization;
using PluginSpike.Host;
using PluginSpike.Policy;
using Spike.Harness;
using Spike.Model;
using Spike.Paths.OwnTables;
using HostParty = PluginSpike.Host.Party;
using PolicyActor = PluginSpike.Policy.Actor;

namespace Spike.Simulate;

/// <summary>What the policy sees of a sales invoice: generated into a JSON Schema the CEL conditions are checked against.</summary>
public sealed record SalesInvoicePolicyView(string CustomerId, string Currency, decimal AmountEur, int LineCount);

/// <summary>
/// The stages the kernel runs before the sales invoice handler, in order:
/// <list type="number">
/// <item><description>a trusted in-process validator (our module code);</description></item>
/// <item><description>the partner validator plugin (Rust, Extism, WASI off, a fresh instance per command,
/// default fuel, memory and time limits). It reads the customer through its <c>read_party</c> host
/// function, which serves the row from the command's snapshot; that row is in the command's read set,
/// so phase 2 checks it like any other read;</description></item>
/// <item><description>the policy engine: CEL conditions type-checked against the generated schema of
/// <see cref="SalesInvoicePolicyView"/>, evaluated on the command, its actor and provenance.</description></item>
/// </list>
/// A refusal at any stage is the command's decision. Require-approval is recorded, not refused: the
/// kernel would park the command for approval, and a simulate shows that outcome.
/// </summary>
internal sealed class SalesInvoiceStages : ICommandStages, IDisposable
{
    public const string CommandType = "sales.post-invoice";

    /// <summary>An agent-submitted sales invoice over €5,000 needs the Sales lead (the design doc's purchase example, for sales).</summary>
    public static readonly PolicyRule LargeAgentInvoice = new(
        Id: "sales-invoice-agent-over-5000",
        AppliesTo: CommandType,
        Summary: "Agent-submitted sales invoice over EUR 5,000 needs the Sales lead",
        Cel: "actor.kind == 'agent' && payload.amountEur > 5000.0",
        JsonLogic: """{"and": [{"==": [{"var": "actor.kind"}, "agent"]}, {">": [{"var": "payload.amountEur"}, 5000]}]}""",
        Outcome: PolicyOutcome.RequireApproval("SalesLead"));

    private static readonly decimal[] VatRates = [0m, 0.09m, 0.13m, 0.24m];

    private readonly PluginHost _plugin;
    private readonly PolicyEngine _policy;
    private readonly SnapshotPartyDirectory _parties = new();
    private readonly PolicyActor _actor;

    public SalesInvoiceStages(PolicyActor actor)
    {
        _actor = actor;
        _plugin = PluginHost.FromFile("validator_rust.wasm", _parties, PluginLimits.Default, InstanceMode.FreshPerCall, withWasi: false);
        _policy = new PolicyEngine(new CelLanguage(), [LargeAgentInvoice, PolicyCatalog.SuggestOnlyAgent],
            new Dictionary<string, Type> { [CommandType] = typeof(CommandEnvelope<SalesInvoicePolicyView>) });
    }

    /// <summary>Time of each stage in the last <see cref="Run"/>, in ms (0 for a stage that did not run).</summary>
    public double LastTrustedHookMs { get; private set; }
    public double LastPluginMs { get; private set; }
    public double LastPolicyMs { get; private set; }

    /// <summary>Plugin input size in bytes, of the last call.</summary>
    public int PluginInputBytes { get; private set; }

    public long RequireApproval => Interlocked.Read(ref _requireApproval);
    public long Allowed => Interlocked.Read(ref _allowed);

    /// <summary>
    /// Plugin calls that did not read the customer exactly once through <c>read_party</c>: must stay 0.
    /// (The version it read is the snapshot's by construction, so that is not a separate check.)
    /// </summary>
    public long UnexpectedPluginReads => Interlocked.Read(ref _unexpectedReads);

    private long _requireApproval, _allowed, _unexpectedReads;

    /// <summary>Counts policy outcomes only while true (off during warm-up and for the commits).</summary>
    public bool Record { get; set; } = true;

    public IReadOnlyList<Read> Reads(Command command) => command switch
    {
        PostSalesInvoice c => [Read.Party(c.CustomerId, forWrite: false)],
        _ => [],
    };

    public string? Run(Command command, Snapshot snapshot)
    {
        LastTrustedHookMs = LastPluginMs = LastPolicyMs = 0;
        if (command is not PostSalesInvoice invoice) return null;

        // 1. Trusted in-process validator.
        var t = Stopwatch.StartNew();
        var trusted = TrustedValidate(invoice);
        LastTrustedHookMs = t.Elapsed.TotalMilliseconds;
        if (trusted is not null) return trusted;

        // 2. Partner plugin. Its only read goes through the snapshot the handler decides on.
        t.Restart();
        var party = snapshot.Party(invoice.CustomerId);
        var json = SampleData.ToJson(ToPluginInvoice(invoice));
        PluginInputBytes = System.Text.Encoding.UTF8.GetByteCount(json);
        PluginResult<ValidationResult> result;
        using (SnapshotPartyDirectory.Serve(invoice, party))
            result = _plugin.Validate(json);
        LastPluginMs = t.Elapsed.TotalMilliseconds;
        if (!result.Ok) return "plugin." + result.Error!.Code;
        if (result.Call.Reads.Count != 1 || result.Call.Reads[0].Key != invoice.CustomerId.ToString()) Interlocked.Increment(ref _unexpectedReads);
        if (!result.Value!.Valid) return "plugin.invalid:" + string.Join(',', result.Value.Errors.Select(e => e.Code));

        // 3. Policy.
        t.Restart();
        var rate = snapshot.Rate(invoice.Currency);
        var amountEur = invoice.Lines.Sum(l => Posting.ToLocal(Posting.Round(l.Quantity * l.UnitPrice), rate));
        var envelope = CommandSchema.ToJson(new CommandEnvelope<SalesInvoicePolicyView>(
            CommandType, "ND01", _actor, new Provenance(InputSource.Api, null),
            new SalesInvoicePolicyView(invoice.CustomerId.ToString(), invoice.Currency, amountEur, invoice.Lines.Count)));
        var decision = _policy.Decide(CommandType, envelope);
        LastPolicyMs = t.Elapsed.TotalMilliseconds;
        switch (decision.Kind)
        {
            case DecisionKind.Deny:
                return "policy.denied:" + string.Join(';', decision.Reasons);
            case DecisionKind.RequireApproval:
                if (Record) Interlocked.Increment(ref _requireApproval);
                break;
            default:
                if (Record) Interlocked.Increment(ref _allowed);
                break;
        }
        return null;
    }

    private static string? TrustedValidate(PostSalesInvoice c)
    {
        if (c.Lines.Count == 0) return "sales.no-lines";
        foreach (var l in c.Lines)
        {
            if (l.Quantity <= 0) return "sales.invalid-quantity";
            if (l.UnitPrice < 0) return "sales.negative-price";
            if (Array.IndexOf(VatRates, l.VatRate) < 0) return "sales.unknown-vat-rate";
        }
        return null;
    }

    /// <summary>The partner contract's view of the invoice (about 1.5 KB of JSON for 3 lines).</summary>
    internal static SalesInvoice ToPluginInvoice(PostSalesInvoice c) => new(
        CommandId: c.CommandId,
        Company: "ND01",
        CustomerId: c.CustomerId.ToString(),
        InvoiceDate: c.PostingDate,
        DueDate: c.PostingDate.AddDays(30),
        Currency: c.Currency,
        PaymentTermsCode: "NET30",
        BillTo: new Address("Customer", "Tööstuse 12", "Tallinn", "10416", "EE", "EE102345678"),
        ShipTo: new Address("Customer warehouse", "Kadaka tee 70", "Tallinn", "12618", "EE", null),
        Lines: c.Lines.Select((l, i) => new SalesInvoiceLine(
            i + 1, "ITEM-" + l.Account, "Line " + (i + 1).ToString(CultureInfo.InvariantCulture), l.Quantity, l.UnitPrice, 0m,
            Posting.Round(l.Quantity * l.UnitPrice), "S" + (l.VatRate * 100).ToString("0", CultureInfo.InvariantCulture), l.VatRate * 100,
            new Dictionary<string, string> { ["department"] = l.Dimensions.Department ?? "", ["project"] = l.Dimensions.Project ?? "" })).ToList(),
        Notes: null);

    public void Dispose() => _plugin.Dispose();

    /// <summary>
    /// Serves <c>read_party</c> from the command's snapshot. The plugin call runs synchronously on the
    /// calling thread (host functions are native callbacks inside it), so a thread-static scope is enough.
    /// </summary>
    private sealed class SnapshotPartyDirectory : IPartyDirectory
    {
        [ThreadStatic] private static (PostSalesInvoice Invoice, (string Name, long Version)? Party)? _current;

        public static IDisposable Serve(PostSalesInvoice invoice, (string Name, long Version)? party)
        {
            _current = (invoice, party);
            return new Scope();
        }

        public HostParty? Find(string id)
        {
            if (_current is not { } c || c.Invoice.CustomerId.ToString() != id || c.Party is not { } p) return null;
            // The spike's party row has a name and a version; the rest is what a customer read model
            // would add (currency, credit limit, balance), fixed so every generated invoice is valid.
            return new HostParty(id, p.Name, Blocked: false, Currency: c.Invoice.Currency, CreditLimit: 1_000_000_000m, Balance: 0m, Version: p.Version);
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose() => _current = null;
        }
    }
}
