using System.Text;
using System.Xml.Linq;
using NewDay.Modules.Banking;

namespace NewDay.Localization.EU.Tests;

/// <summary>Review follow-ups of the bank stream (#68): batch entries without a bank reference, and ids within Max35Text.</summary>
public sealed class BankFileReviewTests
{
    private static readonly XNamespace Ns = Pain001Format.Namespace;

    [Fact]
    public void A_batch_entry_without_a_bank_reference_gets_deterministic_references_per_transaction()
    {
        var withoutReference = BankFiles.BatchAndPending.Replace("<AcctSvcrRef>B7</AcctSvcrRef>", "", StringComparison.Ordinal);

        var first = new Camt053Format().Read(Encoding.UTF8.GetBytes(withoutReference));
        var again = new Camt053Format().Read(Encoding.UTF8.GetBytes(withoutReference.Replace("MSG-B", "MSG-C", StringComparison.Ordinal)));

        Assert.True(first.Succeeded, first.Error?.Message);
        var references = first.Statements[0].Lines.Select(l => l.BankReference).ToArray();
        Assert.All(references, r => Assert.StartsWith("x-", r, StringComparison.Ordinal));
        Assert.Equal(3, references.Distinct().Count());
        Assert.Equal(references, again.Statements[0].Lines.Select(l => l.BankReference).ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(99)]
    [InlineData(100)]
    [InlineData(12345)]
    public void A_message_id_is_at_most_35_characters_and_differs_per_generation(int version)
    {
        var file = Guid.NewGuid();

        var id = PaymentFiles.MessageId(file, version);

        Assert.True(id.Length <= 35, id);
        Assert.NotEqual(PaymentFiles.MessageId(file, version + 1), id);
        Assert.EndsWith(version == 1 ? file.ToString("N")[^4..] : "-" + version, id, StringComparison.Ordinal);
    }

    [Fact]
    public void A_structured_reference_without_xml_characters_is_written()
    {
        var transaction = new PaymentFileTransaction("PM-1", "PM-1", Guid.NewGuid(), "V", "EE382200221020145685", null, 1.00m, "EUR", "RF18\u0001539007547034", null);
        var document = new PaymentFileDocument(new string('a', 40), DateTimeOffset.UnixEpoch, "D", "D", "EE367700771000000001", null, new DateOnly(2026, 11, 20), "EUR", [transaction]);

        var xml = XDocument.Parse(Encoding.UTF8.GetString(new Pain001Format().Write(document)));

        Assert.Equal("RF18539007547034", xml.Descendants(Ns + "Ref").Single().Value);
        Assert.Equal(35, xml.Descendants(Ns + "MsgId").Single().Value.Length);
    }
}

/// <summary>Re-review of #68 (new test, implementer): identical batch entries in one statement are not each other's duplicates.</summary>
public sealed class BankFileReReviewTests
{
    [Fact]
    public void Two_identical_batch_entries_without_bank_references_get_different_references()
    {
        var file = BankFiles.BatchAndPending.Replace("<AcctSvcrRef>B7</AcctSvcrRef>", "", StringComparison.Ordinal);
        var start = file.LastIndexOf("<Ntry>", StringComparison.Ordinal);
        Assert.True(start > 0);
        var end = file.IndexOf("</Ntry>", start, StringComparison.Ordinal) + "</Ntry>".Length;
        var batch = file[start..end];
        var doubled = file.Insert(end, "\n              " + batch).Replace(">10.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05", ">70.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05", StringComparison.Ordinal);

        var result = new Camt053Format().Read(Encoding.UTF8.GetBytes(doubled));

        Assert.True(result.Succeeded, result.Error?.Message);
        var references = result.Statements[0].Lines.Select(l => l.BankReference!).ToArray();
        Assert.Equal(6, references.Length);
        Assert.Equal(6, references.Distinct().Count());
        Assert.Equal(references[0] + "-2", references[3]);
    }
}
