using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Modules.Banking;

namespace NewDay.Localization.EU.Tests;

/// <summary>
/// Spec docs/specs/slice-3/bank.md B100–B103: ISO 20022 camt.053 (.001.02 and .001.08) is read into typed statements
/// only - IBAN, dates, balances, signed amounts, references, counterparty and remittance fields - and a file that is not
/// such a statement is refused as a whole. Design rule 7: the reader returns fields, it decides nothing.
/// </summary>
public sealed class Camt053FormatTests
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);

    private static byte[] Bytes(string xml) => Encoding.UTF8.GetBytes(xml);

    private static string Json(object? value) => KernelJson.Canonical(value);

    /// <summary>S1 as the spec's table gives it.</summary>
    private static BankStatementData S1 => new(
        "EE367700771000000001",
        "LHV-2026-11-001",
        Nov1,
        Nov30,
        "EUR",
        1000.00m,
        555.50m,
        [
            new BankStatementLine(new DateOnly(2026, 11, 10), 434.00m, new DateOnly(2026, 11, 10), "A1", null, "Acme OÜ", "EE097700771000000002", "13", null),
            new BankStatementLine(new DateOnly(2026, 11, 12), 124.00m, new DateOnly(2026, 11, 12), "A2", null, "Acme OÜ", "EE097700771000000002", null, "Arve SI-2, viitenumber 26"),
            new BankStatementLine(new DateOnly(2026, 11, 20), -1000.00m, new DateOnly(2026, 11, 20), "A3", "PM-1", "Tarnija AS", "EE382200221020145685", null, "A-1001"),
            new BankStatementLine(new DateOnly(2026, 11, 30), -2.50m, new DateOnly(2026, 11, 30), "A4", null, null, null, null, "Teenustasu"),
        ]);

    [Fact]
    public void B100_a_camt_053_001_02_statement_is_read_into_typed_fields_with_signed_amounts()
    {
        // [SCENARIO] B100: OPBD opening, CLBD closing, CRDT positive, DBIT negative, NOTPROVIDED end-to-end id as none, the
        // debtor of a credit and the creditor of a debit as counterparty, Strd/CdtrRefInf/Ref, Ustrd joined by a space.
        var result = new Camt053Format().Read(Bytes(BankFiles.S1V02));

        Assert.True(result.Succeeded, Json(result.Error));
        Assert.Equal(Json(new[] { S1 }), Json(result.Statements));
    }

    [Fact]
    public void B100_the_content_hash_is_the_sha256_of_the_bytes()
    {
        var bytes = Bytes(BankFiles.S1V02);

        var result = new Camt053Format().Read(bytes);

        Assert.Equal("sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)), result.ContentHash);
    }

    [Fact]
    public void B100_one_changed_byte_changes_the_content_hash()
    {
        var other = new Camt053Format().Read(Bytes(BankFiles.S1V02.Replace("MSG-2026-11-001", "MSG-2026-11-00X", StringComparison.Ordinal)));

        Assert.NotEqual(new Camt053Format().Read(Bytes(BankFiles.S1V02)).ContentHash, other.ContentHash);
    }

    [Fact]
    public void B101_the_same_statement_as_camt_053_001_08_reads_the_same()
    {
        // [SCENARIO] B101: parties under Pty, status as Cd, a booking date given as a date-time.
        var result = new Camt053Format().Read(Bytes(BankFiles.S1V08));

        Assert.True(result.Succeeded, Json(result.Error));
        Assert.Equal(Json(new[] { S1 }), Json(result.Statements));
    }

    [Fact]
    public void B102_pending_entries_are_left_out_a_debit_opening_is_negative_and_a_batch_is_one_line_per_transaction()
    {
        // [SCENARIO] B102
        var result = new Camt053Format().Read(Bytes(BankFiles.BatchAndPending));

        Assert.True(result.Succeeded, Json(result.Error));
        var statement = Assert.Single(result.Statements);
        Assert.Equal((-50.00m, 10.00m), (statement.OpeningBalance, statement.ClosingBalance));
        var day = new DateOnly(2026, 11, 5);
        Assert.Equal(
            Json(new[]
            {
                new BankStatementLine(day, 10.00m, day, "B7/1", null, null, null, "13", null),
                new BankStatementLine(day, 20.00m, day, "B7/2", null, null, null, "26", null),
                new BankStatementLine(day, 30.00m, day, "B7/3", null, null, null, null, "third"),
            }),
            Json(statement.Lines));
        Assert.Equal(statement.ClosingBalance, statement.OpeningBalance + statement.Lines.Sum(l => l.Amount));
    }

    [Fact]
    public void B102_a_file_with_two_statements_gives_two_in_order()
    {
        var result = new Camt053Format().Read(Bytes(BankFiles.TwoStatements));

        Assert.Equal(new[] { ("EE367700771000000001", "LHV-X", 0.00m), ("EE231010220000000001", "SEB-X", 5.00m) }, result.Statements.Select(s => (s.Iban, s.StatementId, s.ClosingBalance)).ToArray());
    }

    [Theory]
    [InlineData("this is not xml")]
    [InlineData("")]
    [InlineData(BankFiles.NotAStatement)]
    [InlineData(BankFiles.EntryWithoutAmount)]
    [InlineData("<?xml version=\"1.0\"?><Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"><BkToCstmrStmt>")]
    public void B103_a_file_that_is_not_a_readable_statement_is_refused_as_a_whole(string text)
    {
        // [SCENARIO] B103: never a partial statement.
        var result = new Camt053Format().Read(Bytes(text));

        Assert.False(result.Succeeded);
        Assert.Equal(BankFileErrors.Unreadable, result.Error!.Code);
        Assert.Empty(result.Statements);
    }

    [Fact]
    public void B103_an_xml_bomb_is_refused_not_expanded()
    {
        // Untrusted input: DTDs are not processed, so an entity expansion attack cannot exhaust memory.
        const string bomb =
            """
            <?xml version="1.0"?>
            <!DOCTYPE lolz [<!ENTITY lol "lol"><!ENTITY lol2 "&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;"><!ENTITY lol3 "&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;">]>
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02"><BkToCstmrStmt><GrpHdr><MsgId>&lol3;</MsgId></GrpHdr></BkToCstmrStmt></Document>
            """;

        var result = new Camt053Format().Read(Bytes(bomb));

        Assert.Equal(BankFileErrors.Unreadable, result.Error?.Code);
    }

    [Fact]
    public void The_format_code_is_camt_053() => Assert.Equal("camt.053", new Camt053Format().Code);
}
