using System.Globalization;
using System.Text;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// The test return definition TEST of spec §1 ("A test return definition fills, explains and files through a fake
/// channel", #161), offered to every company, with its format <c>test-json</c> and the electronic channel <c>fake</c>.
/// Written by the test author as a localization would write one: data, a pure format, a channel description.
/// </summary>
public sealed class TestReturnModule : IModule
{
    public const string Code = "TEST";

    public const string FormatCode = "test-json";

    public const string FakeChannel = "fake";

    public string Name => "test-returns";

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static TaxReturnLineRule Rule(TaxDirection direction, TaxReturnMeasure measure, params TaxTreatment[] treatments) =>
        new(direction, measure, treatments.Length == 0 ? null : treatments);

    /// <summary>The definition of spec §1, monthly from 1 Jan 2026.</summary>
    public static TaxReturnDefinition Definition { get; } = new(
        Code,
        Labels("Test VAT return", "Test käibedeklaratsioon"),
        1,
        new DateOnly(2026, 1, 1),
        FormatCode,
        [
            new("S-STD", Labels("Taxable sales", "Maksustatav müük"), [Rule(TaxDirection.Sales, TaxReturnMeasure.Base, TaxTreatment.Normal)]),
            new("S-TAX", Labels("Tax on sales", "Müügi maks"), [Rule(TaxDirection.Sales, TaxReturnMeasure.Tax, TaxTreatment.Normal)]),
            new("S-ZERO", Labels("Untaxed sales", "Maksustamata müük"), [Rule(TaxDirection.Sales, TaxReturnMeasure.Base, TaxTreatment.ZeroRated, TaxTreatment.ReverseCharge, TaxTreatment.OutsideScope)]),
            new("S-EXEMPT", Labels("Exempt sales", "Maksuvaba müük"), [Rule(TaxDirection.Sales, TaxReturnMeasure.Base, TaxTreatment.Exempt)]),
            new("P-TAX", Labels("Tax deducted", "Mahaarvatav maks"), [Rule(TaxDirection.Purchase, TaxReturnMeasure.Tax, TaxTreatment.Normal, TaxTreatment.ReverseCharge)]),
            new("P-RC", Labels("Reverse-charged purchases", "Pöördmaksustatud ostud"), [Rule(TaxDirection.Purchase, TaxReturnMeasure.Base, TaxTreatment.ReverseCharge)]),
            new("P-RC-EU", Labels("Reverse-charged purchases in the union", "Pöördmaksustatud ostud liidust"),
                [new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Base, [TaxTreatment.ReverseCharge], PartyTreatments: [PartyVatTreatment.Eu])]),
            new("CHECK", Labels("24 % of taxable sales", "24 % maksustatavast müügist"), Formula: [new TaxReturnTerm("S-STD", 0.24m)]),
            new("CHECK9", Labels("9 % of taxable sales", "9 % maksustatavast müügist"), Formula: [new TaxReturnTerm("S-STD", 0.09m)]),
            new("PAYABLE", Labels("Payable", "Tasumisele"), Formula: [new TaxReturnTerm("S-TAX", 1m), new TaxReturnTerm("P-TAX", -1m)], Clamp: TaxReturnClamp.PositivePart),
            new("REFUND", Labels("Refundable", "Tagastamisele"), Formula: [new TaxReturnTerm("S-TAX", 1m), new TaxReturnTerm("P-TAX", -1m)], Clamp: TaxReturnClamp.NegativePart),
        ],
        [
            new("TEST-A", Labels("Sales invoices", "Müügiarved"), TaxDirection.Sales, [Rule(TaxDirection.Sales, TaxReturnMeasure.Base, TaxTreatment.Normal)], 1000m, "^[0-9]{8}$", true, "M"),
            new("TEST-B", Labels("Purchase invoices", "Ostuarved"), TaxDirection.Purchase, [Rule(TaxDirection.Purchase, TaxReturnMeasure.Tax, TaxTreatment.Normal)], 1000m, "^[0-9]{8}$", false, null),
        ]);

    public void Register(IModuleBuilder builder) => builder
        .Provide(TaxReturnSlots.Definitions, new Definitions())
        .Provide(TaxReturnSlots.Format, new Formats())
        .Provide(TaxReturnSlots.Channels, new Channels());

    private sealed class Definitions : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
            [.. previous, Definition];
    }

    private sealed class Formats : IChainedProvider<TaxReturnFormatRequest, ITaxReturnFormat?>
    {
        public ITaxReturnFormat? Provide(TaxReturnFormatRequest request, ITaxReturnFormat? previous, IReadContext reads) =>
            request.Code == FormatCode ? new TestJsonFormat() : previous;
    }

    private sealed class Channels : IChainedProvider<TaxFilingChannelRequest, IReadOnlyList<TaxFilingChannelInfo>>
    {
        public IReadOnlyList<TaxFilingChannelInfo> Provide(TaxFilingChannelRequest request, IReadOnlyList<TaxFilingChannelInfo> previous, IReadContext reads) =>
            [.. previous, new TaxFilingChannelInfo(FakeChannel, true, [FormatCode])];
    }
}

/// <summary>
/// The test format: one line of JSON with the return code, the period, the filer's registration number and every box
/// (two decimals, in the definition's order), then the annex rows' listed numbers. Deterministic.
/// </summary>
public sealed class TestJsonFormat : ITaxReturnFormat
{
    public string Code => TestReturnModule.FormatCode;

    public static string Content(TaxReturnFormatInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{{\"return\":\"{input.Return.ReturnCode}\",\"period\":\"{input.Return.Start:yyyy-MM}\",\"filer\":\"{input.Filer.RegistrationNumber}\",\"boxes\":{{");
        text.AppendJoin(',', input.Return.Boxes.Select(b => string.Create(CultureInfo.InvariantCulture, $"\"{b.Code}\":\"{b.Amount:0.00}\"")));
        text.Append("},\"rows\":[");
        text.AppendJoin(',', input.Return.Annexes.SelectMany(a => a.Rows.Select(r => $"\"{a.Code}:{r.ListedNo}\"")));
        text.Append("]}\n");
        return text.ToString();
    }

    public TaxReturnFormatResult Write(TaxReturnFormatInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new TaxReturnFormatResult(
            TaxReturnFile.Of(string.Create(CultureInfo.InvariantCulture, $"TEST-{input.Return.Start:yyyy-MM}.json"), "application/json", Content(input)),
            []);
    }
}

/// <summary>
/// The I/O side of channel <c>fake</c>, standing in for the authority (spec durable-filing-answer §2): answers with a
/// configurable receipt, or fails; records every call (<c>find:{id}</c>, <c>submit:{id}</c>), every attempt and every
/// submission that reached the authority, and remembers the answer it gave per submission id, which
/// <see cref="FindAsync"/> returns (matching on the submission id only). The authority outlives the worker: a "restart"
/// in the tests is a new worker with the same instance of this channel.
/// </summary>
public sealed class FakeFilingChannel(Func<TaxFilingSubmission, TaxFilingReceipt> answer, bool unreachable = false) : ITaxFilingChannel
{
    private readonly Lock _gate = new();
    private readonly List<TaxFilingSubmission> _attempts = [];
    private readonly List<TaxFilingSubmission> _submissions = [];
    private readonly List<string> _calls = [];
    private readonly Dictionary<Guid, TaxFilingReceipt> _known = [];
    private readonly HashSet<Guid> _processing = [];

    public string Code => TestReturnModule.FakeChannel;

    /// <summary>Every submission that reached the authority, in order.</summary>
    public IReadOnlyList<TaxFilingSubmission> Submissions
    {
        get
        {
            lock (_gate)
            {
                return [.. _submissions];
            }
        }
    }

    /// <summary>Every call of <see cref="SubmitAsync"/>, whether or not it reached the authority.</summary>
    public IReadOnlyList<TaxFilingSubmission> Attempts
    {
        get
        {
            lock (_gate)
            {
                return [.. _attempts];
            }
        }
    }

    /// <summary>Every call, in order: <c>find:{submission id}</c> or <c>submit:{submission id}</c>.</summary>
    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>
    /// When true, a submission reaches the authority (it answers and remembers the answer) but the call fails on the way
    /// back with a plain exception, which counts as <see cref="TaxFilingDelivery.Unknown"/> (DF23).
    /// </summary>
    public bool LoseAnswers { get; set; }

    /// <summary>When true, <see cref="FindAsync"/> fails: the authority cannot be asked (DF25).</summary>
    public bool QueriesFail { get; set; }

    /// <summary>When true, <see cref="FindAsync"/> fails for a submission the authority has received; other queries work (DF23a).</summary>
    public bool QueriesFailAfterSubmission { get; set; }

    /// <summary>
    /// When true, a submission reaches the authority but is not answered yet: the call fails with
    /// <see cref="TaxFilingDelivery.Unknown"/> and queries answer <see cref="TaxFilingLookupState.InProgress"/> until
    /// <see cref="FinishProcessing"/> (DF23b).
    /// </summary>
    public bool Slow { get; set; }

    public static FakeFilingChannel Accepting(string reference) => new(_ => new TaxFilingReceipt(TaxFilingOutcome.Accepted, reference, []));

    public static FakeFilingChannel Rejecting(params string[] problems) => new(_ => new TaxFilingReceipt(TaxFilingOutcome.Rejected, null, problems));

    /// <summary>
    /// The authority cannot be reached and the channel knows it: a submission never reaches it (the call throws
    /// <see cref="TaxFilingDelivery.NotReceived"/>, nothing is remembered); it knows nothing.
    /// </summary>
    public static FakeFilingChannel Throwing() => new(_ => throw new InvalidOperationException("Never asked."), unreachable: true);

    public static string Find(Guid submissionId) => "find:" + submissionId.ToString("D");

    public static string Submit(Guid submissionId) => "submit:" + submissionId.ToString("D");

    /// <summary>The authority answers every submission it is still processing.</summary>
    public void FinishProcessing()
    {
        lock (_gate)
        {
            _processing.Clear();
        }
    }

    public Task<TaxFilingReceipt> SubmitAsync(TaxFilingSubmission submission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(submission);
        lock (_gate)
        {
            _calls.Add(Submit(submission.SubmissionId));
            _attempts.Add(submission);
            if (unreachable)
            {
                throw new TaxFilingSubmissionException(TaxFilingDelivery.NotReceived, "The authority is down: nothing was sent.");
            }

            _submissions.Add(submission);
            var receipt = answer(submission);
            _known[submission.SubmissionId] = receipt;
            if (Slow)
            {
                _processing.Add(submission.SubmissionId);
                throw new TaxFilingSubmissionException(TaxFilingDelivery.Unknown, "The authority took the file but did not answer in time.");
            }

            if (LoseAnswers)
            {
                throw new HttpRequestException("The connection was reset after the authority received the file.");
            }

            return Task.FromResult(receipt);
        }
    }

    public Task<TaxFilingLookup> FindAsync(TaxFilingSubmission submission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(submission);
        lock (_gate)
        {
            var id = submission.SubmissionId;
            _calls.Add(Find(id));
            if (QueriesFail || (QueriesFailAfterSubmission && _known.ContainsKey(id)))
            {
                throw new HttpRequestException("The authority cannot be reached.");
            }

            return Task.FromResult(
                _processing.Contains(id) ? TaxFilingLookup.InProgress
                : _known.TryGetValue(id, out var receipt) ? TaxFilingLookup.Answered(receipt)
                : TaxFilingLookup.Unknown);
        }
    }
}

/// <summary>Thrown by <see cref="CrashingKernel"/>: the process stopped at this point (spec durable-filing-answer §2).</summary>
public sealed class ProcessCrashedException : Exception
{
    public ProcessCrashedException()
        : base("The process crashed.")
    {
    }

    public ProcessCrashedException(string message)
        : base(message)
    {
    }

    public ProcessCrashedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Where a <see cref="CrashingKernel"/> stops the process.</summary>
public enum CrashPoint
{
    /// <summary>No crash.</summary>
    None,

    /// <summary>Before <c>vat.record-filing-result</c> commits: the authority answered, the log does not know it.</summary>
    BeforeRecord,

    /// <summary>After <c>vat.record-filing-result</c> committed, before the delivery is acknowledged.</summary>
    AfterRecord,
}

/// <summary>
/// The kernel as the filing worker sees it, in a process that stops at <paramref name="crash"/>: executing a plan with
/// <c>vat.record-filing-result</c> throws <see cref="ProcessCrashedException"/> before (nothing committed) or after
/// (committed) the inner kernel runs it. Every other plan runs normally.
/// </summary>
public sealed class CrashingKernel(IKernel inner, CrashPoint crash) : IKernel
{
    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public async Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var records = plan.Commands.Any(c => c is RecordTaxFilingResult);
        if (records && crash == CrashPoint.BeforeRecord)
        {
            throw new ProcessCrashedException("The process crashed before the answer was recorded.");
        }

        var result = await inner.ExecuteAsync(context, plan, cancellationToken);
        if (records && crash == CrashPoint.AfterRecord)
        {
            throw new ProcessCrashedException("The process crashed after the answer was recorded.");
        }

        return result;
    }
}
