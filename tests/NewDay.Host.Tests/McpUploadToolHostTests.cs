using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpUploadKit;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/mcp-parity.md increment 3 (#578, uploads) on the real host with identity, the PostgreSQL kernel and the blob
/// store (needs Docker): <c>upload_bank_statement</c>, <c>upload_inbox_file</c> and <c>upload_attachment_content</c> run
/// their REST routes' own handlers, with the same authorization (MP22, MP33), the same redaction (MP30, agent-redaction
/// AR17), the same reasons (PV97) and the same answers (MP30, MP31, MP34); bad arguments are refused before the route runs
/// (MP32). P is the dev admin on the web app; G is P's MCP agent; both act in the demo company.
/// </summary>
public sealed class McpUploadToolHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string PersonScopes = "openid setup.admin payment.post customer.write sales.post inbox.write documents.write purchase.post vendor.write";

    /// <summary>G: may run <c>bank-statement.import</c> (payment.post), use <c>files.upload</c> (inbox.write) and <c>attachment.upload</c> (documents.write).</summary>
    private const string AgentScopes = "openid payment.post inbox.write documents.write";

    private const string UploadBankStatement = "upload_bank_statement";

    private const string UploadInboxFile = "upload_inbox_file";

    private const string UploadAttachmentContent = "upload_attachment_content";

    private const string Lhv = "LHV";

    private const string LhvIban = "EE367700771000000001";

    private const string S1 = "LHV-2026-11-578";

    private const string Reason = "November statement";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000000578c1");

    private static readonly Guid VendorV = new("00000000-0000-4000-8000-0000000578d1");

    private static TenantId Tenant => new(DevTenant.TenantId);

    private sealed record World(IdentityTestHost Host, PostgresKernel Kernel, string P, string G, string InvoiceRecord) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>
    /// Every shipped module; the demo company with LHV, customer C with SI-1 and SI-2 (agent-redaction G-BANK), vendor V
    /// with PI-1 (A-1001); S1 not imported. P signed in on the web app, G as P's MCP agent with <paramref name="agentScopes"/>.
    /// </summary>
    private async Task<World> StartAsync(string agentScopes = AgentScopes)
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [.. global::NewDay.Server.Distribution.Modules()],
            settings: ["Storage:BlobRoot=" + Path.Combine(Path.GetTempPath(), "newday-mcp-upload-" + Guid.NewGuid().ToString("N"))]);
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo,
                new CreateBankAccount(Guid.NewGuid(), Lhv, "LHV arveldus", LhvIban, EstonianAccounts.Bank, null, "LHVBEE22"),
                new NewDay.Modules.Sales.CreateCustomer(Guid.NewGuid(), CustomerC, "Klient C OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE110000001", "Tartu mnt 1, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
                new CreateVendor(Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic));
            await GivenAsync(kernel, Demo, new NewDay.Modules.Sales.PostSalesInvoice(Guid.NewGuid(), CustomerC, Nov5, [Line(3m, 100.00m), Line(1m, 50.00m, "Travel")]));
            await GivenAsync(kernel, Demo, new NewDay.Modules.Sales.PostSalesInvoice(Guid.NewGuid(), CustomerC, Nov5, [Line(1m, 100.00m)]));
            var posted = await kernel.ExecuteAsync(
                Seed(Demo),
                CommandPlan.Of(new PostPurchaseInvoice(Guid.NewGuid(), VendorV, "A-1001", new DateOnly(2026, 11, 3), Nov5, [new PurchaseLine("Paper", 2m, 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard, null)])),
                Ct);
            Assert.True(posted.Committed && posted.Succeeded, KernelJson.Canonical(posted.Errors));
            var invoiceRecord = PurchaseStreams.Invoice(new CompanyId(Demo), Assert.Single(posted.Numbers).Value).ToString();
            var p = (await host.SignInWebAsync(DevTenant.Admin, PersonScopes)).RequireAccessToken();
            var g = (await host.SignInMcpAsync(DevTenant.Admin, agentScopes)).RequireAccessToken();
            return new World(host, kernel, p, g, invoiceRecord);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>S1 of G-BANK (bank.md B100) for LHV as a camt.053.001.02 file: four lines with names and texts from outside.</summary>
    internal static byte[] S1File(string statementId = S1)
    {
        static string Entry(string amount, string direction, string date, string bankRef, string? name, string? iban, string? reference, string? text, string role) =>
            $"""
             <Ntry><Amt Ccy="EUR">{amount}</Amt><CdtDbtInd>{direction}</CdtDbtInd><Sts>BOOK</Sts><BookgDt><Dt>{date}</Dt></BookgDt><ValDt><Dt>{date}</Dt></ValDt><AcctSvcrRef>{bankRef}</AcctSvcrRef>
               <NtryDtls><TxDtls>
                 {(name is null && iban is null ? "" : $"<RltdPties>{(name is null ? "" : $"<{role}><Nm>{name}</Nm></{role}>")}{(iban is null ? "" : $"<{role}Acct><Id><IBAN>{iban}</IBAN></Id></{role}Acct>")}</RltdPties>")}
                 {(reference is null && text is null ? "" : $"<RmtInf>{(text is null ? "" : $"<Ustrd>{text}</Ustrd>")}{(reference is null ? "" : $"<Strd><CdtrRefInf><Ref>{reference}</Ref></CdtrRefInf></Strd>")}</RmtInf>")}
               </TxDtls></NtryDtls>
             </Ntry>
             """;
        return Encoding.UTF8.GetBytes(
            $"""
             <?xml version="1.0" encoding="UTF-8"?>
             <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
               <BkToCstmrStmt>
                 <GrpHdr><MsgId>MSG-578</MsgId><CreDtTm>2026-12-01T06:00:00</CreDtTm></GrpHdr>
                 <Stmt>
                   <Id>{statementId}</Id>
                   <FrToDt><FrDtTm>2026-11-01T00:00:00</FrDtTm><ToDtTm>2026-11-30T23:59:59</ToDtTm></FrToDt>
                   <Acct><Id><IBAN>{LhvIban}</IBAN></Id><Ccy>EUR</Ccy></Acct>
                   <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">1000.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-01</Dt></Dt></Bal>
                   <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">555.50</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-30</Dt></Dt></Bal>
             {Entry("434.00", "CRDT", "2026-11-10", "A1", "Kliendi OÜ", "EE097700771000000002", "13", null, "Dbtr")}
             {Entry("124.00", "CRDT", "2026-11-12", "A2", "Mari Maasikas", "EE097700771000000002", null, "Arve SI-2, viitenumber 26", "Dbtr")}
             {Entry("1000.00", "DBIT", "2026-11-20", "A3", "Tarnija AS", "EE382200221020145685", null, "A-1001", "Cdtr")}
             {Entry("2.50", "DBIT", "2026-11-30", "A4", null, null, null, "Teenustasu", "Cdtr")}
                 </Stmt>
               </BkToCstmrStmt>
             </Document>
             """);
    }

    /// <summary>JSON with non-ASCII text as it is, so a search for a name finds it.</summary>
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly string[] UntrustedTexts = ["Kliendi OÜ", "Mari Maasikas", "Arve SI-2", "viitenumber", "Tarnija AS", "Teenustasu"];

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static JsonObject FileArguments(byte[] file, string fileName, string? reason = Reason, bool? simulate = null)
    {
        var arguments = new JsonObject { ["fileName"] = fileName, ["content"] = Convert.ToBase64String(file) };
        if (reason is not null)
        {
            arguments["reason"] = reason;
        }

        if (simulate is { } value)
        {
            arguments["simulate"] = value;
        }

        return arguments;
    }

    private static async Task<JsonArray> StatementsAsync(World world) =>
        Arr(await OkAsync(world.Host, "/queries/bank-statement.list", world.P, DemoId));

    /// <summary>An answer without the command ids each upload draws anew (<c>Guid.CreateVersion7</c>), and without <c>redacted</c> (compared as a set).</summary>
    private static JsonObject Comparable(JsonObject answer)
    {
        var copy = Obj(answer.DeepClone());
        copy.Remove("redacted");
        foreach (var statement in Arr(copy["statements"]).Select(Obj))
        {
            statement.Remove("commandId");
        }

        return copy;
    }

    private static string[] Redacted(JsonObject answer) =>
        answer["redacted"] is JsonArray paths ? [.. paths.Select(p => Str(p)!).Order(StringComparer.Ordinal)] : [];

    private static void AssertSame(JsonNode expected, JsonNode actual, string what) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{what}{Environment.NewLine}expected: {expected.ToJsonString()}{Environment.NewLine}actual:   {actual.ToJsonString()}");

    /// <summary>
    /// <c>POST /commands/bank-statement.import</c> with a valid body (an empty statement of LHV) and a reason: what the
    /// command route answers <paramref name="token"/> in <paramref name="company"/>.
    /// </summary>
    private static async Task<HttpResponseMessage> PostImportAsync(World world, string token, string company)
    {
        var body = Because(new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["bankAccount"] = Lhv,
            ["iban"] = LhvIban,
            ["statementId"] = "LHV-EMPTY-1",
            ["fromDate"] = "2026-11-01",
            ["toDate"] = "2026-11-30",
            ["currency"] = "EUR",
            ["openingBalance"] = 0m,
            ["closingBalance"] = 0m,
            ["lines"] = new JsonArray(),
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/bank-statement.import")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        return await world.Host.Client.SendAsync(request, Ct);
    }

    // ---- MP30: a simulated upload --------------------------------------------------------------------------------------------

    [Fact]
    public async Task MP30_a_simulated_upload_answers_what_the_route_answers_redacted_as_AR17_and_writes_nothing()
    {
        // [SCENARIO] MP30
        await using var world = await StartAsync();
        var file = S1File();
        using var pResponse = await RestUploadAsync(world.Host.Client, "/bank/statements?simulate=true", world.P, file, "S1.xml", "application/xml", Reason);
        var p = await BodyAsync(pResponse, HttpStatusCode.OK, "P's simulated upload");
        using var gResponse = await RestUploadAsync(world.Host.Client, "/bank/statements?simulate=true", world.G, file, "S1.xml", "application/xml", Reason);
        var gRest = await BodyAsync(gResponse, HttpStatusCode.OK, "G's simulated upload over REST");
        await using var mcp = await ConnectAsync(world.Host.App, world.G, DemoId);

        var result = await CallAsync(mcp, UploadBankStatement, FileArguments(file, "S1.xml", simulate: true));

        var tool = Answered(result, "upload_bank_statement with simulate");

        // The route's answer to the same caller.
        AssertSame(Comparable(gRest), Comparable(tool), "The tool must answer what POST /bank/statements?simulate=true answers G.");
        Assert.Equal(Redacted(gRest), Redacted(tool));

        // P's answer after agent-redaction's projection (AR17): one statement, four preview lines, names and texts null.
        var expected = Comparable(p);
        foreach (var line in Arr(Obj(Assert.Single(Arr(expected["statements"])))["preview"]?["lines"]).Select(Obj))
        {
            line["counterpartyName"] = null;
            line["remittanceText"] = null;
        }

        AssertSame(expected, Comparable(tool), "The tool's answer must be P's with the untrusted members null.");
        var lines = Arr(Obj(Assert.Single(Arr(tool["statements"])))["preview"]?["lines"]);
        Assert.Equal(4, lines.Count);
        Assert.Equal(
            ["statements[].preview.lines[].counterpartyName", "statements[].preview.lines[].remittanceText"],
            Redacted(tool));
        Assert.True((bool?)tool["simulated"], "A simulated upload says so.");
        var text = tool.ToJsonString(Readable);
        Assert.All(UntrustedTexts, t => Assert.DoesNotContain(t, text, StringComparison.Ordinal));

        Assert.Empty(await StatementsAsync(world));
    }

    // ---- MP31: the import and its duplicate ----------------------------------------------------------------------------------

    [Fact]
    public async Task MP31_the_upload_imports_S1_as_B10_with_the_agent_and_its_reason_in_the_audit_and_the_same_call_again_is_the_duplicate()
    {
        // [SCENARIO] MP31 (B10; the duplicate as B99)
        await using var world = await StartAsync();
        var file = S1File();
        await using var mcp = await ConnectAsync(world.Host.App, world.G, DemoId);

        var first = Answered(await CallAsync(mcp, UploadBankStatement, FileArguments(file, "S1.xml")), "upload_bank_statement");

        Assert.Equal("sha256:" + Sha(file), Str(first["contentHash"]));
        Assert.NotEqual(true, (bool?)first["simulated"]);
        var statement = Obj(Assert.Single(Arr(first["statements"])));
        Assert.Equal((S1, LhvIban, Lhv, (bool?)true), (Str(statement["statementId"]), Str(statement["iban"]), Str(statement["bankAccount"]), (bool?)statement["committed"]));
        Assert.Empty(Arr(statement["errors"]));
        var state = (BankStatementState?)(await world.Kernel.GetStateAsync(Tenant, BankStreams.Statement(new CompanyId(Demo), Lhv, S1), Ct))?.State;
        Assert.Equal(((decimal?)1000.00m, (decimal?)555.50m, (int?)4), (state?.Statement.OpeningBalance, state?.Statement.ClosingBalance, state?.Statement.LineCount));

        // The audit names G, acting for P, with G's reason and the file as evidence.
        var audit = Assert.Single(await world.Kernel.FindAuditAsync(Tenant, [Guid.Parse(Str(statement["commandId"])!)], Ct));
        Assert.Equal(("bank-statement.import", ActorKind.Agent), (audit.CommandName, audit.Actor.Kind));
        Assert.Equal(new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), audit.OnBehalfOf);
        Assert.Equal(Reason, audit.Provenance.Reason);
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "file" && s.ContentHash == Str(first["contentHash"]));

        var again = Answered(await CallAsync(mcp, UploadBankStatement, FileArguments(file, "S1.xml")), "upload_bank_statement again");

        var repeated = Obj(Assert.Single(Arr(again["statements"])));
        Assert.Equal((S1, (bool?)false), (Str(repeated["statementId"]), (bool?)repeated["committed"]));
        Assert.Contains(Arr(repeated["errors"]).Select(Obj), e => Str(e["code"]) == BankErrors.StatementDuplicate);
        Assert.Single(await StatementsAsync(world));
    }

    // ---- MP22, decision 5: authorization is the route's ----------------------------------------------------------------------

    [Fact]
    public async Task MP22_an_agent_that_may_not_import_does_not_see_the_tool_and_a_call_gets_the_command_policys_refusal_before_its_arguments()
    {
        // [SCENARIO] MP22: G without payment.post. The content is not base64 and the name is empty: a refused agent learns
        // nothing about its arguments.
        await using var world = await StartAsync(agentScopes: "openid inbox.write documents.write");
        await using var mcp = await ConnectAsync(world.Host.App, world.G, DemoId);

        var names = await ToolNamesAsync(mcp);
        Assert.DoesNotContain(UploadBankStatement, names);
        Assert.Contains(UploadInboxFile, names);

        var result = await CallAsync(mcp, UploadBankStatement, new JsonObject { ["fileName"] = "", ["content"] = "@@notbase64", ["reason"] = Reason });

        var error = SingleError(result, "upload_bank_statement without bank-statement.import");
        Assert.NotEqual(ContractErrorCodes.InvalidPayload, Str(error["code"]));
        using var rest = await RestUploadAsync(world.Host.Client, "/bank/statements", world.G, S1File(), "S1.xml", "application/xml", Reason);
        var route = await ErrorAsync(rest, HttpStatusCode.Forbidden);
        using var command = await PostImportAsync(world, world.G, DemoId);
        var commandRefusal = await ErrorAsync(command, HttpStatusCode.Forbidden);
        Assert.Equal(Triple(commandRefusal), Triple(route));
        Assert.Equal(Triple(route), Triple(error));
        Assert.Empty(await StatementsAsync(world));
    }

    [Fact]
    public async Task Decision_5_a_caller_who_is_not_a_member_of_the_company_gets_the_refusal_POST_commands_gives()
    {
        // [SCENARIO] Decision 5, the bank route's refusal order: MapContract checks bank-statement.import first, so a
        // non-member gets the command access policy's refusal, exactly as POST /commands/bank-statement.import gives it.
        await using var world = await StartAsync();
        await GivenAsync(world.Kernel, SeededReadHost.Aurora, CompanyPlan(SeededReadHost.Aurora, "Aurora AS", "10005781"));
        var accountant = (await world.Host.SignInWebAsync(DevTenant.Accountant, "openid payment.post")).RequireAccessToken();
        var aurora = SeededReadHost.Aurora.ToString("D");

        using var rest = await RestUploadAsync(world.Host.Client, "/bank/statements", accountant, S1File(), "S1.xml", "application/xml", company: aurora);
        var route = await ErrorAsync(rest, HttpStatusCode.Forbidden);
        using var command = await PostImportAsync(world, accountant, aurora);
        var commandRefusal = await ErrorAsync(command, HttpStatusCode.Forbidden);

        Assert.Equal((commandRefusal.Code, commandRefusal.Field, commandRefusal.Rule, commandRefusal.Message), (route.Code, route.Field, route.Rule, route.Message));
    }

    [Fact]
    public async Task Decision_5_a_caller_who_is_not_a_member_of_the_company_gets_the_operation_refusal_on_the_inbox_and_attachment_uploads()
    {
        // Review of #578 increment 3, m2: MapContract checks files.upload and attachment.upload first, so a non-member gets
        // the access policy's operation refusal, no longer the read refusal (company-member) the handler gave first before.
        // The accountant's role (Bookkeeping) has neither operation: in Aurora, where it is no member, it gets exactly the
        // refusal it gets in the demo company, where it is one.
        await using var world = await StartAsync();
        await GivenAsync(world.Kernel, SeededReadHost.Aurora, CompanyPlan(SeededReadHost.Aurora, "Aurora AS", "10005782"));
        var accountant = (await world.Host.SignInWebAsync(DevTenant.Accountant, "openid payment.post")).RequireAccessToken();
        var aurora = SeededReadHost.Aurora.ToString("D");

        foreach (var path in new[] { "/files", "/attachments/content" })
        {
            using var member = await RestUploadAsync(world.Host.Client, path, accountant, Pdf(256, "m2-demo" + path), "P1.pdf", reason: Reason, company: DemoId);
            var operationRefusal = await ErrorAsync(member, HttpStatusCode.Forbidden);
            using var nonMember = await RestUploadAsync(world.Host.Client, path, accountant, Pdf(256, "m2-aurora" + path), "P1.pdf", reason: Reason, company: aurora);
            var route = await ErrorAsync(nonMember, HttpStatusCode.Forbidden);

            Assert.Equal((operationRefusal.Code, operationRefusal.Field, operationRefusal.Rule), (route.Code, route.Field, route.Rule));
            Assert.NotEqual("company-member", route.Rule);
        }
    }

    [Fact]
    public async Task MP33_an_agent_without_files_upload_or_attachment_upload_gets_the_operations_refusal_before_its_arguments()
    {
        // [SCENARIO] MP33's last sentence, and the same for the attachment upload.
        await using var world = await StartAsync(agentScopes: "openid payment.post");
        await using var mcp = await ConnectAsync(world.Host.App, world.G, DemoId);
        var names = await ToolNamesAsync(mcp);
        Assert.Contains(UploadBankStatement, names);

        foreach (var (tool, path) in new[] { (UploadInboxFile, "/files"), (UploadAttachmentContent, "/attachments/content") })
        {
            Assert.DoesNotContain(tool, names);

            var result = await CallAsync(mcp, tool, new JsonObject { ["fileName"] = "", ["content"] = "@@notbase64", ["reason"] = Reason });

            var error = SingleError(result, tool + " without its operation");
            Assert.NotEqual(ContractErrorCodes.InvalidPayload, Str(error["code"]));
            using var rest = await RestUploadAsync(world.Host.Client, path, world.G, Pdf(256, tool), "P1.pdf", reason: Reason);
            Assert.Equal(Triple(await ErrorAsync(rest, HttpStatusCode.Forbidden)), Triple(error));
        }
    }

    // ---- Reasons -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Decision_5_an_agents_upload_without_a_reason_is_refused_as_over_REST_and_nothing_is_written()
    {
        // ProvenanceEnvelope.ReadUploadReason: the agent gives reason as over REST (PV97).
        await using var world = await StartAsync();
        await using var mcp = await ConnectAsync(world.Host.App, world.G, DemoId);

        var result = await CallAsync(mcp, UploadBankStatement, FileArguments(S1File(), "S1.xml", reason: null));

        var error = SingleError(result, "upload_bank_statement without a reason");
        Assert.Equal((KernelErrorCodes.ReasonRequired, "reason", "agent-reason"), Triple(error));
        using var rest = await RestUploadAsync(world.Host.Client, "/bank/statements", world.G, S1File(), "S1.xml", "application/xml");
        Assert.Equal(Triple(await ErrorAsync(rest, HttpStatusCode.BadRequest)), Triple(error));
        Assert.Empty(await StatementsAsync(world));
    }

    // ---- MP32: refused before the route runs ---------------------------------------------------------------------------------

    [Fact]
    public async Task MP32_bad_content_an_empty_name_and_a_file_one_byte_over_10_MiB_are_refused_before_the_route_and_nothing_is_written()
    {
        // [SCENARIO] MP32 over MCP.
        await using var world = await StartAsync();
        await using var mcp = await ConnectAsync(world.Host.App, world.G, DemoId);

        var notBase64 = SingleError(await CallAsync(mcp, UploadBankStatement, new JsonObject { ["fileName"] = "S1.xml", ["content"] = "@@notbase64", ["reason"] = Reason }), "content @@notbase64");
        Assert.Equal((ContractErrorCodes.InvalidPayload, "content", "base64"), Triple(notBase64));

        var noName = SingleError(await CallAsync(mcp, UploadBankStatement, FileArguments(S1File(), "")), "an empty file name");
        Assert.Equal((ContractErrorCodes.InvalidPayload, "fileName", "file-name"), Triple(noName));

        var tooLarge = SingleError(await CallAsync(mcp, UploadBankStatement, FileArguments(PaddedXml(S1File(), McpUploadsLimit + 1), "S1.xml")), "a file of 10 MiB + 1 byte");
        Assert.Equal((ContractErrorCodes.InvalidPayload, "content", "mcp-file-size"), Triple(tooLarge));
        Assert.Equal("10485760", Str(tooLarge["args"]?["max"]));
        Assert.Contains("REST API", Str(tooLarge["message"]), StringComparison.Ordinal);

        Assert.Empty(await StatementsAsync(world));
    }

    [Fact]
    public async Task MP32_a_file_of_exactly_10_MiB_reaches_the_route_which_reads_it()
    {
        // Under 10 MiB the route's own limits never bite: the route reads the statement and previews its four lines.
        await using var world = await StartAsync();
        await using var mcp = await ConnectAsync(world.Host.App, world.G, DemoId);
        var file = PaddedXml(S1File(), McpUploadsLimit);

        var answer = Answered(await CallAsync(mcp, UploadBankStatement, FileArguments(file, "S1.xml", simulate: true)), "a file of exactly 10 MiB");

        Assert.Equal("sha256:" + Sha(file), Str(answer["contentHash"]));
        Assert.Equal(4, Arr(Obj(Assert.Single(Arr(answer["statements"])))["preview"]?["lines"]).Count);
        Assert.Empty(await StatementsAsync(world));
    }

    private const long McpUploadsLimit = global::NewDay.Contracts.McpUploads.MaxFileBytes;

    // ---- MP34: the attachment upload, then attachment.add --------------------------------------------------------------------

    [Fact]
    public async Task MP34_the_attachment_upload_answers_as_REST_and_attachment_add_links_its_answer_to_PI_1()
    {
        // [SCENARIO] MP34
        await using var world = await StartAsync();
        await using var mcp = await ConnectAsync(world.Host.App, world.G, DemoId);
        var pdf = Pdf(1024, "MP34");

        var answer = Answered(await CallAsync(mcp, UploadAttachmentContent, new JsonObject { ["fileName"] = "leping 1.pdf", ["content"] = Convert.ToBase64String(pdf) }), "upload_attachment_content");

        Assert.Equal((Sha(pdf), 1024L, "application/pdf", "leping 1.pdf", (bool?)false), (Str(answer["sha256"]), (long?)answer["length"] ?? -1, Str(answer["mediaType"]), Str(answer["fileName"]), (bool?)answer["duplicate"]));

        // REST answers the same for the same bytes and name (now a duplicate of the agent's upload).
        using var rest = await RestUploadAsync(world.Host.Client, AttachmentUploads.Route, world.P, pdf, "leping 1.pdf");
        var restAnswer = await BodyAsync(rest, HttpStatusCode.OK, "P's upload of the same bytes");
        Assert.True((bool?)restAnswer["duplicate"], "The company has the bytes already.");
        restAnswer.Remove("duplicate");
        var toolAnswer = Obj(answer.DeepClone());
        toolAnswer.Remove("duplicate");
        AssertSame(restAnswer, toolAnswer, "The tool's UploadedContent must be the route's.");

        var added = Answered(
            await CallAsync(mcp, "attachment_add", Because(new JsonObject
            {
                ["commandId"] = Guid.NewGuid(),
                ["record"] = world.InvoiceRecord,
                ["sha256"] = Str(answer["sha256"]),
                ["length"] = (long?)answer["length"],
                ["fileName"] = Str(answer["fileName"]),
                ["mediaType"] = Str(answer["mediaType"]),
            }, "The signed contract for PI-1")),
            "attachment_add");
        Assert.True((bool?)added["committed"], added.ToJsonString());

        var attachments = Arr(await OkAsync(world.Host, $"/queries/{DocumentReadNames.AttachmentsQuery}?record={Uri.EscapeDataString(world.InvoiceRecord)}", world.P, DemoId));
        var row = Obj(Assert.Single(attachments));
        Assert.Equal((Sha(pdf), "application/pdf", "upload"), (Str(row["sha256"]), Str(row["mediaType"]), Str(row["source"])));
    }
}
