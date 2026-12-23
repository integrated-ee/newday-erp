using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.XlCompany;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md AP43a (#1061): a failure of the moment is no try of a pack version. In memory. Written with the code.
/// </summary>
public sealed class PackUpdatePassingFailureTests
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static readonly CompanyId Other = new(new Guid("00000000-0000-0000-0000-0000000000c4"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("a time limit")]
    [InlineData("a conflict")]
    [InlineData("the lock table is full")]
    public async Task AP43a_a_failure_of_the_moment_is_no_try_and_the_version_is_applied_when_it_can_be(string kind)
    {
        // [SCENARIO] AP43a: four ticks, and an exception has three tries. The other company is updated on the first.
        var toy = new ToyXlModule();
        var kernel = new InMemoryKernel(new FinanceModule(), toy);
        Company(kernel, toy, C1);
        Company(kernel, toy, Other);
        var failing = new FailingKernel(kernel) { Failure = (company, _) => company == C1 ? Of(kind) : null };
        var failures = new PackUpdateFailures();

        for (var tick = 1; tick <= 4; tick++)
        {
            await RunAsync(failing, kernel, failures);
            Assert.Null(Xl.Applied(kernel, C1)!.Auto);
            Assert.Equal(2, Xl.Applied(kernel, Other)!.Auto!.Version);
        }

        failing.Failure = (_, _) => null;
        await RunAsync(failing, kernel, failures);

        Assert.Equal(2, Xl.Applied(kernel, C1)!.Auto!.Version);
        Assert.Empty(Xl.Applied(kernel, C1)!.Auto!.Refused);
        Assert.DoesNotContain(kernel.Log, r => r.Event is CountryPackAdditionsRefused);
    }

    [Fact]
    public async Task AP43a_only_an_exception_that_may_come_each_time_uses_up_the_tries()
    {
        // [SCENARIO] AP43a: two bugs, a time limit, and the third bug is recorded.
        var toy = new ToyXlModule();
        var kernel = new InMemoryKernel(new FinanceModule(), toy);
        Company(kernel, toy, C1);
        var failures = new PackUpdateFailures();
        var kinds = new Queue<string>(["a bug", "a bug", "a time limit", "a bug"]);
        var failing = new FailingKernel(kernel) { Failure = (_, plan) => plan.Commands[0] is ApplyCountryPackAdditions && kinds.TryDequeue(out var kind) ? Of(kind) : null };

        for (var tick = 1; tick <= 3; tick++)
        {
            await RunAsync(failing, kernel, failures);
            Assert.Null(Xl.Applied(kernel, C1)!.Auto);
        }

        await RunAsync(failing, kernel, failures);

        Assert.Equal("countrypack.additions-failed", Assert.Single(Xl.Applied(kernel, C1)!.Auto!.Refused).Code);
    }

    private static Exception Of(string kind) => kind switch
    {
        "a time limit" => new TimeoutException("injected"),
        "a conflict" => new KernelConflictException("injected"),
        "the lock table is full" => new TransientResultException("injected"),
        _ => new InvalidOperationException("injected"),
    };

    private static Task RunAsync(IKernel kernel, InMemoryKernel store, PackUpdateFailures failures) =>
        new PackUpdateRunner(kernel, store, store.Catalog, new FixedClock(new DateTimeOffset(2026, 12, 4, 6, 0, 0, TimeSpan.Zero)), failures).RunAsync(Tenant, Ct);

    /// <summary>A company of country XL on version 1 of its pack, while version 2 is installed.</summary>
    private static void Company(InMemoryKernel kernel, ToyXlModule toy, CompanyId company)
    {
        var person = Xl.Person with { Company = company };
        Given(kernel, person, NewCompany(company.Value));
        toy.Content = 1;
        Given(kernel, person, new ApplyCountryPack(Guid.NewGuid(), Xl.Code));
        toy.Content = toy.Installed;
    }

    private sealed class FailingKernel(IKernel inner) : IKernel
    {
        public required Func<CompanyId, CommandPlan, Exception?> Failure { get; set; }

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            inner.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            Failure(context.Company, plan) is { } failure ? Task.FromException<ExecutionResult>(failure) : inner.ExecuteAsync(context, plan, cancellationToken);
    }
}
