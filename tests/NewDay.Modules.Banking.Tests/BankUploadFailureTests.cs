using System.Net;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Modules.Banking.Tests.BankPartsTestData;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// A kernel decorator for the upload's failure scenarios: it forwards everything to the in-memory kernel, except that the
/// first execution of <c>bank-statement.import</c> of <see cref="StatementId"/> throws <see cref="Throw"/>'s exception
/// before anything is written. It implements the read interfaces the host's routes look for on <c>IKernel</c>.
/// </summary>
internal sealed class ThrowingKernel(InMemoryKernel inner, string statementId, Func<Exception> exception) : IKernel, IPlanLimits, IStateStore, IStreamLog, ICommittedReads, IReadModelStore
{
    private int _armed = 1;

    public string StatementId => statementId;

    public Func<Exception> Throw => exception;

    /// <summary>How many times it threw.</summary>
    public int Thrown { get; private set; }

    public int MaxSteps => inner.MaxSteps;

    public int MaxPlanFootprint => inner.MaxPlanFootprint;

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Commands.Any(c => c is ImportBankStatement i && i.StatementId == statementId) && Interlocked.Exchange(ref _armed, 0) == 1)
        {
            Thrown++;
            throw exception();
        }

        return inner.ExecuteAsync(context, plan, cancellationToken);
    }

    public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
        ((IStateStore)inner).GetStateAsync(tenant, stream, cancellationToken);

    public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
        ((IStateStore)inner).ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);

    public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
        ((IStateStore)inner).ListIndexAsync(tenant, read, cancellationToken);

    public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
        ((IStateStore)inner).LastNumberAsync(tenant, company, series, cancellationToken);

    public Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
        ((IStreamLog)inner).ReadStreamAsync(tenant, stream, cancellationToken);

    public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default) =>
        ((ICommittedReads)inner).ReadCommittedAsync(context, read, cancellationToken);

    public Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
        where TRow : class => ((IReadModelStore)inner).GetAsync<TRow>(model, key, cancellationToken);

    public Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
        where TRow : class => ((IReadModelStore)inner).ListAsync<TRow>(model, after, limit, cancellationToken);

    public Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default) =>
        ((IReadModelStore)inner).StatusAsync(model, cancellationToken);
}

/// <summary>
/// The upload loop's failures (orchestrator's decision on the #787 review, to be added to docs/specs/slice-3/bank.md):
/// a part whose import throws a transient error (<see cref="KernelConflictException"/>,
/// <see cref="TransientResultException"/> or an <c>NpgsqlException</c>) is listed with
/// <see cref="BankFileErrors.ImportFailed"/> and stops its statement, and the upload goes on with the file's next
/// statement; any other exception fails the request (a server error) and leaves the committed parts as they are. A refused
/// part that is no duplicate stops only its own statement (B117's rule, with two statements in one file).
/// </summary>
public sealed class BankUploadFailureTests
{
    private const string A = "LHV-A";

    private const string B = "LHV-B";

    /// <summary>Statement A of LHV (1,200 lines: parts of 500, 500 and 200) and statement B of LHV (10 lines).</summary>
    private static (BankStatementData A, BankStatementData B) Statements() =>
        (Big(A, 1200, prefix: "A"), Big(B, 10, prefix: "B"));

    public static TheoryData<string> Transient => ["conflict", "transient-result"];

    private static Exception TransientOf(string kind) => kind switch
    {
        "conflict" => new KernelConflictException("The plan's streams changed meanwhile; retries exhausted."),
        _ => new TransientResultException("The kernel could not finish the plan; try again."),
    };

    [Theory]
    [MemberData(nameof(Transient))]
    public async Task A_part_whose_import_throws_a_transient_error_is_listed_import_failed_and_stops_its_statement_and_the_next_statement_imports(string kind)
    {
        var (a, b) = Statements();
        var partsA = ExpectedParts(a);
        ThrowingKernel? throwing = null;
        await using var host = await BankUploadHost.StartAsync(wrap: kernel => throwing = new ThrowingKernel(kernel, "LHV-A~3", () => TransientOf(kind)));
        var file = Camt(a, b);

        var results = UploadResult.All(await host.UploadAsync(file));

        Assert.Equal(["LHV-A~1", "LHV-A~2", "LHV-A~3", B], results.Select(r => r.StatementId));
        Assert.Equal(1, throwing!.Thrown);
        Assert.True(results[0].Committed);
        Assert.True(results[1].Committed);
        var failed = results[2];
        Assert.Equal((false, Lhv), (failed.Committed, failed.BankAccount));
        var error = failed.Error(BankFileErrors.ImportFailed);
        Assert.Equal(BankStatementHash.Of(partsA[2]), failed.ContentHash);
        Assert.True(results[3].Committed, string.Join(", ", results[3].Codes));
        Assert.Empty(results[3].Errors);

        Assert.NotNull(StatementOf(host.Kernel, "LHV-A~2"));
        Assert.Null(StatementOf(host.Kernel, "LHV-A~3"));
        Assert.NotNull(StatementOf(host.Kernel, B));

        // Uploading the file again completes A: parts 1 and 2 are duplicates with the same content, part 3 commits, and B is a
        // duplicate.
        var again = UploadResult.All(await host.UploadAsync(file));

        Assert.Equal(["LHV-A~1", "LHV-A~2", "LHV-A~3", B], again.Select(r => r.StatementId));
        Assert.Contains((BankErrors.StatementDuplicate, "statementId"), again[0].Codes);
        Assert.Contains((BankErrors.StatementDuplicate, "statementId"), again[1].Codes);
        Assert.True(again[2].Committed, string.Join(", ", again[2].Codes));
        Assert.Contains((BankErrors.StatementDuplicate, "statementId"), again[3].Codes);
        Assert.Equal(1210, EntriesImported(host.Kernel).Length);
        Assert.Equal(1210, EntriesImported(host.Kernel).Select(e => e.EntryId).Distinct().Count());

        // The decision's text: the part may not have been written (a transient failure can happen after the commit).
        Assert.True(Names((string?)error["message"], "LHV-A~3"), $"The error must name LHV-A~3: {error["message"]}");
        Assert.Contains("may not have been written", (string?)error["message"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a time limit")]
    [InlineData("a time limit, wrapped")]
    [InlineData("a value that the database refuses")]
    [InlineData("several, one of them a conflict")]
    public async Task WL34_the_parts_already_imported_are_listed_when_a_later_one_runs_into_a_time_limit_or_any_error_of_the_database(string kind)
    {
        // [SCENARIO] WL34 (docs/specs/e-invoice-channel-seams.md), B127: the person sees what is in the books, and uploading the file
        // again completes it.
        var (a, b) = Statements();
        await using var host = await BankUploadHost.StartAsync(wrap: kernel => new ThrowingKernel(kernel, "LHV-A~3", () => kind switch
        {
            "a time limit" => new TimeoutException("injected"),
            "a time limit, wrapped" => new InvalidOperationException("wrapped", new TimeoutException("injected")),
            "several, one of them a conflict" => new AggregateException(new InvalidOperationException("injected"), new KernelConflictException("injected")),
            _ => new PostgresException("injected", "ERROR", "ERROR", PostgresErrorCodes.StringDataRightTruncation),
        }));
        var file = Camt(a, b);

        var results = UploadResult.All(await host.UploadAsync(file));

        Assert.Equal([("LHV-A~1", true), ("LHV-A~2", true), ("LHV-A~3", false), (B, true)], results.Select(r => (r.StatementId, r.Committed == true)));
        results[2].Error(BankFileErrors.ImportFailed);

        var again = UploadResult.All(await host.UploadAsync(file));
        Assert.Equal(["LHV-A~3"], again.Where(r => r.Committed == true).Select(r => r.StatementId));
        Assert.Equal(1210, EntriesImported(host.Kernel).Length);
    }

    [Fact]
    public async Task WL34_a_pattern_that_takes_too_long_is_a_bug_and_fails_the_request()
    {
        // [SCENARIO] WL34: "upload the file again" would not help.
        var (a, b) = Statements();
        await using var host = await BankUploadHost.StartAsync(wrap: kernel => new ThrowingKernel(kernel, "LHV-A~3", () => new RegexMatchTimeoutException("text", "pattern", TimeSpan.FromSeconds(1))));

        // As below: a 500, or the exception itself from the test server.
        HttpStatusCode? status = null;
        try
        {
            using var response = await host.PostAsync(Camt(a, b));
            status = response.StatusCode;
        }
        catch (RegexMatchTimeoutException)
        {
        }

        Assert.True(status is null or HttpStatusCode.InternalServerError, $"Expected a server error, got {status}.");
        await host.IdleAsync();
        Assert.Equal(1000, EntriesImported(host.Kernel).Length);
    }

    [Fact]
    public async Task A_part_whose_import_throws_a_non_transient_error_fails_the_request_and_the_committed_parts_stay()
    {
        var (a, b) = Statements();
        await using var host = await BankUploadHost.StartAsync(wrap: kernel => new ThrowingKernel(kernel, "LHV-A~3", () => new InvalidOperationException("A bug, not a transient failure.")));
        var file = Camt(a, b);

        // TestServer either answers the host's 500 or hands the unhandled exception to the client; either is a server
        // error, and never an answer of 200 that lists the part.
        HttpStatusCode? status = null;
        try
        {
            using var response = await host.PostAsync(file);
            status = response.StatusCode;
        }
        catch (InvalidOperationException e) when (e.Message == "A bug, not a transient failure.")
        {
        }

        Assert.True(status is null or HttpStatusCode.InternalServerError, $"Expected a server error, got {status}.");
        await host.IdleAsync();
        Assert.NotNull(StatementOf(host.Kernel, "LHV-A~1"));
        Assert.NotNull(StatementOf(host.Kernel, "LHV-A~2"));
        Assert.Null(StatementOf(host.Kernel, "LHV-A~3"));
        Assert.Null(StatementOf(host.Kernel, B));
        Assert.Equal(1000, EntriesImported(host.Kernel).Length);
    }

    [Fact]
    public async Task A_statement_that_stops_on_a_refusal_other_than_a_duplicate_does_not_stop_the_files_next_statement()
    {
        // A of LHV stops at part 2 (LHV blocked after part 1 commits, through the upload's test seam); B, of bank account SEB,
        // still imports.
        var (a, _) = Statements();
        var seb = Data("SEB-B", Nov1, Nov30, 0m, [.. Enumerable.Range(1, 10).Select(i => BigLine(i, "S"))]) with { Iban = SebIban };
        InMemoryKernel? books = null;
        var hook = new BlockAfter("LHV-A~1", () => Given(books!, P, new UpdateBankAccount(Id(), Lhv, Blocked: true)));
        await using var host = await BankUploadHost.StartAsync(
            given: kernel => Given(kernel, P, new CreateAccount(Id(), SecondBank, "Pank SEB", AccountCategory.Asset), NewLhv(code: "SEB", iban: SebIban, glAccount: SecondBank, bic: null, name: "SEB")),
            hook: hook);
        books = host.Kernel;

        var results = UploadResult.All(await host.UploadAsync(Camt(a, seb)));

        Assert.Equal(["LHV-A~1", "LHV-A~2", "SEB-B"], results.Select(r => r.StatementId));
        Assert.True(results[0].Committed);
        Assert.False(results[1].Committed);
        Assert.Contains((BankErrors.AccountBlocked, "bankAccount"), results[1].Codes);
        Assert.Equal(("SEB", (bool?)true), (results[2].BankAccount, results[2].Committed));
        Assert.Null(StatementOf(host.Kernel, "LHV-A~3"));
        Assert.NotNull(host.Kernel.State<BankStatementState>(BankStreams.Statement(Company, "SEB", "SEB-B")));
    }

    /// <summary>The upload's seam: runs <paramref name="act"/> once after <paramref name="statementId"/> commits.</summary>
    private sealed class BlockAfter(string statementId, Action act) : IStatementUploadPartHook
    {
        private int _armed = 1;

        public ValueTask AfterPartAsync(StatementUploadResult part, CancellationToken cancellationToken)
        {
            if (part.StatementId == statementId && part.Committed && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                act();
            }

            return ValueTask.CompletedTask;
        }
    }
}
