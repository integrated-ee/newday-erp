using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/global-search.md (#122), GS3 and GS8: the sentinel sweep that guards what a search source declares. The
/// kernel's personal-data check skips the keys of terms declared not personal, so it cannot see a sealed member declared
/// open. Here every sealed member of every searchable state holds a text of its own, every shipped command that saves such
/// a state is committed, and after each one the <c>search.*</c> entries and the open terms are searched for those texts.
/// The sweep is also run over a source that declares wrongly, where it must fail. A second walk marks every
/// <c>[UntrustedText]</c> member and looks for the mark in the cards.
/// </summary>
public sealed partial class SearchSourceSentinelTests
{
    private const string UntrustedMark = "untrusted-mark-qzx";

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.CultureInvariant)]
    private static partial Regex Guid36();

    private static readonly CompanyId Company = DevelopmentCallerContext.Company;

    private static readonly Guid Customer = new("00000000-0000-4000-8000-0000001223a1");
    private static readonly Guid Vendor = new("00000000-0000-4000-8000-0000001223b1");

    private static readonly CommandContext Seed = new(DevelopmentCallerContext.Tenant, Company, new Actor("seed", ActorKind.System));

    /// <summary>One sweep serves every test: the kernel is only read after it.</summary>
    private static readonly Lazy<(InMemoryKernel Kernel, SortedSet<string> Found, SortedDictionary<string, int> Seen)> Swept = new(Sweep);

    // ==== GS3 =================================================================================================================

    [Fact]
    public void GS3_no_search_entry_and_no_open_term_of_a_shipped_source_holds_a_sealed_text_after_any_command()
    {
        // [SCENARIO] GS3.
        var (_, found, seen) = Swept.Value;

        Assert.True(found.Count == 0, "Sealed texts in search entries or open terms:\n" + string.Join("\n", found));
        Assert.All(seen, s => Assert.True(s.Value > 0, $"The sweep saw no entry of {s.Key}."));
        Assert.Contains("search.customer", seen.Keys);
        Assert.Contains("search.vendor", seen.Keys);
    }

    [Fact]
    public void GS3_the_sweep_reaches_every_searchable_state_every_sealed_member_and_every_command_that_saves_one()
    {
        // The guard of the guard: a new source, a new sealed member or a new party command joins the sweep or fails here.
        var (kernel, _, _) = Swept.Value;
        var catalog = kernel.Catalog;
        var streams = kernel.Streams();
        Assert.Contains("customer", catalog.Searches.Select(s => s.Entity));
        Assert.Contains("vendor", catalog.Searches.Select(s => s.Entity));
        foreach (var source in catalog.Searches)
        {
            var states = streams.Where(s => s.Key.Category == source.Category).Select(s => s.Value.State!).ToArray();
            Assert.True(states.Length > 0, $"The sweep seeds no record of the searchable type {source.Entity}.");
            foreach (var member in Properties(states[0].GetType()).Where(p => AttributeOf<PersonalDataAttribute>(states[0].GetType(), p) is not null))
            {
                Assert.True(states.Any(s => member.GetValue(s) is string { Length: >= 5 }), $"The sweep gives {source.Entity}.{member.Name} no text.");
            }
        }

        var seeded = Steps().Select(s => ContractNameAttribute.Of(s.Make(1).GetType())!).ToHashSet(StringComparer.Ordinal);
        var shipped = catalog.Commands.Values.Where(n => n.StartsWith("customer.", StringComparison.Ordinal) || n.StartsWith("vendor.", StringComparison.Ordinal)).ToArray();
        Assert.Contains("customer.create", shipped);
        Assert.Contains("vendor.create", shipped);
        Assert.All(shipped, n => Assert.Contains(n, seeded));
    }

    [Fact]
    public void GS3_a_shipped_source_declares_personal_terms_exactly_when_its_cards_return_them()
    {
        // The declaration drives the three-character read: without it a sealed name is not found, with it in vain every
        // search of the type reads up to the budget. customer and vendor have personal terms and must say so.
        var (kernel, _, _) = Swept.Value;
        var streams = kernel.Streams();
        var wrong = new List<string>();
        foreach (var source in kernel.Catalog.Searches)
        {
            var returned = streams
                .Where(s => s.Key.Category == source.Category)
                .Any(s => source.CardOf(s.Key, s.Value.State!)?.Terms.Any(t => t.Personal) == true);
            if (returned != source.PersonalTerms)
            {
                wrong.Add($"{source.Entity} declares {source.PersonalTerms}, its cards say {returned}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.All(new[] { "customer", "vendor" }, e => Assert.True(kernel.Catalog.Searches.Single(s => s.Entity == e).PersonalTerms, e));
    }

    // ==== GS8 =================================================================================================================

    [Fact]
    public void GS8_the_sweep_fails_over_a_source_that_declares_a_sealed_member_not_personal()
    {
        // [SCENARIO] GS8, its second half: the kernel accepts the commit (SearchScenarios), the sweep finds the declaration.
        var wrong = Toy(SearchToyModule.CardWithSealedTermDeclaredOpen);

        var entries = wrong.SelectMany(s => SealedInEntries(s.Catalog, s.Stream, s.State)).ToArray();
        var terms = wrong.SelectMany(s => SealedInOpenTerms(s.Catalog, s.Stream, s.State)).ToArray();

        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.Contains("ownerName", e, StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(terms);
        Assert.All(terms, t => Assert.Contains("ownerName", t, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GS8_the_sweep_passes_over_the_same_source_declared_right()
    {
        // The control: the same records, the owner's name declared personal. Its three-letter keys are allowed.
        var right = Toy(SearchToyModule.PartCard);

        Assert.Contains(right, s => s.Catalog.ListIndexEntries(s.Stream, s.State).Any(e => e.Index == "search.toy-part"));
        Assert.Empty(right.SelectMany(s => SealedInEntries(s.Catalog, s.Stream, s.State)));
        Assert.Empty(right.SelectMany(s => SealedInOpenTerms(s.Catalog, s.Stream, s.State)));
    }

    [Fact]
    public void GS3_the_sweep_finds_a_whole_letterless_text_and_ignores_case_and_marks()
    {
        // Negative control: a postal code in an open term is found whole; an owner Õzxjvk is found as OZXJ.
        static SearchCard? PostalCodeOpen(StreamId stream, SearchPart part) =>
            new(part.Code, null, [new(part.Code, SearchTermKind.Code), new(part.PostalCode ?? "", SearchTermKind.Code)]);

        var found = Toy(PostalCodeOpen).SelectMany(s => SealedInEntries(s.Catalog, s.Stream, s.State)).ToArray();

        Assert.NotEmpty(found);
        Assert.All(found, f => Assert.Contains("postalCode", f, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(SealedIn("x ozxjvk", "Õzxjvk"));
        Assert.Null(SealedIn("ozx jvk", "Õzxjvk"));
        Assert.NotNull(SealedIn("97531", "97531"));
        Assert.Null(SealedIn("9753", "97531"));
    }

    // ==== GS3: untrusted text =================================================================================================

    [Fact]
    public void GS3_no_card_of_a_shipped_source_reads_an_untrusted_member()
    {
        // [SCENARIO] GS3, the architecture half, as AR100 over lookups: every [UntrustedText] member of the state holds a
        // mark, and no title, detail or term of the card holds it.
        var (kernel, _, _) = Swept.Value;
        var cards = 0;
        var found = new List<string>();
        foreach (var (stream, snapshot) in kernel.Streams())
        {
            foreach (var source in kernel.Catalog.Searches.Where(s => s.Category == stream.Category))
            {
                cards++;
                found.AddRange(UntrustedReads(source, stream, snapshot.State!));
            }
        }

        Assert.True(cards >= 2, $"Only {cards} cards were built.");
        Assert.Empty(found);
    }

    private sealed record Note(string Code, [UntrustedText("a toy file")] string? Text, IReadOnlyList<NoteLine> Lines);

    private sealed record NoteLine([property: UntrustedText("a toy file")] string Remark);

    [Theory]
    [InlineData("title")]
    [InlineData("detail")]
    [InlineData("term")]
    [InlineData("nested")]
    [InlineData("none")]
    public void GS3_the_walk_finds_an_untrusted_member_wherever_the_card_shows_it(string where)
    {
        // Negative control of the walk, with an untrusted member that was empty and one in a line.
        var source = SearchDefinition.For<Note>("toy-note", "toy.note", 1, (_, n) => new SearchCard(
            where == "title" ? n.Text ?? "" : n.Code,
            where == "detail" ? n.Text : null,
            [new(n.Code, SearchTermKind.Code), new(where switch { "term" => n.Text ?? "", "nested" => n.Lines[0].Remark, _ => n.Code }, SearchTermKind.Name)]));

        var found = UntrustedReads(source, StreamId.For("toy.note", "n-1"), new Note("N-1", null, [new NoteLine("Paper")])).ToArray();

        Assert.Equal(where != "none", found.Length > 0);
    }

    // ==== the sweep ===========================================================================================================

    /// <summary>Commits every step and searches both parties' states after each; the entries seen are counted per index.</summary>
    private static (InMemoryKernel Kernel, SortedSet<string> Found, SortedDictionary<string, int> Seen) Sweep()
    {
        var kernel = new InMemoryKernel(global::NewDay.Server.Distribution.Modules().ToArray());
        Commit(kernel, Seed, EstonianDemoCompany.Plan(Company.Value, 2026));
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var source in kernel.Catalog.Searches)
        {
            seen["search." + source.Entity] = 0;
        }

        foreach (var step in Steps())
        {
            var command = step.Make(kernel.Streams().TryGetValue(step.Stream, out var before) ? VersionOf(before.State) : 0);
            Commit(kernel, step.Context, CommandPlan.Of(command));
            foreach (var (stream, snapshot) in kernel.Streams().Where(s => kernel.Catalog.Searches.Any(x => x.Category == s.Key.Category)))
            {
                foreach (var entry in kernel.Catalog.ListIndexEntries(stream, snapshot.State).Where(e => seen.ContainsKey(e.Index)))
                {
                    seen[entry.Index]++;
                }

                foreach (var hit in SealedInEntries(kernel.Catalog, stream, snapshot.State!).Concat(SealedInOpenTerms(kernel.Catalog, stream, snapshot.State!)))
                {
                    found.Add($"after {ContractNameAttribute.Of(command.GetType())}: {hit}");
                }
            }
        }

        return (kernel, found, seen);
    }

    private static long VersionOf(object? state) => state switch
    {
        CustomerState c => c.Version,
        VendorState v => v.Version,
        _ => 0,
    };

    private static void Commit(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
    {
        var result = kernel.Execute(context, plan);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(plan.Commands[0].GetType())} must commit; got " + KernelJson.Canonical(result.Errors));
    }

    /// <summary>One command of the sweep; it is given the party's version before it.</summary>
    private sealed record Step(StreamId Stream, CommandContext Context, Func<long, Command> Make);

    /// <summary>
    /// Every command that saves a customer or a vendor, each value of a sealed member a text of its own: names, addresses,
    /// contact people, cities and e-mails with rare letters; registration numbers, postal codes and phones without letters.
    /// </summary>
    private static IEnumerable<Step> Steps()
    {
        static Guid Id() => Guid.NewGuid();
        static Optional<string?> Given(string text) => new(text);
        var now = DateTimeOffset.UtcNow;
        CommandContext Person(string id) => Seed with { Actor = new Actor(id, ActorKind.Person), SignedInAt = now, Provenance = new Provenance(TestContexts.Reason) };
        var person = Person("person-1");
        var second = Person("person-2");
        var third = Person("person-3");
        var agent = person with { Actor = new Actor("agent-1", ActorKind.Agent), OnBehalfOf = person.Actor, SignedInAt = null };
        var customer = SalesStreams.Customer(Company, Customer);
        var vendor = PurchaseStreams.Vendor(Company, Vendor);
        IReadOnlyList<VendorBankAccount> accounts = [new("EE382200221020145685")];

        yield return new(customer, person, _ => new CreateCustomer(
            Id(), Customer, "Qzõjvk Wqzv", EstonianPostingGroups.Domestic, 14, "86420864", "EE975310864", "Qzxwjq 9", PartyVatTreatment.Domestic,
            "qzxjkv@qzxwq.zq", "8642-0975", "Qzxvjw Kqz", "97531", "Qzxkjw", NaturalPerson: true, Street2: "Wqjzxk 4", Region: "Xkqwjz Vqx"));
        yield return new(customer, person, v => new UpdateCustomer(
            Id(), Customer, "Zqvkõj Xwqz", RegistrationNumber: Given("75309753"), VatNumber: Given("EE964208642"), Address: Given("Zqwjkx 7"), ExpectedVersion: v,
            Email: Given("zqvwjx@zqkjx.zq"), Phone: Given("7531-9642"), ContactName: Given("Zqjxwv Vkq"), PostalCode: Given("86429"), City: Given("Zqkxvw"),
            Street2: Given("Jwxkqv 6"), Region: Given("Vkjqxw Zjw")));
        yield return new(customer, person, v => new RestoreCustomerVersion(Id(), Customer, 1, v));
        yield return new(customer, agent, v => new ProposeCustomerVatTreatment(Id(), Customer, PartyVatTreatment.NonEu, v));
        yield return new(customer, person, v => new AcceptCustomerVatTreatment(Id(), Customer, v));
        yield return new(customer, agent, v => new ProposeCustomerVatTreatment(Id(), Customer, PartyVatTreatment.Domestic, v));
        yield return new(customer, person, v => new RejectCustomerVatTreatment(Id(), Customer, v));

        yield return new(vendor, person, _ => new CreateVendor(
            Id(), Vendor, "Qzxwvj Kqzõ", EstonianPostingGroups.Domestic, 14, "64208531", "EE953186420", "Qzxjqw 7", VatTreatment: PartyVatTreatment.Domestic,
            Email: "qzxvqk@qzxwq.zq", Phone: "75319-864", ContactName: "Qzxqwv", PostalCode: "97532", City: "Qzxwkq", NaturalPerson: true));
        yield return new(vendor, person, v => new UpdateVendor(
            Id(), Vendor, "Zqxvkj Wõqz", RegistrationNumber: Given("53197531"), VatNumber: Given("EE942086421"), Address: Given("Zqjvwk 3"), ExpectedVersion: v,
            Email: Given("zqkvjw@zqwvx.zq"), Phone: Given("8643-1975"), ContactName: Given("Zqwkvj"), PostalCode: Given("75318"), City: Given("Zqvjkw")));
        yield return new(vendor, person, v => new RestoreVendorVersion(Id(), Vendor, 1, v));
        yield return new(vendor, agent, v => new ProposeVendorVatTreatment(Id(), Vendor, PartyVatTreatment.NonEu, v));
        yield return new(vendor, person, v => new AcceptVendorVatTreatment(Id(), Vendor, v));
        yield return new(vendor, agent, v => new ProposeVendorVatTreatment(Id(), Vendor, PartyVatTreatment.Domestic, v));
        yield return new(vendor, person, v => new RejectVendorVatTreatment(Id(), Vendor, v));

        // The bank account change: once rejected, once confirmed by a third person after the second called the number.
        yield return new(vendor, person, v => new RequestVendorBankAccountChange(Id(), Vendor, accounts, v));
        yield return new(vendor, person, v => new RejectVendorBankAccountChange(Id(), Vendor, v));
        yield return new(vendor, person, v => new RequestVendorBankAccountChange(Id(), Vendor, accounts, v));
        yield return new(vendor, second, _ => new SetVendorCallbackPhone(Id(), Vendor, "+372 5555 0101"));
        yield return new(vendor, second, v => new RecordVendorBankAccountCallback(Id(), Vendor, v, "+37255550101", now, CallbackOutcome.Confirmed));
        yield return new(vendor, third, v => new ConfirmVendorBankAccountChange(Id(), Vendor, v));
    }

    /// <summary>Toy parts with owners and postal codes on a kernel with one version of the toy source.</summary>
    private static List<(ModuleCatalog Catalog, StreamId Stream, object State)> Toy(Func<StreamId, SearchPart, SearchCard?> card)
    {
        var kernel = new InMemoryKernel(new SearchToyModule(card: card));
        Commit(kernel, Seed, CommandPlan.Of(new SaveSearchParts(Guid.NewGuid(),
        [
            new(new Guid("00000000-0000-4000-8000-000000122e01"), "P-1", "Puit plank", "Mari Maasikas", "97531"),
            new(new Guid("00000000-0000-4000-8000-000000122e02"), "P-2", "Kala kast", "Qzõjvk Wqzv", "86429"),
        ])));
        return [.. kernel.Streams().Where(s => s.Key.Category == SearchToyModule.PartCategory).Select(s => (kernel.Catalog, s.Key, s.Value.State!))];
    }

    // ==== what the sweep looks for ============================================================================================

    /// <summary>The sealed texts of a state that its <c>search.*</c> entries hold, GUIDs of the partitions and keys blanked.</summary>
    private static IEnumerable<string> SealedInEntries(ModuleCatalog catalog, StreamId stream, object state)
    {
        var texts = PersonalDataInventory.Texts(state);
        foreach (var entry in catalog.ListIndexEntries(stream, state).Where(e => e.Index.StartsWith("search.", StringComparison.Ordinal)))
        {
            foreach (var text in texts)
            {
                if (SealedIn(entry.SortKey, text.Value) is { } hit)
                {
                    yield return $"{entry.Index} key '{Readable(entry.SortKey)}' holds '{hit}' of {text.Path}";
                }

                if (SealedIn(entry.Partition, text.Value) is { } inPartition)
                {
                    yield return $"{entry.Index} partition '{entry.Partition}' holds '{inPartition}' of {text.Path}";
                }
            }
        }
    }

    /// <summary>The sealed texts of a state that a term declared not personal holds.</summary>
    private static IEnumerable<string> SealedInOpenTerms(ModuleCatalog catalog, StreamId stream, object state)
    {
        var texts = PersonalDataInventory.Texts(state);
        foreach (var source in catalog.Searches.Where(s => s.Category == stream.Category))
        {
            foreach (var term in source.CardOf(stream, state)?.Terms.Where(t => !t.Personal) ?? [])
            {
                foreach (var text in texts)
                {
                    if (SealedIn(term.Text, text.Value) is { } hit)
                    {
                        yield return $"{source.Entity}'s open term '{term.Text}' holds '{hit}' of {text.Path}";
                    }
                }
            }
        }
    }

    /// <summary>
    /// The part of a sealed text a key or term holds, compared folded: four consecutive characters of a text with letters, or
    /// a whole text without; null when it holds neither.
    /// </summary>
    private static string? SealedIn(string held, string sealedText)
    {
        var open = string.Concat(Guid36().Replace(held, " ").Where(c => c != '\u0003').Select(c => char.IsControl(c) || c == '|' ? ' ' : c));
        var folded = ListKeys.SearchFold(open);
        var runes = ListKeys.SearchFold(sealedText).EnumerateRunes().Select(r => r.ToString()).ToArray();
        if (!sealedText.Any(char.IsLetter))
        {
            var whole = string.Concat(runes);
            return whole.Length > 0 && folded.Contains(whole, StringComparison.Ordinal) ? whole : null;
        }

        for (var i = 0; i + 4 <= runes.Length; i++)
        {
            var piece = string.Concat(runes[i..(i + 4)]);
            if (folded.Contains(piece, StringComparison.Ordinal))
            {
                return piece;
            }
        }

        return null;
    }

    private static string Readable(string key) => string.Concat(key.Select(c => char.IsControl(c) ? '·' : c));

    // ==== untrusted members ===================================================================================================

    /// <summary>The places of a card that show an <c>[UntrustedText]</c> member of the state.</summary>
    private static IEnumerable<string> UntrustedReads(SearchDefinition source, StreamId stream, object state)
    {
        var type = state.GetType();
        var node = JsonSerializer.SerializeToNode(state, type, KernelJson.Options);
        MarkUntrusted(node, type);
        if (source.CardOf(stream, node.Deserialize(type, KernelJson.Options)!) is not { } card)
        {
            yield break;
        }

        foreach (var (where, text) in card.Terms.Select(t => ("term", t.Text)).Prepend(("detail", card.Detail ?? "")).Prepend(("title", card.Title)))
        {
            if (text.Contains(UntrustedMark, StringComparison.OrdinalIgnoreCase))
            {
                yield return $"{source.Entity}: the {where} reads an untrusted member";
            }
        }
    }

    private static void MarkUntrusted(JsonNode? node, Type type)
    {
        if (node is JsonArray array)
        {
            var element = type.IsArray
                ? type.GetElementType()
                : type.GetInterfaces().Append(type).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
            foreach (var item in array.Where(_ => element is not null))
            {
                MarkUntrusted(item, element!);
            }

            return;
        }

        if (node is not JsonObject o || typeof(IDictionary).IsAssignableFrom(type))
        {
            return;
        }

        foreach (var property in Properties(type))
        {
            var name = KernelJson.Options.PropertyNamingPolicy?.ConvertName(property.Name) ?? property.Name;
            if (property.PropertyType == typeof(string) && AttributeOf<UntrustedTextAttribute>(type, property) is not null)
            {
                o[name] = UntrustedMark;
            }
            else if (o[name] is { } value)
            {
                MarkUntrusted(value, Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType);
            }
        }
    }

    private static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0);

    /// <summary>The attribute on the property or on the primary-constructor parameter of the same name.</summary>
    private static T? AttributeOf<T>(Type type, PropertyInfo property)
        where T : Attribute =>
        property.GetCustomAttribute<T>(inherit: false)
        ?? type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .SelectMany(c => c.GetParameters())
            .FirstOrDefault(p => p.Name == property.Name && p.ParameterType == property.PropertyType && p.IsDefined(typeof(T), inherit: false))
            ?.GetCustomAttribute<T>(inherit: false);
}
