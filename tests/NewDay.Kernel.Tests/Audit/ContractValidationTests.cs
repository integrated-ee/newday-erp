using System.Text.Json;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// The value contracts explain depends on: party and source references are well-formed however they
/// are made (constructor, with-expression, JSON), explain requests read from JSON written by any client,
/// and a stored command can be read back by its contract name.
/// </summary>
public sealed class ContractValidationTests
{
    [Theory]
    [InlineData("Customer")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("1st")]
    [InlineData("-customer")]
    [InlineData("cust omer")]
    [InlineData("customer.x")]
    [InlineData("customer_x")]
    public void A_party_kind_must_be_lowercase_letters_digits_and_hyphens(string kind)
    {
        // Balances are totalled by party; "Customer" and "customer" must never be two parties.
        Assert.ThrowsAny<ArgumentException>(() => new PartyRef(kind, "C"));
        Assert.ThrowsAny<ArgumentException>(() => new PartyRef("customer", "C") with { Kind = kind });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_party_needs_an_id(string id)
    {
        Assert.ThrowsAny<ArgumentException>(() => new PartyRef("customer", id));
        Assert.ThrowsAny<ArgumentException>(() => new PartyRef("customer", "C") with { Id = id });
    }

    [Fact]
    public void Null_party_kind_or_id_is_refused()
    {
        Assert.ThrowsAny<ArgumentException>(() => new PartyRef(null!, "C"));
        Assert.ThrowsAny<ArgumentException>(() => new PartyRef("customer", null!));
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("e-invoice")]
    [InlineData("vendor2")]
    public void A_well_formed_party_keeps_its_parts_and_compares_by_value(string kind)
    {
        var party = new PartyRef(Kind: kind, Id: "C-1");

        Assert.Equal(kind, party.Kind);
        Assert.Equal("C-1", party.Id);
        Assert.Equal(new PartyRef(kind, "C-1"), party);
        Assert.NotEqual(new PartyRef(kind, "C-2"), party);
        Assert.Equal(kind + ":C-1", party.ToString());
        Assert.Equal(party, JsonSerializer.Deserialize<PartyRef>(JsonSerializer.Serialize(party, KernelJson.Options), KernelJson.Options));
    }

    [Theory]
    [InlineData("Email")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("9file")]
    [InlineData("e invoice")]
    public void A_source_kind_must_be_lowercase_letters_digits_and_hyphens(string kind)
    {
        Assert.ThrowsAny<ArgumentException>(() => new SourceReference(kind, "msg-1"));
        Assert.ThrowsAny<ArgumentException>(() => new SourceReference("email", "msg-1") with { Kind = kind });
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_source_needs_an_id(string id)
    {
        Assert.ThrowsAny<ArgumentException>(() => new SourceReference("email", id));
        Assert.ThrowsAny<ArgumentException>(() => new SourceReference("email", "msg-1") with { Id = id });
    }

    [Fact]
    public void A_well_formed_source_keeps_its_parts_and_round_trips_through_json()
    {
        var source = new SourceReference(Kind: "e-invoice", Id: "blobs/ab/cd", ContentHash: "sha256:abcd", Label: "invoice.xml");

        Assert.Equal("e-invoice", source.Kind);
        Assert.Equal("blobs/ab/cd", source.Id);
        Assert.Equal("sha256:abcd", source.ContentHash);
        Assert.Equal("invoice.xml", source.Label);
        Assert.Equal(source with { Label = null }, new SourceReference("e-invoice", "blobs/ab/cd", "sha256:abcd"));
        Assert.Equal(source, JsonSerializer.Deserialize<SourceReference>(JsonSerializer.Serialize(source, KernelJson.Options), KernelJson.Options));
    }

    [Fact]
    public void The_kind_discriminator_may_come_after_the_other_members()
    {
        // Clients (and LLM-written tool calls) do not order JSON members.
        var read = (string json) => JsonSerializer.Deserialize<ExplainRequest>(json, KernelJson.Options);

        Assert.Equal(new ExplainRequest(new DocumentTarget("SC-1")), read("""{"target":{"documentNo":"SC-1","kind":"document"}}"""));
        Assert.Equal(new ExplainRequest(new EntryTarget(9), 3), read("""{"maxEntries":3,"target":{"sequence":9,"kind":"entry"}}"""));
        Assert.Equal(new ExplainRequest(new JournalLineTarget(9, 1)), read("""{"target":{"sequence":9,"line":1,"kind":"line"}}"""));
        Assert.Equal(
            new ExplainRequest(new BalanceTarget("1200", new PartyRef("customer", "C")), 50, 120, IncludeFreeText: true),
            read("""{"target":{"account":"1200","party":{"kind":"customer","id":"C"},"kind":"balance"},"maxEntries":50,"after":120,"includeFreeText":true}"""));
    }

    [Fact]
    public void Paging_and_free_text_options_default_to_first_page_without_free_text_and_round_trip()
    {
        var plain = JsonSerializer.Deserialize<ExplainRequest>("""{"target":{"kind":"document","documentNo":"SI-1"}}""", KernelJson.Options);
        var full = new ExplainRequest(new BalanceTarget("1200"), 10, After: 42, IncludeFreeText: true);

        Assert.NotNull(plain);
        Assert.Null(plain.After);
        Assert.False(plain.IncludeFreeText);
        Assert.Equal(200, plain.MaxEntries);
        Assert.Equal(full, JsonSerializer.Deserialize<ExplainRequest>(JsonSerializer.Serialize(full, KernelJson.Options), KernelJson.Options));
        Assert.False(new HistoryRequest(StreamId.For("sales.customer", "C")).IncludeFreeText);
    }

    [Fact]
    public void A_command_type_is_found_by_its_contract_name_and_nothing_else_is()
    {
        var catalog = ModuleCatalog.Build([new SalesTestModule(), new TaxTestModule(), new CrmTestModule()]);

        Assert.Equal(typeof(PostInvoice), catalog.CommandType("sales.post-invoice"));
        Assert.Equal(typeof(OpenContactLog), catalog.CommandType("crm.open-contact-log"));
        Assert.Null(catalog.CommandType("sales.invoice-posted")); // an event, not a command
        Assert.Null(catalog.CommandType("sales.unknown"));
        Assert.Null(catalog.CommandType("Sales.Post-Invoice"));
    }
}
