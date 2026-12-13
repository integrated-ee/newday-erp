using System.Text.RegularExpressions;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD96 and PD97 (decision 14): the sentinel sweep that guards what
/// the fixed-format mark hides. The kernel masks the digits <c>ListKeys.Number</c>, <c>Date</c>, <c>DateDescending</c> and
/// <c>Moment</c> write, so it cannot see a sealed letterless text a module passes through them. A demo company whose
/// customers, vendors and contacts hold a sentinel in every sealed member (letterless ones made of digits and hyphens, the
/// only texts the mark can hide, and ones with letters) is seeded through every shipped module; every list index entry of
/// every stream is built and searched raw (GUIDs blanked, nothing else masked), and so is every journal text.
/// </summary>
public sealed partial class PersonalDataKeySentinelTests
{
    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.CultureInvariant)]
    private static partial Regex Guid36();

    /// <summary>Letterless sentinels: digits and hyphens only, each distinct.</summary>
    private static readonly string[] Letterless =
    [
        "97531", "86420864", "8642-0975", // customer: postal code, registration code, phone
        "97532", "75319-864", // vendor: postal code, phone
        "53197-531", "31975-319", // contact person: phone; company contact: registration code
    ];

    /// <summary>
    /// Sentinels with letters, of rare letters so that no label or word of the seed holds four of their characters (the
    /// first three, QZX, are the prefix an index may keep).
    /// </summary>
    private static readonly string[] Lettered =
    [
        "Qzxjvk Wqzv", "Qzxwjq 9", "qzxjkv@qzxwq.zq", "Qzxvjw Kqz", "Qzxkjw", // customer
        "Qzxwvj Kqzj", "Qzxjqw 7", "qzxvqk@qzxwq.zq", "Qzxqwv", "Qzxwkq", // vendor
        "Qzxkvq Jwz", "Qzxjwk", "qzxkwj@qzxwq.zq", "Qzxqjk Vwz", "Qzxvkw 3", // contacts
    ];

    private static readonly Guid Customer = new("00000000-0000-4000-8000-0000007520a1");
    private static readonly Guid Vendor = new("00000000-0000-4000-8000-0000007520b1");
    private static readonly Guid Contact = new("00000000-0000-4000-8000-0000007520d1");
    private static readonly Guid ContactCompany = new("00000000-0000-4000-8000-0000007520d2");

    [Fact]
    public void PD96_no_list_index_entry_or_journal_text_holds_a_sentinel_of_a_sealed_member()
    {
        // [SCENARIO] PD96.
        var kernel = Seeded();
        var catalog = kernel.Catalog;
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var indexes = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (stream, snapshot) in kernel.Streams())
        {
            foreach (var placement in catalog.ListIndexEntries(stream, snapshot.State))
            {
                indexes.Add(placement.Index);
                foreach (var (part, text) in new[] { ("partition", placement.Partition), ("key", placement.SortKey) })
                {
                    var raw = Guid36().Replace(text, " ");
                    foreach (var hit in Hits(raw))
                    {
                        found.Add($"{placement.Index} {part} of {stream}: '{hit}'");
                    }
                }
            }
        }

        foreach (var posted in kernel.Journal)
        {
            foreach (var text in posted.Entry.Lines.Select(l => l.Description).Append(posted.Entry.Description).OfType<string>())
            {
                foreach (var sentinel in Letterless.Where(s => text.Contains(s, StringComparison.Ordinal)))
                {
                    found.Add($"journal text '{text}': '{sentinel}'");
                }
            }
        }

        foreach (var index in new[] { "sales.customer-list", "sales.invoice-list", "sales.credit-memo-list", "purchasing.vendor-list", "purchasing.invoice-list", "crm.contact-list" })
        {
            Assert.Contains(index, indexes);
        }

        Assert.True(found.Count == 0, "Sealed sentinels in list indexes or journal texts:\n" + string.Join("\n", found));
    }

    [Fact]
    public void PD96_the_sweep_finds_a_sentinel_a_key_holds_whole_or_by_four_characters()
    {
        // Negative control of Hits: a whole letterless sentinel, padded like a number, and four characters of a lettered one
        // are found; the three-character prefix alone is not.
        Assert.NotEmpty(Hits("SI-\u00010000000000000097531"));
        Assert.NotEmpty(Hits("2026-11-05\u0001QZXK"));
        Assert.Empty(Hits("2026-11-05\u0001QZX\u0001SI-\u00010000000000000000001"));
    }

    /// <summary>
    /// The sources that may name the mark: <c>ListKeys</c> (writes it), the personal-data check (masks it) and the catalog
    /// (refuses a collation key holding it).
    /// </summary>
    private static readonly string[] Readers =
    [
        "src/NewDay.Kernel.Abstractions/ListIndexReads.cs", "src/NewDay.Kernel/PersonalDataKernel.cs", "src/NewDay.Kernel/ModuleCatalog.cs",
    ];

    [Fact]
    public void PD97_only_ListKeys_writes_the_fixed_mark()
    {
        // [SCENARIO] PD97: the mark is written by the key helpers alone, so a marked run of digits is always theirs; the
        // check that masks it and the catalog that refuses it in a collation key may name it.
        var offenders = Directory.GetFiles(Path.Combine(Repo.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Readers.Any(r => f.Replace('\\', '/').EndsWith(r, StringComparison.Ordinal)))
            .Where(f => f.Replace('\\', '/').Contains("/obj/", StringComparison.Ordinal) is false && f.Replace('\\', '/').Contains("/bin/", StringComparison.Ordinal) is false)
            .Where(f =>
            {
                var source = File.ReadAllText(f);
                return source.Contains("\\u0003", StringComparison.OrdinalIgnoreCase) || source.Contains('\u0003', StringComparison.Ordinal) || source.Contains("FixedMark", StringComparison.Ordinal);
            })
            .Select(f => Path.GetRelativePath(Repo.Root, f))
            .ToArray();

        Assert.True(offenders.Length == 0, "Sources outside ListKeys that write the fixed mark: " + string.Join(", ", offenders));
    }

    /// <summary>The sentinels <paramref name="raw"/> holds: a whole letterless one, or four characters with a letter of a lettered one.</summary>
    private static IEnumerable<string> Hits(string raw)
    {
        foreach (var sentinel in Letterless.Where(s => raw.Contains(s, StringComparison.Ordinal)))
        {
            yield return sentinel;
        }

        foreach (var sentinel in Lettered)
        {
            for (var i = 0; i + 4 <= sentinel.Length; i++)
            {
                var piece = sentinel.Substring(i, 4);
                if (piece.Any(char.IsLetter) && raw.Contains(piece, StringComparison.OrdinalIgnoreCase))
                {
                    yield return $"{piece} of {sentinel}";
                    break;
                }
            }
        }
    }

    private static DateOnly Nov(int day) => new(2026, 11, day);

    private static SalesLine Sale(decimal quantity, decimal price) => new("Consulting", quantity, price, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

    private static InMemoryKernel Seeded()
    {
        var kernel = new InMemoryKernel(global::NewDay.Server.Distribution.Modules().ToArray());
        var context = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
        Given(kernel, context, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
        var person = context with { Actor = new Actor("seed-person", ActorKind.Person), Provenance = new Provenance(TestContexts.Reason) };
        foreach (var command in Seed())
        {
            Given(kernel, person, CommandPlan.Of(command));
        }

        return kernel;
    }

    private static IEnumerable<Command> Seed()
    {
        static Guid Id() => Guid.NewGuid();
        var domestic = PartyVatTreatment.Domestic;

        yield return new CreateCustomer(
            Id(), Customer, "Qzxjvk Wqzv", EstonianPostingGroups.Domestic, 14, "86420864", null, "Qzxwjq 9", domestic,
            "qzxjkv@qzxwq.zq", "8642-0975", "Qzxvjw Kqz", "97531", "Qzxkjw");
        yield return new CreateVendor(
            Id(), Vendor, "Qzxwvj Kqzj", EstonianPostingGroups.Domestic, 14, Address: "Qzxjqw 7", VatTreatment: domestic,
            Email: "qzxvqk@qzxwq.zq", Phone: "75319-864", ContactName: "Qzxqwv", PostalCode: "97532", City: "Qzxwkq");
        yield return new CreateContact(Id(), ContactCompany, ContactKind.Company, "Qzxqjk Vwz", RegistrationNumber: "31975-319", Address: "Qzxvkw 3");
        yield return new CreateContact(Id(), Contact, ContactKind.Person, "Qzxkvq Jwz", ContactCompany, "Qzxjwk", "qzxkwj@qzxwq.zq", "53197-531");
        yield return new PostSalesInvoice(Id(), Customer, Nov(1), [Sale(1m, 100m)]);
        yield return new PostSalesInvoice(Id(), Customer, Nov(3), [Sale(3m, 100m)]);
        yield return new PostSalesCreditMemo(Id(), "SI-1", Nov(21));
        yield return new RecordReceivedPayment(Id(), Customer, Nov(12), EstonianAccounts.Bank, 50m);
        yield return new PostPurchaseInvoice(Id(), Vendor, "A-100", Nov(4), Nov(4), [new PurchaseLine("Paper", 1m, 62m, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)]);
        yield return new PostPurchaseCreditMemo(Id(), "PI-1", Nov(5));
        var quote = Id();
        yield return new CreateSalesQuote(Id(), quote, Customer, Nov(5), Nov(30), [Sale(1m, 100m)]);
        yield return new IssueSalesQuote(Id(), quote);
    }

    private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
    {
        var result = kernel.Execute(context, plan);
        Assert.True(result.Committed && result.Succeeded, $"Test setup {ContractNameAttribute.Of(plan.Commands[0].GetType())} must commit; got " + KernelJson.Canonical(result.Errors));
    }
}
