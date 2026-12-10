using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EU;

/// <summary>
/// Reads ISO 20022 bank-to-customer statements, camt.053.001.02 and camt.053.001.08 (spec docs/specs/slice-3/bank.md
/// B100–B103), into typed statements: one per <c>Stmt</c>, booked entries only, signed amounts, opening balance
/// <c>OPBD</c> (or <c>PRCD</c>), closing <c>CLBD</c>, a batch entry as one line per transaction. A file that is not such a
/// statement is refused with <see cref="BankFileErrors.Unreadable"/>, never read in part. Uses System.Xml only.
/// <para>
/// The file is untrusted input (design rule 7): DTDs are refused (no entity expansion), nothing is resolved, and the
/// reader returns typed fields only. Free text (names, remittance text) is passed on as data, never interpreted.
/// </para>
/// </summary>
public sealed class Camt053Format : IBankStatementFormat
{
    /// <summary>The format code.</summary>
    public const string FormatCode = "camt.053";

    /// <summary>The namespace every camt.053 version shares, up to its version number.</summary>
    private const string NamespacePrefix = "urn:iso:std:iso:20022:tech:xsd:camt.053.001.";

    /// <summary>Files above this size are refused unread (a monthly statement of a busy account is a few megabytes).</summary>
    private const int MaxBytes = 50 * 1024 * 1024;

    /// <inheritdoc />
    public string Code => FormatCode;

    /// <inheritdoc />
    public bool Recognizes(ReadOnlySpan<byte> content) =>
        NewDay.Modules.Documents.Inbox.InboundXml.RootOf(content) is { } root
        && root.LocalName == "Document"
        && root.NamespaceName.StartsWith(NamespacePrefix, StringComparison.Ordinal);

    /// <inheritdoc />
    public BankStatementReadResult Read(byte[] file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(file));
        if (file.Length > MaxBytes)
        {
            return Unreadable(hash, FormattableString.Invariant($"The file is larger than {MaxBytes / (1024 * 1024)} MB."));
        }

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true };
            using var stream = new MemoryStream(file, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException e)
        {
            return Unreadable(hash, "The file is not well-formed XML: " + e.Message);
        }

        var root = document.Root;
        if (root is null || root.Name.LocalName != "Document" || !root.Name.NamespaceName.StartsWith(NamespacePrefix, StringComparison.Ordinal))
        {
            return Unreadable(hash, $"The file is not an ISO 20022 camt.053 statement (its root is {root?.Name.ToString() ?? "missing"}).");
        }

        XNamespace ns = root.Name.Namespace;
        try
        {
            var message = Required(root, ns, "BkToCstmrStmt");
            var statements = message.Elements(ns + "Stmt").Select(s => Statement(s, ns)).ToArray();
            return statements.Length == 0
                ? Unreadable(hash, "The file has no statement (Stmt).")
                : new BankStatementReadResult(hash, statements, null);
        }
        catch (FormatException e)
        {
            return Unreadable(hash, e.Message);
        }
    }

    private static BankStatementReadResult Unreadable(string hash, string why) =>
        new(hash, [], new TypedError(BankFileErrors.Unreadable, why, "file", "camt-053-readable"));

    private static BankStatementData Statement(XElement stmt, XNamespace ns)
    {
        var id = Text(Required(stmt, ns, "Id"));
        var account = Required(stmt, ns, "Acct");
        var iban = BankIdentifiers.Compact(Text(Required(Required(account, ns, "Id"), ns, "IBAN")));
        var balances = stmt.Elements(ns + "Bal").Select(b => Balance(b, ns)).ToArray();
        var opening = balances.FirstOrDefault(b => b.Code == "OPBD") ?? balances.FirstOrDefault(b => b.Code == "PRCD")
            ?? throw new FormatException($"Statement {id} has no opening balance (OPBD or PRCD).");
        var closing = balances.FirstOrDefault(b => b.Code == "CLBD") ?? throw new FormatException($"Statement {id} has no closing balance (CLBD).");
        var currency = Optional(account, ns, "Ccy") ?? opening.Currency ?? throw new FormatException($"Statement {id} names no currency.");

        DateOnly from;
        DateOnly to;
        if (stmt.Element(ns + "FrToDt") is { } period)
        {
            from = Date(Text(Required(period, ns, "FrDtTm")));
            to = Date(Text(Required(period, ns, "ToDtTm")));
        }
        else
        {
            from = opening.Code == "PRCD" ? opening.Date.AddDays(1) : opening.Date;
            to = closing.Date;
        }

        var lines = Distinct(stmt.Elements(ns + "Ntry").Where(e => Booked(e, ns)).SelectMany(e => Lines(e, ns)).ToArray());
        return new BankStatementData(iban, id, from, to, currency, opening.Amount, closing.Amount, lines);
    }

    private sealed record BalanceData(string Code, decimal Amount, string? Currency, DateOnly Date);

    private static BalanceData Balance(XElement bal, XNamespace ns)
    {
        var code = Optional(Required(Required(bal, ns, "Tp"), ns, "CdOrPrtry"), ns, "Cd") ?? "";
        var amount = Required(bal, ns, "Amt");
        var signed = Sign(bal, ns) * Amount(amount);
        var dt = Required(bal, ns, "Dt");
        return new BalanceData(code, signed, (string?)amount.Attribute("Ccy"), Date(Optional(dt, ns, "Dt") ?? Text(Required(dt, ns, "DtTm"))));
    }

    /// <summary>True for a booked entry: status <c>BOOK</c> (v02 text, v08 <c>Sts/Cd</c>), or no status.</summary>
    private static bool Booked(XElement entry, XNamespace ns)
    {
        if (entry.Element(ns + "Sts") is not { } status)
        {
            return true;
        }

        var code = status.Element(ns + "Cd")?.Value ?? status.Value;
        return code.Trim() == "BOOK";
    }

    private static BankStatementLine[] Lines(XElement entry, XNamespace ns)
    {
        var sign = Sign(entry, ns);
        var amount = Amount(Required(entry, ns, "Amt"));
        var booking = DateOf(Required(entry, ns, "BookgDt"), ns);
        var value = entry.Element(ns + "ValDt") is { } valueDate ? DateOf(valueDate, ns) : (DateOnly?)null;
        var bankReference = Optional(entry, ns, "AcctSvcrRef");
        var details = entry.Elements(ns + "NtryDtls").SelectMany(d => d.Elements(ns + "TxDtls")).ToArray();
        if (details.Length <= 1)
        {
            return [Line(details.FirstOrDefault(), ns, booking, value, sign * amount, sign, bankReference)];
        }

        // A batch: one line per transaction, each with its own amount; together they must make the entry.
        var lines = details.Select((tx, i) =>
        {
            var txAmount = TransactionAmount(tx, ns) ?? throw new FormatException($"A transaction of batch entry {bankReference} has no amount.");
            var txSign = tx.Element(ns + "CdtDbtInd") is not null ? Sign(tx, ns) : sign;
            var line = Line(tx, ns, booking, value, txSign * txAmount, txSign, null);
            return line with
            {
                BankReference = bankReference is null
                    ? FallbackReference(line, sign * amount, i + 1)
                    : FormattableString.Invariant($"{bankReference}/{i + 1}"),
            };
        }).ToArray();
        if (lines.Sum(l => l.Amount) != sign * amount)
        {
            throw new FormatException($"The transactions of batch entry {bankReference} do not add up to its amount.");
        }

        return lines;
    }

    /// <summary>
    /// Fallback references (<c>x-</c>) that repeat within one statement (identical batch entries) get <c>-2</c>, <c>-3</c>, … in
    /// order, so they are not taken for duplicates of each other; the same batch in a later statement gets the same ones.
    /// </summary>
    private static BankStatementLine[] Distinct(BankStatementLine[] lines)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].BankReference is { } reference && reference.StartsWith("x-", StringComparison.Ordinal))
            {
                var count = seen[reference] = seen.GetValueOrDefault(reference) + 1;
                if (count > 1)
                {
                    lines[i] = lines[i] with { BankReference = reference + "-" + count.ToString(CultureInfo.InvariantCulture) };
                }
            }
        }

        return lines;
    }

    /// <summary>
    /// The bank reference of a batch transaction whose entry has no <c>AcctSvcrRef</c>: <c>x-</c> and 20 hex digits of the
    /// SHA-256 of the transaction's typed fields, its entry's amount and its position in the batch, so the same batch in a
    /// later statement gets the same references and is recognised as a duplicate.
    /// </summary>
    private static string FallbackReference(BankStatementLine line, decimal entryAmount, int position)
    {
        var text = string.Join(
            "\n",
            line.BookingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            entryAmount.ToString(CultureInfo.InvariantCulture),
            position.ToString(CultureInfo.InvariantCulture),
            line.Amount.ToString(CultureInfo.InvariantCulture),
            line.EndToEndId ?? "",
            line.CounterpartyIban ?? "",
            line.Reference ?? "",
            line.RemittanceText ?? "");
        return "x-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..20];
    }

    private static BankStatementLine Line(XElement? tx, XNamespace ns, DateOnly booking, DateOnly? value, decimal amount, decimal sign, string? bankReference)
    {
        var endToEnd = tx?.Element(ns + "Refs")?.Element(ns + "EndToEndId")?.Value.Trim();
        if (endToEnd is "NOTPROVIDED" or "")
        {
            endToEnd = null;
        }

        // The other party: the debtor of money in, the creditor of money out.
        var parties = tx?.Element(ns + "RltdPties");
        var role = sign > 0 ? "Dbtr" : "Cdtr";
        var party = parties?.Element(ns + role);
        var name = (party?.Element(ns + "Pty") ?? party)?.Element(ns + "Nm")?.Value.Trim();
        var iban = parties?.Element(ns + (role + "Acct"))?.Element(ns + "Id")?.Element(ns + "IBAN")?.Value;

        var remittance = tx?.Element(ns + "RmtInf");
        var reference = remittance?.Elements(ns + "Strd").Select(s => s.Element(ns + "CdtrRefInf")?.Element(ns + "Ref")?.Value.Trim()).FirstOrDefault(r => !string.IsNullOrEmpty(r));
        var text = remittance?.Elements(ns + "Ustrd").Select(u => u.Value.Trim()).Where(u => u.Length > 0).ToArray() is { Length: > 0 } parts ? string.Join(' ', parts) : null;
        return new BankStatementLine(
            booking,
            amount,
            value,
            bankReference,
            endToEnd,
            string.IsNullOrEmpty(name) ? null : name,
            string.IsNullOrWhiteSpace(iban) ? null : BankIdentifiers.Compact(iban),
            reference,
            text);
    }

    private static decimal? TransactionAmount(XElement tx, XNamespace ns) =>
        (tx.Element(ns + "AmtDtls")?.Element(ns + "TxAmt")?.Element(ns + "Amt") ?? tx.Element(ns + "Amt")) is { } amount ? Amount(amount) : null;

    private static decimal Sign(XElement element, XNamespace ns) => Text(Required(element, ns, "CdtDbtInd")) switch
    {
        "CRDT" => 1m,
        "DBIT" => -1m,
        var other => throw new FormatException($"'{other}' is not a credit/debit indicator (CRDT or DBIT)."),
    };

    private static decimal Amount(XElement amount) =>
        decimal.TryParse(amount.Value.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new FormatException($"'{amount.Value}' is not an amount.");

    private static DateOnly DateOf(XElement dateAndTime, XNamespace ns) =>
        Date(Optional(dateAndTime, ns, "Dt") ?? Text(Required(dateAndTime, ns, "DtTm")));

    /// <summary>The date of an ISO date or date-time as written (its first ten characters), whatever its offset.</summary>
    private static DateOnly Date(string text) =>
        text.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new FormatException($"'{text}' is not an ISO date.");

    private static XElement Required(XElement parent, XNamespace ns, string name) =>
        parent.Element(ns + name) ?? throw new FormatException($"{parent.Name.LocalName} has no {name}.");

    private static string? Optional(XElement parent, XNamespace ns, string name) =>
        parent.Element(ns + name)?.Value.Trim() is { Length: > 0 } value ? value : null;

    private static string Text(XElement element) =>
        element.Value.Trim() is { Length: > 0 } value ? value : throw new FormatException($"{element.Name.LocalName} is empty.");
}

/// <summary>
/// Writes ISO 20022 customer credit transfer initiations, pain.001.001.09 (spec docs/specs/slice-3/bank.md B52): one
/// group header, one payment information block (transfer, requested execution date, the company as debtor, charges
/// <c>SLEV</c>) and one credit transfer per transaction, with the payment number as end-to-end id and either a
/// structured creditor reference (<c>SCOR</c>) or unstructured remittance text. UTF-8; the same document gives the same
/// bytes. Uses System.Xml only.
/// </summary>
public sealed class Pain001Format : IPaymentFileFormat
{
    /// <summary>The format code.</summary>
    public const string FormatCode = "pain.001.001.09";

    /// <summary>The XML namespace of pain.001.001.09.</summary>
    public const string Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09";

    /// <summary>The longest name (ISO 20022 <c>Max140Text</c>).</summary>
    private const int MaxNameLength = 140;

    /// <inheritdoc />
    public string Code => FormatCode;

    /// <inheritdoc />
    public byte[] Write(PaymentFileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
        };
        using var buffer = new MemoryStream();
        using (var w = XmlWriter.Create(buffer, settings))
        {
            var count = document.Transactions.Count.ToString(CultureInfo.InvariantCulture);
            var sum = Amount(document.Transactions.Sum(t => t.Amount));
            w.WriteStartDocument();
            w.WriteStartElement("Document", Namespace);
            w.WriteStartElement("CstmrCdtTrfInitn");

            w.WriteStartElement("GrpHdr");
            w.WriteElementString("MsgId", Max35(document.MessageId));
            w.WriteElementString("CreDtTm", document.CreatedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            w.WriteElementString("NbOfTxs", count);
            w.WriteElementString("CtrlSum", sum);
            w.WriteStartElement("InitgPty");
            w.WriteElementString("Nm", Name(document.InitiatingParty));
            w.WriteEndElement();
            w.WriteEndElement();

            w.WriteStartElement("PmtInf");
            w.WriteElementString("PmtInfId", Max35(document.MessageId));
            w.WriteElementString("PmtMtd", "TRF");
            w.WriteElementString("BtchBookg", "false");
            w.WriteElementString("NbOfTxs", count);
            w.WriteElementString("CtrlSum", sum);
            if (document.Currency == "EUR")
            {
                w.WriteStartElement("PmtTpInf");
                w.WriteStartElement("SvcLvl");
                w.WriteElementString("Cd", "SEPA");
                w.WriteEndElement();
                w.WriteEndElement();
            }

            w.WriteStartElement("ReqdExctnDt");
            w.WriteElementString("Dt", document.ExecutionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            w.WriteEndElement();
            w.WriteStartElement("Dbtr");
            w.WriteElementString("Nm", Name(document.DebtorName));
            w.WriteEndElement();
            Account(w, "DbtrAcct", document.DebtorIban);
            Agent(w, "DbtrAgt", document.DebtorBic, required: true);
            w.WriteElementString("ChrgBr", "SLEV");

            foreach (var t in document.Transactions)
            {
                Transaction(w, t);
            }

            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndDocument();
        }

        return buffer.ToArray();
    }

    private static void Transaction(XmlWriter w, PaymentFileTransaction t)
    {
        w.WriteStartElement("CdtTrfTxInf");
        w.WriteStartElement("PmtId");
        w.WriteElementString("EndToEndId", t.EndToEndId);
        w.WriteEndElement();
        w.WriteStartElement("Amt");
        w.WriteStartElement("InstdAmt");
        w.WriteAttributeString("Ccy", t.Currency);
        w.WriteString(Amount(t.Amount));
        w.WriteEndElement();
        w.WriteEndElement();
        Agent(w, "CdtrAgt", t.Bic, required: false);
        w.WriteStartElement("Cdtr");
        w.WriteElementString("Nm", Name(t.VendorName));
        w.WriteEndElement();
        Account(w, "CdtrAcct", t.Iban);
        w.WriteStartElement("RmtInf");
        if (t.Reference is { Length: > 0 } reference)
        {
            w.WriteStartElement("Strd");
            w.WriteStartElement("CdtrRefInf");
            w.WriteStartElement("Tp");
            w.WriteStartElement("CdOrPrtry");
            w.WriteElementString("Cd", "SCOR");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteElementString("Ref", Clean(reference));
            w.WriteEndElement();
            w.WriteEndElement();
        }
        else
        {
            w.WriteElementString("Ustrd", Clean(t.RemittanceText ?? t.PaymentNo));
        }

        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void Account(XmlWriter w, string element, string iban)
    {
        w.WriteStartElement(element);
        w.WriteStartElement("Id");
        w.WriteElementString("IBAN", iban);
        w.WriteEndElement();
        w.WriteEndElement();
    }

    /// <summary>A bank by its BIC; without one, the debtor's agent (which the message requires) is <c>NOTPROVIDED</c> and a creditor's is left out.</summary>
    private static void Agent(XmlWriter w, string element, string? bic, bool required)
    {
        if (bic is null && !required)
        {
            return;
        }

        w.WriteStartElement(element);
        w.WriteStartElement("FinInstnId");
        if (bic is not null)
        {
            w.WriteElementString("BICFI", bic);
        }
        else
        {
            w.WriteStartElement("Othr");
            w.WriteElementString("Id", "NOTPROVIDED");
            w.WriteEndElement();
        }

        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static string Amount(decimal amount) => amount.ToString("0.00###", CultureInfo.InvariantCulture);

    /// <summary>An id cut to ISO 20022 <c>Max35Text</c>.</summary>
    private static string Max35(string id) => id.Length > 35 ? id[..35] : id;

    private static string Name(string name)
    {
        var clean = Clean(name);
        return clean.Length > MaxNameLength ? clean[..MaxNameLength] : clean;
    }

    /// <summary>The text without characters XML cannot carry.</summary>
    private static string Clean(string text) => string.Concat(text.Where(XmlConvert.IsXmlChar));
}
