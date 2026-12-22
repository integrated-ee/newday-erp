using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.YearEnd.YearEndBooks;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// Issue #201 (kernel hardening), review M1: the reason member of a command marked <c>[RequiresReason(Member = ...)]</c>
/// becomes the audit's reason (PV46), and a provenance cannot hold U+0000. So <c>year-end.reopen</c> with a NUL in its
/// <c>reason</c> is refused with the typed error of <c>provenance.reason</c> (<c>provenance.invalid-reason</c>, rule
/// <c>plain-text</c>) at the member's field, in simulate and execute, on both kernels, before any hook: never an exception
/// (simulate answered 500 before the fix), nothing committed, the year stays closed.
/// </summary>
public sealed class YearEndReasonTextTests(LedgerPostgres postgres) : IClassFixture<LedgerPostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Command[] Givens() => [.. Chart(), E1(), E2(), E3(), E4(), E5(), E7(), .. CloseMonths(11), ResultAccount(), CloseYear()];

    private async Task<IKernel> KernelAsync(string kind)
    {
        IKernel kernel = kind == "postgres"
            ? await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), YearEndBooks.Modules(), cancellationToken: Ct)
            : new YearEndBooks().Kernel;
        foreach (var command in Givens())
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"Given {ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }

        return kernel;
    }

    private static void AssertInvalidReason(ExecutionResult result)
    {
        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((KernelErrorCodes.ReasonInvalid, "reason", "plain-text"), (error.Code, error.Field, error.Rule));
        Assert.Equal("provenance.invalid-reason", error.Code);
    }

    public static TheoryData<string, string> Cases => new()
    {
        { "memory", "Late\0supplier invoice" },
        { "memory", "Late supplier invoice\0" },
        { "postgres", "Late\0supplier invoice" },
        { "postgres", "Late supplier invoice\0" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_NUL_in_the_reopen_reason_is_a_typed_refusal_in_simulate_and_execute(string kind, string reason)
    {
        // [SCENARIO] #201 review M1, on both kernels.
        var kernel = await KernelAsync(kind);
        try
        {
            var reopen = ReopenYear(reason: reason);

            // A person signed in (#813): year-end.reopen runs only for one, so the reason is what is refused.
            var simulated = await Record.ExceptionAsync(async () => AssertInvalidReason(await kernel.SimulateAsync(DefaultContext, CommandPlan.Of(reopen), Ct)));
            var executed = await Record.ExceptionAsync(async () => AssertInvalidReason(await kernel.ExecuteAsync(DefaultContext, CommandPlan.Of(reopen), Ct)));

            Assert.Null(simulated);
            Assert.Null(executed);
            var year = await Assert.IsAssignableFrom<IStateStore>(kernel).GetStateAsync(TestContexts.Default.Tenant, LedgerStreams.YearEnd(Company, Y2026), Ct);
            Assert.Equal(YearEndStatus.Closed, Assert.IsType<YearEndState>(year?.State).Status);
        }
        finally
        {
            if (kernel is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
            }
        }
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task The_same_reason_without_the_NUL_reopens_the_year(string kind)
    {
        // [SCENARIO] #201 review M1, control: only the text is refused, the command itself runs.
        var kernel = await KernelAsync(kind);
        try
        {
            var result = await kernel.ExecuteAsync(DefaultContext, CommandPlan.Of(ReopenYear(reason: "Late supplier invoice")), Ct);

            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }
        finally
        {
            if (kernel is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
            }
        }
    }
}
