using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.BankRules;

/// <summary>
/// The givens of docs/specs/bank-entry-rules.md on the host rig: G-BANK in the demo company (LHV on 1020, customer C
/// <i>Acme OÜ</i> with SI-1 434.00 and SI-2 124.00, vendor V, PM-1 1000.00 to V unlinked) and the statements S1 and S3 as
/// camt.053 files.
/// </summary>
internal static class BankRuleHostGivens
{
    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000b0c1");
    public static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000b0e1");

    public const string CustomerName = "Acme OÜ";
    public const string Lhv = "LHV";
    public const string LhvIban = "EE367700771000000001";
    public const string S1Id = "LHV-2026-11-001";
    public const string S3Id = "LHV-2026-11-003";

    public static TenantId Tenant => new(DevTenant.TenantId);

    public static CompanyId Company => new(Demo);

    public static Guid EntryOf(string statementId, int line) => BankEntries.Id(Tenant, Company, Lhv, statementId, line);

    public static Guid X1 => EntryOf(S3Id, 1);

    public static Guid L3 => EntryOf(S1Id, 3);

    private static string Entry(string amount, string direction, string date, string bankReference, string details = "") =>
        $"""
                <Ntry>
                  <Amt Ccy="EUR">{amount}</Amt><CdtDbtInd>{direction}</CdtDbtInd><Sts>BOOK</Sts>
                  <BookgDt><Dt>{date}</Dt></BookgDt><ValDt><Dt>{date}</Dt></ValDt>
                  <AcctSvcrRef>{bankReference}</AcctSvcrRef>{details}
                </Ntry>
        """;

    private static string Statement(string id, string from, string to, string opening, string closing, string entries) =>
        $"""
              <Stmt>
                <Id>{id}</Id>
                <FrToDt><FrDtTm>{from}T00:00:00</FrDtTm><ToDtTm>{to}T23:59:59</ToDtTm></FrToDt>
                <Acct><Id><IBAN>{LhvIban}</IBAN></Id><Ccy>EUR</Ccy></Acct>
                <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">{opening}</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>{from}</Dt></Dt></Bal>
                <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">{closing}</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>{to}</Dt></Dt></Bal>
        {entries}
              </Stmt>
        """;

    /// <summary>S1 of bank.md: 1–30 Nov, opening 1000.00, L1–L4, closing 555.50.</summary>
    public static string S1 => Statement(S1Id, "2026-11-01", "2026-11-30", "1000.00", "555.50",
        Entry("434.00", "CRDT", "2026-11-10", "A1",
            """<NtryDtls><TxDtls><RltdPties><Dbtr><Nm>Acme OÜ</Nm></Dbtr><DbtrAcct><Id><IBAN>EE097700771000000002</IBAN></Id></DbtrAcct></RltdPties><RmtInf><Strd><CdtrRefInf><Tp><CdOrPrtry><Cd>SCOR</Cd></CdOrPrtry></Tp><Ref>13</Ref></CdtrRefInf></Strd></RmtInf></TxDtls></NtryDtls>""")
        + Entry("124.00", "CRDT", "2026-11-12", "A2",
            """<NtryDtls><TxDtls><RltdPties><Dbtr><Nm>Acme OÜ</Nm></Dbtr><DbtrAcct><Id><IBAN>EE097700771000000002</IBAN></Id></DbtrAcct></RltdPties><RmtInf><Ustrd>Arve SI-2, viitenumber 26</Ustrd></RmtInf></TxDtls></NtryDtls>""")
        + Entry("1000.00", "DBIT", "2026-11-20", "A3",
            """<NtryDtls><TxDtls><Refs><EndToEndId>PM-1</EndToEndId></Refs><RltdPties><Cdtr><Nm>Tarnija AS</Nm></Cdtr><CdtrAcct><Id><IBAN>EE382200221020145685</IBAN></Id></CdtrAcct></RltdPties><RmtInf><Ustrd>A-1001</Ustrd></RmtInf></TxDtls></NtryDtls>""")
        + Entry("2.50", "DBIT", "2026-11-30", "A4", """<NtryDtls><TxDtls><RmtInf><Ustrd>Teenustasu</Ustrd></RmtInf></TxDtls></NtryDtls>"""));

    /// <summary>S3: 25 Nov, opening 555.50, one line X1 +124.00 with bank reference X1 and nothing else, closing 679.50.</summary>
    public static string S3 => Statement(S3Id, "2026-11-25", "2026-11-25", "555.50", "679.50", Entry("124.00", "CRDT", "2026-11-25", "X1"));

    public static byte[] File(params string[] statements) => Encoding.UTF8.GetBytes(
        $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>MSG-BER-{statements.Length}-{statements[0].Length}</MsgId><CreDtTm>2026-12-01T06:00:00</CreDtTm></GrpHdr>
        {string.Concat(statements)}
          </BkToCstmrStmt>
        </Document>
        """);

    /// <summary>The same S1 and S3 as kernel commands, for givens run on the kernel directly.</summary>
    public static ImportBankStatement S3Command() =>
        new(Guid.NewGuid(), Lhv, LhvIban, S3Id, new DateOnly(2026, 11, 25), new DateOnly(2026, 11, 25), "EUR", 555.50m, 679.50m,
            [new BankStatementLine(new DateOnly(2026, 11, 25), 124.00m, new DateOnly(2026, 11, 25), "X1", null, null, null, null, null)]);
}

/// <summary>
/// docs/specs/bank-entry-rules.md on the real host with identity and the PostgreSQL kernel (#549; needs Docker): BER16 (the
/// simulated upload previews the bound provider's proposal with <c>proposedBy</c> and the party's name, writes nothing, and
/// the real upload commits the same), BER30 (a two-statement upload under a provider whose answers are invalid refuses each
/// statement <c>kernel.rule-result-invalid</c>), BER52 (G-MATCHER: a service client whose only grant is
/// <c>bank-entry.propose</c> is refused <c>auth.not-permitted</c> on other payment-scope commands and writes nothing, its
/// proposal commits and reads back as BER41; a person whose token lacks <c>payment.post</c> is refused
/// <c>auth.missing-scope</c>) and BER53 (agent G's proposal records G's actor, which the identity directory names). The
/// toy providers come from <see cref="BankRuleHostToys"/>.
/// </summary>
public sealed class BankEntryRulesHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Slot = "bank.entry-proposal";
    private const string AdminScopes = "openid setup.admin payment.post customer.write sales.post vendor.write purchase.post";
    private const string ToyCustom = "custom";

    private sealed record Rig(IdentityTestHost Host, string Database, PostgresKernel Kernel, string AdminToken, string Si1, string Si2) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static async Task<ExecutionResult> SeedAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(Seed(Demo), CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"Given {ContractNameAttribute.Of(command.GetType())} must commit; got {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    private static string InvoiceNo(ExecutionResult result) => result.Events.Select(e => e.Event).OfType<global::NewDay.Modules.Sales.SalesInvoicePosted>().Single().No;

    /// <summary>The host with the shipped modules and the toys, the demo company and G-BANK.</summary>
    private async Task<Rig> StartAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        // BER16 and BER52 count every row the kernel writes. The inbox poll of the shipped modules gives Demo its address one
        // interval after the start (a minute by default), so here its first pass comes long after any test has ended (#956).
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            database,
            modules: [.. global::NewDay.Server.Distribution.Modules(), new BankRuleHostToys()],
            settings: [global::NewDay.Modules.Documents.Inbox.InboxServer.PollIntervalKey + "=12:00:00"]);
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(BankRuleHostGivens.Tenant, Demo, 2026));
            await SeedAsync(kernel, new CreateBankAccount(Guid.NewGuid(), BankRuleHostGivens.Lhv, "LHV arveldus", BankRuleHostGivens.LhvIban, EstonianAccounts.Bank, null, "LHVBEE22"));
            await SeedAsync(kernel, Customer(BankRuleHostGivens.CustomerC, BankRuleHostGivens.CustomerName, "10000001"));
            await SeedAsync(kernel, new CreateVendor(Guid.NewGuid(), BankRuleHostGivens.VendorV, "Tarnija AS", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic));
            var si1 = InvoiceNo(await SeedAsync(kernel, new global::NewDay.Modules.Sales.PostSalesInvoice(Guid.NewGuid(), BankRuleHostGivens.CustomerC, Nov5, [Line(3m, 100.00m), Line(1m, 50.00m, "Travel")])));
            var si2 = InvoiceNo(await SeedAsync(kernel, new global::NewDay.Modules.Sales.PostSalesInvoice(Guid.NewGuid(), BankRuleHostGivens.CustomerC, Nov5, [Line(1m, 100.00m)])));
            await SeedAsync(kernel, new RecordMadePayment(Guid.NewGuid(), BankRuleHostGivens.VendorV, new DateOnly(2026, 11, 20), EstonianAccounts.Bank, 1000.00m, null, null, null, null));

            // BER16 and BER52 count every row the kernel writes before and after a step. The number series index writes in Demo
            // after it was created, on a slow runner seconds later (#956), so it has run before the rig is handed out.
            await NumberSeriesIndexWait.IndexedAsync(kernel, BankRuleHostGivens.Tenant, Demo);
            var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
            return new Rig(host, database, kernel, admin, si1, si2);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task BindAsync(Rig rig, string provider) =>
        _ = await PostCommandAsync(rig.Host, rig.AdminToken, "rule-binding.set", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["slot"] = Slot,
            ["provider"] = provider,
        }, DemoId);

    private static Task HintAsync(Rig rig, string bankReference, string documentNo, decimal amount) =>
        SeedAsync(rig.Kernel, new SetToyBankHintJson(Guid.NewGuid(), bankReference,
            BankRuleHostToys.Match(BankProposalKind.RecordReceived, ToyCustom, SalesStreams.Party(BankRuleHostGivens.CustomerC), null, [new PaymentApplication(documentNo, amount)])));

    private static async Task<HttpResponseMessage> UploadAsync(Rig rig, byte[] file, string query = "")
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        content.Add(part, "file", "statement.xml");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bank/statements" + query) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", rig.AdminToken);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await rig.Host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonObject[]> StatementsAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {body}");
        return [.. Arr(Obj(JsonNode.Parse(body))["statements"]).Select(Obj)];
    }

    private static async Task<long> CountAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct) ?? 0L, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>What a write would grow: events, audit, command and plan logs, record versions, journal, number sequences.</summary>
    private static async Task<long[]> WrittenAsync(string database) =>
    [
        await CountAsync(database, "SELECT count(*) FROM event"),
        await CountAsync(database, "SELECT count(*) FROM audit_record"),
        await CountAsync(database, "SELECT count(*) FROM command_log"),
        await CountAsync(database, "SELECT count(*) FROM plan_log"),
        await CountAsync(database, "SELECT count(*) FROM record_version"),
        await CountAsync(database, "SELECT count(*) FROM journal_entry"),
        await CountAsync(database, "SELECT coalesce(sum(last_sequence), 0) FROM number_series"),
    ];

    private static async Task<BankEntryState?> EntryAsync(Rig rig, Guid entryId) =>
        (await rig.Kernel.GetStateAsync(BankRuleHostGivens.Tenant, BankStreams.Entry(BankRuleHostGivens.Company, entryId), Ct))?.State as BankEntryState;

    private static async Task<BankStatementState?> StatementAsync(Rig rig, string statementId) =>
        (await rig.Kernel.GetStateAsync(BankRuleHostGivens.Tenant, BankStreams.Statement(BankRuleHostGivens.Company, BankRuleHostGivens.Lhv, statementId), Ct))?.State as BankStatementState;

    /// <summary>A JSON member by name, ignoring case (the wire is camelCase; the kernel's JSON may differ).</summary>
    private static JsonNode? Member(JsonNode? node, string name) =>
        node is JsonObject o ? o.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value : null;

    private static string Token(JsonNode? node) =>
        (node is JsonValue v ? v.ToString() : node?.ToJsonString() ?? "").Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal).ToUpperInvariant();

    /// <summary>A proposal's kind, rule, party id, applications and provider, normalised so the wire and the kernel's JSON compare.</summary>
    private static string Shape(JsonNode? proposal)
    {
        Assert.NotNull(proposal);
        var party = Member(proposal, "party");
        var applications = Member(proposal, "applications") is JsonArray a
            ? string.Join(";", a.Select(x => $"{Member(x, "documentNo")}={Member(x, "amount")!.GetValue<decimal>():0.00}"))
            : "";
        return string.Join("|", Token(Member(proposal, "kind")), Member(proposal, "rule")?.ToString(), Member(party, "id")?.ToString(), applications, Member(proposal, "provider")?.ToString());
    }

    private static string ExpectedShape(string documentNo, decimal amount, string? provider) =>
        string.Join("|", "RECORDRECEIVED", ToyCustom, BankRuleHostGivens.CustomerC.ToString("D"), $"{documentNo}={amount:0.00}", provider);

    // ==== BER16 ===============================================================================================================

    [Fact]
    public async Task BER16_the_simulated_upload_previews_the_bound_providers_proposal_writes_nothing_and_the_upload_commits_the_same()
    {
        // [SCENARIO] BER16: BER10's binding and hint record (toy.hint; X1 → received from C, custom, [SI-2 124.00]).
        await using var rig = await StartAsync();
        await BindAsync(rig, BankRuleHostToys.Hint);
        await HintAsync(rig, "X1", rig.Si2, 124.00m);
        var file = BankRuleHostGivens.File(BankRuleHostGivens.S3);
        var before = await WrittenAsync(rig.Database);

        using var simulated = await UploadAsync(rig, file, "?simulate=true");

        var statement = Assert.Single(await StatementsAsync(simulated));
        Assert.Empty(Arr(statement["errors"]));
        var line = Obj(Assert.Single(Arr(Obj(statement["preview"])["lines"])));
        Assert.Equal("X1", Str(line["bankReference"]));
        Assert.Equal(ExpectedShape(rig.Si2, 124.00m, BankRuleHostToys.Hint), Shape(line["proposal"]));
        Assert.Equal(BankRuleHostToys.HintTitle, Str(line["proposedBy"]));
        Assert.Equal(BankRuleHostGivens.CustomerName, Str(line["proposalPartyName"]));
        Assert.Equal(before, await WrittenAsync(rig.Database));
        Assert.Null(await StatementAsync(rig, BankRuleHostGivens.S3Id));

        using var real = await UploadAsync(rig, file);

        Assert.True((bool?)Assert.Single(await StatementsAsync(real))["committed"]);
        var entry = Assert.IsType<BankEntryState>(await EntryAsync(rig, BankRuleHostGivens.X1));
        Assert.Equal(Shape(line["proposal"]), Shape(JsonSerializer.SerializeToNode(entry.Entry.Proposal, KernelJson.Options)));
    }

    // ==== BER30 ===============================================================================================================

    [Fact]
    public async Task BER30_an_upload_of_S1_and_S3_under_toy_wrong_direction_refuses_each_statement_and_imports_neither()
    {
        // [SCENARIO] BER30 (B99's upload; BER20's binding).
        await using var rig = await StartAsync();
        await BindAsync(rig, BankRuleHostToys.WrongDirection);

        using var response = await UploadAsync(rig, BankRuleHostGivens.File(BankRuleHostGivens.S1, BankRuleHostGivens.S3));

        var statements = await StatementsAsync(response);
        Assert.Equal([BankRuleHostGivens.S1Id, BankRuleHostGivens.S3Id], statements.Select(s => Str(s["statementId"])).ToArray());
        foreach (var statement in statements)
        {
            Assert.False((bool?)statement["committed"] ?? false, statement.ToJsonString());
            var error = Obj(Assert.Single(Arr(statement["errors"]), e => Str(Obj(e)["code"]) == KernelErrorCodes.RuleResultInvalid));
            Assert.Equal(Slot, Str(Member(error["args"], "slot")));
            Assert.Equal(BankRuleHostToys.WrongDirection, Str(Member(error["args"], "provider")));
        }

        Assert.Null(await StatementAsync(rig, BankRuleHostGivens.S1Id));
        Assert.Null(await StatementAsync(rig, BankRuleHostGivens.S3Id));
        Assert.Null(await EntryAsync(rig, BankRuleHostGivens.X1));
        Assert.Null(await EntryAsync(rig, BankRuleHostGivens.EntryOf(BankRuleHostGivens.S1Id, 1)));
    }

    // ==== BER52 / BER53 =======================================================================================================

    private const string AcmeRecon = "acme-recon";

    /// <summary>
    /// G-MATCHER: the dev service client becomes <c>acme-recon</c>, whose only grant in the demo company is a role with the
    /// permission set of the single pattern <c>bank-entry.propose</c>.
    /// </summary>
    private static Task MatcherAsync(Rig rig) => rig.Host.UpdateIdentityAsync(async db =>
    {
        var tenant = DevTenant.TenantId;
        db.PermissionSets.Add(new PermissionSetRecord { Id = Guid.NewGuid(), TenantId = tenant, Name = "Matcher", Commands = ["bank-entry.propose"] });
        db.Roles.Add(new RoleRecord { Id = Guid.NewGuid(), TenantId = tenant, Name = "Matcher", PermissionSets = ["Matcher"] });
        db.RoleAssignments.RemoveRange(await db.RoleAssignments.Where(a => a.TenantId == tenant && a.PrincipalId == DevTenant.ServicePrincipalId).ToListAsync(Ct));
        db.RoleAssignments.Add(new RoleAssignmentRecord
        {
            Id = Guid.NewGuid(),
            TenantId = tenant,
            PrincipalId = DevTenant.ServicePrincipalId,
            Role = "Matcher",
            Companies = [Demo],
            ValidFrom = new DateOnly(2026, 1, 1),
        });
        (await db.Clients.SingleAsync(c => c.ClientId == DevTenant.ServiceClientId, Ct)).DisplayName = AcmeRecon;
    });

    /// <summary>BER40's proposal of X1 as the REST body: received from C, [SI-2 124.00].</summary>
    private static JsonObject Ber40Body(Rig rig, string source, string? externalRef) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["entryId"] = BankRuleHostGivens.X1,
        ["kind"] = "record-received",
        ["partyId"] = BankRuleHostGivens.CustomerC,
        ["applications"] = new JsonArray(new JsonObject { ["documentNo"] = rig.Si2, ["amount"] = 124.00m }),
        ["source"] = source,
        ["externalRef"] = externalRef,
    };

    private static JsonObject Body(Command command) => Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(command, command.GetType(), ContractJson.Options));

    private static async Task<TypedError> RefusedCommandAsync(Rig rig, string token, string contractName, JsonObject body, HttpStatusCode status)
    {
        using var response = await rig.Host.PostCommandAsync("/commands/" + contractName, token, DemoId, Because(body).ToJsonString());
        return await ErrorAsync(response, status);
    }

    private static async Task<JsonObject> X1RecordAsync(Rig rig, string token) =>
        Obj(Obj(await OkAsync(rig.Host, "/records/bank-entry/" + BankRuleHostGivens.X1.ToString("D"), token, DemoId))["values"]);

    /// <summary>The actor id a record field holds: the id itself, or an object's <c>id</c>.</summary>
    private static string? ActorIdOf(JsonNode? node) => node is JsonObject o ? Str(Member(o, "id")) : Str(node);

    [Fact]
    public async Task BER52_the_matcher_is_refused_not_permitted_on_other_payment_commands_its_proposal_commits_and_P_without_payment_post_is_refused()
    {
        // [SCENARIO] BER52 (and BER41's record on the host).
        await using var rig = await StartAsync();
        await SeedAsync(rig.Kernel, BankRuleHostGivens.S3Command());
        using (var s1 = await UploadAsync(rig, BankRuleHostGivens.File(BankRuleHostGivens.S1)))
        {
            Assert.True((bool?)Assert.Single(await StatementsAsync(s1))["committed"]);
        }

        await MatcherAsync(rig);
        var acme = await OAuthFlow.ClientCredentialsAsync(rig.Host.Client, NewDayScopes.PaymentPost);
        Assert.Contains(NewDayScopes.PaymentPost, acme.Scopes);
        var token = acme.RequireAccessToken();
        var before = await WrittenAsync(rig.Database);

        var refused = new[]
        {
            ("payment.record-received", Body(new RecordReceivedPayment(Guid.NewGuid(), BankRuleHostGivens.CustomerC, new DateOnly(2026, 11, 25), EstonianAccounts.Bank, 124.00m, null, null, [new PaymentApplication(rig.Si2, 124.00m)], BankRuleHostGivens.X1))),
            ("bank-entry.match-payment", Body(new MatchBankEntryToPayment(Guid.NewGuid(), BankRuleHostGivens.L3, "PM-1"))),
            ("bank-statement.import", Body(BankRuleHostGivens.S3Command() with { StatementId = "LHV-2026-11-009" })),
        };
        foreach (var (contract, body) in refused)
        {
            var error = await RefusedCommandAsync(rig, token, contract, body, HttpStatusCode.Forbidden);
            Assert.True(error.Code == AccessErrorCodes.NotPermitted, $"{contract}: expected {AccessErrorCodes.NotPermitted}, got {error.Code} ({error.Message})");
        }

        Assert.Equal(before, await WrittenAsync(rig.Database));
        Assert.Equal(BankEntryStatus.Open, (await EntryAsync(rig, BankRuleHostGivens.X1))!.Status);

        var proposed = await PostCommandAsync(rig.Host, token, "bank-entry.propose", Ber40Body(rig, AcmeRecon, "RUN-77"), DemoId);
        Assert.True(proposed.Committed);

        var record = await X1RecordAsync(rig, rig.AdminToken);
        Assert.Equal("External: " + AcmeRecon, Str(record["proposedBy"]));
        Assert.Equal("RUN-77", Str(record["proposalExternalRef"]));
        var actor = ActorIdOf(record["proposedByActor"]);
        Assert.Equal(DevTenant.ServicePrincipalId.ToString("D"), actor);
        Assert.Equal(AcmeRecon, Str(Obj(await OkAsync(rig.Host, "/principals/" + actor, rig.AdminToken, DemoId))["name"]));

        var accountant = await rig.Host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");
        Assert.DoesNotContain(NewDayScopes.PaymentPost, accountant.Scopes);
        var missing = await RefusedCommandAsync(rig, accountant.RequireAccessToken(), "bank-entry.propose", Ber40Body(rig, "manual", null), HttpStatusCode.Forbidden);
        Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.PaymentPost), (missing.Code, missing.Rule));
    }

    [Fact]
    public async Task BER53_agent_Gs_proposal_records_Gs_actor_and_the_directory_names_it()
    {
        // [SCENARIO] BER53: agent G acts for P (the dev accountant, Bookkeeping) through the MCP client.
        await using var rig = await StartAsync();
        await SeedAsync(rig.Kernel, BankRuleHostGivens.S3Command());
        var agent = await rig.Host.SignInMcpAsync(DevTenant.Accountant, "openid " + NewDayScopes.PaymentPost);
        Assert.Contains(NewDayScopes.PaymentPost, agent.Scopes);

        var result = await PostCommandAsync(rig.Host, agent.RequireAccessToken(), "bank-entry.propose", Ber40Body(rig, "agent-g", null), DemoId);

        Assert.True(result.Committed);
        var proposed = Assert.Single(await rig.Kernel.ReadLogAsync(Ct), e => e.Event.GetType().Name == "BankEntryProposed");
        var proposedBy = Assert.IsType<Actor>(proposed.Event.GetType().GetProperty("ProposedBy")!.GetValue(proposed.Event));
        Assert.Equal(new Actor(DevTenant.McpAgentId.ToString("D"), ActorKind.Agent), proposedBy);

        var record = await X1RecordAsync(rig, rig.AdminToken);
        Assert.Equal("External: agent-g", Str(record["proposedBy"]));
        Assert.Equal(proposedBy.Id, ActorIdOf(record["proposedByActor"]));
        var principal = Obj(await OkAsync(rig.Host, "/principals/" + proposedBy.Id, rig.AdminToken, DemoId));
        Assert.Equal("agent", Str(principal["kind"]));
        Assert.False(string.IsNullOrWhiteSpace(Str(principal["name"])));
        Assert.NotEqual(proposedBy.Id, Str(principal["name"]));
        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), Str(Obj(principal["onBehalfOf"])["id"]));
    }
}
