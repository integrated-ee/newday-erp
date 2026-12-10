using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c>, invariants: for random sequences of customer updates, restores,
/// invoices and credit memos, every posted invoice's snapshot is exactly the customer version the posting read
/// (data and version number, recorded in the audit), a later change never alters it, every credit memo carries
/// its invoice's snapshot, simulate equals commit and replay rebuilds identical state.
/// </summary>
public sealed class PartySnapshotPropertyTests
{
    private static readonly Guid[] Customers = [CustomerC, CustomerD];

    private static readonly string?[] Names = [null, "Acme OÜ", "Acme Group OÜ", "Gamma AS"];

    private static readonly string?[] Registrations = [null, "", "10000001", "10000009"];

    private static readonly string?[] VatNumbers = [null, "", "EE100000001", "EE199999999"];

    private static readonly string?[] Addresses = [null, "", "Tartu mnt 1, Tallinn", "Narva mnt 5, Tartu"];

    /// <summary>A text given as it is; null stays "left out" (keep), as it meant before members were Optional.</summary>
    private static Optional<string?>? Given(string? text) => text is null ? null : Optional.Of(text);

    private static readonly Gen<Command> UpdateGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[0, 3], Gen.Int[0, 3], Gen.Int[0, 3], Gen.Int[0, 3], (id, customer, n, r, v, a) =>
            (Command)new UpdateCustomer(id, customer, Names[n], RegistrationNumber: Given(Registrations[r]), VatNumber: Given(VatNumbers[v]), Address: Given(Addresses[a])));

    private static readonly Gen<Command> RestoreGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[1, 4], (id, customer, version) => (Command)new RestoreCustomerVersion(id, customer, version));

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[1, 30], (id, customer, day) =>
            (Command)new PostSalesInvoice(id, customer, new DateOnly(2026, 11, day), [Line(1m, 100.00m)]));

    private static readonly Gen<Command> CreditMemoGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 6], Gen.Int[1, 30], (id, invoice, day) =>
            (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{invoice}"), new DateOnly(2026, 11, day)));

    private static readonly Gen<Command> Commands = Gen.OneOf(UpdateGen, UpdateGen, RestoreGen, InvoiceGen, InvoiceGen, CreditMemoGen);

    private static InMemoryKernel NewSnapshotKernel() => NewKernel(
        null,
        NewCustomer(),
        NewCustomer(CustomerD, EstonianPostingGroups.Domestic, 30, "Beta AS"));

    [Fact]
    public void Every_posted_documents_snapshot_is_the_customer_version_its_posting_read()
    {
        // [INVARIANT] Plans of up to three commands (an update and an invoice may share a plan). KernelProperties
        // checks simulate = execute, balance and replay; this adds the snapshot invariants.
        KernelProperties.Check(NewSnapshotKernel, Commands, SnapshotInvariants, iterations: 60, maxLength: 12);
    }

    [Fact]
    public void A_posted_snapshot_equals_the_customer_just_before_posting_and_never_changes_afterwards()
    {
        // [INVARIANT] One command per plan, against a model: the snapshot is the customer's state right before the
        // invoice (every field and the version), and stays so whatever follows.
        Gen.OneOf(UpdateGen, RestoreGen, InvoiceGen, CreditMemoGen).Array[1, 20].Sample(
            commands =>
            {
                var kernel = NewSnapshotKernel();
                var expected = new Dictionary<string, PartySnapshot>(StringComparer.Ordinal);
                foreach (var command in commands)
                {
                    var before = command is PostSalesInvoice invoice
                        ? kernel.State<CustomerState>(SalesStreams.Customer(Company, invoice.CustomerId))
                        : null;
                    var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    if (!result.Committed)
                    {
                        continue;
                    }

                    foreach (var posted in result.Events.Select(e => e.Event))
                    {
                        if (posted is SalesInvoicePosted si)
                        {
                            Assert.NotNull(before);
                            var snapshot = new PartySnapshot(before.Name, before.RegistrationNumber, before.VatNumber, before.Address, before.Version);
                            Assert.Equal(snapshot, si.Customer);
                            expected[si.No] = snapshot;
                        }
                        else if (posted is SalesCreditMemoPosted sc)
                        {
                            Assert.Equal(expected[sc.InvoiceNo!], sc.Customer);
                            expected[sc.No] = expected[sc.InvoiceNo!];
                        }
                    }
                }

                foreach (var (no, snapshot) in expected)
                {
                    var stored = no.StartsWith("SI-", StringComparison.Ordinal)
                        ? kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, no))!.Invoice.Customer
                        : kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, no))!.CreditMemo.Customer;
                    Assert.Equal(snapshot, stored);
                }

                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 60,
            threads: 1,
            print: commands => Json(commands));
    }

    private static void SnapshotInvariants(InMemoryKernel kernel)
    {
        var invoices = kernel.Log.Where(e => e.Event is SalesInvoicePosted).ToArray();
        foreach (var recorded in invoices)
        {
            var invoice = (SalesInvoicePosted)recorded.Event;
            var customer = SalesStreams.Customer(Company, invoice.CustomerId);
            var snapshot = invoice.Customer;
            Assert.NotNull(snapshot);

            // The data is that version's data ...
            var version = Assert.Single(kernel.RecordVersions, v => v.Record == customer && v.Version == snapshot.Version);
            var state = Assert.IsType<CustomerState>(version.State);
            Assert.Equal((state.Name, state.RegistrationNumber, state.VatNumber, state.Address), (snapshot.Name, snapshot.RegistrationNumber, snapshot.VatNumber, snapshot.Address));
            Assert.Equal(snapshot.Name, invoice.CustomerName);

            // ... and that version is the one the posting recorded as read (so it was current at commit).
            var audit = Assert.Single(kernel.Audit, a => a.CommandId == recorded.CommandId);
            AssertPartyRead(kernel, audit, customer, snapshot.Version);

            // The state still holds what the event recorded.
            Assert.Equal(snapshot, kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, invoice.No))!.Invoice.Customer);
        }

        foreach (var creditMemo in kernel.Log.Select(e => e.Event).OfType<SalesCreditMemoPosted>())
        {
            var invoice = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, creditMemo.InvoiceNo!))!.Invoice;
            Assert.Equal(invoice.Customer, creditMemo.Customer);
            Assert.Equal(invoice.CustomerName, creditMemo.CustomerName);
        }
    }

    /// <summary>
    /// The posting's audit names the party version its snapshot came from (spec party-snapshot invariant, strict since
    /// #252, spec kernel-ids-audit K13): the read is at the snapshot's version, and when an earlier step of the same plan
    /// wrote that version, it is marked with that step (the last earlier step that saved the party).
    /// </summary>
    private static void AssertPartyRead(InMemoryKernel kernel, AuditRecord posting, StreamId party, long snapshotVersion)
    {
        var earlierSteps = kernel.Audit
            .Where(a => a.PlanId == posting.PlanId && a.Step < posting.Step)
            .ToDictionary(a => a.CommandId, a => a.Step);
        var writers = kernel.RecordVersions
            .Where(v => v.Record == party && earlierSteps.ContainsKey(v.CommandId))
            .Select(v => earlierSteps[v.CommandId])
            .ToArray();
        int? planStep = writers.Length == 0 ? null : writers.Max();

        var reads = posting.Reads.Where(r => r.Kind == AuditReadKind.Version && r.Stream == party).ToArray();
        Assert.NotEmpty(reads);
        Assert.All(reads, r => Assert.Equal(new AuditRead(AuditReadKind.Version, party, snapshotVersion, PlanStep: planStep), r));
    }
}
