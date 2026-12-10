using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.EInvoicing;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/agent-redaction.md (#576) AR100 on the in-memory host, for the bank (camt.053, both versions), inbox and
/// e-invoice channels. The sentinel world is generated from the input formats, not from the attributes: every text node
/// of the camt files and every text member of the e-invoice holds a fresh <c>⟦AR-SENTINEL-n⟧</c>; the files go through the
/// shipped readers (<see cref="Camt053Format"/>, <see cref="PeppolBisBillingFormat"/>), and what they extract is imported
/// and received as the workers do. Each sentinel remembers its origin; a redacted reader (G, S) may see a sentinel only if
/// its origin is one of decision 8's allowed members. P must see the untrusted ones (the sweep reaches them).
/// </summary>
/// <remarks>
/// Left out here (see the report): uploads and their refusals with malformed files (NewDay.Host.Tests AR44), the mail
/// provider's and e-invoice operator's responses, attachments, a pending approval's stored step, explain of postings, and
/// the MCP surface (only explain and simulate exist before mcp-parity; AR12).
/// </remarks>
public sealed partial class AgentRedactionRestTests
{
    [GeneratedRegex(@"⟦AR-SENTINEL-(\d+)⟧", RegexOptions.CultureInvariant)]
    private static partial Regex SentinelPattern();

    private sealed class Sentinels
    {
        private readonly List<(string Origin, bool Allowed)> _origins = [];

        public string New(string origin, bool allowed = false)
        {
            _origins.Add((origin, allowed));
            return $"⟦AR-SENTINEL-{_origins.Count}⟧";
        }

        public (string Origin, bool Allowed) this[int n] => _origins[n - 1];

        public int Of(string origin) => _origins.FindIndex(o => o.Origin == origin) + 1 is var n and > 0 ? n : throw new InvalidOperationException("No sentinel from " + origin);

        public IEnumerable<int> Untrusted => Enumerable.Range(1, _origins.Count).Where(n => !_origins[n - 1].Allowed);
    }

    /// <summary>A camt.053 file of LHV with two entries in which every free-text node holds a sentinel.</summary>
    private static byte[] SentinelCamt(Sentinels s, string version, string statementId, decimal opening, int day)
    {
        static string Amount(decimal value) => value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var date = $"2026-12-{day:00}";
        string Party(string role) => version == "08"
            ? $"<{role}><Pty><Nm>{s.New($"camt{version} {role}/Pty/Nm")}</Nm><PstlAdr><AdrLine>{s.New($"camt{version} {role} AdrLine")}</AdrLine></PstlAdr></Pty></{role}>"
            : $"<{role}><Nm>{s.New($"camt{version} {role}/Nm")}</Nm><PstlAdr><AdrLine>{s.New($"camt{version} {role} AdrLine")}</AdrLine></PstlAdr></{role}>";
        string Entry(string amount, string direction, string party, string account) =>
            $"""
             <Ntry>
               <NtryRef>{s.New($"camt{version} NtryRef")}</NtryRef>
               <Amt Ccy="EUR">{amount}</Amt><CdtDbtInd>{direction}</CdtDbtInd><Sts>BOOK</Sts>
               <BookgDt><Dt>{date}</Dt></BookgDt><ValDt><Dt>{date}</Dt></ValDt>
               <AcctSvcrRef>{s.New($"camt{version} Ntry/AcctSvcrRef", allowed: true)}</AcctSvcrRef>
               <NtryDtls><TxDtls>
                 <Refs><MsgId>{s.New($"camt{version} Refs/MsgId")}</MsgId><EndToEndId>{s.New($"camt{version} EndToEndId", allowed: true)}</EndToEndId></Refs>
                 <RltdPties>{Party(party)}<{account}><Id><IBAN>EE097700771000000002</IBAN></Id></{account}></RltdPties>
                 <RmtInf><Ustrd>{s.New($"camt{version} Ustrd 1")}</Ustrd><Ustrd>{s.New($"camt{version} Ustrd 2")}</Ustrd>
                   <Strd><CdtrRefInf><Tp><CdOrPrtry><Cd>SCOR</Cd></CdOrPrtry></Tp><Ref>{s.New($"camt{version} Strd/Ref", allowed: true)}</Ref></CdtrRefInf><AddtlRmtInf>{s.New($"camt{version} AddtlRmtInf")}</AddtlRmtInf></Strd></RmtInf>
                 <AddtlTxInf>{s.New($"camt{version} AddtlTxInf")}</AddtlTxInf>
               </TxDtls></NtryDtls>
               <AddtlNtryInf>{s.New($"camt{version} AddtlNtryInf")}</AddtlNtryInf>
             </Ntry>
             """;
        var closing = opening + 10.00m - 2.50m;
        return Encoding.UTF8.GetBytes(
            $"""
             <?xml version="1.0" encoding="UTF-8"?>
             <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.{version}">
               <BkToCstmrStmt>
                 <GrpHdr><MsgId>{s.New($"camt{version} GrpHdr/MsgId")}</MsgId><CreDtTm>{date}T23:59:59</CreDtTm><AddtlInf>{s.New($"camt{version} GrpHdr/AddtlInf")}</AddtlInf></GrpHdr>
                 <Stmt>
                   <Id>{statementId}</Id>
                   <FrToDt><FrDtTm>{date}T00:00:00</FrDtTm><ToDtTm>{date}T23:59:59</ToDtTm></FrToDt>
                   <Acct><Id><IBAN>{BankWorld.LhvIban}</IBAN></Id><Ccy>EUR</Ccy><Nm>{s.New($"camt{version} Acct/Nm")}</Nm><Ownr><Nm>{s.New($"camt{version} Acct/Ownr/Nm")}</Nm></Ownr></Acct>
                   <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">{Amount(opening)}</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>{date}</Dt></Dt></Bal>
                   <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">{Amount(closing)}</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>{date}</Dt></Dt></Bal>
             {Entry("10.00", "CRDT", "Dbtr", "DbtrAcct")}
             {Entry("2.50", "DBIT", "Cdtr", "CdtrAcct")}
                   <AddtlStmtInf>{s.New($"camt{version} AddtlStmtInf")}</AddtlStmtInf>
                 </Stmt>
               </BkToCstmrStmt>
             </Document>
             """);
    }

    /// <summary>An e-invoice whose every text member holds a sentinel (codes and amounts stay valid), as the format writes it.</summary>
    private static byte[] SentinelEInvoice(Sentinels s, string number)
    {
        EInvoiceParty Party(string who, string reg) => new(
            s.New($"einvoice {who}.Name"), reg, null,
            new EInvoiceAddress(s.New($"einvoice {who}.Address.Line1"), s.New($"einvoice {who}.Address.City"), s.New($"einvoice {who}.Address.PostalCode"), "EE"),
            new EInvoiceElectronicAddress("0191", s.New($"einvoice {who}.ElectronicAddress.Value")));
        var invoice = new EInvoice(
            EInvoiceKind.Invoice, number, new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 17), null, "EUR", null,
            s.New("einvoice BuyerReference"), s.New("einvoice PaymentReference", allowed: true), null,
            Party("Seller", "10000002"), Party("Buyer", "12345678"),
            [new EInvoicePaymentAccount("EE471000001020145685", null, s.New("einvoice PaymentAccount.AccountName"))],
            [new EInvoiceLine("1", s.New("einvoice Line.ItemName"), 1m, "C62", 100.00m, 100.00m, new EInvoiceVatCategory("E", 0m))],
            [new EInvoiceVatBreakdown("E", 0m, 100.00m, 0m, "VATEX-EU-O", s.New("einvoice VatBreakdown.ExemptionReason"))],
            new EInvoiceTotals(100.00m, 0m, 0m, 100.00m, 0m, null, 100.00m, 0m, 0m, 100.00m),
            [s.New("einvoice Note 1"), s.New("einvoice Note 2")]);
        return PeppolBisBillingFormat.Instance.Serialize(invoice, new EInvoiceSerializeContext("f-" + number, new DateOnly(2026, 11, 3)));
    }

    private sealed record SentinelWorld(BankWorld World, Sentinels Sentinels);

    private static SentinelWorld BuildSentinelWorld()
    {
        var s = new Sentinels();
        var world = BankWorld.Build();
        var person = new CommandContext(BankWorld.Tenant, BankWorld.Company, ReaderCallerContext.P,
            Provenance: new Provenance(s.New("provenance reason (P)"), [new SourceReference("file", "blob-ar100", null, s.New("provenance source label"))]));
        var mail = new CommandContext(BankWorld.Tenant, BankWorld.Company, InboundMailWorker.Actor);

        // Bank: both camt versions through the shipped reader, imported as the upload does.
        var opening = 555.50m;
        foreach (var (version, id, day) in new[] { ("02", "LHV-AR100-02", 10), ("08", "LHV-AR100-08", 11) })
        {
            var read = new Camt053Format().Read(SentinelCamt(s, version, id, opening, day));
            Assert.True(read.Succeeded, $"camt.053.001.{version} with sentinels must be readable: {read.Error?.Message}");
            foreach (var statement in read.Statements)
            {
                Run(world.Kernel, person, new ImportBankStatement(Guid.NewGuid(), BankWorld.Lhv, statement.Iban, statement.StatementId, statement.FromDate, statement.ToDate,
                    statement.Currency, statement.OpeningBalance, statement.ClosingBalance, statement.Lines));
                opening = statement.ClosingBalance;
            }
        }

        // Inbox and e-invoices: mailed twice (the second a duplicate), plus a malformed one whose parser problem quotes it.
        var files = new List<(byte[] Bytes, string Format)>
        {
            (SentinelEInvoice(s, "A-AR100"), PeppolBisBillingFormat.FormatCode),
            (SentinelEInvoice(s, "A-AR100"), PeppolBisBillingFormat.FormatCode),
        };
        var broken = Encoding.UTF8.GetString(SentinelEInvoice(s, "A-AR101"));
        broken = Regex.Replace(broken, "<cbc:IssueDate>[^<]*</cbc:IssueDate>", $"<cbc:IssueDate>{s.New("einvoice malformed IssueDate")}</cbc:IssueDate>");
        files.Add((Encoding.UTF8.GetBytes(broken), PeppolBisBillingFormat.FormatCode));
        for (var i = 0; i < files.Count; i++)
        {
            var (bytes, format) = files[i];
            var sha = Sha(Convert.ToBase64String(bytes) + i);
            Run(world.Kernel, mail, new ReceiveInboundFile(Guid.NewGuid(), InboundChannel.Mailbox, sha, bytes.Length, s.New($"inbox FileName {i}") + ".xml", "application/xml", At.AddMinutes(i),
                InboundKinds.EInvoice, format, $"ar100-sender-{i}@tarnija.example", "inbox@demo.example", $"<ar100-{i}@tarnija.example>", Sha("raw" + i),
                new MailAuthentication(MailAuthResult.Pass, MailAuthResult.Pass, MailAuthResult.Pass)));
            var item = InboxIds.Item(BankWorld.Tenant, BankWorld.Company, sha);
            var parsed = PeppolBisBillingFormat.Instance.Parse(bytes);
            if (i < 2)
            {
                Assert.True(parsed.Invoice is not null, "The sentinel e-invoice must parse: " + string.Join("; ", parsed.Problems.Select(p => p.Message)));
            }

            var inbound = EInvoiceInboxWorker.InboundId(BankWorld.Tenant, BankWorld.Company, item);
            Command receive = i == 1
                ? new RecordDuplicateEInvoice(Guid.NewGuid(), inbound, "inbox", item.ToString("D"), sha, bytes.Length, format, parsed.Invoice!, parsed.Problems, null, BankWorld.VendorV)
                : new ReceiveEInvoice(Guid.NewGuid(), inbound, "inbox", item.ToString("D"), sha, bytes.Length, format, parsed.Invoice, parsed.Problems, null, parsed.Invoice is null ? null : BankWorld.VendorV, item);
            Run(world.Kernel, mail, receive);
        }

        // An upload by P with a sentinel file name.
        Run(world.Kernel, person, new ReceiveInboundFile(Guid.NewGuid(), InboundChannel.Upload, Sha("ar100 upload"), 100, s.New("inbox upload FileName") + ".pdf", "application/pdf", At, InboundKinds.Other));
        return new SentinelWorld(world, s);
    }

    /// <summary>The sentinels in an answer: every JSON string and property name (decoded, so escaping cannot hide one), and the raw text.</summary>
    private static IEnumerable<int> SentinelsIn(Answer answer)
    {
        var texts = new List<string> { answer.Text, answer.Redacted ?? "" };
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (key, value) in o)
                    {
                        texts.Add(key);
                        Walk(value);
                    }

                    break;
                case JsonArray a:
                    foreach (var item in a)
                    {
                        Walk(item);
                    }

                    break;
                case JsonValue v when v.TryGetValue<string>(out var text):
                    texts.Add(text);
                    break;
            }
        }

        Walk(answer.Body);
        return texts.SelectMany(t => SentinelPattern().Matches(t)).Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).Distinct();
    }

    [Fact]
    public async Task AR100_no_untrusted_sentinel_reaches_G_or_S_through_any_record_query_lookup_or_history_and_P_sees_them()
    {
        // [SCENARIO] AR100 for the bank, inbox and e-invoice channels (format-driven sentinel world).
        var (world, s) = BuildSentinelWorld();
        await using var app = await world.StartAsync();
        var client = app.GetTestClient();
        var catalog = world.Kernel.Catalog;

        // Every page of every query (with q as a sentinel's neighbours and a sentinel prefix, and every sortable column).
        var paths = new List<string>();
        foreach (var query in catalog.Queries.Concat(catalog.KernelQueries))
        {
            paths.Add($"/queries/{query.Name}?limit=500");
            paths.Add($"/queries/{query.Name}?limit=500&q=" + Uri.EscapeDataString("⟦AR"));
            paths.AddRange(query.Sortable.Select(column => $"/queries/{query.Name}?limit=500&sort={System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(column)}"));
        }

        paths.AddRange(catalog.Lookups.Select(l => $"/lookup/{l.Entity}?limit=50"));
        paths.AddRange(catalog.Lookups.Select(l => $"/lookup/{l.Entity}?limit=50&q=" + Uri.EscapeDataString("⟦AR")));

        // Every record the lists name, and its history.
        var records = new List<string>();
        foreach (var (query, entity) in new[] { ("bank-entry.list", "bank-entry"), ("inbox.items", "inbox-item"), ("e-invoice.inbound-list", "inbound-e-invoice"), ("bank-statement.list", "bank-statement") })
        {
            var rows = await OkAsync(client, $"/queries/{query}?limit=500", "P");
            records.AddRange(Arr(rows).Select(r => $"/records/{entity}/{Uri.EscapeDataString(Str(Obj(r)["id"]))}"));
        }

        Assert.True(records.Count >= 10, "The sweep must reach the sentinel world's records.");
        foreach (var record in records)
        {
            paths.Add(record);
            var stream = Str(Obj(await OkAsync(client, record, "P"))["stream"]);
            paths.Add($"/history/{stream}");
        }

        var seenByP = new HashSet<int>();
        var leaks = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var p = await GetAsync(client, path, "P");
            seenByP.UnionWith(SentinelsIn(p));
            foreach (var reader in new[] { "G", "S" })
            {
                var r = await GetAsync(client, path, reader);
                // Senders must be plain addresses (no sentinel brackets): their local part is the needle.
                if (r.Text.Contains("ar100-sender-", StringComparison.Ordinal))
                {
                    leaks.Add($"{reader} {path}: a mail sender address");
                }

                foreach (var n in SentinelsIn(r).Where(n => !s[n].Allowed))
                {
                    leaks.Add($"{reader} {path}: sentinel {n} from {s[n].Origin}");
                }
            }
        }

        Assert.True(leaks.Count == 0, $"Untrusted text reached a redacted reader ({leaks.Count}):\n{string.Join("\n", leaks.Take(80))}");

        // The sweep is not vacuous: P sees the untrusted members it must (names, texts, file names, senders, item names).
        string[] mustReachP =
        [
            "camt02 Dbtr/Nm", "camt08 Dbtr/Pty/Nm", "camt02 Ustrd 1", "einvoice Seller.Name", "einvoice Line.ItemName", "inbox FileName 0",
            "inbox upload FileName", "provenance reason (P)",
        ];
        foreach (var origin in mustReachP)
        {
            var n = s.Of(origin);
            Assert.True(seenByP.Contains(n), $"P must see sentinel {n} ({origin}) somewhere in the sweep.");
        }

        Assert.True(seenByP.Any(n => s[n].Allowed), "Allowed members (references, numbers) reach P too.");
        Assert.True(paths.Any(path => path.StartsWith("/queries/inbox.items", StringComparison.Ordinal)), "The sweep covers the inbox list.");
    }
}
