using System.Data.Common;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/provenance-and-activity-log.md PV108 and PV109 (#1062): a source whose look-up meets a fault of the platform is not
/// said to be missing; the fault comes out as it does from any other read. A look-up that fails for a reason of its own still
/// means "not located". Written with the code.
/// </summary>
public sealed class SourceLookupFaultTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CommandContext Caller => TestContexts.Default;

    private static Exception Failure(string kind) => kind switch
    {
        "database" => new DatabaseAwayException(),
        "timeout" => new TimeoutException("the database did not answer in time"),
        "lost key" => new PersonalDataKeyMissingException("the key is gone"),
        "slow pattern" => new RegexMatchTimeoutException("text", "pattern", TimeSpan.FromSeconds(1)),
        _ => new InvalidOperationException("a bug"),
    };

    private static (InMemoryKernel Kernel, ContractSet Contracts) World()
    {
        var kernel = new InMemoryKernel(new SourceProbeModule());
        Assert.True(kernel.Execute(Caller, CommandPlan.Of(new SaveSourceThing(Guid.NewGuid(), "X-1", "First"))).Committed);
        return (kernel, ContractSet.Generate(kernel.Catalog));
    }

    private static ReadScope Scope(InMemoryKernel kernel, IStateStore state) => new(Caller.Tenant, Caller.Company, state, kernel, kernel.Explainer());

    private static IStateStore Failing(Exception failure)
    {
        var store = DispatchProxy.Create<IStateStore, FailingStore>();
        ((FailingStore)(object)store).Failure = failure;
        return store;
    }

    private static Task<(Provenance? Provenance, TypedError[] Errors)> CiteAsync((InMemoryKernel Kernel, ContractSet Contracts) world, IStateStore state)
    {
        var envelope = JsonSerializer.SerializeToElement(new JsonObject
        {
            ["reason"] = "Based on the cited record",
            ["sources"] = new JsonArray(new JsonObject { ["kind"] = SourceProbeModule.Entity, ["id"] = "X-1" }),
        });
        return ProvenanceEnvelope.ReadAsync(envelope, world.Contracts, Scope(world.Kernel, state), world.Kernel.Catalog, demoAllowed: false, Ct);
    }

    [Theory]
    [InlineData("database")]
    [InlineData("timeout")]
    [InlineData("lost key")]
    public async Task PV108_a_source_is_not_said_to_be_missing_when_nobody_could_look(string kind)
    {
        // [SCENARIO] PV108: the same source is accepted when the fault is gone.
        var world = World();
        var fault = Failure(kind);

        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => CiteAsync(world, Failing(fault))));

        var (provenance, errors) = await CiteAsync(world, world.Kernel);
        Assert.Empty(errors);
        Assert.Equal([new SourceReference(SourceProbeModule.Entity, "X-1")], provenance?.Sources);
    }

    [Theory]
    [InlineData("slow pattern")]
    [InlineData("bug")]
    public async Task PV108_a_look_up_that_fails_for_its_own_reason_still_refuses_the_source(string kind)
    {
        // [SCENARIO] PV108
        var (provenance, errors) = await CiteAsync(World(), Failing(Failure(kind)));

        Assert.Null(provenance);
        var error = Assert.Single(errors);
        Assert.Equal(("provenance.unknown-source", "provenance.sources[0].id"), (error.Code, error.Field));
    }

    [Theory]
    [InlineData("database", true)]
    [InlineData("timeout", true)]
    [InlineData("lost key", true)]
    [InlineData("slow pattern", false)]
    [InlineData("bug", false)]
    public async Task PV109_a_record_located_by_its_read_lets_only_a_fault_of_the_platform_out(string kind, bool comesOut)
    {
        // [SCENARIO] PV109: the row finds nothing, so the record's read runs, and that fails.
        var (kernel, _) = World();
        var failure = Failure(kind);
        var record = RecordReadDefinition.For<SourceThingView>(SourceProbeModule.Entity, SourceProbeModule.Category, (_, _, _) => throw failure)
            .LocatedByRead((_, _, _) => Task.FromResult<StreamId?>(null));

        if (comesOut)
        {
            Assert.Same(failure, await Assert.ThrowsAnyAsync<Exception>(() => record.LocateAsync(Scope(kernel, kernel), "X-1", Ct)));
        }
        else
        {
            Assert.Null(await record.LocateAsync(Scope(kernel, kernel), "X-1", Ct));
        }
    }

    private sealed class DatabaseAwayException() : DbException("the connection is gone");

    /// <summary>A state store that fails on every call.</summary>
    public class FailingStore : DispatchProxy
    {
        /// <summary>What it fails with.</summary>
        public Exception? Failure { get; set; }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw Failure!;
    }
}
