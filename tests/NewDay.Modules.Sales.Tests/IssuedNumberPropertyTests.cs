using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md, invariant "Issued numbers are unique per company" (IN4–IN8, IN16):
/// for random sequences of invoices and credit memos with issued numbers drawn from a small pool (case and spaces
/// varied), credits, retries and simulations, no two documents that are not credited invoices share an issued number
/// (trimmed, case-insensitive), every refusal is <c>sales.issued-no-duplicate</c> naming a document that has it, series
/// numbers stay gapless, and replay rebuilds the same states (and the same uniqueness).
/// </summary>
public sealed class IssuedNumberPropertyTests
{
    private static readonly string?[] Pool = [null, "MA2600040", "MA2600041", "2026/40"];

    /// <summary>How the pool's number is entered: as is, lower case, padded, mixed case and padded.</summary>
    private static string? Variant(string? issuedNo, int variant) => issuedNo is null ? null : variant switch
    {
        0 => issuedNo,
        1 => issuedNo.ToLowerInvariant(),
        2 => "  " + issuedNo + " ",
        _ => " " + issuedNo.ToLowerInvariant(),
    };

    private static string Key(string issuedNo) => issuedNo.Trim().ToUpperInvariant();

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.Int[0, Pool.Length - 1], Gen.Int[0, 3], (id, p, v) =>
            (Command)new PostSalesInvoice(id, CustomerC, Nov5, [Line(1m, 100.00m)], IssuedNo: Variant(Pool[p], v)));

    private static readonly Gen<Command> CreditMemoGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 6], Gen.Int[0, Pool.Length - 1], Gen.Int[0, 3], (id, invoice, p, v) =>
            (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{invoice}"), new DateOnly(2026, 11, 20), IssuedNo: Variant(Pool[p], v)));

    private static readonly Gen<Command> Commands = Gen.OneOf(InvoiceGen, InvoiceGen, CreditMemoGen);

    private static InMemoryKernel NewIssuedKernel() => NewKernel(null, NewCustomer());

    [Fact]
    public void No_two_documents_that_are_not_credited_invoices_share_an_issued_number()
    {
        // [INVARIANT] Plans of up to three commands; KernelProperties checks simulate = execute, a refused plan changes
        // nothing, balance and replay. This adds uniqueness and gapless series over the final log.
        KernelProperties.Check(NewIssuedKernel, Commands, UniqueAndGapless, iterations: 80, maxLength: 14);
    }

    [Fact]
    public void Every_refusal_names_the_document_that_holds_the_number_retries_are_duplicates_and_replay_keeps_it()
    {
        // [INVARIANT] One command per step against a model of the held issued numbers: an invoice or credit memo whose
        // issued number is held is refused naming the holder; otherwise it posts (a credited invoice frees its number).
        // Some steps re-run an earlier committed command (a retry: the stored result, nothing new) and some simulate first.
        var steps = Gen.Select(Gen.OneOf(InvoiceGen, InvoiceGen, CreditMemoGen), Gen.Int[0, 5], (command, mode) => (command, mode)).Array[1, 18];
        steps.Sample(
            sequence =>
            {
                var kernel = NewIssuedKernel();
                var held = new Dictionary<string, string>(StringComparer.Ordinal);   // key -> our number holding it
                var issuedOf = new Dictionary<string, string?>(StringComparer.Ordinal); // invoice no -> its key
                var credited = new HashSet<string>(StringComparer.Ordinal);
                var committed = new List<(Command Command, ExecutionResult Result)>();

                foreach (var (generated, mode) in sequence)
                {
                    // mode 0: retry the latest committed command (when there is one).
                    if (mode == 0 && committed.Count > 0)
                    {
                        var (original, first) = committed[^1];
                        var log = kernel.Log.Count;
                        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(original));
                        Assert.True(retry.Committed && retry.Duplicate, Json(retry.Errors));
                        Assert.Equal(Json(first.Events.Select(e => e.Event)), Json(retry.Events.Select(e => e.Event)));
                        Assert.Equal(log, kernel.Log.Count);
                        continue;
                    }

                    // mode 1: simulate first; the simulation must change nothing and agree with the execute.
                    ExecutionResult? simulated = null;
                    if (mode == 1)
                    {
                        var log = kernel.Log.Count;
                        simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(generated));
                        Assert.Equal(log, kernel.Log.Count);
                    }

                    var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(generated));
                    if (simulated is not null)
                    {
                        Assert.Equal(Json(simulated.Errors), Json(result.Errors));
                        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(result.Events.Select(e => e.Event)));
                    }

                    var issued = generated switch
                    {
                        PostSalesInvoice i => i.IssuedNo,
                        PostSalesCreditMemo c => c.IssuedNo,
                        _ => null,
                    };
                    var key = string.IsNullOrWhiteSpace(issued) ? null : Key(issued);

                    if (generated is PostSalesInvoice)
                    {
                        if (key is not null && held.TryGetValue(key, out var holder))
                        {
                            var error = Assert.Single(result.Errors);
                            Assert.False(result.Committed);
                            Assert.Empty(result.Numbers);
                            Assert.Equal((SalesErrors.IssuedNoDuplicate, "issuedNo", "issued-no-unique"), (error.Code, error.Field, error.Rule));
                            Assert.Equal((issued!.Trim(), holder), (error.Args!["issuedNo"], error.Args["no"]));
                            continue;
                        }

                        Assert.True(result.Committed, Json(result.Errors));
                        var posted = Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
                        Assert.Equal(issued is null || key is null ? null : issued.Trim(), posted.IssuedNo);
                        issuedOf[posted.No] = key;
                        if (key is not null)
                        {
                            held[key] = posted.No;
                        }

                        committed.Add((generated, result));
                        continue;
                    }

                    var memo = (PostSalesCreditMemo)generated;
                    var invoiceExists = issuedOf.ContainsKey(memo.InvoiceNo);
                    var creditable = invoiceExists && !credited.Contains(memo.InvoiceNo);
                    var heldByOther = key is not null && held.TryGetValue(key, out var other) && other != memo.InvoiceNo;
                    var heldByItsInvoice = key is not null && held.TryGetValue(key, out var own) && own == memo.InvoiceNo;

                    if (!creditable)
                    {
                        Assert.False(result.Committed);
                        if (result.Errors.FirstOrDefault(e => e.Code == SalesErrors.IssuedNoDuplicate) is { } duplicate)
                        {
                            Assert.True(key is not null && held.TryGetValue(key, out var h) && h == duplicate.Args!["no"], Json(duplicate));
                        }

                        continue;
                    }

                    if (heldByOther)
                    {
                        var error = Assert.Single(result.Errors);
                        Assert.False(result.Committed);
                        Assert.Equal(SalesErrors.IssuedNoDuplicate, error.Code);
                        Assert.Equal(held[key!], error.Args!["no"]);
                        continue;
                    }

                    if (heldByItsInvoice)
                    {
                        // Spec open question 10 (IN7a): the invoice being credited still holds its issued number when its
                        // credit memo posts, so the credit memo giving the same number is refused naming that invoice.
                        Assert.False(result.Committed, "a credit memo may not take its own invoice's issued number");
                        Assert.Empty(result.Numbers);
                        var error = Assert.Single(result.Errors);
                        Assert.Equal((SalesErrors.IssuedNoDuplicate, memo.InvoiceNo), (error.Code, error.Args!["no"]));
                        continue;
                    }

                    Assert.True(result.Committed, Json(result.Errors));
                    var sc = Assert.Single(result.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>());
                    Assert.Equal(key is null ? null : issued!.Trim(), sc.IssuedNo);
                    credited.Add(memo.InvoiceNo);
                    if (issuedOf[memo.InvoiceNo] is { } freed && held.TryGetValue(freed, out var was) && was == memo.InvoiceNo)
                    {
                        held.Remove(freed);
                    }

                    if (key is not null)
                    {
                        held[key] = sc.No;
                    }

                    committed.Add((generated, result));
                }

                UniqueAndGapless(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);

                // After replay a held number is still refused naming its holder, and a freed one posts.
                var replayed = kernel.Replay();
                foreach (var (key, holder) in held)
                {
                    var again = replayed.Execute(TestContexts.Default, CommandPlan.Of(new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 1.00m)], IssuedNo: key.ToLowerInvariant())));
                    var error = Assert.Single(again.Errors);
                    Assert.Equal((SalesErrors.IssuedNoDuplicate, holder), (error.Code, error.Args!["no"]));
                }

                foreach (var free in Pool.OfType<string>().Select(Key).Where(k => !held.ContainsKey(k)))
                {
                    var posted = replayed.Execute(TestContexts.Default, CommandPlan.Of(new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 1.00m)], IssuedNo: free)));
                    Assert.True(posted.Committed, Json(posted.Errors));
                }
            },
            iter: 80,
            threads: 1,
            print: sequence => Json(sequence.Select(s => new { s.mode, s.command })));
    }

    /// <summary>
    /// Over the final log: the issued numbers of the invoices that are not credited and of all credit memos are distinct
    /// (trimmed, case-insensitive), every stored issued number is trimmed and not blank, and SI and SC are gapless from 1.
    /// </summary>
    private static void UniqueAndGapless(InMemoryKernel kernel)
    {
        var events = kernel.Log.Select(e => e.Event).ToArray();
        var invoices = events.OfType<SalesInvoicePosted>().ToArray();
        var memos = events.OfType<SalesCreditMemoPosted>().ToArray();
        var creditedNos = memos.Select(m => m.InvoiceNo).ToHashSet(StringComparer.Ordinal);

        var active = invoices.Where(i => !creditedNos.Contains(i.No)).Select(i => (i.No, i.IssuedNo))
            .Concat(memos.Select(m => (m.No, m.IssuedNo)))
            .Where(d => d.IssuedNo is not null)
            .ToArray();
        Assert.All(active, d => Assert.Equal(d.IssuedNo!.Trim(), d.IssuedNo));
        Assert.All(active, d => Assert.False(string.IsNullOrWhiteSpace(d.IssuedNo)));
        var clashes = active.GroupBy(d => Key(d.IssuedNo!), StringComparer.Ordinal).Where(g => g.Count() > 1).ToArray();
        Assert.True(clashes.Length == 0, "Shared issued numbers: " + Json(clashes.Select(g => g.Select(d => d.No))));

        Assert.Equal(Enumerable.Range(1, invoices.Length).Select(i => $"SI-{i}"), invoices.Select(i => i.No));
        Assert.Equal(Enumerable.Range(1, memos.Length).Select(i => $"SC-{i}"), memos.Select(m => m.No));

        // Each posted document carries its command's issued number, trimmed (null for blank): uniqueness is not met by
        // dropping the number.
        foreach (var recorded in kernel.Log.Where(e => e.Event is SalesInvoicePosted or SalesCreditMemoPosted))
        {
            var command = kernel.Audit.Single(a => a.CommandId == recorded.CommandId).Command;
            var entered = command switch
            {
                PostSalesInvoice i => i.IssuedNo,
                PostSalesCreditMemo c => c.IssuedNo,
                _ => null,
            };
            var expected = string.IsNullOrWhiteSpace(entered) ? null : entered.Trim();
            var actual = recorded.Event switch
            {
                SalesInvoicePosted i => i.IssuedNo,
                SalesCreditMemoPosted c => c.IssuedNo,
                _ => null,
            };
            Assert.Equal(expected, actual);
        }

        // The state keeps what the event recorded.
        foreach (var invoice in invoices)
        {
            Assert.Equal(invoice.IssuedNo, kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, invoice.No))!.Invoice.IssuedNo);
        }
    }
}
