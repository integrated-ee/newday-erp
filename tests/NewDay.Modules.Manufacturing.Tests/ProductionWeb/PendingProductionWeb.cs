using NewDay.Kernel;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb
{
    /// <summary>
    /// PENDING MEMBERS (test-first, #517), as M2's PendingMembers: how a test host injects <see cref="ProductionReadOptions"/>.
    /// Each body throws until the member exists; THE IMPLEMENTATION REPLACES THE BODY WITH THE EXPRESSION IN ITS COMMENT (or
    /// its own constructor shape) and changes nothing else in the tests.
    /// </summary>
    public static class ProductionWebPending
    {
        /// <summary><c>new ManufacturingModule(options)</c></summary>
        public static IModule ManufacturingWith(ProductionReadOptions options) => new ManufacturingModule(options);
    }

    /// <summary>
    /// A fault injection for PW55 and the reconciliation's bound (PW56): posts one balanced entry on the WIP account against
    /// overhead absorption, with or without a production reference, as a production costing worker that dropped (or
    /// added) a reference would. Test-only: a test host's module, never shipped.
    /// </summary>
    [ContractName("wipfault.post")]
    public sealed record PostWipFault(Guid CommandId, DateOnly PostingDate, string DocumentNo, decimal Amount, string? OrderNo) : Command(CommandId);

    [ContractName("wipfault.posted")]
    public sealed record WipFaultPosted(string DocumentNo) : Event;

    public sealed record WipFaultState(string DocumentNo);

    public sealed class WipFaultModule : IModule
    {
        public const string Category = "wipfault.entry";

        public string Name => "wipfault";

        public void Register(IModuleBuilder builder) => builder
            .Event<WipFaultPosted>()
            .Projection<WipFaultState>(Category, (_, e) => e is WipFaultPosted p ? new WipFaultState(p.DocumentNo) : null)
            .Handle<PostWipFault>(Post);

        private static Decision Post(PostWipFault c, IReadContext reads)
        {
            var eur = new Currency("EUR", 2);
            var reference = c.OrderNo is null ? null : new CostObjectRef(CostObjectKinds.ProductionOrder, c.OrderNo);
            var entry = new JournalEntry(
                c.PostingDate,
                [
                    new JournalLine(ManufacturingTestData.Wip, new Money(c.Amount, eur), Dimensions.None, Description: "fault", CostObject: reference),
                    new JournalLine(ManufacturingTestData.OverheadAbsorption, new Money(-c.Amount, eur), Dimensions.None, Description: "fault"),
                ],
                c.DocumentNo,
                "WIP fault");
            return Decision.Emit(StreamId.For(Category, c.CommandId), new WipFaultPosted(c.DocumentNo)).AndPost(entry);
        }
    }
}
