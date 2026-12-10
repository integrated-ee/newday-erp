using System.Text.Json;
using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Tests.Audit.Books;
using static NewDay.Kernel.Tests.Audit.SalesTestModule;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Audit invariants over random command sequences: exactly one audit record per committed step
/// (sync-reactor follow-ups included), none for simulations, refusals or retries; every journal entry
/// has the audit record of the command that posted it, so explain never meets a missing audit; and the
/// explained balance always equals the ledger.
/// </summary>
public sealed class AuditPropertyTests
{
    private static readonly string[] Customers = ["C", "D"];
    private static readonly string[] InvoiceNos = ["SI-1", "SI-2", "SI-3"];
    private static readonly DateOnly FirstDay = new(2025, 1, 1);

    /// <summary>A small key space, so commands often hit the same customers and invoices and sometimes are refused.</summary>
    private static readonly Gen<Command> Commands = Gen.OneOf<Command>(
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), (id, c) => (Command)new CreateCustomer(id, c, "Name " + c, "Main 1", "Tallinn", 14)),
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.OneOf("Acme", "Beta"), Gen.Int[7, 30], (id, c, name, days) => (Command)new UpdateCustomer(id, c, name, "Main 1", "Tallinn", days)),
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[1, 100_000], Gen.Int[0, 800], (id, c, cents, day) => (Command)new PostInvoice(id, c, FirstDay.AddDays(day), cents / 100m)),
        Gen.Select(Gen.Guid, Gen.OneOf(InvoiceNos), Gen.Int[0, 50_000], (id, no, cents) => (Command)new PostCreditMemo(id, no, new DateOnly(2027, 1, 10), cents == 0 ? null : (decimal?)(cents / 100m))),
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[1, 50_000], (id, c, cents) => (Command)new ReceivePrepayment(id, c, FirstDay, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[1, 3], Gen.Int[1, 50_000], Gen.Int[1, 50_000], (id, c, no, cents, parallel) =>
            (Command)new PostAdjustment(id, c, "ADJ-" + no.ToString(System.Globalization.CultureInfo.InvariantCulture), FirstDay, cents / 100m, parallel / 100m)));

    private static InMemoryKernel NewKernel()
    {
        var books = Books.With(new CrmTestModule());
        return books.Kernel;
    }

    [Fact]
    public void The_property_kit_checks_one_audit_record_per_committed_step_and_every_entry_audited() =>
        KernelProperties.Check(NewKernel, Commands, invariant: AuditAssert.EveryEntryAudited, iterations: 50);

    [Fact]
    public async Task Audit_records_match_committed_steps_and_explain_always_finds_them()
    {
        var ct = TestContext.Current.CancellationToken;
        await KernelProperties.Sequences(Commands, maxLength: 15).SampleAsync(
            async plans =>
            {
                var books = Books.With(new CrmTestModule());
                var committed = new List<Guid>();
                var index = 0;
                foreach (var plan in plans)
                {
                    var context = index++ % 2 == 0 ? Person : Agent;
                    var commandPlan = CommandPlan.Of(plan.DistinctBy(c => c.CommandId).ToArray());
                    var before = books.Kernel.Audit.Count;

                    _ = books.Kernel.Simulate(context, commandPlan);
                    Assert.Equal(before, books.Kernel.Audit.Count);

                    var result = books.Kernel.Execute(context, commandPlan);
                    if (!result.Committed)
                    {
                        Assert.Equal(before, books.Kernel.Audit.Count);
                        continue;
                    }

                    committed.AddRange(result.Steps.Select(s => s.Command.CommandId));
                    var records = books.Kernel.Audit.Skip(before).ToArray();
                    Assert.Equal(result.Steps.Select(s => s.Command.CommandId), records.Select(a => a.CommandId));
                    Assert.Equal(Enumerable.Range(0, result.Steps.Count), records.Select(a => a.Step));
                    Assert.All(records, a => Assert.Equal(commandPlan.PlanId, a.PlanId));
                    Assert.All(records, a => Assert.Equal(records[0].CommittedAt, a.CommittedAt));
                    Assert.All(records.Take(commandPlan.Commands.Count), a =>
                    {
                        Assert.Equal(context.Actor, a.Actor);
                        Assert.Equal(context.OnBehalfOf, a.OnBehalfOf);
                    });

                    var retry = books.Kernel.Execute(context, commandPlan);
                    Assert.True(retry.Duplicate);
                    Assert.Equal(committed.Count, books.Kernel.Audit.Count);
                }

                Assert.Equal(committed, books.Kernel.Audit.Select(a => a.CommandId));
                AuditAssert.EveryEntryAudited(books.Kernel);

                // A store reads a stored command back by its contract name.
                foreach (var audit in books.Kernel.Audit)
                {
                    var type = books.Kernel.Catalog.CommandType(audit.CommandName);
                    Assert.Equal(audit.Command.GetType(), type);
                    Assert.Equal(audit.Command, JsonSerializer.Deserialize(KernelJson.Serialize(audit.Command), type!, KernelJson.Options));
                }

                var explainer = books.Kernel.Explainer();
                var audited = books.Kernel.Audit.Select(a => a.CommandId).ToHashSet();
                foreach (var posted in books.Kernel.Journal)
                {
                    Assert.Contains(posted.CommandId, audited);
                    var explanation = await explainer.ExplainAsync(Person, new ExplainRequest(new EntryTarget(posted.Sequence)), ct);
                    Assert.NotNull(explanation);
                    Assert.Equal(0m, explanation.Amount);
                    var entry = Assert.Single(explanation.Entries);
                    Assert.Equal(posted.CommandId, entry.Command.CommandId);
                    Assert.Equal(posted.Entry.Lines.Count(l => l.Ledger is null), entry.Lines.Count);
                    Assert.All(entry.Lines, l => Assert.Null(l.Line.Ledger));
                }

                foreach (var customer in Customers)
                {
                    var party = Party(customer);
                    bool Counts(JournalLine l) => l.Ledger is null && l.Account == Receivables && l.Party == party;
                    var matching = books.Kernel.Journal.Where(e => e.Entry.Lines.Any(Counts)).ToArray();
                    var target = new BalanceTarget(Receivables, party);
                    var expectedAmount = matching.SelectMany(e => e.Entry.Lines).Where(Counts).Sum(l => l.Amount.Amount);

                    var explanation = await explainer.ExplainAsync(Person, new ExplainRequest(target, ExplainRequest.MaxEntriesLimit), ct);
                    Assert.NotNull(explanation);
                    Assert.Equal(matching.Length, explanation.EntryCount);
                    Assert.Equal(expectedAmount, explanation.Amount);
                    Assert.Equal(matching.Select(e => e.Sequence), explanation.Entries.Select(e => e.Sequence));

                    // Walking pages of two visits every entry exactly once, in order, with the same totals.
                    var walked = new List<long>();
                    long? after = null;
                    while (true)
                    {
                        var page = await explainer.ExplainAsync(Person, new ExplainRequest(target, 2, after), ct);
                        Assert.NotNull(page);
                        Assert.Equal(expectedAmount, page.Amount);
                        Assert.Equal(matching.Length, page.EntryCount);
                        Assert.Equal(explanation.Currency, page.Currency);
                        walked.AddRange(page.Entries.Select(e => e.Sequence));
                        Assert.True(walked.Count <= matching.Length, "Paging must not repeat entries.");
                        if (!page.Truncated)
                        {
                            break;
                        }

                        Assert.Equal(2, page.Entries.Count);
                        after = page.Entries[^1].Sequence;
                    }

                    Assert.Equal(matching.Select(e => e.Sequence), walked);
                }
            },
            iter: 100,
            threads: 1,
            print: plans => KernelJson.Canonical(plans));
    }
}
