using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>Short forms for running commands against a <see cref="IKernelUnderTest"/>.</summary>
public static class KernelTestExtensions
{
    /// <summary>The default test context: a person in a fixed tenant and company.</summary>
    public static CommandContext Ctx => TestContexts.Default;

    /// <summary>The test's cancellation token.</summary>
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The default context, but for another company of the same tenant.</summary>
    public static CommandContext OtherCompany() => Ctx with { Company = new CompanyId(Guid.NewGuid()) };

    /// <summary>Executes the commands as one plan in the default context.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="commands">The commands.</param>
    public static Task<ExecutionResult> ExecuteAsync(this IKernelUnderTest kernel, params Command[] commands) =>
        kernel.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(commands), Ct);

    /// <summary>Executes the commands as one plan in a context.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="context">The context.</param>
    /// <param name="commands">The commands.</param>
    public static Task<ExecutionResult> ExecuteAsync(this IKernelUnderTest kernel, CommandContext context, params Command[] commands) =>
        kernel.Kernel.ExecuteAsync(context, CommandPlan.Of(commands), Ct);

    /// <summary>Executes a plan in the default context.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="plan">The plan.</param>
    public static Task<ExecutionResult> ExecuteAsync(this IKernelUnderTest kernel, CommandPlan plan) =>
        kernel.Kernel.ExecuteAsync(Ctx, plan, Ct);

    /// <summary>Simulates the commands as one plan in the default context.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="commands">The commands.</param>
    public static Task<ExecutionResult> SimulateAsync(this IKernelUnderTest kernel, params Command[] commands) =>
        kernel.Kernel.SimulateAsync(Ctx, CommandPlan.Of(commands), Ct);

    /// <summary>Simulates a plan in the default context.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="plan">The plan.</param>
    public static Task<ExecutionResult> SimulateAsync(this IKernelUnderTest kernel, CommandPlan plan) =>
        kernel.Kernel.SimulateAsync(Ctx, plan, Ct);

    /// <summary>Givens: executes each command as its own plan in the default context; each must commit.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="commands">The commands.</param>
    public static Task GivenAsync(this IKernelUnderTest kernel, params Command[] commands) => kernel.GivenAsync(Ctx, commands);

    /// <summary>Givens: executes each command as its own plan in a context; each must commit.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="context">The context.</param>
    /// <param name="commands">The commands.</param>
    public static async Task GivenAsync(this IKernelUnderTest kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.Kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            if (!result.Committed || !result.Succeeded)
            {
                Assert.Fail($"Given {ContractNameAttribute.Of(command.GetType())} must commit, but got {Canon.Json(result.Errors)}.");
            }
        }
    }

    /// <summary>Givens on any <see cref="IKernel"/>: executes each command as its own plan in the default context; each must commit.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="commands">The commands.</param>
    public static async Task GivenAsync(this IKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            if (!result.Committed || !result.Succeeded)
            {
                Assert.Fail($"Given {ContractNameAttribute.Of(command.GetType())} must commit, but got {Canon.Json(result.Errors)}.");
            }
        }
    }

    /// <summary>A defined toy invoice series in the default company: code <see cref="ToyModule.InvoiceSeries"/>, numbers SI-1, SI-2, ….</summary>
    public static DefineNumberSeries ToyInvoiceSeries(string prefix = "SI-", int width = 0, long lastSequence = 0) =>
        new(Guid.NewGuid(), ToyModule.InvoiceSeries, prefix, width, lastSequence);
}

/// <summary>Canonical text forms of results and kernel state, for comparisons with readable failures.</summary>
public static class Canon
{
    /// <summary>Canonical JSON of any value (decimals without trailing zeros, commands and events with their contract names).</summary>
    /// <param name="value">The value.</param>
    public static string Json(object? value) => KernelJson.Canonical(value);

    /// <summary>
    /// What a step decided: command after defaulters, events, journal entries, numbers and errors. Read
    /// sets are left out: a stored (duplicate) result may come back without them.
    /// </summary>
    /// <param name="result">The result.</param>
    public static string Steps(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        s.Command,
        s.Events,
        s.JournalEntries,
        s.Numbers,
        s.Errors,
    }).ToArray());

    /// <summary>Every stream's state and version, ordered by stream id.</summary>
    /// <param name="streams">The streams.</param>
    public static string Streams(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());

    /// <summary>The event log without positions and timestamps: stream, version, command id, contract name and event, in order.</summary>
    /// <param name="log">The log.</param>
    public static string Log(IEnumerable<RecordedEvent> log) => Json(log
        .Select(e => new { Stream = e.Stream.ToString(), e.Version, e.CommandId, e.ContractName, e.Event })
        .ToArray());

    /// <summary>
    /// Everything a kernel has committed: the log, the journal, every stream, and the last sequence of
    /// the given series (plus the toy invoice series of the default company). Equal before and after
    /// means nothing was written.
    /// </summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="series">Further series to include.</param>
    public static async Task<string> StateAsync(IKernelUnderTest kernel, params (CompanyId Company, string Code)[] series)
    {
        var log = await kernel.LogAsync();
        var journal = await kernel.JournalAsync();
        var streams = await kernel.StreamsAsync();
        var numbers = new List<string>();
        foreach (var (company, code) in series.Prepend((KernelTestExtensions.Ctx.Company, ToyModule.InvoiceSeries)))
        {
            numbers.Add(FormattableString.Invariant($"{company}:{code}={await kernel.LastSequenceAsync(company, code)}"));
        }

        return Json(new
        {
            Log = Log(log),
            Journal = journal.Select(j => new { j.CommandId, j.Entry }).ToArray(),
            Streams = Streams(streams),
            Numbers = numbers,
        });
    }
}

/// <summary>Ledger invariants on any kernel.</summary>
public static class Ledger
{
    /// <summary>Balance per account over every committed entry (primary ledger).</summary>
    /// <param name="journal">The journal.</param>
    public static Dictionary<string, decimal> TrialBalance(IEnumerable<LedgerRow> journal) => journal
        .SelectMany(j => j.Entry.Lines)
        .Where(l => l.Ledger is null)
        .GroupBy(l => l.Account, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount), StringComparer.Ordinal);

    /// <summary>Fails unless every committed entry has lines that sum to zero per ledger, and the trial balance sums to zero.</summary>
    /// <param name="kernel">The kernel.</param>
    public static async Task AssertBalancedAsync(IKernelUnderTest kernel) => AssertBalanced(await kernel.JournalAsync());

    /// <summary>Fails unless every entry has lines that sum to zero per ledger, and the trial balance sums to zero.</summary>
    /// <param name="journal">The committed journal.</param>
    public static void AssertBalanced(IReadOnlyList<LedgerRow> journal)
    {
        foreach (var row in journal)
        {
            Assert.True(row.Entry.Lines.Count > 0, $"Entry of command {row.CommandId} must have lines.");
            foreach (var ledger in row.Entry.Lines.GroupBy(l => l.Ledger ?? "", StringComparer.Ordinal))
            {
                var sum = ledger.Sum(l => l.Amount.Amount);
                Assert.True(sum == 0m, FormattableString.Invariant($"Entry of command {row.CommandId} must balance in ledger '{ledger.Key}', but sums to {sum}."));
            }
        }

        var total = TrialBalance(journal).Values.Sum();
        Assert.True(total == 0m, FormattableString.Invariant($"The trial balance must sum to zero, but sums to {total}."));
    }
}
