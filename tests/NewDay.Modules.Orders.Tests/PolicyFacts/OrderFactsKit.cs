using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.PolicyFacts;

/// <summary>One stored facts entry of an approval (spec policy-order-totals decision 8: <c>PolicyFactsEntry</c>), read from the wire.</summary>
/// <param name="CommandId">The judged command's id.</param>
/// <param name="Command">Its contract name.</param>
/// <param name="Facts">The facts record's contract name.</param>
/// <param name="Values">The facts, as JSON.</param>
public sealed record OrderFacts(Guid CommandId, string Command, string Facts, JsonElement Values)
{
    /// <summary>A decimal fact; null when it is null or left out.</summary>
    public decimal? Number(string name) =>
        Values.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetDecimal() : null;

    /// <summary>A text fact; null when it is null or left out.</summary>
    public string? Text(string name) =>
        Values.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetString() : null;

    /// <summary>The order-total facts as one comparable line: netTotal, currency, netTotalBase, baseCurrency.</summary>
    public string Totals => $"{N(Number("netTotal"))} {Text("currency")} {N(Number("netTotalBase"))} {Text("baseCurrency")}";

    /// <summary>The change facts as one comparable line: previousNetTotal, previousCurrency, netTotalChange.</summary>
    public string Change => $"{N(Number("previousNetTotal"))} {Text("previousCurrency")} {N(Number("netTotalChange"))}";

    /// <summary>A number without trailing zeros (10008.00 as 10008), or <c>null</c>.</summary>
    public static string N(decimal? value) => value?.ToString("0.##########", System.Globalization.CultureInfo.InvariantCulture) ?? "null";
}

/// <summary>
/// Givens and helpers of spec docs/specs/policy-order-totals.md (#566) on the Orders module: G-ORD (company A in EUR, USD
/// at 0.90 from 1 Nov 2026, vendors V1 and V2, customer C1, location MAIN, W/MAIN 10 × 12.50, the GOODS order posting
/// setup; orders dated 12 Nov 2026), the persons Ann and Ben and the agent Bot (agent-1 for Ann), and the rules the spec
/// names. The new error codes, the approval's <c>facts</c> and the facts records are named by their wire names.
/// </summary>
public static class OrderFactsKit
{
    public const string CreatePurchase = "purchase.create-order";
    public const string ChangePurchase = "purchase.change-order";
    public const string IssuePurchase = "purchase.issue-order";
    public const string CreateSales = "sales.create-order";
    public const string ChangeSales = "sales.change-order";
    public const string ReleaseSales = "sales.release-order";

    public const string TotalFacts = "order.total-facts";
    public const string ChangeFacts = "order.change-facts";

    public const string FactsChanged = "approval.facts-changed";
    public const string FactsUnchangedRule = "approved-facts-unchanged";
    public const string ConditionInvalid = "policy.condition-invalid";
    public const string ConditionFailed = "policy.condition-failed";
    public const string ConditionNeedsCommand = "policy.condition-needs-command";
    public const string SuggestOnly = "policy.suggest-only";
    public const string FollowUpsChanged = "approval.follow-ups-changed";

    /// <summary>The order date of G-ORD.</summary>
    public static readonly DateOnly OrderDate = Nov(12);

    public static readonly Actor AnnActor = new("ann", ActorKind.Person);
    public static readonly Actor BenActor = new("ben", ActorKind.Person);
    public static readonly Actor BotActor = new("agent-1", ActorKind.Agent);

    /// <summary>Ann, signed in now (the kernels here run on the system clock).</summary>
    public static CommandContext Ann => TestContexts.Default with { Actor = AnnActor, OnBehalfOf = null, SignedInAt = DateTimeOffset.UtcNow };

    /// <summary>Ben, signed in now.</summary>
    public static CommandContext Ben => TestContexts.Default with { Actor = BenActor, OnBehalfOf = null, SignedInAt = DateTimeOffset.UtcNow };

    /// <summary>Bot (agent-1) acting for Ann.</summary>
    public static CommandContext Bot => TestContexts.Default with { Actor = BotActor, OnBehalfOf = AnnActor, SignedInAt = null };

    public static PolicyRule Rule(string code, ActorKind kind, string command, AutonomyLevel level, string? condition = null, string? actorId = null) =>
        new(code, kind, command, level, condition, actorId);

    /// <summary><c>po-big (agent, purchase.create-order, approval-required, derived.netTotalBase &gt; 10000.0)</c>.</summary>
    public static readonly PolicyRule PoBig = Rule("po-big", ActorKind.Agent, CreatePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0");

    /// <summary><c>pc (agent, purchase.change-order, approval-required, derived.netTotalBase &gt; 10000.0 &amp;&amp; derived.netTotalChange &gt; 0.0)</c>.</summary>
    public static readonly PolicyRule Pc = Rule("pc", ActorKind.Agent, ChangePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0 && derived.netTotalChange > 0.0");

    /// <summary><c>pc-big (agent, purchase.change-order, approval-required, derived.netTotalBase &gt; 10000.0)</c>.</summary>
    public static readonly PolicyRule PcBig = Rule("pc-big", ActorKind.Agent, ChangePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0");

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    /// <summary>G-ORD's books: the O1 books without their USD rates, the customer C1, and the GOODS order posting setup.</summary>
    private static Command[] Books() =>
    [
        .. OrdersTestData.Books().Where(c => c is not SetExchangeRate),
        Setup(Goods, Grni, Sni, Cogs, PriceDifference),
        NewCustomer(C1, C1Name, "10000001"),
    ];

    /// <summary>
    /// A kernel with G-ORD: USD at <paramref name="usdRates"/> (by default 0.90 valid from 1 Nov; none to leave USD without a
    /// rate), W/MAIN 10 × 12.50, then <paramref name="rules"/> saved by Ann (none: no policy record).
    /// </summary>
    public static InMemoryKernel GOrd(PolicyRule[]? rules = null, (DateOnly From, decimal Rate)[]? usdRates = null)
    {
        var kernel = EmptyKernel();
        foreach (var command in Books())
        {
            Run(kernel, command);
        }

        foreach (var (from, rate) in usdRates ?? [(Nov(1), 0.90m)])
        {
            Run(kernel, new SetExchangeRate(Id(), Usd, from, rate));
        }

        Run(kernel, StockIn(Nov(2), Main, W, 10m, 12.50m, A01));
        if (rules is { Length: > 0 })
        {
            SetPolicy(kernel, rules);
        }

        return kernel;
    }

    /// <summary>G-ORD without any USD rate on or before 12 Nov (POT14).</summary>
    public static InMemoryKernel GOrdWithoutUsdRate(params PolicyRule[] rules) => GOrd(rules, []);

    /// <summary>Ann saves exactly these rules; the update must commit.</summary>
    public static void SetPolicy(InMemoryKernel kernel, params PolicyRule[] rules)
    {
        var result = kernel.Execute(Ann, CommandPlan.Of(new UpdatePolicy(Id(), rules)));
        Assert.True(result.Committed && result.Succeeded, $"Given policy.update must commit, but got {Json(result.Errors)}.");
    }

    // --- commands ---------------------------------------------------------------------------------------------------------

    /// <summary>A purchase order of V1 at MAIN dated 12 Nov, in EUR (currency left out) unless given.</summary>
    public static CreatePurchaseOrder Po(params PurchaseOrderLineInput[] lines) => CreatePo(V1, OrderDate, Main, lines);

    public static CreatePurchaseOrder PoIn(string currency, params PurchaseOrderLineInput[] lines) => CreatePoIn(currency, V1, OrderDate, Main, lines);

    /// <summary>A sales order of C1 at MAIN dated 12 Nov.</summary>
    public static CreateSalesOrder So(params SalesOrderLineInput[] lines) => CreateSo(C1, OrderDate, Main, lines);

    // --- running --------------------------------------------------------------------------------------------------------------

    /// <summary>What simulate and execute must agree on (POT57): the policy decision, each step's command, events, numbers and errors.</summary>
    public static string Outcome(ExecutionResult result) => Json(new
    {
        policy = result.Policy is null ? null : new { result.Policy.Level, result.Policy.Rule, result.Policy.PolicyVersion, result.Policy.ApprovalId, result.Policy.FollowUp },
        steps = result.Steps.Select(s => new { s.Command, events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }), numbers = s.Numbers.Select(n => n.Value), s.Errors }),
    });

    /// <summary>What a run must leave as it was when nothing commits: the log, the journal, the states and the order series.</summary>
    public static string Footprint(InMemoryKernel kernel) => Json(new
    {
        log = kernel.Log.Count,
        journal = kernel.Journal.Count,
        states = kernel.Streams().Count,
        series = new[] { OrderSeries, SalesOrderSeries, ReceiptSeries }.Select(s => kernel.LastSequence(Company, s)).ToArray(),
    });

    /// <summary>Simulates (which writes nothing), then executes; both must agree (POT57). Returns the execution.</summary>
    public static ExecutionResult Submit(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var before = Footprint(kernel);
        var simulated = kernel.Simulate(context, CommandPlan.Of(commands));
        Assert.Equal(before, Footprint(kernel));
        var executed = kernel.Execute(context, CommandPlan.Of(commands));
        Assert.Equal(Outcome(simulated), Outcome(executed));
        return executed;
    }

    /// <summary>Submits; the plan must wait for approval under <paramref name="rule"/>, writing nothing but the approval. Returns the approval id.</summary>
    public static (ExecutionResult Result, Guid ApprovalId) Held(InMemoryKernel kernel, string rule, CommandContext context, params Command[] commands)
    {
        var series = kernel.LastSequence(Company, OrderSeries);
        var result = Submit(kernel, context, commands);
        Assert.False(result.Committed, $"The plan must wait for approval, but it committed.");
        Assert.True(result.Succeeded, Json(result.Errors));
        Assert.Equal((AutonomyLevel.ApprovalRequired, rule), (result.Policy?.Level, result.Policy?.Rule));
        Assert.Equal(series, kernel.LastSequence(Company, OrderSeries));
        return (result, result.Policy!.ApprovalId!.Value);
    }

    /// <summary>Submits; the plan must commit with no policy decision.</summary>
    public static ExecutionResult Commits(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var result = Submit(kernel, context, commands);
        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.Null(result.Policy);
        return result;
    }

    /// <summary>Submits; the plan must be refused, writing nothing and drawing no number. Returns the single error.</summary>
    public static TypedError Refused(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var before = Footprint(kernel);
        var result = Submit(kernel, context, commands);
        Assert.False(result.Committed);
        Assert.Equal(before, Footprint(kernel));
        return Assert.Single(result.Steps.SelectMany(s => s.Errors));
    }

    public static ExecutionResult Approve(InMemoryKernel kernel, Guid approvalId) =>
        kernel.Execute(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)));

    // --- reading approvals --------------------------------------------------------------------------------------------------

    public static ApprovalRequested Requested(InMemoryKernel kernel, Guid approvalId) =>
        (ApprovalRequested)Assert.Single(kernel.Log, e => e.Event is ApprovalRequested r && r.ApprovalId == approvalId).Event;

    public static ApprovalState Approval(InMemoryKernel kernel, Guid approvalId) =>
        kernel.State<ApprovalState>(Approvals.Stream(Company, approvalId)) ?? throw new Xunit.Sdk.XunitException("No approval " + approvalId);

    /// <summary>The approval's stored <c>facts</c>; null when the member is absent or null.</summary>
    public static OrderFacts[]? FactsOf(object approval)
    {
        var json = JsonSerializer.SerializeToElement(approval, approval.GetType(), Wire);
        if (!json.TryGetProperty("facts", out var facts) || facts.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return [.. facts.EnumerateArray().Select(e => new OrderFacts(
            e.GetProperty("commandId").GetGuid(),
            e.GetProperty("command").GetString()!,
            e.GetProperty("facts").GetString()!,
            e.GetProperty("values").Clone()))];
    }

    /// <summary>The stored facts of an approval; fails when the member is absent.</summary>
    public static OrderFacts[] StoredFacts(InMemoryKernel kernel, Guid approvalId) =>
        FactsOf(Requested(kernel, approvalId)) ?? throw new Xunit.Sdk.XunitException("approval.requested has no facts member.");

    /// <summary>Asserts an entry is the facts of this command with these totals (<c>"10008 EUR 10008 EUR"</c>, null as <c>null</c>).</summary>
    public static void AssertTotals(OrderFacts entry, Guid commandId, string command, string facts, string totals)
    {
        Assert.Equal((commandId, command, facts), (entry.CommandId, entry.Command, entry.Facts));
        Assert.Equal(totals, entry.Totals);
    }

    /// <summary>Asserts the result was refused <c>approval.facts-changed</c> naming this command and fact, and the approval is pending.</summary>
    public static void AssertFactsChanged(InMemoryKernel kernel, ExecutionResult result, Guid approvalId, string command, string fact)
    {
        Assert.False(result.Committed, "An approval whose facts changed must not commit.");
        var step = Assert.Single(result.Steps, s => s.Errors.Count > 0);
        var error = Assert.Single(step.Errors);
        Assert.Equal((FactsChanged, "approvalId", FactsUnchangedRule), (error.Code, error.Field, error.Rule));
        Assert.Equal((command, fact), (Arg(error, "command"), Arg(error, "fact")));
        Assert.Equal(approvalId, Assert.IsType<ApproveApproval>(step.Command).ApprovalId);
        Assert.Equal(ApprovalStatus.Pending, Approval(kernel, approvalId).Status);
        Assert.DoesNotContain(kernel.Log, e => e.Event is ApprovalApproved);
    }

    /// <summary>The events every step of a result emitted (committed or proposed).</summary>
    public static T[] StepEvents<T>(ExecutionResult result)
        where T : Event => [.. result.Steps.SelectMany(s => s.Events).Select(e => e.Event).OfType<T>()];

    /// <summary>
    /// A step's reads without the policy's own (the policy record, approvals and pending-command rows), as text, for comparing
    /// read sets across kernels.
    /// </summary>
    public static string[] ReadsWithoutPolicy(StepResult step) =>
        [.. step.Reads
            .Where(r => r.Stream != Policies.Record(Company) && r.Stream.Category is not (Approvals.Category or "approval-command"))
            .Select(r => r switch
            {
                VersionRead v => $"{v.Stream}@{v.Version}",
                ValueRead v => $"{v.Stream}={Json(v.Value)}",
                _ => r.ToString() ?? r.Stream.ToString(),
            })
            .Order(StringComparer.Ordinal)];

    /// <summary>The net total of a purchase order as the spec computes it: each line rounded to the currency, summed.</summary>
    public static decimal NetTotal(IEnumerable<(decimal Quantity, decimal UnitPrice)> lines, int decimals = 2) =>
        lines.Sum(l => Math.Round(l.Quantity * l.UnitPrice, decimals, MidpointRounding.AwayFromZero));
}
