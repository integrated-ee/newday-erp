using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md IN-SCM13, invariant "Issued numbers are unique per company" with
/// standalone credit memos and their reversals (#423): for random sequences of invoices, credit memos of invoices,
/// standalone credit memos and reversals, with issued numbers from a small pool (case and spaces varied), retries and
/// simulations, no two of {invoices not credited, all credit memos, reversed or not} share an issued number, every
/// refusal is <c>sales.issued-no-duplicate</c> naming the holder, a reversal never frees a number, SI and SC are gapless,
/// and replay rebuilds the same states and the same refusals.
/// </summary>
public sealed class StandaloneIssuedNumberPropertyTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);
    private static readonly DateOnly Nov25 = new(2026, 11, 25);

    private static readonly string?[] Pool = [null, "MA2600040", "MA2600041", "2026/40"];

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
        Gen.Select(Gen.Guid, Gen.Int[1, 5], Gen.Int[0, Pool.Length - 1], Gen.Int[0, 3], (id, invoice, p, v) =>
            (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{invoice}"), Nov20, IssuedNo: Variant(Pool[p], v)));

    private static readonly Gen<Command> StandaloneGen =
        Gen.Select(Gen.Guid, Gen.Int[0, Pool.Length - 1], Gen.Int[0, 3], (id, p, v) =>
            (Command)new PostStandaloneSalesCreditMemo(id, CustomerC, Nov20, "2025-0142", [Line(1m, 100.00m)]) { IssuedNo = Variant(Pool[p], v) });

    private static readonly Gen<Command> ReverseGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 5], (id, memo) => (Command)new ReverseSalesCreditMemo(id, FormattableString.Invariant($"SC-{memo}"), Nov25));

    private static readonly Gen<Command> Commands = Gen.OneOf(InvoiceGen, InvoiceGen, CreditMemoGen, StandaloneGen, StandaloneGen, ReverseGen);

    private static string? IssuedOf(Command command) => command switch
    {
        PostSalesInvoice i => i.IssuedNo,
        PostSalesCreditMemo c => c.IssuedNo,
        PostStandaloneSalesCreditMemo s => s.IssuedNo,
        _ => null,
    };

    [Fact]
    public void Every_refusal_names_the_holder_a_reversal_frees_nothing_retries_are_duplicates_and_replay_keeps_it()
    {
        // [INVARIANT] IN-SCM13 against a model of the held issued numbers.
        var steps = Gen.Select(Commands, Gen.Int[0, 5], (command, mode) => (command, mode)).Array[1, 20];
        steps.Sample(
            sequence =>
            {
                var kernel = NewKernel(null, NewCustomer());
                var held = new Dictionary<string, string>(StringComparer.Ordinal);    // key -> our number holding it
                var invoiceKey = new Dictionary<string, string?>(StringComparer.Ordinal); // invoice no -> its key
                var credited = new HashSet<string>(StringComparer.Ordinal);
                var standalone = new HashSet<string>(StringComparer.Ordinal);
                var reversed = new HashSet<string>(StringComparer.Ordinal);
                var committed = new List<(Command Command, ExecutionResult Result)>();

                foreach (var (generated, mode) in sequence)
                {
                    if (mode == 0 && committed.Count > 0)
                    {
                        // A retry of the latest committed command: the stored result, nothing new.
                        var (original, first) = committed[^1];
                        var log = kernel.Log.Count;
                        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(original));
                        Assert.True(retry.Committed && retry.Duplicate, Json(retry.Errors));
                        Assert.Equal(Json(first.Events.Select(e => e.Event)), Json(retry.Events.Select(e => e.Event)));
                        Assert.Equal(log, kernel.Log.Count);
                        continue;
                    }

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

                    if (generated is ReverseSalesCreditMemo reverse)
                    {
                        var reversible = standalone.Contains(reverse.CreditMemoNo) && !reversed.Contains(reverse.CreditMemoNo);
                        Assert.Equal(reversible, result.Committed);
                        if (reversible)
                        {
                            // Decision S3: the reversed credit memo keeps holding its number; the model does not change.
                            reversed.Add(reverse.CreditMemoNo);
                            committed.Add((generated, result));
                        }

                        continue;
                    }

                    var issued = IssuedOf(generated);
                    var key = string.IsNullOrWhiteSpace(issued) ? null : Key(issued);
                    var holder = key is not null && held.TryGetValue(key, out var h) ? h : null;

                    if (generated is PostSalesCreditMemo memo)
                    {
                        var creditable = invoiceKey.ContainsKey(memo.InvoiceNo) && !credited.Contains(memo.InvoiceNo);
                        if (!creditable)
                        {
                            Assert.False(result.Committed);
                            continue;
                        }
                    }

                    if (holder is not null)
                    {
                        // Held by anyone, its own invoice included (IN7a): refused naming the holder, nothing drawn.
                        Assert.False(result.Committed, $"{issued} is held by {holder}");
                        Assert.Empty(result.Numbers);
                        var error = Assert.Single(result.Errors);
                        Assert.Equal((SalesErrors.IssuedNoDuplicate, "issuedNo", "issued-no-unique"), (error.Code, error.Field, error.Rule));
                        Assert.Equal((issued!.Trim(), holder), (error.Args!["issuedNo"], error.Args["no"]));
                        continue;
                    }

                    Assert.True(result.Committed, Json(result.Errors));
                    committed.Add((generated, result));
                    switch (generated)
                    {
                        case PostSalesInvoice:
                        {
                            var posted = Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
                            Assert.Equal(key is null ? null : issued!.Trim(), posted.IssuedNo);
                            invoiceKey[posted.No] = key;
                            if (key is not null)
                            {
                                held[key] = posted.No;
                            }

                            break;
                        }

                        case PostSalesCreditMemo credit:
                        {
                            var posted = Assert.Single(result.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>());
                            Assert.Equal(key is null ? null : issued!.Trim(), posted.IssuedNo);
                            credited.Add(credit.InvoiceNo);
                            if (invoiceKey[credit.InvoiceNo] is { } freed && held.TryGetValue(freed, out var was) && was == credit.InvoiceNo)
                            {
                                held.Remove(freed);
                            }

                            if (key is not null)
                            {
                                held[key] = posted.No;
                            }

                            break;
                        }

                        case PostStandaloneSalesCreditMemo:
                        {
                            var posted = Assert.Single(result.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>());
                            Assert.Null(posted.InvoiceNo);
                            Assert.Equal(key is null ? null : issued!.Trim(), posted.IssuedNo);
                            standalone.Add(posted.No);
                            if (key is not null)
                            {
                                held[key] = posted.No;
                            }

                            break;
                        }
                    }
                }

                UniqueAndGapless(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);

                // After replay a held number is still refused naming its holder (reversed standalone ones included), by an
                // invoice and by a standalone credit memo, and a free one posts.
                var replayed = kernel.Replay();
                foreach (var (key, holder) in held)
                {
                    foreach (Command again in new Command[]
                    {
                        new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 1.00m)], IssuedNo: key.ToLowerInvariant()),
                        new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov20, "X-1", [Line(1m, 1.00m)]) { IssuedNo = key },
                    })
                    {
                        var refused = replayed.Execute(TestContexts.Default, CommandPlan.Of(again));
                        var error = Assert.Single(refused.Errors);
                        Assert.Equal((SalesErrors.IssuedNoDuplicate, holder), (error.Code, error.Args!["no"]));
                    }
                }

                foreach (var free in Pool.OfType<string>().Select(Key).Where(k => !held.ContainsKey(k)))
                {
                    var posted = replayed.Execute(TestContexts.Default, CommandPlan.Of(new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov20, "X-2", [Line(1m, 1.00m)]) { IssuedNo = free }));
                    Assert.True(posted.Committed, Json(posted.Errors));
                }
            },
            iter: 80,
            threads: 1,
            print: sequence => Json(sequence.Select(s => new { s.mode, s.command })));
    }

    /// <summary>
    /// Over the final log: the issued numbers of the invoices that are not credited and of all credit memos (standalone,
    /// reversed or not) are distinct; each posted document carries its command's trimmed issued number; SI and SC are
    /// gapless from 1; a reversal never draws a number.
    /// </summary>
    private static void UniqueAndGapless(InMemoryKernel kernel)
    {
        var events = kernel.Log.Select(e => e.Event).ToArray();
        var invoices = events.OfType<SalesInvoicePosted>().ToArray();
        var memos = events.OfType<SalesCreditMemoPosted>().ToArray();
        var creditedNos = memos.Where(m => m.InvoiceNo is not null).Select(m => m.InvoiceNo!).ToHashSet(StringComparer.Ordinal);

        var active = invoices.Where(i => !creditedNos.Contains(i.No)).Select(i => (i.No, i.IssuedNo))
            .Concat(memos.Select(m => (m.No, m.IssuedNo)))
            .Where(d => d.IssuedNo is not null)
            .ToArray();
        var clashes = active.GroupBy(d => Key(d.IssuedNo!), StringComparer.Ordinal).Where(g => g.Count() > 1).ToArray();
        Assert.True(clashes.Length == 0, "Shared issued numbers: " + Json(clashes.Select(g => g.Select(d => d.No))));

        Assert.Equal(Enumerable.Range(1, invoices.Length).Select(i => $"SI-{i}"), invoices.Select(i => i.No));
        Assert.Equal(Enumerable.Range(1, memos.Length).Select(i => $"SC-{i}"), memos.Select(m => m.No));

        foreach (var recorded in kernel.Log.Where(e => e.Event is SalesInvoicePosted or SalesCreditMemoPosted))
        {
            var entered = IssuedOf(kernel.Audit.Single(a => a.CommandId == recorded.CommandId).Command);
            var expected = string.IsNullOrWhiteSpace(entered) ? null : entered.Trim();
            var actual = recorded.Event switch
            {
                SalesInvoicePosted i => i.IssuedNo,
                SalesCreditMemoPosted c => c.IssuedNo,
                _ => null,
            };
            Assert.Equal(expected, actual);
        }

        // The state of every credit memo keeps what its event recorded, also after a reversal.
        foreach (var memo in memos)
        {
            Assert.Equal(memo.IssuedNo, kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, memo.No))!.CreditMemo.IssuedNo);
        }
    }
}
