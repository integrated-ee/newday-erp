using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using static NewDay.Modules.Sales.Tests.BuyerAddressKit;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c>, <i>Invariants (A)</i> (#503), at posting: for any customer the
/// snapshot holds its parts and the line of the tests' own join (<see cref="BuyerAddressModel"/>), or no line when the
/// address text alone is printed; no later change alters a posted snapshot; a credit memo carries its invoice's; and
/// replaying rebuilds identical customers and documents, from the log and from its stored JSON.
/// </summary>
public sealed class BuyerAddressPropertyTests
{
    private static readonly BuyerParts OneText = new("Harju maakond, 10111, Näidise küla, Näite tee 1");

    /// <summary>Customers without registration or VAT numbers, so that no number rule of a country refuses a move abroad and back.</summary>
    private static CreateCustomer Unregistered(BuyerParts b, Guid id) => Create(b, id) with { RegistrationNumber = null, VatNumber = null };

    private static PartySnapshot Expected(BuyerParts b, long version) =>
        Snapshot(b, version, BuyerAddressModel.Printed(b, Home)) with { RegistrationNumber = null, VatNumber = null };

    [Fact]
    public void Property_the_posted_snapshot_holds_every_part_and_the_line_of_the_tests_own_join()
    {
        // [INVARIANT] A, first and second: a customer whose only address value is its address text posts the values it posted
        // before this change, with the three new members null; any other posts the expected line, or none when complete.
        var kernel = Books();
        var (oneText, composed, complete) = (0, 0, 0);

        BuyerAddressModel.AnyBuyer(Home, Abroad).Sample(
            buyer =>
            {
                var id = Guid.NewGuid();
                Given(kernel, TestContexts.Default, Unregistered(buyer, id));

                var posted = Posted<SalesInvoicePosted>(SalesTestData.Run(kernel, TestContexts.Default, V1Invoice() with { CustomerId = id })).Customer!;

                Assert.Equal(Expected(buyer, 1), posted);
                if (buyer.OneText)
                {
                    oneText++;
                    Assert.Equal(new PartySnapshot(CustomerName, null, null, buyer.Address, 1), posted);
                }
                else if (posted.PrintedAddress is null)
                {
                    complete++;
                }
                else
                {
                    composed++;
                }
            },
            iter: 400,
            threads: 1);

        Assert.True(composed > 80 && complete > 50 && oneText > 20, $"The samples must reach every case; got {composed} composed, {complete} complete, {oneText} in one text.");
    }

    // --- Sequences of customer changes and documents -------------------------------------------------------------------------

    private static readonly Guid[] Customers = [CustomerC, CustomerD];

    private static readonly Gen<BuyerParts> Buyers = BuyerAddressModel.AnyBuyer(Home, Abroad);

    /// <summary>A change of one address field to a value, or to none.</summary>
    private static readonly Gen<Command> PatchGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[0, 5], Buyers, (id, customer, field, b) => (Command)(field switch
        {
            0 => new UpdateCustomer(id, customer, Address: Optional.Of(b.Address)),
            1 => new UpdateCustomer(id, customer, Street2: Optional.Of(b.Street2)),
            2 => new UpdateCustomer(id, customer, PostalCode: Optional.Of(b.PostalCode)),
            3 => new UpdateCustomer(id, customer, City: Optional.Of(b.City)),
            4 => new UpdateCustomer(id, customer, Region: Optional.Of(b.Region)),
            _ => new UpdateCustomer(id, customer, CountryCode: Optional.Of(b.CountryCode)),
        }));

    private static readonly Gen<Command> MoveGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Buyers, (id, customer, b) => (Command)(Move(b, customer) with { CommandId = id }));

    private static readonly Gen<Command> RestoreGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[1, 4], (id, customer, version) => (Command)new RestoreCustomerVersion(id, customer, version));

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[1, 30], (id, customer, day) => (Command)new PostSalesInvoice(id, customer, new DateOnly(2026, 11, day), [Line(1m, 100.00m)]));

    private static readonly Gen<Command> CreditMemoGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 6], Gen.Int[1, 30], (id, invoice, day) => (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{invoice}"), new DateOnly(2026, 11, day)));

    private static readonly Gen<Command> StandaloneGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[1, 30], (id, customer, day) => (Command)new PostStandaloneSalesCreditMemo(id, customer, new DateOnly(2026, 11, day), "2025-0142", [Line(1m, 100.00m)]));

    private static readonly Gen<Command> Commands = Gen.OneOf(MoveGen, PatchGen, PatchGen, RestoreGen, InvoiceGen, InvoiceGen, CreditMemoGen, StandaloneGen);

    private static InMemoryKernel TwoCustomers() => Books(Unregistered(CFullStreet2, CustomerC), Unregistered(OneText, CustomerD));

    /// <summary>The address values of each version of each customer, as the commands gave them: the tests' own record of what every posting must have read.</summary>
    private sealed class CustomerVersions
    {
        private readonly Dictionary<Guid, List<BuyerParts>> versions = new() { [CustomerC] = [CFullStreet2], [CustomerD] = [OneText] };

        public (BuyerParts Parts, long Version) Now(Guid customer) => (versions[customer][^1], versions[customer].Count);

        public void Apply(Command command)
        {
            if (command is RestoreCustomerVersion restore)
            {
                Save(restore.CustomerId, versions[restore.CustomerId][(int)restore.Version - 1]);
            }
            else if (command is UpdateCustomer u)
            {
                var old = Now(u.CustomerId).Parts;
                Save(u.CustomerId, new BuyerParts(
                    After(u.Address, old.Address), After(u.Street2, old.Street2), After(u.PostalCode, old.PostalCode),
                    After(u.City, old.City), After(u.Region, old.Region), After(u.CountryCode, old.CountryCode)));
            }
        }

        private static string? After(Optional<string?>? given, string? old) => given is { } value ? value.Value : old;

        /// <summary>An update that changes nothing saves no version.</summary>
        private void Save(Guid customer, BuyerParts parts)
        {
            if (parts != Now(customer).Parts)
            {
                versions[customer].Add(parts);
            }
        }
    }

    [Fact]
    public void Property_every_document_keeps_the_address_its_customer_had_at_posting_and_replay_rebuilds_it()
    {
        // [INVARIANT] A, second, fourth and fifth. One command per plan against the tests' own record of the customers.
        var (invoices, credits, standalone, laterChanges) = (0, 0, 0, 0);

        Commands.Array[4, 20].Sample(
            commands =>
            {
                var kernel = TwoCustomers();
                var customers = new CustomerVersions();
                var expected = new Dictionary<string, PartySnapshot>(StringComparer.Ordinal);
                foreach (var command in commands)
                {
                    if (!kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Committed)
                    {
                        continue;
                    }

                    customers.Apply(command);
                    laterChanges += command is UpdateCustomer or RestoreCustomerVersion && expected.Count > 0 ? 1 : 0;
                    switch (kernel.Log[^1].CommandId == command.CommandId ? command : null)
                    {
                        case PostSalesInvoice or PostStandaloneSalesCreditMemo or PostSalesCreditMemo:
                            foreach (var posted in kernel.Log.Where(e => e.CommandId == command.CommandId).Select(e => e.Event))
                            {
                                if (posted is SalesInvoicePosted si)
                                {
                                    invoices++;
                                    var (parts, version) = customers.Now(si.CustomerId);
                                    expected[si.No] = Expected(parts, version);
                                    Assert.Equal(expected[si.No], si.Customer);
                                }
                                else if (posted is SalesCreditMemoPosted { InvoiceNo: { } invoiceNo } sc)
                                {
                                    credits++;
                                    expected[sc.No] = expected[invoiceNo];
                                    Assert.Equal(expected[sc.No], sc.Customer);
                                }
                                else if (posted is SalesCreditMemoPosted alone)
                                {
                                    standalone++;
                                    var (parts, version) = customers.Now(alone.CustomerId);
                                    expected[alone.No] = Expected(parts, version);
                                    Assert.Equal(expected[alone.No], alone.Customer);
                                }
                            }

                            break;
                    }
                }

                foreach (var customer in Customers)
                {
                    var (parts, version) = customers.Now(customer);
                    var state = StateOf(kernel, SalesStreams.Customer(Company, customer));
                    Assert.Equal((parts, version), (PartsOf(state), state.Version));
                }

                foreach (var (no, snapshot) in expected)
                {
                    Assert.Equal(snapshot, StoredSnapshot(kernel, no));
                }

                ReplayAssert.RebuildsIdenticalState(kernel);
                AssertStoredJsonRebuildsIt(kernel);
            },
            iter: 80,
            threads: 1,
            print: commands => Json(commands));

        Assert.True(invoices > 50 && credits > 5 && standalone > 20 && laterChanges > 50, $"The sequences must reach every case; got {invoices} invoices, {credits} credit memos, {standalone} standalone ones, {laterChanges} later changes.");
    }

    [Fact]
    public void Property_in_plans_of_several_commands_simulate_equals_commit_and_the_line_is_that_of_the_version_read()
    {
        // [INVARIANT] A with plans of up to three commands (an address change and an invoice may share a plan, BA17):
        // KernelProperties checks simulate = commit, balance and replay; this adds that each snapshot is the version it
        // names, with the tests' own line.
        KernelProperties.Check(
            TwoCustomers,
            Commands,
            kernel =>
            {
                foreach (var posted in kernel.Log.Select(e => e.Event))
                {
                    var (customer, snapshot) = posted switch
                    {
                        SalesInvoicePosted si => (si.CustomerId, si.Customer),
                        SalesCreditMemoPosted sc => (sc.CustomerId, sc.Customer),
                        _ => (Guid.Empty, null),
                    };
                    if (customer == Guid.Empty)
                    {
                        continue;
                    }

                    Assert.NotNull(snapshot);
                    var read = Assert.Single(kernel.RecordVersions, v => v.Record == SalesStreams.Customer(Company, customer) && v.Version == snapshot.Version);
                    Assert.Equal(Expected(PartsOf(Assert.IsType<CustomerState>(read.State)), snapshot.Version), snapshot);
                }
            },
            iterations: 60,
            maxLength: 12);
    }

    private static PartySnapshot? StoredSnapshot(InMemoryKernel kernel, string no) => no.StartsWith("SI-", StringComparison.Ordinal)
        ? kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, no))!.Invoice.Customer
        : kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, no))!.CreditMemo.Customer;

    /// <summary>Folding the log again from its stored JSON gives the same documents, and every customer version reads back equal.</summary>
    private static void AssertStoredJsonRebuildsIt(InMemoryKernel kernel)
    {
        var fromJson = new InMemoryKernel(kernel.Catalog);
        foreach (var recorded in kernel.Log)
        {
            var type = kernel.Catalog.EventType(recorded.ContractName)!;
            fromJson.Seed(recorded.Stream, (Event)JsonSerializer.Deserialize(KernelJson.Serialize(recorded.Event), type, KernelJson.Options)!);
        }

        Assert.Equal(DocumentStates(kernel), DocumentStates(fromJson));
        foreach (var state in kernel.RecordVersions.Select(v => v.State).OfType<CustomerState>())
        {
            Assert.Equal(state, JsonSerializer.Deserialize<CustomerState>(KernelJson.Serialize(state), KernelJson.Options));
        }
    }

    private static string DocumentStates(InMemoryKernel kernel) => Json(kernel.Streams()
        .Where(s => s.Key.Category is SalesStreams.InvoiceCategory or SalesStreams.CreditMemoCategory)
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());
}
