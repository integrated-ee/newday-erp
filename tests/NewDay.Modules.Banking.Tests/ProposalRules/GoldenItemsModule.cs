using NewDay.Kernel;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

// BER100's generator needs "references naming items of two parties" (docs/specs/bank-entry-rules.md, Invariants). The
// shipped modules issue a payment reference only for a sales invoice, from its own number, so no two shipped items can
// share one. This test module opens receivable items with a chosen reference through the public payments API
// (OpenItems.Open from a contributor, as purchasing does), exactly as another module that issues references would. It
// posts no journal entry: the bank import reads open items and the reference index, never the ledger.

/// <summary>Opens a receivable open item of a customer with a chosen payment reference (BER100's worlds only).</summary>
[ContractName("golden-items.open")]
public sealed record OpenGoldenItem(Guid CommandId, string DocumentNo, Guid CustomerId, string CustomerName, string Currency, decimal Amount, string Reference) : Command(CommandId);

/// <summary>A golden item was opened.</summary>
[ContractName("golden-items.opened")]
public sealed record GoldenItemOpened(string DocumentNo, Guid CustomerId, string CustomerName, string Currency, decimal Amount, string Reference) : Event;

/// <summary>The state of a golden item.</summary>
public sealed record GoldenItemState(GoldenItemOpened Item);

/// <summary>The module of <see cref="OpenGoldenItem"/>.</summary>
public sealed class GoldenItemsModule : IModule
{
    public const string Kind = "golden-item";

    public string Name => "golden-items";

    public static StreamId Item(CompanyId company, string documentNo) =>
        StreamId.For("golden-items.item", company.Value.ToString("D") + ":" + Uri.EscapeDataString(documentNo));

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Event<GoldenItemOpened>()
            .Projection<GoldenItemState>("golden-items.item", (state, e) => e is GoldenItemOpened o ? new GoldenItemState(o) : state)
            .Handle<OpenGoldenItem>(Open)
            .Contribute(new ItemContributor());
    }

    private static Decision Open(OpenGoldenItem c, IReadContext reads) =>
        Decision.Emit(Item(reads.Context.Company, c.DocumentNo), new GoldenItemOpened(c.DocumentNo, c.CustomerId, c.CustomerName, c.Currency, c.Amount, c.Reference));

    private sealed class ItemContributor : IContributor<OpenGoldenItem>
    {
        public Contribution Contribute(OpenGoldenItem command, Decision decision, IReadContext reads)
        {
            var item = decision.Events.Select(e => e.Event).OfType<GoldenItemOpened>().Single();
            var date = new DateOnly(2026, 11, 5);
            return OpenItems.Open(
                new OpenItemOpened(
                    item.DocumentNo,
                    Kind,
                    OpenItemRole.Invoice,
                    SalesStreams.Party(item.CustomerId),
                    item.CustomerName,
                    Localization.EE.EstonianAccounts.Receivables,
                    date,
                    date,
                    date.AddDays(14),
                    item.Currency,
                    1m,
                    item.Amount,
                    item.Amount,
                    item.Reference),
                reads);
        }
    }
}
