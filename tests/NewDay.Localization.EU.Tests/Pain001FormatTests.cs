using System.Globalization;
using System.Text;
using System.Xml.Linq;
using NewDay.Modules.Banking;

namespace NewDay.Localization.EU.Tests;

/// <summary>
/// Spec docs/specs/slice-3/bank.md B52: a payment file document is written as ISO 20022 pain.001.001.09 - one group
/// header, one payment information block (transfer, execution date, the company as debtor, SLEV), one credit transfer per
/// transaction with the payment number as end-to-end id and either a structured SCOR reference or unstructured text.
/// The same document gives the same bytes; names are escaped and read back unchanged. Structure is asserted with
/// System.Xml (the XSD is not shipped until its terms are checked, spec open question 7).
/// </summary>
public sealed class Pain001FormatTests
{
    private static readonly XNamespace Ns = Pain001Format.Namespace;

    private static readonly DateTimeOffset CreatedAt = new(2026, 11, 20, 8, 30, 0, TimeSpan.Zero);

    private static PaymentFileTransaction Pm1(string? reference = null, string? remittance = "A-1001", string? bic = "HABAEE2X", string name = "Tarnija AS") =>
        new("PM-1", "PM-1", new Guid("00000000-0000-4000-8000-00000000b0e1"), name, "EE382200221020145685", bic, 1000.00m, "EUR", reference, remittance);

    private static PaymentFileDocument Document(params PaymentFileTransaction[] transactions) => new(
        "6f1e00000000400080000000000000f1",
        CreatedAt,
        "Demo OÜ",
        "Demo OÜ",
        "EE367700771000000001",
        "LHVBEE22",
        new DateOnly(2026, 11, 20),
        "EUR",
        transactions.Length == 0 ? [Pm1()] : transactions);

    private static XDocument Write(PaymentFileDocument document)
    {
        var bytes = new Pain001Format().Write(document);
        return XDocument.Parse(Encoding.UTF8.GetString(bytes));
    }

    private static XElement One(XContainer parent, params string[] path)
    {
        var current = parent;
        foreach (var name in path)
        {
            current = Assert.Single(current.Elements(Ns + name));
        }

        return (XElement)current;
    }

    [Fact]
    public void B52_the_group_header_names_the_message_time_count_sum_and_initiating_party()
    {
        var xml = Write(Document());

        Assert.Equal(Ns + "Document", xml.Root!.Name);
        var header = One(xml.Root, "CstmrCdtTrfInitn", "GrpHdr");
        Assert.Equal("6f1e00000000400080000000000000f1", One(header, "MsgId").Value);
        Assert.Equal(CreatedAt, DateTimeOffset.Parse(One(header, "CreDtTm").Value, CultureInfo.InvariantCulture));
        Assert.Equal("1", One(header, "NbOfTxs").Value);
        Assert.Equal("1000.00", One(header, "CtrlSum").Value);
        Assert.Equal("Demo OÜ", One(header, "InitgPty", "Nm").Value);
    }

    [Fact]
    public void B52_one_payment_information_block_with_the_debtor_and_execution_date()
    {
        var info = One(Write(Document()).Root!, "CstmrCdtTrfInitn", "PmtInf");

        Assert.Equal("TRF", One(info, "PmtMtd").Value);
        Assert.Equal("2026-11-20", One(info, "ReqdExctnDt", "Dt").Value);
        Assert.Equal("Demo OÜ", One(info, "Dbtr", "Nm").Value);
        Assert.Equal("EE367700771000000001", One(info, "DbtrAcct", "Id", "IBAN").Value);
        Assert.Equal("LHVBEE22", One(info, "DbtrAgt", "FinInstnId", "BICFI").Value);
        Assert.Equal("SLEV", One(info, "ChrgBr").Value);
        Assert.False(string.IsNullOrWhiteSpace(One(info, "PmtInfId").Value));
    }

    [Fact]
    public void B52_a_credit_transfer_carries_the_payment_number_amount_creditor_and_remittance_text()
    {
        var transfer = One(Write(Document()).Root!, "CstmrCdtTrfInitn", "PmtInf", "CdtTrfTxInf");

        Assert.Equal("PM-1", One(transfer, "PmtId", "EndToEndId").Value);
        var amount = One(transfer, "Amt", "InstdAmt");
        Assert.Equal(("EUR", "1000.00"), ((string?)amount.Attribute("Ccy"), amount.Value));
        Assert.Equal("HABAEE2X", One(transfer, "CdtrAgt", "FinInstnId", "BICFI").Value);
        Assert.Equal("Tarnija AS", One(transfer, "Cdtr", "Nm").Value);
        Assert.Equal("EE382200221020145685", One(transfer, "CdtrAcct", "Id", "IBAN").Value);
        Assert.Equal("A-1001", One(transfer, "RmtInf", "Ustrd").Value);
        Assert.Empty(One(transfer, "RmtInf").Elements(Ns + "Strd"));
    }

    [Fact]
    public void B52_a_reference_is_a_structured_scor_creditor_reference_without_text()
    {
        // [SCENARIO] B51 written out.
        var transfer = One(Write(Document(Pm1(reference: "RF18539007547034", remittance: null))).Root!, "CstmrCdtTrfInitn", "PmtInf", "CdtTrfTxInf");

        var reference = One(transfer, "RmtInf", "Strd", "CdtrRefInf");
        Assert.Equal("SCOR", One(reference, "Tp", "CdOrPrtry", "Cd").Value);
        Assert.Equal("RF18539007547034", One(reference, "Ref").Value);
        Assert.Empty(One(transfer, "RmtInf").Elements(Ns + "Ustrd"));
    }

    [Fact]
    public void B52_a_creditor_without_bic_has_no_bicfi()
    {
        var transfer = One(Write(Document(Pm1(bic: null))).Root!, "CstmrCdtTrfInitn", "PmtInf", "CdtTrfTxInf");

        Assert.Empty(transfer.Descendants(Ns + "BICFI"));
    }

    [Fact]
    public void B52_several_transactions_keep_their_order_and_sum()
    {
        var second = new PaymentFileTransaction("PM-2", "PM-2", Guid.NewGuid(), "Teine Tarnija OÜ", "DE89370400440532013000", null, 350.25m, "EUR", null, "W-7, W-8");

        var xml = Write(Document(second, Pm1()));

        var header = One(xml.Root!, "CstmrCdtTrfInitn", "GrpHdr");
        Assert.Equal(("2", "1350.25"), (One(header, "NbOfTxs").Value, One(header, "CtrlSum").Value));
        Assert.Equal(new[] { "PM-2", "PM-1" }, xml.Descendants(Ns + "EndToEndId").Select(e => e.Value).ToArray());
    }

    [Fact]
    public void B52_writing_twice_gives_identical_bytes()
    {
        var document = Document();

        Assert.Equal(new Pain001Format().Write(document), new Pain001Format().Write(document));
    }

    [Theory]
    [InlineData("Tom & Jerry <Ltd>")]
    [InlineData("Õun ja Äädikas OÜ")]
    [InlineData("\"Quotes\" 'n' stuff")]
    public void B52_names_are_escaped_and_read_back_unchanged(string name)
    {
        var transfer = One(Write(Document(Pm1(name: name))).Root!, "CstmrCdtTrfInitn", "PmtInf", "CdtTrfTxInf");

        Assert.Equal(name, One(transfer, "Cdtr", "Nm").Value);
    }

    [Fact]
    public void B52_the_file_is_utf8_with_an_xml_declaration()
    {
        var bytes = new Pain001Format().Write(Document());
        var text = Encoding.UTF8.GetString(bytes).TrimStart('﻿');

        Assert.StartsWith("<?xml", text, StringComparison.Ordinal);
        Assert.Contains("UTF-8", text[..text.IndexOf("?>", StringComparison.Ordinal)], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_format_code_is_pain_001_001_09() => Assert.Equal("pain.001.001.09", new Pain001Format().Code);
}
