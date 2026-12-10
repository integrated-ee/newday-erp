using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Host.Tests.Identity;

// Three tiny modules whose command contract names ScopeCatalog.Default covers, so the generated REST and MCP
// surfaces run real commands under real tokens: customer.create (customer.write, company-level),
// company.create (setup.admin, tenant-level) and sales.post-invoice (sales.post, company-level).
// Each handler is pure and just emits one event.

[ContractName("customer.create")]
public sealed record CreateCustomer(Guid CommandId, string Name) : Command(CommandId);

[ContractName("customer.created")]
public sealed record CustomerCreated(Guid CustomerId, string Name) : Event;

[ContractName("company.create")]
public sealed record CreateCompany(Guid CommandId, string Name) : Command(CommandId);

[ContractName("company.created")]
public sealed record CompanyCreated(Guid CompanyId, string Name) : Event;

[ContractName("sales.post-invoice")]
public sealed record PostSalesInvoice(Guid CommandId, string Customer) : Command(CommandId);

[ContractName("sales.invoice-posted")]
public sealed record SalesInvoicePosted(Guid InvoiceId, string Customer) : Event;

public sealed record NamedThing(string Name);

public sealed class TestCustomerModule : IModule
{
    public string Name => "customer";

    public void Register(IModuleBuilder builder) =>
        builder
            .Event<CustomerCreated>()
            .Projection<NamedThing>("customer", (state, e) => e is CustomerCreated c ? new NamedThing(c.Name) : state)
            .Handle<CreateCustomer>((c, _) => Decision.Emit(StreamId.For("customer", c.CommandId.ToString("D")), new CustomerCreated(c.CommandId, c.Name)));
}

public sealed class TestCompanyModule : IModule
{
    public string Name => "company";

    public void Register(IModuleBuilder builder) =>
        builder
            .Event<CompanyCreated>()
            .Projection<NamedThing>("company", (state, e) => e is CompanyCreated c ? new NamedThing(c.Name) : state)
            .Handle<CreateCompany>((c, _) => Decision.Emit(StreamId.For("company", c.CommandId.ToString("D")), new CompanyCreated(c.CommandId, c.Name)));
}

public sealed class TestSalesModule : IModule
{
    public string Name => "sales";

    public void Register(IModuleBuilder builder) =>
        builder
            .Event<SalesInvoicePosted>()
            .Projection<NamedThing>("sales.invoice", (state, e) => e is SalesInvoicePosted p ? new NamedThing(p.Customer) : state)
            .Handle<PostSalesInvoice>((c, _) => Decision.Emit(StreamId.For("sales.invoice", c.CommandId.ToString("D")), new SalesInvoicePosted(c.CommandId, c.Customer)));
}

/// <summary>Wraps a kernel and records the context of every call, to see what the surfaces gave the kernel.</summary>
internal sealed class RecordingKernel(IKernel inner) : IKernel
{
    private readonly ConcurrentQueue<(ExecutionMode Mode, CommandContext Context)> _calls = new();

    public static IModule[] Modules => [new TestCustomerModule(), new TestCompanyModule(), new TestSalesModule()];

    public IReadOnlyList<(ExecutionMode Mode, CommandContext Context)> Calls => [.. _calls];

    public static RecordingKernel Create() => new(new InMemoryKernel(Modules));

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        _calls.Enqueue((ExecutionMode.Simulate, context));
        return inner.SimulateAsync(context, plan, cancellationToken);
    }

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        _calls.Enqueue((ExecutionMode.Execute, context));
        return inner.ExecuteAsync(context, plan, cancellationToken);
    }
}
