using CsCheck;
using NewDay.Kernel;
using static NewDay.Modules.Banking.Tests.BankPartsTestData;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// The split helper of the #787 erratum of docs/specs/slice-3/bank.md (decision 28, "The split helper"):
/// <see cref="BankStatementParts.Split"/> is pure; it refuses a statement that fails a stateless check of the import as a
/// whole, and otherwise splits it into ordinary statements of at most 500 lines that balance one after the other.
/// B111, B112 and the split's invariants over random statements.
/// </summary>
public sealed class BankStatementPartsTests
{
    private static (string Code, string? Field) Pair(TypedError error) => (error.Code, error.Field);

    [Fact]
    public void The_cap_is_500_lines_and_the_error_code_is_bank_statement_too_many_lines()
    {
        Assert.Equal(500, BankStatementParts.MaxLines);
        Assert.Equal("bank-statement.too-many-lines", BankErrors.StatementTooManyLines);
    }

    // ---- B111 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void B111_BIG_splits_into_ten_parts_of_500_lines_that_balance_one_after_the_other()
    {
        // [SCENARIO] B111
        var big = Big();

        var split = BankStatementParts.Split(big, 2);

        Assert.True(split.Succeeded, Json(split.Errors));
        Assert.Empty(split.Errors);
        Assert.Equal(Enumerable.Range(1, 10).Select(j => $"LHV-BIG-1~{j}"), split.Parts.Select(p => p.StatementId));
        for (var j = 1; j <= 10; j++)
        {
            var part = split.Parts[j - 1];
            Assert.Equal((LhvIban, Eur), (part.Iban, part.Currency));
            Assert.Equal(500, part.Lines.Count);

            // Lines 500(j − 1) + 1 to 500j of the file, in file order (each line keeps its own bank reference R{i}).
            Assert.Equal(Enumerable.Range((500 * (j - 1)) + 1, 500).Select(i => $"R{i}"), part.Lines.Select(l => l.BankReference));
            Assert.Equal(Json(big.Lines.Skip(500 * (j - 1)).Take(500).ToArray()), Json(part.Lines.ToArray()));

            Assert.Equal(250.00m, part.Lines.Where(l => l.Amount > 0).Sum(l => l.Amount));
            Assert.Equal(125.00m, -part.Lines.Where(l => l.Amount < 0).Sum(l => l.Amount));
            Assert.Equal(125.00m * (j - 1), part.OpeningBalance);
            Assert.Equal(125.00m * j, part.ClosingBalance);

            // Every part covers 1–30 Nov: its lines include both days.
            Assert.Equal((Nov1, Nov30), (part.FromDate, part.ToDate));
            Assert.Contains(part.Lines, l => l.BookingDate == Nov1);
            Assert.Contains(part.Lines, l => l.BookingDate == Nov30);
        }

        Assert.Equal(1250.00m, split.Parts[^1].ClosingBalance);
        Assert.Equal(Same(ExpectedParts(big)), Same(split.Parts));
    }

    [Fact]
    public void B111_splitting_again_gives_equal_parts()
    {
        var first = BankStatementParts.Split(Big(), 2);
        var again = BankStatementParts.Split(Big(), 2);

        Assert.Equal(10, first.Parts.Count);
        Assert.Equal(Same(first.Parts), Same(again.Parts));
        Assert.Equal(first.Parts.Select(BankStatementHash.Of), again.Parts.Select(BankStatementHash.Of));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(499)]
    [InlineData(500)]
    public void B111_a_statement_of_at_most_500_lines_gives_one_part_equal_to_itself(int lines)
    {
        var statement = Big("LHV-SMALL", lines);

        var split = BankStatementParts.Split(statement, 2);

        Assert.Empty(split.Errors);
        var only = Assert.Single(split.Parts);
        Assert.Equal("LHV-SMALL", only.StatementId);
        Assert.Equal(Same(statement), Same(only));
        Assert.Equal(BankStatementHash.Of(statement), BankStatementHash.Of(only));
    }

    [Fact]
    public void B111_an_empty_statement_gives_one_part_equal_to_itself()
    {
        var empty = new BankStatementData(LhvIban, "LHV-EMPTY", Nov1, Nov30, Eur, 10.00m, 10.00m, []);

        var only = Assert.Single(BankStatementParts.Split(empty, 2).Parts);

        Assert.Equal(Same(empty), Same(only));
    }

    [Fact]
    public void B111_501_lines_give_a_part_of_500_and_a_last_part_of_1_line_that_ends_on_the_files_to_date()
    {
        // The boundary: k = ⌈501 / 500⌉ = 2. Line 501 is booked 1 Nov + (501 mod 30) = 22 Nov; the last part still ends on 30 Nov
        // (the file's to date) and starts on its own line's date.
        var statement = Big("LHV-501", 501);

        var split = BankStatementParts.Split(statement, 2);

        Assert.Equal(["LHV-501~1", "LHV-501~2"], split.Parts.Select(p => p.StatementId));
        Assert.Equal((500, 1), (split.Parts[0].Lines.Count, split.Parts[1].Lines.Count));
        Assert.Equal((Nov1, Nov30), (split.Parts[0].FromDate, split.Parts[0].ToDate));
        Assert.Equal((new DateOnly(2026, 11, 22), Nov30), (split.Parts[1].FromDate, split.Parts[1].ToDate));
        Assert.Equal(split.Parts[0].ClosingBalance, split.Parts[1].OpeningBalance);
        Assert.Equal(statement.ClosingBalance, split.Parts[1].ClosingBalance);
        Assert.Equal(Same(ExpectedParts(statement)), Same(split.Parts));
    }

    [Fact]
    public void B111_inner_part_boundaries_are_the_parts_own_earliest_and_latest_booking_dates()
    {
        // 1,200 lines in date order over 1 Nov – 15 Dec (statement 1 Nov – 31 Dec): part 1 starts on the file's 1 Nov and ends
        // on its latest line; part 2 runs from its earliest to its latest line; part 3 ends on the file's 31 Dec.
        var dec31 = new DateOnly(2026, 12, 31);
        var lines = Enumerable.Range(1, 1200).Select(i => new BankStatementLine(Nov1.AddDays((i - 1) / 27), 1.00m, null, $"D{i}")).ToArray();
        var statement = Data("LHV-DATES", Nov1, dec31, 0m, lines);

        var split = BankStatementParts.Split(statement, 2);

        Assert.Equal(3, split.Parts.Count);
        Assert.Equal((Nov1, lines[499].BookingDate), (split.Parts[0].FromDate, split.Parts[0].ToDate));
        Assert.Equal((lines[500].BookingDate, lines[999].BookingDate), (split.Parts[1].FromDate, split.Parts[1].ToDate));
        Assert.Equal((lines[1000].BookingDate, dec31), (split.Parts[2].FromDate, split.Parts[2].ToDate));
        Assert.Equal(Same(ExpectedParts(statement)), Same(split.Parts));
    }

    [Fact]
    public void B111_part_numbers_have_no_padding()
    {
        // 5,000 lines are 10 parts: ~1 … ~10, never ~01.
        var ids = BankStatementParts.Split(Big(), 2).Parts.Select(p => p.StatementId).ToArray();

        Assert.Equal("LHV-BIG-1~1", ids[0]);
        Assert.Equal("LHV-BIG-1~9", ids[8]);
        Assert.Equal("LHV-BIG-1~10", ids[9]);
    }

    // ---- B112 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void B112_BIG_with_the_closing_1250_01_is_refused_unbalanced_naming_the_computed_1250_00_and_no_part_is_formed()
    {
        // [SCENARIO] B112
        var split = BankStatementParts.Split(Big(closing: 1250.01m), 2);

        Assert.False(split.Succeeded);
        Assert.Empty(split.Parts);
        var error = Assert.Single(split.Errors);
        Assert.Equal((BankErrors.StatementUnbalanced, "closingBalance"), (error.Code, error.Field));
        Assert.Contains("1250.00", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void B112_BIG_with_line_4500_booked_1_Dec_is_refused_on_the_whole_statements_line_index()
    {
        var split = BankStatementParts.Split(Big(change: (i, l) => i == 4500 ? l with { BookingDate = Dec1 } : l), 2);

        Assert.Empty(split.Parts);
        var error = Assert.Single(split.Errors);
        Assert.Equal((BankErrors.StatementLineOutsidePeriod, "lines[4499].bookingDate"), (error.Code, error.Field));
    }

    [Fact]
    public void B112_BIG_with_line_3000_of_0_001_is_refused_amount_invalid_and_not_unbalanced()
    {
        // The closing stays BIG's 1,250.00, so the statement no longer balances either; unbalanced is checked only when the
        // other checks pass, as in the import.
        var split = BankStatementParts.Split(Big(change: (i, l) => i == 3000 ? l with { Amount = 0.001m } : l), 2);

        Assert.Empty(split.Parts);
        var error = Assert.Single(split.Errors);
        Assert.Equal((BankErrors.StatementAmountInvalid, "lines[2999].amount"), (error.Code, error.Field));
    }

    [Fact]
    public void B112_a_blank_id_and_dates_the_wrong_way_round_are_refused_as_the_import_refuses_them()
    {
        var blank = BankStatementParts.Split(Big(" "), 2);
        Assert.Empty(blank.Parts);
        Assert.Contains(blank.Errors, e => (e.Code, e.Field) == (BankErrors.StatementIdRequired, "statementId"));

        var dates = BankStatementParts.Split(Big() with { FromDate = Nov30, ToDate = Nov1 }, 2);
        Assert.Empty(dates.Parts);
        Assert.Contains(dates.Errors, e => (e.Code, e.Field) == (BankErrors.StatementDatesInvalid, "toDate"));
    }

    [Fact]
    public void B112_the_helper_judges_amounts_by_the_decimals_it_is_given()
    {
        // A currency of 3 decimals takes 0.001: then the split goes on and the only problem left is the balance.
        var big = Big(change: (i, l) => i == 3000 ? l with { Amount = 1.001m } : l, closing: 1250.001m);

        var three = BankStatementParts.Split(big, 3);
        var two = BankStatementParts.Split(big, 2);

        Assert.Empty(three.Errors);
        Assert.Equal(10, three.Parts.Count);
        Assert.Equal(1250.001m, three.Parts[^1].ClosingBalance);
        Assert.Equal((BankErrors.StatementAmountInvalid, "lines[2999].amount"), Pair(Assert.Single(two.Errors)));
    }

    [Fact]
    public void B112_a_statement_within_the_cap_is_checked_the_same_way()
    {
        var split = BankStatementParts.Split(Big("LHV-SMALL", 10, closing: 99m), 2);

        Assert.Empty(split.Parts);
        Assert.Equal((BankErrors.StatementUnbalanced, "closingBalance"), Pair(Assert.Single(split.Errors)));
    }

    // ---- invariants ----------------------------------------------------------------------------------------------------

    private sealed record Shape(int Lines, decimal Opening, int Seed);

    private static readonly Gen<Shape> Shapes = Gen.Select(Gen.Int[0, 2300], Gen.Int[-50_000, 50_000], Gen.Int, (n, opening, seed) => new Shape(n, opening / 100m, seed));

    /// <summary>A random statement of <paramref name="shape"/>: amounts of 2 decimals, never zero; dates inside 1 Nov – 31 Dec in any order.</summary>
    private static BankStatementData RandomStatement(Shape shape)
    {
        var random = new Random(shape.Seed);
        var lines = Enumerable.Range(1, shape.Lines)
            .Select(i =>
            {
                var cents = random.Next(1, 100_000) * (random.Next(2) == 0 ? -1 : 1);
                return new BankStatementLine(Nov1.AddDays(random.Next(0, 61)), cents / 100m, null, $"P{shape.Seed}-{i}");
            })
            .ToArray();
        return Data($"LHV-P{shape.Seed}", Nov1, new DateOnly(2026, 12, 31), shape.Opening, lines);
    }

    [Fact]
    public void Every_balanced_statement_splits_by_the_rule_into_parts_that_each_balance_and_together_are_the_statement()
    {
        // Property: for any statement that passes the stateless checks, the parts are the oracle's; the lines of the parts in
        // order are the file's lines; no part has more than 500 lines; each part balances (opening + lines = closing) and
        // opens at the previous part's closing; the first opens at the file's opening and the last closes at its closing;
        // every line lies inside its part's period; the split is deterministic.
        Shapes.Sample(
            shape =>
            {
                var statement = RandomStatement(shape);

                var split = BankStatementParts.Split(statement, 2);

                Assert.Empty(split.Errors);
                Assert.Equal(Same(ExpectedParts(statement)), Same(split.Parts));
                Assert.Equal(Json(statement.Lines.ToArray()), Json(split.Parts.SelectMany(p => p.Lines).ToArray()));
                Assert.Equal(Math.Max(1, (statement.Lines.Count + 499) / 500), split.Parts.Count);
                Assert.All(split.Parts, p => Assert.InRange(p.Lines.Count, 0, 500));
                Assert.All(split.Parts, p => Assert.Equal(p.OpeningBalance + p.Lines.Sum(l => l.Amount), p.ClosingBalance));
                Assert.All(split.Parts, p => Assert.All(p.Lines, l => Assert.InRange(l.BookingDate, p.FromDate, p.ToDate)));
                Assert.Equal(statement.OpeningBalance, split.Parts[0].OpeningBalance);
                Assert.Equal(statement.ClosingBalance, split.Parts[^1].ClosingBalance);
                Assert.Equal(statement.FromDate, split.Parts[0].FromDate);
                Assert.Equal(statement.ToDate, split.Parts[^1].ToDate);
                for (var j = 1; j < split.Parts.Count; j++)
                {
                    Assert.Equal(split.Parts[j - 1].ClosingBalance, split.Parts[j].OpeningBalance);
                }

                Assert.Equal(Same(split.Parts), Same(BankStatementParts.Split(statement, 2).Parts));
            },
            iter: 60,
            threads: 1);
    }

    [Fact]
    public void Every_unbalanced_statement_is_refused_whole_and_forms_no_part()
    {
        // Property: a statement whose closing is off by any amount is refused unbalanced on closingBalance, whatever its length.
        Gen.Select(Shapes, Gen.Int[1, 10_000], Gen.Bool, (shape, cents, up) => (shape, off: (up ? cents : -cents) / 100m)).Sample(
            c =>
            {
                var statement = RandomStatement(c.shape);
                var wrong = statement with { ClosingBalance = statement.ClosingBalance + c.off };

                var split = BankStatementParts.Split(wrong, 2);

                Assert.Empty(split.Parts);
                Assert.Equal((BankErrors.StatementUnbalanced, "closingBalance"), Pair(Assert.Single(split.Errors)));
            },
            iter: 40,
            threads: 1);
    }

    [Fact]
    public void Part_ids_round_trip_through_the_statement_stream_and_record_id()
    {
        // Why '~' (bank.md "Why ~"): Uri.EscapeDataString leaves it as it is, so the stream key and the record id of a part
        // name it unescaped.
        var stream = BankStreams.Statement(Company, Lhv, "LHV-BIG-1~3");

        Assert.Equal($"bank.statement/{Company.Value:D}:LHV:LHV-BIG-1~3", stream.ToString());
        Assert.Equal("LHV:LHV-BIG-1~3", BankReadNames.StatementRecordId(Lhv, "LHV-BIG-1~3"));
    }
}
