namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/slice-2/payments.md §6 "The entry says what kind it is" (#277, ADR 0044) without a kernel: the form of
/// <see cref="JournalEntry.Kind"/> (decision 2, Y73), that <see cref="JournalEntry.Reverse"/> keeps it (decision 1, Y76),
/// and <see cref="JournalEntryBuilder.Kind"/>. No Docker.
/// </summary>
public sealed class JournalEntryKindUnitTests
{
    private static readonly Currency Eur = new("EUR", 2);

    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    /// <summary>Exactly 64 characters: <c>payments.</c> (9) and 55 letters.</summary>
    private static readonly string Kind64 = "payments." + new string('a', 55);

    /// <summary>65 characters: one more than allowed.</summary>
    private static readonly string Kind65 = "payments." + new string('a', 56);

    private static JournalLine[] Lines() =>
    [
        new JournalLine("1020", new Money(117.80m, Eur), Dimensions.None, Description: "PR-1"),
        new JournalLine("1200", new Money(-117.80m, Eur), Dimensions.None, SourceAmount: new Money(-124.00m, new Currency("USD", 2)), Description: "PR-1", Party: new PartyRef("customer", "c1")),
    ];

    private static JournalEntry Entry(string? kind, bool closing = false) => new(Nov20, Lines(), "PR-1", "Payment PR-1", closing, kind);

    // ---- Y73: the form ----------------------------------------------------------------------------------------------

    [Fact]
    public void Y73_an_entry_has_no_kind_unless_given_one()
    {
        // [SCENARIO] Decision 2: only null means "no kind"; an entry built as before has none.
        Assert.Null(new JournalEntry(Nov20, Lines(), "SI-1").Kind);
        Assert.Null(Entry(null).Kind);
    }

    public static TheoryData<string> WellFormed() => new()
    {
        "payments.payment",
        "payments.exchange-difference",
        "payments.write-off",
        "a.b",
        "a1.b-2.c3",
        "payments." + new string('a', 55),
    };

    [Theory]
    [MemberData(nameof(WellFormed))]
    public void Y73_a_well_formed_kind_is_accepted_and_kept_exactly(string kind)
    {
        // [SCENARIO] Y73: kind payments.payment and a kind of exactly 64 characters are accepted (two or more dot-separated
        // segments, each starting with a lowercase letter, then lowercase letters, digits or hyphens).
        var entry = Entry(kind);

        Assert.Equal(kind, entry.Kind);
        Assert.Equal(("PR-1", "Payment PR-1", Nov20), (entry.DocumentNo, entry.Description, entry.PostingDate));
        Assert.Equal([117.80m, -117.80m], entry.Lines.Select(l => l.Amount.Amount).ToArray());
    }

    [Fact]
    public void Y73_a_kind_of_exactly_64_characters_is_accepted_and_65_is_not()
    {
        Assert.Equal(64, Kind64.Length);
        Assert.Equal(65, Kind65.Length);
        Assert.Equal(Kind64, Entry(Kind64).Kind);
        Assert.ThrowsAny<ArgumentException>(() => Entry(Kind65));
    }

    public static TheoryData<string> Malformed() => new()
    {
        "Payments",            // upper case
        "payments",            // one segment
        "payments.",           // empty last segment
        "payments..payment",   // empty middle segment
        "payments.1payment",   // segment starts with a digit
        "payments.-payment",   // segment starts with a hyphen
        "",                    // empty: only null means no kind
        " ",                   // whitespace
        "payments." + new string('a', 56), // 65 characters
        "payments.Payment",    // upper case in a later segment
        ".payments.payment",   // empty first segment
        "payments.payment.",   // trailing dot
        "payments payment",    // a space
        " payments.payment",   // leading whitespace is not trimmed
        "payments.payment ",   // trailing whitespace is not trimmed
        "payments.payment\n",  // a regex '$' that matches before a final newline would let this through; the database CHECK does not
        "payments.päyment",    // [a-z] is ASCII only
        "payments_x.payment",  // underscore
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void Y73_a_malformed_kind_throws_ArgumentException_when_the_entry_is_built(string kind)
    {
        // [SCENARIO] Y73 / decision 2: Payments, payments, payments., payments..payment, payments.1payment,
        // payments.-payment, "", " " and 65 characters each throw ArgumentException (a bug in the posting rule), and so do
        // the other forms the pattern ^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$ refuses.
        Assert.ThrowsAny<ArgumentException>(() => Entry(kind));
    }

    [Fact]
    public void Y73_the_form_check_does_not_replace_the_balance_check()
    {
        // An unbalanced entry stays an UnbalancedEntryException whatever its kind.
        Assert.Throws<UnbalancedEntryException>(() => new JournalEntry(
            Nov20,
            [new JournalLine("1020", new Money(1m, Eur), Dimensions.None), new JournalLine("1200", new Money(-2m, Eur), Dimensions.None)],
            "PR-1",
            kind: "payments.payment"));
    }

    // ---- Y76 / decision 1: Reverse keeps the kind --------------------------------------------------------------------

    [Theory]
    [InlineData("payments.payment")]
    [InlineData("payments.exchange-difference")]
    [InlineData("payments.write-off")]
    public void Y76_a_reversal_keeps_the_kind_with_or_without_its_own_number_and_text(string kind)
    {
        // [SCENARIO] Decision 1 / Y76: Reverse keeps Kind, as it keeps Closing; a reversal is still that kind of entry.
        var entry = Entry(kind);

        var reversal = entry.Reverse(Nov20.AddDays(1));
        var renamed = entry.Reverse(Nov20.AddDays(1), "PR-1-R", "Other text");

        Assert.Equal(kind, reversal.Kind);
        Assert.Equal(kind, renamed.Kind);
        Assert.Equal([-117.80m, 117.80m], reversal.Lines.Select(l => l.Amount.Amount).ToArray());
        Assert.Equal(kind, reversal.Reverse(Nov20.AddDays(2)).Kind);
    }

    [Fact]
    public void Y76_the_reversal_of_an_entry_without_a_kind_has_none()
    {
        Assert.Null(Entry(null).Reverse(Nov20.AddDays(1)).Kind);
    }

    [Fact]
    public void Y76_reverse_keeps_kind_and_closing_together()
    {
        // The two marks are independent: each survives the reversal as it was.
        var both = Entry("test.closing-kind", closing: true).Reverse(Nov20.AddDays(1));
        var kindOnly = Entry("test.closing-kind").Reverse(Nov20.AddDays(1));

        Assert.Equal((true, "test.closing-kind"), (both.Closing, both.Kind));
        Assert.Equal((false, "test.closing-kind"), (kindOnly.Closing, kindOnly.Kind));
    }

    // ---- the builder -------------------------------------------------------------------------------------------------

    [Fact]
    public void The_builder_sets_the_kind()
    {
        // [SCENARIO] Decision 1: JournalEntryBuilder gets Kind(code).
        var entry = new JournalEntryBuilder(Nov20, Eur)
            .DocumentNo("PR-1")
            .Debit("1020", 117.80m)
            .Kind("payments.payment")
            .BalanceTo("1200", party: new PartyRef("customer", "c1"))
            .Build();

        Assert.Equal("payments.payment", entry.Kind);
        Assert.Equal([("1020", 117.80m), ("1200", -117.80m)], entry.Lines.Select(l => (l.Account, l.Amount.Amount)).ToArray());
        Assert.Null(new JournalEntryBuilder(Nov20, Eur).Debit("1020", 1m).BalanceTo("1200").Build().Kind);
    }

    [Theory]
    [MemberData(nameof(Malformed))]
    public void A_malformed_kind_given_to_the_builder_throws_ArgumentException_by_the_time_the_entry_is_built(string kind) =>
        Assert.ThrowsAny<ArgumentException>(() => new JournalEntryBuilder(Nov20, Eur).Debit("1020", 1m).Kind(kind).BalanceTo("1200").Build());
}
