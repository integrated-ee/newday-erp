using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c>, invariants, customers: numbers are gapless and unique per series and never
/// change; the duplicate warning names exactly the other customers whose current number has the same comparison key; a
/// warning never changes what is saved; a blocked customer gets no invoice and nothing else is refused for it; simulate
/// equals commit at every step (warnings included) and replay rebuilds the same states.
/// </summary>
public sealed class PartyDetailsPropertyTests
{
    /// <summary>VAT numbers of a small pool, each in several spellings, so duplicates are frequent.</summary>
    private static readonly string?[] Vats = [null, "EE100000001", "ee 100 000 001", "EE100-000-001", "EE100000009", "SE556677889901", "se 5566 7788 9901"];

    private static readonly string?[] Registrations = [null, "10000001", "1000 0001", "10000009", "Q-1001"];

    private static string? Key(string? number) =>
        number is null ? null : new string(number.Where(ch => !char.IsWhiteSpace(ch) && ch is not '.' and not '-' and not '/').ToArray()).ToUpperInvariant();

    /// <summary>One step of a random history over at most 5 customers.</summary>
    private sealed record Step(int Kind, int Party, int Vat, int Registration, int Version, bool Flag);

    private static readonly Gen<Step> Steps = Gen.Select(Gen.Int[0, 9], Gen.Int[0, 4], Gen.Int[0, Vats.Length - 1], Gen.Int[0, Registrations.Length - 1], Gen.Int[1, 4], Gen.Bool, (k, p, v, r, ver, f) => new Step(k, p, v, r, ver, f));

    private static readonly Guid[] Parties = [.. Enumerable.Range(1, 5).Select(i => new Guid($"00000000-0000-4000-8000-0000000c0a0{i}"))];

    private static Command? CommandFor(Step step, InMemoryKernel kernel, List<Command> creates)
    {
        var id = Parties[step.Party];
        var exists = kernel.State<CustomerState>(SalesStreams.Customer(Company, id)) is not null;
        return step.Kind switch
        {
            0 or 1 when !exists => Customer(id, $"Party {step.Party}", Registrations[step.Registration], Vats[step.Vat]),
            2 when !exists => Customer(id, $"Party {step.Party}", email: "not an e-mail"),                          // refused
            3 when creates.Count > 0 => creates[step.Version % creates.Count],                                       // a retry
            4 when exists => new UpdateCustomer(Guid.NewGuid(), id, VatNumber: Optional.Of(Vats[step.Vat]), RegistrationNumber: Optional.Of(Registrations[step.Registration])),
            5 when exists => new UpdateCustomer(Guid.NewGuid(), id, Name: $"Party {step.Party} v{step.Version}"),
            6 when exists => new UpdateCustomer(Guid.NewGuid(), id, Blocked: step.Flag),
            7 when exists => new RestoreCustomerVersion(Guid.NewGuid(), id, step.Version),
            8 when exists => new PostSalesInvoice(Guid.NewGuid(), id, Nov5, [Line(1m, 10m)]),
            _ => null,
        };
    }

    /// <summary>The duplicate-index rows (key, version, state) in key order.</summary>
    public static string IndexRows(InMemoryKernel kernel) => Json(kernel.Streams()
        .Where(s => s.Key.Category == SalesStreams.CustomerNumberIndexCategory)
        .OrderBy(s => s.Key.Key, StringComparer.Ordinal)
        .Select(s => new { key = s.Key.Key, s.Value.Version, s.Value.State })
        .ToArray());

    [Fact]
    public void Numbers_are_gapless_unique_in_commit_order_and_never_change_and_simulate_equals_commit()
    {
        Gen.Select(Steps.Array[1, 24], Gen.Bool, (steps, simulateOnly) => (steps, simulateOnly)).Sample(
            sample =>
            {
                var kernel = Books();
                var creates = new List<Command>();
                foreach (var step in sample.steps)
                {
                    if (CommandFor(step, kernel, creates) is not { } command)
                    {
                        continue;
                    }

                    if (step.Kind == 3)
                    {
                        // A retry of a committed create: the stored result, nothing new drawn or saved.
                        var before = Snapshot(kernel);
                        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                        Assert.True(retry.Committed && retry.Duplicate);
                        Assert.Equal(before, Snapshot(kernel));
                        continue;
                    }

                    if (sample.simulateOnly && step.Flag)
                    {
                        var before = Snapshot(kernel);
                        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
                        Assert.Equal(before, Snapshot(kernel));
                        continue;
                    }

                    var result = PartyKit.Run(kernel, TestContexts.Default, command);
                    if (command is CreateCustomer && result.Committed && !result.Duplicate)
                    {
                        creates.Add(command);
                    }
                }

                var firstVersions = kernel.RecordVersions
                    .Where(v => v.Record.Category == SalesStreams.CustomerCategory && v.Version == 1)
                    .OrderBy(v => kernel.RecordVersions.ToList().IndexOf(v))
                    .Select(v => Assert.IsType<CustomerState>(v.State).Number)
                    .ToArray();
                Assert.Equal(Enumerable.Range(1, firstVersions.Length).Select(i => $"C-{i:0000}").ToArray(), firstVersions);
                Assert.Equal(firstVersions.Length, kernel.LastSequence(Company, SalesNumberSeries.Customer));

                foreach (var group in kernel.RecordVersions.Where(v => v.Record.Category == SalesStreams.CustomerCategory).GroupBy(v => v.Record))
                {
                    Assert.Single(group.Select(v => Assert.IsType<CustomerState>(v.State).Number).Distinct());
                }

                var replayed = kernel.Replay();
                foreach (var party in Parties)
                {
                    var stream = SalesStreams.Customer(Company, party);
                    Assert.Equal(Json(kernel.State<CustomerState>(stream)), Json(replayed.State<CustomerState>(stream)));
                }

                // The duplicate index too (review of #248): replay folds the change log into the same rows, versions included.
                Assert.Equal(IndexRows(kernel), IndexRows(replayed));
            },
            iter: 60,
            threads: 1);
    }

    [Fact]
    public void A_create_or_update_warns_for_exactly_the_other_customers_with_the_same_number_now()
    {
        Steps.Array[1, 24].Sample(
            steps =>
            {
                var kernel = Books();
                var creates = new List<Command>();
                foreach (var step in steps)
                {
                    if (CommandFor(step, kernel, creates) is not { } command || step.Kind == 3)
                    {
                        continue;
                    }

                    var states = Parties
                        .Select(p => kernel.State<CustomerState>(SalesStreams.Customer(Company, p)))
                        .OfType<CustomerState>()
                        .ToArray();
                    var result = PartyKit.Run(kernel, TestContexts.Default, command);
                    if (command is CreateCustomer && result.Committed)
                    {
                        creates.Add(command);
                    }

                    var (subject, vat, registration, checks) = command switch
                    {
                        CreateCustomer c => (c.CustomerId, Key(c.VatNumber), Key(c.RegistrationNumber), result.Committed),
                        UpdateCustomer { VatNumber: { } v, RegistrationNumber: { } r } u => (u.CustomerId, Key(v.Value), Key(r.Value), result.Committed),
                        _ => (Guid.Empty, null, null, false),
                    };
                    if (!checks)
                    {
                        Assert.Empty(result.Warnings);
                        continue;
                    }

                    var before = states.SingleOrDefault(s => s.CustomerId == subject);
                    var expectVat = vat is not null && vat != Key(before?.VatNumber)
                        ? states.Where(s => s.CustomerId != subject && Key(s.VatNumber) == vat).Select(s => s.CustomerId.ToString("D")).Order(StringComparer.Ordinal).ToArray()
                        : [];
                    var expectRegistration = registration is not null && registration != Key(before?.RegistrationNumber)
                        ? states.Where(s => s.CustomerId != subject && Key(s.RegistrationNumber) == registration).Select(s => s.CustomerId.ToString("D")).Order(StringComparer.Ordinal).ToArray()
                        : [];

                    Assert.Equal(expectVat, result.Warnings.Where(w => w.Code == SalesErrors.CustomerDuplicateVatNumber).Select(w => w.Args!["customerId"]).Order(StringComparer.Ordinal).ToArray());
                    Assert.Equal(expectRegistration, result.Warnings.Where(w => w.Code == SalesErrors.CustomerDuplicateRegistrationNumber).Select(w => w.Args!["customerId"]).Order(StringComparer.Ordinal).ToArray());
                    Assert.All(result.Warnings, w => Assert.Contains(w.Code, new[] { SalesErrors.CustomerDuplicateVatNumber, SalesErrors.CustomerDuplicateRegistrationNumber }));
                }
            },
            iter: 60,
            threads: 1);
    }

    [Fact]
    public void A_warning_never_changes_what_is_saved()
    {
        // The same create in a company where other customers have its numbers and in an empty one: the same record apart
        // from the number drawn.
        Gen.Select(Gen.Int[0, Vats.Length - 1], Gen.Int[0, Registrations.Length - 1], Gen.Int[0, Vats.Length - 1].Array[0, 4], (v, r, others) => (v, r, others)).Sample(
            sample =>
            {
                var crowded = Books([.. sample.others.Select((o, i) => (Command)Customer(Guid.NewGuid(), $"Other {i}", Registrations[(o + 1) % Registrations.Length], Vats[o]))]);
                var empty = Books();
                var create = Customer(CustomerC, CustomerName, Registrations[sample.r], Vats[sample.v], "Tartu mnt 1");

                Ok(crowded, create);
                Ok(empty, create);

                Assert.Equal(Json(StateOf(empty, C) with { Number = null }), Json(StateOf(crowded, C) with { Number = null }));
                Assert.Equal($"C-{sample.others.Length + 1:0000}", StateOf(crowded, C).Number);
            },
            iter: 40,
            threads: 1);
    }

    [Fact]
    public void A_blocked_customer_gets_no_invoice_and_nothing_else_is_refused_for_being_blocked()
    {
        Gen.Select(Gen.Int[0, 4], Gen.Bool, Gen.Int[1, 6], (kind, flag, version) => (kind, flag, version)).Array[1, 20].Sample(
            steps =>
            {
                var kernel = Books(NewCustomer());
                var invoices = new List<string>();
                foreach (var (kind, flag, version) in steps)
                {
                    var blocked = StateOf(kernel, C).Blocked;
                    Command command = kind switch
                    {
                        0 => new UpdateCustomer(Guid.NewGuid(), CustomerC, Blocked: flag),
                        1 => new UpdateCustomer(Guid.NewGuid(), CustomerC, Name: $"Acme {version}"),
                        2 => new RestoreCustomerVersion(Guid.NewGuid(), CustomerC, Math.Min(version, StateOf(kernel, C).Version)),
                        3 when invoices.Count > 0 => CreditMemo(invoices[^1], Nov5),
                        _ => V1Invoice(),
                    };
                    var result = PartyKit.Run(kernel, TestContexts.Default, command);

                    if (command is PostSalesInvoice)
                    {
                        Assert.Equal(!blocked, result.Committed);
                        Assert.Equal(blocked, result.Errors.Any(e => e.Code == SalesErrors.CustomerBlocked));
                        if (result.Committed)
                        {
                            invoices.Add(result.Numbers.Single(n => n.Series == SalesNumberSeries.Invoice).Value);
                        }
                    }
                    else
                    {
                        Assert.DoesNotContain(result.Errors, e => e.Code == SalesErrors.CustomerBlocked);
                        if (command is PostSalesCreditMemo)
                        {
                            invoices.RemoveAt(invoices.Count - 1);
                        }
                    }

                    if (command is RestoreCustomerVersion)
                    {
                        Assert.Equal(blocked, StateOf(kernel, C).Blocked);
                    }
                }
            },
            iter: 40,
            threads: 1);
    }
}
