using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;
using static NewDay.Modules.Ledger.Tests.OpenItemsKit;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Random histories for the §6 invariants (spec month-end, "Invariants (property-tested)"): sales and purchase invoices
/// and credit memos in USD, GBP and EUR (the base currency), some USD items posted before the first period (December 2025,
/// before fiscal year 2026 opens); payments applied in part and in full, credit memos applied to invoices and posted
/// against them, write-offs, unapplications and reversals of standalone credit memos; dates from September to December
/// 2026 in random order, so before, on and after each period end; random period-end rates, and GBP from the ECB only on
/// some dates, so on some period ends it has no usable rate. The runner turns abstract operations into commands against
/// the kernel's current state and records every command that committed, so another kernel can replay exactly them.
/// </summary>
internal static class OpenItemsHistory
{
    public static readonly DateOnly First = new(2026, 9, 1);

    /// <summary>The period ends the invariants revalue: 30 Sep, 31 Oct, 30 Nov (1 Dec still has an open period after each).</summary>
    public static readonly DateOnly[] PeriodEnds = [Sep30, Oct31, Nov30];

    /// <summary>The ECB publications of GBP the givens import; GBP documents and payments are dated on one of them.</summary>
    public static readonly DateOnly[] GbpDates =
        [new(2026, 9, 1), new(2026, 9, 15), new(2026, 10, 1), new(2026, 10, 15), new(2026, 11, 2), new(2026, 11, 16), new(2026, 12, 1), new(2026, 12, 15)];

    /// <summary>The last ECB day on or before each period end: an import there makes GBP usable on that period end.</summary>
    private static readonly DateOnly[] GbpPeriodEndDates = [new(2026, 9, 30), new(2026, 10, 30), new(2026, 11, 30)];

    /// <summary>The givens of one history: items before the first period, rates.</summary>
    /// <param name="PrePeriod">USD items posted in December 2025 (0–3), alternately sales and purchases.</param>
    /// <param name="PrePaid">Whether the first of them is half paid in December 2025.</param>
    /// <param name="UsdRate">USD from 1 Dec 2025, per 10,000.</param>
    /// <param name="UsdEnds">Per period end: under 3,000 no rate on that day, else 8,500 + value mod 2,000 per 10,000.</param>
    /// <param name="GbpEnds">Per period end: whether the ECB GBP rate of that day is imported.</param>
    /// <param name="GbpRate">GBP per 10,000.</param>
    public sealed record Setup(int PrePeriod, bool PrePaid, int UsdRate, int[] UsdEnds, bool[] GbpEnds, int GbpRate);

    /// <summary>One operation; the runner resolves its target against the state when it runs.</summary>
    /// <param name="Kind">0–1 sales invoice, 2 purchase invoice, 3 standalone sales credit memo, 4–5 settle (pay or apply a credit memo), 6 credit an invoice, 7 write off, 8 unapply, 9 reverse a standalone credit memo, 10 a USD rate.</param>
    /// <param name="Target">Picks the item or settlement (modulo the candidates).</param>
    /// <param name="Percent">How much of what is open a settlement takes, 1–100.</param>
    /// <param name="Day">Days after 1 Sep 2026, 0–121.</param>
    /// <param name="Cents">The amount of a new document, in cents.</param>
    /// <param name="Currency">0 USD, 1 GBP, 2 EUR.</param>
    public sealed record Op(int Kind, int Target, int Percent, int Day, int Cents, int Currency);

    public static readonly Gen<Setup> SetupGen =
        Gen.Select(Gen.Int[0, 3], Gen.Bool, Gen.Int[8_500, 10_500], Gen.Int[0, 10_000].Array[3], Gen.Bool.Array[3], Gen.Int[10_500, 12_500],
            (pre, paid, usd, ends, gbp, gbpRate) => new Setup(pre, paid, usd, ends, gbp, gbpRate));

    public static readonly Gen<Op> OpGen =
        Gen.Select(Gen.Int[0, 10], Gen.Int[0, 1_000], Gen.Int[1, 100], Gen.Int[0, 121], Gen.Int[100, 500_000], Gen.Int[0, 2],
            (kind, target, percent, day, cents, currency) => new Op(kind, target, percent, day, cents, currency));

    public static readonly Gen<(Setup Setup, Op[] Ops)> Histories = Gen.Select(SetupGen, OpGen.Array[5, 30], (s, o) => (s, o));

    /// <summary>Runs a history on an in-memory kernel and records what committed.</summary>
    public sealed class Runner
    {
        private readonly Func<CommandContext, Command, ExecutionResult> _execute;

        /// <param name="execute">Executes one command as a plan (a test may wrap it with checks); null executes it plainly.</param>
        public Runner(Func<InMemoryKernel, CommandContext, Command, ExecutionResult>? execute = null)
        {
            Kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
            _execute = (context, command) => execute is null
                ? Kernel.Execute(context, CommandPlan.Of(command))
                : execute(Kernel, context, command);
        }

        public InMemoryKernel Kernel { get; }

        /// <summary>Every command that committed, with its context, in order: replaying them gives the same history.</summary>
        public List<(CommandContext Context, Command Command)> Committed { get; } = [];

        public ExecutionResult Try(Command command, CommandContext? context = null)
        {
            var ctx = context ?? TestContexts.Default;
            var result = _execute(ctx, command);
            if (result.Committed && result.Succeeded && !result.Duplicate)
            {
                Committed.Add((ctx, command));
            }

            return result;
        }

        private void Must(Command command, CommandContext? context = null)
        {
            var result = Try(command, context);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }

        public Runner Run(Setup setup, IEnumerable<Op> ops)
        {
            Given(setup);
            foreach (var op in ops)
            {
                Apply(op);
            }

            return this;
        }

        public void Given(Setup setup)
        {
            Must(NewCompany(), TenantLevel);
            Must(ApplyPack());
            Must(NewCustomer());
            Must(NewVendor());
            Must(CreateUsd());
            Must(new CreateCurrency(Id(), Gbp, "Pound sterling", 2));
            Must(UsdRate(Dec2025(1), setup.UsdRate / 10_000m));
            Must(WriteOffSetup(tolerance: 1_000_000.00m));

            // Before the first period: the company has no calendar yet.
            for (var i = 0; i < setup.PrePeriod; i++)
            {
                var date = Dec2025(10 + i);
                Must(i % 2 == 0 ? SaleOf(100.00m + (37.11m * i), date) : PurchaseInvoice(250.00m + i, postingDate: date, vendorInvoiceNo: "PRE-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            if (setup.PrePeriod > 0 && setup.PrePaid)
            {
                Must(Receive(50.00m, Dec2025(20), "SI-1"));
            }

            Must(new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)));
            for (var i = 0; i < GbpDates.Length; i++)
            {
                Must(Ecb(GbpDates[i], (setup.GbpRate + (i * 37)) / 10_000m));
            }

            for (var i = 0; i < PeriodEnds.Length; i++)
            {
                if (setup.UsdEnds[i] >= 3_000)
                {
                    Must(UsdRate(PeriodEnds[i], (8_500 + (setup.UsdEnds[i] % 2_000)) / 10_000m));
                }

                if (setup.GbpEnds[i])
                {
                    Must(Ecb(GbpPeriodEndDates[i], (setup.GbpRate - 211 + (i * 53)) / 10_000m));
                }
            }
        }

        private static ImportExchangeRates Ecb(DateOnly date, decimal rate) =>
            new(Id(), "ECB", date, Eur, [new ImportedRate(Gbp, rate)], RateQuotation.BasePerUnit);

        private static string CurrencyOf(int code) => code switch { 0 => Usd, 1 => Gbp, _ => Eur };

        /// <summary>The date for a document or settlement: the op's day, not before <paramref name="notBefore"/>, and for GBP an ECB day.</summary>
        private static DateOnly? DateFor(Op op, string currency, DateOnly? notBefore = null)
        {
            var date = First.AddDays(op.Day);
            if (notBefore is { } floor && floor > date)
            {
                date = floor;
            }

            if (currency != Gbp)
            {
                return date.Year == 2026 ? date : null;
            }

            return GbpDates.Where(d => d >= date).Select(d => (DateOnly?)d).FirstOrDefault();
        }

        private OpenItemState[] OpenItems() =>
            [.. Items(Kernel).Where(i => i.Item.Role != OpenItemRole.Payment && i.ReversedOn is null && i.Remaining != 0m).OrderBy(i => i.Item.DocumentNo, StringComparer.Ordinal)];

        private static T? Pick<T>(IReadOnlyList<T> candidates, int target)
            where T : class => candidates.Count == 0 ? null : candidates[target % candidates.Count];

        public void Apply(Op op)
        {
            var currency = CurrencyOf(op.Currency);
            var amount = op.Cents / 100m;
            switch (op.Kind)
            {
                case 0 or 1 when DateFor(op, currency) is { } date:
                    _ = Try(SaleOf(amount, date, currency));
                    break;
                case 2 when DateFor(op, currency) is { } date:
                    _ = Try(PurchaseInvoice(amount, currency, date, "V-" + Guid.NewGuid().ToString("N")[..10]));
                    break;
                case 3 when DateFor(op, currency) is { } date:
                    _ = Try(StandaloneMemo(amount, date, currency));
                    break;
                case 4 or 5:
                    Settle(op);
                    break;
                case 6 when Pick([.. OpenItems().Where(i => i.Item.Role == OpenItemRole.Invoice)], op.Target) is { } invoice
                             && DateFor(op, invoice.Item.Currency, invoice.Item.PostingDate) is { } date:
                    _ = Try(invoice.Item.Kind == OpenItemKinds.PurchaseInvoice
                        ? new PostPurchaseCreditMemo(Id(), invoice.Item.DocumentNo, date, VendorCreditMemoNo: "VC-" + Guid.NewGuid().ToString("N")[..10])
                        : new PostSalesCreditMemo(Id(), invoice.Item.DocumentNo, date));
                    break;
                case 7 when Pick(OpenItems(), op.Target) is { } item && DateFor(op, item.Item.Currency, item.Item.PostingDate) is { } date:
                    _ = Try(new WriteOffOpenItem(Id(), item.Item.DocumentNo, date, "Rounding by the payer"));
                    break;
                case 8:
                    var holding = Items(Kernel).SelectMany(i => i.Settlements).Where(s => s.UnappliedOn is null)
                        .DistinctBy(s => s.SettlementId).OrderBy(s => s.SettlementId).ToArray();
                    if (holding.Length > 0)
                    {
                        var settlement = holding[op.Target % holding.Length];
                        var day = First.AddDays(op.Day);
                        _ = Try(new UnapplySettlement(Id(), settlement.SettlementId, day > settlement.PostingDate ? day : settlement.PostingDate));
                    }

                    break;
                case 9 when Pick([.. Items(Kernel).Where(i => i.Item.Kind == OpenItemKinds.SalesCreditMemo && i.ReversedOn is null).OrderBy(i => i.Item.DocumentNo, StringComparer.Ordinal)], op.Target) is { } memo
                            && DateFor(op, memo.Item.Currency, memo.Item.PostingDate) is { } date:
                    _ = Try(new ReverseSalesCreditMemo(Id(), memo.Item.DocumentNo, date));
                    break;
                case 10:
                    _ = Try(UsdRate(First.AddDays(op.Day), (8_500 + (op.Cents % 2_000)) / 10_000m));
                    break;
            }
        }

        private void Settle(Op op)
        {
            var open = OpenItems();
            if (Pick(open, op.Target) is not { } item || DateFor(op, item.Item.Currency, item.Item.PostingDate) is not { } date)
            {
                return;
            }

            var no = item.Item.DocumentNo;
            var share = Math.Max(0.01m, decimal.Round(Math.Abs(item.Remaining) * op.Percent / 100m, 2, MidpointRounding.AwayFromZero));
            var sales = item.Item.Party == C;
            if (item.Item.Role == OpenItemRole.Invoice)
            {
                _ = Try(sales ? Receive(share, date, no, share, item.Item.Currency) : Pay(share, date, no, share, item.Item.Currency));
                return;
            }

            // A credit memo: apply what is open of it to an open invoice of the same party and currency.
            if (open.FirstOrDefault(i => i.Item.Role == OpenItemRole.Invoice && i.Item.Party == item.Item.Party && i.Item.Currency == item.Item.Currency) is { } invoice)
            {
                var applied = Math.Min(share, Math.Abs(invoice.Remaining));
                var on = invoice.Item.PostingDate > date ? invoice.Item.PostingDate : date;
                _ = Try(new ApplyCreditMemo(Id(), no, on, [new PaymentApplication(invoice.Item.DocumentNo, applied)]));
            }
        }
    }
}
