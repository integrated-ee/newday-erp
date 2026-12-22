using System.Text.Json;
using System.Text.Json.Nodes;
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
/// docs/specs/slice-4/personal-data.md "Added for #752", PD96, PD97 and PD100 (decisions 13 and 14): the sentinel sweep that guards what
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

    /// <summary>The mark written as a literal: <c>\u0003</c>, <c>\x03</c>, <c>(char)3</c>, <c>(char)0x03</c>.</summary>
    [GeneratedRegex(@"\\u0003|\\x0*3(?![0-9a-fA-F])|\(char\)\s*(?:0x0*3|0*3)(?![0-9a-fA-FxX])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MarkLiteral();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    /// <summary>
    /// Categories with list indexes whose state holds personal data that the seed does not reach, each with the reason it is
    /// safe to leave out (decision 14).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> NotSeeded = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["bank.payment-file"] = "keys are the execution date and the file id, partitions the bank account code and status " +
            "(BankReads.PaymentFileEntries): no party member is read; seeding one needs the four-eyes vendor bank account flow",
    };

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
                    foreach (var hit in Hits(text))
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
                foreach (var sentinel in Letterless.Where(s => Unmarked(text).Contains(s, StringComparison.Ordinal)))
                {
                    found.Add($"journal text '{text}': '{sentinel}'");
                }
            }
        }

        foreach (var index in new[] { "sales.customer-list", "sales.invoice-list", "sales.invoice-draft-list", "sales.credit-memo-list", "purchasing.vendor-list", "purchasing.invoice-list", "crm.contact-list" })
        {
            Assert.Contains(index, indexes);
        }

        Assert.True(found.Count == 0, "Sealed sentinels in list indexes or journal texts:\n" + string.Join("\n", found));
    }

    [Fact]
    public void PD96_every_category_listing_a_state_with_personal_data_is_seeded_or_allowed_with_a_reason()
    {
        // [SCENARIO] PD96 (review M4): a module that starts listing a new state holding personal data joins the sweep.
        var kernel = Seeded();
        var catalog = kernel.Catalog;
        var required = catalog.ListIndexes.Values.Distinct(StringComparer.Ordinal)
            .Where(c => catalog.StateType(c) is { } type && PersonalDataInventory.Holds(type))
            .ToHashSet(StringComparer.Ordinal);
        var reached = kernel.Streams().Keys.Select(s => s.Category).ToHashSet(StringComparer.Ordinal);

        var missing = required.Where(c => !reached.Contains(c) && !NotSeeded.ContainsKey(c)).Order(StringComparer.Ordinal).ToArray();
        var stale = NotSeeded.Keys.Where(c => !required.Contains(c) || reached.Contains(c)).ToArray();
        Assert.True(missing.Length == 0, "Not seeded and not allowed: " + string.Join(", ", missing));
        Assert.True(stale.Length == 0, "Allowed but seeded or holding no personal data: " + string.Join(", ", stale));
        Assert.All(NotSeeded.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Fact]
    public async Task PD100_no_query_row_or_lookup_option_of_the_seeded_world_holds_a_control_character()
    {
        // [SCENARIO] PD100 (review M1): the key helpers write the mark, so they are for keys only; a row id, a date shown in
        // a lookup option's detail or a parsed key that used them would carry it to the screen and the API. Only the
        // separator, which Join-built row ids hold by design, is allowed.
        var kernel = Seeded();
        var scope = new ReadScope(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, kernel, kernel, kernel.Explainer());
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var read = 0;
        foreach (var query in kernel.Catalog.Queries)
        {
            QueryPage page;
            try
            {
                page = await query.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, 50), Ct);
            }
            catch (Exception e) when (e is QueryRefusedException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                continue; // a query that needs a filter
            }

            read++;
            foreach (var text in Strings(JsonSerializer.SerializeToNode(page.Rows, KernelJson.Options)).Where(HasControl))
            {
                found.Add($"query {query.Name}: '{Escaped(text)}'");
            }
        }

        foreach (var lookup in kernel.Catalog.Lookups)
        {
            IReadOnlyList<LookupOption> options;
            try
            {
                options = await lookup.SearchAsync(scope, new LookupRequest("", 50, new Dictionary<string, string>()), Ct);
            }
            catch (Exception e) when (e is QueryRefusedException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                continue;
            }

            read++;
            foreach (var text in options.SelectMany(o => new[] { o.Id, o.Label, o.Detail }).OfType<string>().Where(HasControl))
            {
                found.Add($"lookup {lookup.Entity}: '{Escaped(text)}'");
            }
        }

        Assert.True(read > 40, $"only {read} queries and lookups were read");
        Assert.True(found.Count == 0, "Control characters in rows or options:\n" + string.Join("\n", found));
    }

    [Fact]
    public void PD96_the_sweep_finds_a_sentinel_a_key_holds_whole_wrapped_in_a_number_or_by_four_characters()
    {
        // Negative control of Hits: a whole letterless sentinel padded like a number, a letterless sentinel passed through
        // ListKeys.Number (whose hyphen splits it into a prefix and padded digits), four characters of a lettered one, and
        // the same with a mark inside are found; the three-character prefix alone is not.
        Assert.NotEmpty(Hits("SI-\u00010000000000000097531"));
        Assert.NotEmpty(Hits(ListKeys.Join(ListKeys.Date(new DateOnly(2026, 11, 5)), ListKeys.Number("8642-0975"))));
        Assert.NotEmpty(Hits("2026-11-05\u0001QZXJ"));
        Assert.NotEmpty(Hits("QZX\u0003JVK"));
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
        // [SCENARIO] PD97, a lint and not a proof (a mark computed another way is not found): the mark is written by the key
        // helpers alone, so a marked run of digits is always theirs; the check that masks it and the catalog that refuses it
        // in a collation key may name it.
        var offenders = Directory.GetFiles(Path.Combine(Repo.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Readers.Any(r => f.Replace('\\', '/').EndsWith(r, StringComparison.Ordinal)))
            .Where(f => f.Replace('\\', '/').Contains("/obj/", StringComparison.Ordinal) is false && f.Replace('\\', '/').Contains("/bin/", StringComparison.Ordinal) is false)
            .Where(f =>
            {
                var source = File.ReadAllText(f);
                return MarkLiteral().IsMatch(source) || source.Contains('\u0003', StringComparison.Ordinal) || source.Contains("FixedMark", StringComparison.Ordinal);
            })
            .Select(f => Path.GetRelativePath(Repo.Root, f))
            .ToArray();

        Assert.True(offenders.Length == 0, "Sources outside ListKeys that write the fixed mark: " + string.Join(", ", offenders));
    }

    [Fact]
    public void PD97_only_ListIndexReads_calls_LookupPrefix()
    {
        // [SCENARIO] PD97 (implementation review minor 1), a lint: LookupPrefix ends in an open run, so it is for the lookup
        // prefix reads only; a key built from it could close that run around digits written after it.
        var offenders = Directory.GetFiles(Path.Combine(Repo.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Replace('\\', '/').EndsWith("src/NewDay.Kernel.Abstractions/ListIndexReads.cs", StringComparison.Ordinal))
            .Where(f => f.Replace('\\', '/').Contains("/obj/", StringComparison.Ordinal) is false && f.Replace('\\', '/').Contains("/bin/", StringComparison.Ordinal) is false)
            .Where(f => File.ReadAllText(f).Contains("LookupPrefix", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(Repo.Root, f))
            .ToArray();

        Assert.True(offenders.Length == 0, "Sources outside ListIndexReads that call LookupPrefix: " + string.Join(", ", offenders));
    }

    /// <summary>The text with GUIDs blanked and the marks deleted (review m3: deleted, not masked, so no piece is split).</summary>
    private static string Unmarked(string text) => Guid36().Replace(text, " ").Replace("\u0003", "", StringComparison.Ordinal);

    /// <summary>
    /// The sentinels a key or partition holds: a whole letterless one, in the text with the marks deleted or as
    /// <c>ListKeys.Number</c> writes it, or four characters with a letter of a lettered one, case ignored.
    /// </summary>
    private static IEnumerable<string> Hits(string text)
    {
        var raw = Guid36().Replace(text, " ");
        var unmarked = Unmarked(text);
        foreach (var sentinel in Letterless.Where(s => unmarked.Contains(s, StringComparison.Ordinal) || raw.Contains(ListKeys.Number(s), StringComparison.Ordinal)))
        {
            yield return sentinel;
        }

        foreach (var sentinel in Lettered)
        {
            for (var i = 0; i + 4 <= sentinel.Length; i++)
            {
                var piece = sentinel.Substring(i, 4);
                if (piece.Any(char.IsLetter) && unmarked.Contains(piece, StringComparison.OrdinalIgnoreCase))
                {
                    yield return $"{piece} of {sentinel}";
                    break;
                }
            }
        }
    }

    /// <summary>
    /// A C0 control character other than the separator (round 2 minor 5): row ids that join their parts with
    /// <c>ListKeys.Join</c> (InventoryReads.cs:806, 841, MethodChangeReads.cs:43) hold U+0001 by design and round-trip it as
    /// an opaque id; the mark, U+0002 and the rest never belong in a row or an option.
    /// </summary>
    private static bool HasControl(string text) => text.Any(c => c < '\u0020' && c != ListKeys.Separator);

    private static string Escaped(string text) => string.Concat(text.Select(c => c < '\u0020' ? $"\\u{(int)c:X4}" : c.ToString()));

    private static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => Strings(p.Value)),
        JsonArray a => a.SelectMany(Strings),
        JsonValue v when v.TryGetValue<string>(out var text) => [text],
        _ => [],
    };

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
        yield return new SaveSalesInvoiceDraft(Id(), Customer, [new SalesInvoiceDraftLine("Consulting", 2m, 100m)]); // sales-invoice-drafts.md DR60 (#350)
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
