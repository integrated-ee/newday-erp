using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>Test setup only: saves a customer's record as one stored before party numbers existed (no number).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer to rewrite.</param>
[ContractName("testlegacy-parties.strip-customer-number")]
public sealed record StripCustomerNumber(Guid CommandId, Guid CustomerId) : Command(CommandId);

/// <summary>
/// Stands in for a database written before spec slice-4/parties: the only way to get a customer without a number. Never
/// shipped. A test module, like <see cref="LegacyCustomerModule"/>.
/// </summary>
public sealed class LegacyPartyNumberModule : IModule
{
    public string Name => "testlegacy-parties";

    public void Register(IModuleBuilder builder) => builder.Handle<StripCustomerNumber>((c, reads) =>
    {
        var stream = SalesStreams.Customer(reads.Context.Company, c.CustomerId);
        var state = reads.Get<CustomerState>(stream)!;
        return Decision.Save(stream, state with { Number = null, Version = state.Version + 1 });
    });
}

/// <summary>
/// Supplies <paramref name="pack"/> for its code, after (and so instead of) any installed pack of that code: an earlier
/// version of the Estonian pack, or its content under another code (a company without the Estonian pack applied).
/// </summary>
public sealed class PackAs(SetupPack pack) : IModule
{
    public string Name => "testpack-" + pack.Code.ToLowerInvariant();

    public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(pack));

    private sealed class Supplier(SetupPack pack) : IChainedProvider<SetupPackRequest, SetupPack?>
    {
        public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
            request.PackCode == pack.Code ? pack : previous;
    }
}

/// <summary>
/// Shared givens and checks for spec <c>docs/specs/slice-4/parties.md</c> on the sales side: a kernel with company EE and
/// the Estonian pack (version 10: series C), every command simulated first and compared with its execution, warnings
/// included (design rule 3).
/// </summary>
public static class PartyKit
{
    /// <summary>Customer E, a third customer.</summary>
    public static readonly Guid CustomerE = new("00000000-0000-4000-8000-00000000c0f1");

    public static readonly StreamId C = SalesStreams.Customer(Company, CustomerC);

    public static readonly StreamId D = SalesStreams.Customer(Company, CustomerD);

    public static readonly StreamId E = SalesStreams.Customer(Company, CustomerE);

    /// <summary>The kernel of the sales tests plus the legacy test module, with company EE and the pack, then <paramref name="givens"/> by a person.</summary>
    public static InMemoryKernel Books(params Command[] givens)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new LegacyPartyNumberModule()]));
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), .. givens]);
        return kernel;
    }

    /// <summary>A customer with only the fields the tests below need: DOMESTIC, 14 days, domestic treatment.</summary>
    public static CreateCustomer Customer(
        Guid id,
        string name,
        string? registrationNumber = null,
        string? vatNumber = null,
        string? address = null,
        string? email = null,
        string? phone = null,
        string? contactName = null,
        string? postalCode = null,
        string? city = null,
        string? countryCode = null,
        string? languageCode = null,
        Guid? commandId = null) =>
        new(commandId ?? Id(), id, name, EstonianPostingGroups.Domestic, 14, registrationNumber, vatNumber, address, PartyVatTreatment.Domestic,
            email, phone, contactName, postalCode, city, countryCode, languageCode);

    /// <summary>Everything simulate and execute must agree on, warnings and records included.</summary>
    public static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events,
        journal = s.JournalEntries,
        numbers = s.Numbers,
        records = s.Records,
        errors = s.Errors,
        warnings = s.Warnings,
    }).ToArray());

    /// <summary>What the kernel holds, to prove a simulation or a refusal changed nothing.</summary>
    public static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Count,
        Journal = kernel.Journal.Count,
        Versions = kernel.RecordVersions.Count,
        Audit = kernel.Audit.Count,
        Numbers = kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}#{n.Value}").ToArray(),
    });

    /// <summary>Simulates the plan (which must change nothing), executes it, and asserts both results agree, warnings included.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(context, plan);
        Assert.Equal(before, Snapshot(kernel));
        var executed = kernel.Execute(context, plan);
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    /// <summary><see cref="Run"/> by a person; fails unless the plan commits.</summary>
    public static ExecutionResult Ok(InMemoryKernel kernel, params Command[] commands)
    {
        var result = Run(kernel, TestContexts.Default, commands);
        Assert.True(result.Committed && result.Succeeded, $"Must commit, but got {Json(result.Errors)}");
        return result;
    }

    /// <summary>
    /// <see cref="Run"/> by a person; fails unless the plan is refused with an error of <paramref name="code"/> on
    /// <paramref name="field"/>, changing nothing and carrying no warnings. Returns that error.
    /// </summary>
    public static TypedError Refused(InMemoryKernel kernel, string code, string? field, params Command[] commands)
    {
        var before = Snapshot(kernel);
        var result = Run(kernel, TestContexts.Default, commands);
        Assert.False(result.Committed, $"Expected {code}, but the plan committed.");
        Assert.Equal(before, Snapshot(kernel));
        Assert.Empty(result.Warnings);
        var error = Assert.Single(result.Errors, e => e.Code == code);
        Assert.Equal(field, error.Field);
        return error;
    }

    /// <summary>The Estonian pack's content without the step that defines <paramref name="series"/>.</summary>
    public static SetupPack EstonianPackWithout(string series)
    {
        var pack = EstonianSetup.Pack;
        return new SetupPack(pack.Code, pack.Version, pack.Country, [.. pack.Steps.Where(s => s.Key != "number-series:" + series)]);
    }

    /// <summary>The Estonian pack's content under code <c>XX</c>: a company set up the same way without the Estonian pack applied.</summary>
    public static SetupPack EstonianContentAsXx()
    {
        var pack = EstonianSetup.Pack;
        return new SetupPack("XX", pack.Version, pack.Country, pack.Steps);
    }

    public static CustomerState StateOf(InMemoryKernel kernel, StreamId stream) =>
        kernel.State<CustomerState>(stream) ?? throw new InvalidOperationException($"{stream} has no state.");
}
