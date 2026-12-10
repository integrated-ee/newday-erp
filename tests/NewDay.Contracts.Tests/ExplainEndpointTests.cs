using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;
using KernelExplainRequest = NewDay.Kernel.ExplainRequest;
using KernelExplainService = NewDay.Kernel.IExplainService;

namespace NewDay.Contracts.Tests;

/// <summary>
/// <c>POST /explain</c> (spec #119 section A, slice 1 E1/E2) through the real host: the kernel's
/// explanation of a document, a balance, an entry or a line, mapped to <see cref="ExplanationResponse"/>.
/// </summary>
public sealed class ExplainEndpointTests
{
    [Fact]
    public async Task Explaining_a_toy_invoice_returns_its_entry_lines_command_actor_time_and_events()
    {
        // [SCENARIO] E1 (source document side): explaining invoice INV-0001 must walk back to the one
        // entry posted for it (2026-11-30, revenue 3000 credit 150.00, receivables 1100 debit 150.00 EUR),
        // the command toy.issue-invoice by agent-7 for person-3 at 09:00 UTC, and the event on stream
        // "toy.invoice/INV-0001" that leads back to the document. Streams are "category/key" on the wire.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        var target = Obj(body["target"]);
        Assert.Equal("document", Str(target["kind"]));
        Assert.Equal("INV-0001", Str(target["documentNo"]));
        Assert.Equal(1m, Num(body["entryCount"]));
        Assert.False(Bool(body["truncated"]), "A single entry fits on the first page.");
        Assert.Equal("EUR", Str(body["currency"]));

        var entry = Obj(Assert.Single(Arr(body["entries"])));
        Assert.Equal(books.InvoiceSequence, (long)Num(entry["sequence"]));
        Assert.Equal("2026-11-30", Str(entry["postingDate"]));
        Assert.Equal("INV-0001", Str(entry["documentNo"]));
        var lines = Arr(entry["lines"]).Select(Obj).ToArray();
        Assert.Equal(
            new[] { (0m, "3000", -150.00m, "EUR"), (1m, "1100", 150.00m, "EUR") },
            lines.Select(l => (Num(l["index"]), Str(l["account"]), Num(l["amount"]), Str(l["currency"]))).ToArray());
        Assert.All(lines, l => Arr(l["facts"]));

        var command = Obj(entry["command"]);
        Assert.Equal(books.InvoiceId, Guid.Parse(Str(command["commandId"])));
        Assert.Equal("toy.issue-invoice", Str(command["command"]));
        Assert.Equal(("agent-7", "agent"), (Str(Obj(command["actor"])["id"]), Str(Obj(command["actor"])["kind"])));
        Assert.Equal(("person-3", "person"), (Str(Obj(command["onBehalfOf"])["id"]), Str(Obj(command["onBehalfOf"])["kind"])));
        Assert.Equal(ExplainBooks.InvoicedAt, ExplainBooks.Time(command["committedAt"]));
        Arr(command["policyDecisions"]);
        Assert.Contains(Arr(command["reads"]).Select(Obj), r => Str(r["stream"]) == "toy.account/A-1");
        var issued = Obj(Assert.Single(Arr(command["events"])));
        Assert.Equal(("toy.invoice/INV-0001", 1m, "toy.invoice-issued"), (Str(issued["stream"]), Num(issued["version"]), Str(issued["type"])));
    }

    [Fact]
    public async Task The_wire_explanation_carries_the_same_numbers_as_the_kernels_own_explain_service()
    {
        // [SCENARIO] Spec A: the response "is exactly the kernel's IExplainService.ExplainAsync(caller.Context,
        // request) result mapped". REST, MCP and the UI must show one explanation, so for a document, a
        // balance, an entry and a line the amount, currency, count, truncation, entry sequences, command
        // and plan ids and every line's (index, account, amount) equal what kernel.Explainer() answers.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();
        var cases = new (JsonObject Wire, ExplainTarget Kernel, int MaxEntries)[]
        {
            (ExplainBooks.Document("INV-0001"), new DocumentTarget("INV-0001"), 200),
            (ExplainBooks.Balance("1000"), new BalanceTarget("1000"), 200),
            (ExplainBooks.Balance("1000"), new BalanceTarget("1000"), 1),
            (ExplainBooks.Balance("1100"), new BalanceTarget("1100"), 200),
            (ExplainBooks.Entry(books.FirstDepositSequence), new EntryTarget(books.FirstDepositSequence), 200),
            (ExplainBooks.Line(books.InvoiceSequence, 1), new JournalLineTarget(books.InvoiceSequence, 1), 200),
        };

        foreach (var (wire, kernelTarget, maxEntries) in cases)
        {
            var expected = await books.Kernel.Explainer().ExplainAsync(ExplainBooks.PersonContext, new KernelExplainRequest(kernelTarget, maxEntries), Ct);
            Assert.NotNull(expected);

            using var response = await ExplainBooks.PostExplainAsync(client, wire, maxEntries: maxEntries);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await BodyAsync(response);
            var label = wire.ToJsonString() + " max " + maxEntries.ToString(CultureInfo.InvariantCulture);
            Assert.True(expected.Amount == Num(body["amount"]), $"The amount of {label} must be the kernel's {expected.Amount}.");
            Assert.Equal(expected.Currency, body["currency"]?.GetValue<string>());
            Assert.True(expected.EntryCount == (int)Num(body["entryCount"]), $"The entry count of {label} must be the kernel's {expected.EntryCount}.");
            Assert.True(expected.Truncated == Bool(body["truncated"]), $"Truncated of {label} must be the kernel's {expected.Truncated}.");
            var entries = Arr(body["entries"]).Select(Obj).ToArray();
            Assert.Equal(expected.Entries.Select(e => e.Sequence).ToArray(), entries.Select(e => (long)Num(e["sequence"])).ToArray());
            for (var i = 0; i < entries.Length; i++)
            {
                var kernelEntry = expected.Entries[i];
                var command = Obj(entries[i]["command"]);
                Assert.Equal(kernelEntry.Amount, Num(entries[i]["amount"]));
                Assert.Equal(kernelEntry.Command.CommandId, Guid.Parse(Str(command["commandId"])));
                Assert.Equal(kernelEntry.Command.PlanId, Guid.Parse(Str(command["planId"])));
                Assert.Equal(kernelEntry.Command.CommandName, Str(command["command"]));
                Assert.Equal(
                    kernelEntry.Lines.Select(l => ((decimal)l.Index, l.Line.Account, l.Line.Amount.Amount)).ToArray(),
                    Arr(entries[i]["lines"]).Select(Obj).Select(l => (Num(l["index"]), Str(l["account"]), Num(l["amount"]))).ToArray());
            }
        }
    }

    [Fact]
    public async Task A_balance_is_the_sum_over_every_entry_and_pages_with_after_the_last_sequence()
    {
        // [SCENARIO] E1 / ADR 0002-audit §5: the cash account 1000 got two deposits (100.00 then 25.00),
        // so its balance is 125.00 over 2 entries on every page. With maxEntries 1 the first page lists
        // only the first deposit and says truncated; asking again with after = that sequence gives the
        // second deposit and no more.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var firstResponse = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Balance("1000"), maxEntries: 1);

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var first = await BodyAsync(firstResponse);
        Assert.Equal("balance", Str(Obj(first["target"])["kind"]));
        Assert.Equal("1000", Str(Obj(first["target"])["account"]));
        Assert.Equal(125.00m, Num(first["amount"]));
        Assert.Equal("EUR", Str(first["currency"]));
        Assert.Equal(2m, Num(first["entryCount"]));
        Assert.True(Bool(first["truncated"]), "Two entries do not fit on a page of one, so the page must say more follow.");
        var firstEntry = Obj(Assert.Single(Arr(first["entries"])));
        Assert.Equal(books.FirstDepositSequence, (long)Num(firstEntry["sequence"]));
        Assert.Equal("2026-11-05", Str(firstEntry["postingDate"]));
        var cash = Obj(Assert.Single(Arr(firstEntry["lines"])));
        Assert.Equal(("1000", 100.00m), (Str(cash["account"]), Num(cash["amount"])));

        using var secondResponse = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Balance("1000"), maxEntries: 1, after: books.FirstDepositSequence);

        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        var second = await BodyAsync(secondResponse);
        Assert.Equal(125.00m, Num(second["amount"]));
        Assert.Equal(2m, Num(second["entryCount"]));
        Assert.False(Bool(second["truncated"]), "The second page holds the last entry.");
        var secondEntry = Obj(Assert.Single(Arr(second["entries"])));
        Assert.Equal(books.SecondDepositSequence, (long)Num(secondEntry["sequence"]));
        Assert.Equal(25.00m, Num(Obj(Assert.Single(Arr(secondEntry["lines"])))["amount"]));
    }

    [Fact]
    public async Task A_balance_without_lines_is_zero_with_no_entries()
    {
        // [SCENARIO] Spec A: "A balance with no lines is 200 with amount 0, no entries (kernel behaviour)" -
        // an empty account is a valid answer, not a missing target.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Balance("9999"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal(0m, Num(body["amount"]));
        Assert.Equal(0m, Num(body["entryCount"]));
        Assert.False(Bool(body["truncated"]));
        Assert.Empty(Arr(body["entries"]));
    }

    [Fact]
    public async Task An_entry_target_returns_that_entry_with_all_its_lines()
    {
        // [SCENARIO] Spec A target {kind:"entry", sequence}: the first deposit's entry is debit cash 1000
        // 100.00 and credit customer deposits 2000 100.00, posted by toy.deposit.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Entry(books.FirstDepositSequence));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal("entry", Str(Obj(body["target"])["kind"]));
        Assert.Equal(books.FirstDepositSequence, (long)Num(Obj(body["target"])["sequence"]));
        var entry = Obj(Assert.Single(Arr(body["entries"])));
        Assert.Equal(books.FirstDepositSequence, (long)Num(entry["sequence"]));
        Assert.Equal(
            new[] { ("1000", 100.00m), ("2000", -100.00m) },
            Arr(entry["lines"]).Select(Obj).Select(l => (Str(l["account"]), Num(l["amount"]))).ToArray());
        Assert.Equal("toy.deposit", Str(Obj(entry["command"])["command"]));
        Assert.Equal(books.FirstDepositId, Guid.Parse(Str(Obj(entry["command"])["commandId"])));
    }

    [Fact]
    public async Task A_line_target_returns_only_that_line_with_its_facts_list()
    {
        // [SCENARIO] E2 shape: explaining one line (the receivables line 1 of INV-0001) shows only that
        // line, its amount is the number explained (150.00), and it carries a facts list. The toy module
        // registers no line explainer, so the list is present and empty.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Line(books.InvoiceSequence, 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        var target = Obj(body["target"]);
        Assert.Equal(("line", 1m), (Str(target["kind"]), Num(target["line"])));
        Assert.Equal(150.00m, Num(body["amount"]));
        var entry = Obj(Assert.Single(Arr(body["entries"])));
        var line = Obj(Assert.Single(Arr(entry["lines"])));
        Assert.Equal((1m, "1100", 150.00m, "EUR"), (Num(line["index"]), Str(line["account"]), Num(line["amount"]), Str(line["currency"])));
        Assert.Empty(Arr(line["facts"]));
    }

    [Fact]
    public async Task A_person_asking_for_free_text_sees_the_reason_and_the_source_label()
    {
        // [SCENARIO] ADR 0002-audit §9 / spec A: free text is returned when includeFreeText is true AND
        // the caller is a person. The invoice was committed with the reason "From the email" and the
        // source file blob-7f3a labelled "invoice.pdf"; the person reviewing it must see both.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"), includeFreeText: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var command = ExplainBooks.FirstCommand(await BodyAsync(response));
        Assert.Equal("From the email", Str(command["reason"]));
        var source = Obj(Assert.Single(Arr(command["sources"])));
        Assert.Equal(
            ("file", "blob-7f3a", "sha256:9f86d081", "invoice.pdf"),
            (Str(source["kind"]), Str(source["id"]), Str(source["contentHash"]), Str(source["label"])));
    }

    [Fact]
    public async Task Without_include_free_text_the_reason_and_label_are_null_but_the_source_is_still_identified()
    {
        // [SCENARIO] ADR 0002-audit §9: free text is opt-in. Without includeFreeText even a person gets
        // no reason and no label, while kind, id and content hash (kernel-generated, trusted) remain.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"), includeFreeText: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var command = ExplainBooks.FirstCommand(await BodyAsync(response));
        Assert.Null(command["reason"]);
        var source = Obj(Assert.Single(Arr(command["sources"])));
        Assert.Null(source["label"]);
        Assert.Equal(("file", "blob-7f3a", "sha256:9f86d081"), (Str(source["kind"]), Str(source["id"]), Str(source["contentHash"])));
    }

    [Fact]
    public async Task An_agent_asking_for_free_text_gets_no_reason_and_no_label_but_kinds_ids_and_hashes()
    {
        // [SCENARIO] Design rule 7 / ADR 0002-audit §9 / spec A: an agent must not read document text on
        // its way to choosing its next command, so an AGENT caller on REST that sets includeFreeText true
        // still gets reason and label as null. Kind, id and content hash are always returned.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.AgentCaller);
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"), includeFreeText: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var command = ExplainBooks.FirstCommand(await BodyAsync(response));
        Assert.Null(command["reason"]);
        var source = Obj(Assert.Single(Arr(command["sources"])));
        Assert.Null(source["label"]);
        Assert.Equal(("file", "blob-7f3a", "sha256:9f86d081"), (Str(source["kind"]), Str(source["id"]), Str(source["contentHash"])));
        Assert.Equal("toy.issue-invoice", Str(command["command"]));
    }

    [Fact]
    public async Task Explain_sees_only_the_callers_company()
    {
        // [SCENARIO] ADR 0002-audit §8 / spec A: journal entries are per company. An invoice committed in
        // another company of the same tenant is not found (404) for a caller of this company, by document
        // number or by sequence; the caller of that other company does find it (positive control).
        var books = ExplainBooks.Empty();
        var other = ExplainBooks.PersonContext with { Company = ExplainBooks.OtherCompany };
        books.Run(ExplainBooks.InvoicedAt, other, new IssueInvoice(Guid.NewGuid(), "A-1", new DateOnly(2026, 11, 30), [new InvoiceLine("Consulting", 1m, 80.00m)]));
        var sequence = Assert.Single(books.Kernel.Journal).Sequence;

        await using (var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller))
        {
            using var client = app.GetTestClient();

            using var byDocument = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"));
            using var byEntry = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Entry(sequence));

            Assert.Equal(HttpStatusCode.NotFound, byDocument.StatusCode);
            Assert.Equal(ContractErrorCodes.ExplainNotFound, (await SingleErrorAsync(byDocument)).Code);
            Assert.Equal(HttpStatusCode.NotFound, byEntry.StatusCode);
            Assert.Equal(ContractErrorCodes.ExplainNotFound, (await SingleErrorAsync(byEntry)).Code);
        }

        await using (var app = await ExplainBooks.StartAsAsync(books.Kernel, new Caller(other, FakeCallerContext.Scopes())))
        {
            using var client = app.GetTestClient();

            using var mine = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"));

            Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
            Assert.Equal(sequence, (long)Num(Obj(Assert.Single(Arr((await BodyAsync(mine))["entries"])))["sequence"]));
        }
    }
}

/// <summary><c>POST /explain</c> errors: one <see cref="TypedError"/> in an <see cref="ErrorResponse"/>, with a stable code.</summary>
public sealed class ExplainEndpointErrorTests
{
    [Fact]
    public async Task An_unknown_document_entry_or_line_is_404_explain_not_found()
    {
        // [SCENARIO] Spec A: when the kernel returns null (unknown entry, line or document) the answer is
        // 404 explain.not-found, so the UI can say "nothing to explain" instead of showing an empty number.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var document = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-9999"));
        using var entry = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Entry(987_654));
        using var line = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Line(books.InvoiceSequence, 99));

        foreach (var response in new[] { document, entry, line })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(ContractErrorCodes.ExplainNotFound, (await SingleErrorAsync(response)).Code);
        }
    }

    [Fact]
    public async Task A_body_that_is_not_json_or_does_not_match_the_request_is_400_invalid_payload()
    {
        // [SCENARIO] Spec A: broken JSON, an unknown target kind and a sequence sent as a string are client
        // errors with contract.invalid-payload, never a 500, and never reach the explain service.
        var explain = new RecordingKernelExplainService();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller, s => s.AddSingleton<KernelExplainService>(explain));
        using var client = app.GetTestClient();

        using var notJson = await PostRawAsync(client, ContractEndpoints.ExplainPath, "{\"target\":");
        using var unknownKind = await PostRawAsync(client, ContractEndpoints.ExplainPath, "{\"target\":{\"kind\":\"planet\",\"name\":\"Mars\"}}");
        using var stringSequence = await PostRawAsync(client, ContractEndpoints.ExplainPath, "{\"target\":{\"kind\":\"entry\",\"sequence\":\"5\"}}");

        foreach (var response in new[] { notJson, unknownKind, stringSequence })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(ContractErrorCodes.InvalidPayload, (await SingleErrorAsync(response)).Code);
        }

        Assert.Empty(explain.Calls);
    }

    [Fact]
    public async Task A_request_the_kernel_refuses_as_malformed_is_400_invalid_payload()
    {
        // [SCENARIO] Spec A: the kernel throws ArgumentException for a balance with neither account nor
        // party, and for maxEntries 0 or above 1000; the endpoint answers 400 contract.invalid-payload,
        // not 500, so the caller knows to fix its request.
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var neither = await ExplainBooks.PostExplainAsync(client, new JsonObject { ["kind"] = "balance" });
        using var zero = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Balance("1000"), maxEntries: 0);
        using var tooMany = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Balance("1000"), maxEntries: KernelExplainRequest.MaxEntriesLimit + 1);

        foreach (var response in new[] { neither, zero, tooMany })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(ContractErrorCodes.InvalidPayload, (await SingleErrorAsync(response)).Code);
        }
    }

    [Fact]
    public async Task A_body_that_is_not_application_json_is_415()
    {
        // [SCENARIO] Spec A: 415 contract.unsupported-media-type when the body is not application/json,
        // the same rule as the command endpoints.
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();
        using var content = new StringContent("{\"target\":{\"kind\":\"document\",\"documentNo\":\"INV-0001\"}}", Encoding.UTF8, "text/plain");

        using var response = await client.PostAsync(ContractEndpoints.ExplainPath, content, Ct);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(ContractErrorCodes.UnsupportedMediaType, (await SingleErrorAsync(response)).Code);
    }

    [Fact]
    public async Task Without_a_caller_explain_is_401_and_the_explain_service_is_not_called()
    {
        // [SCENARIO] Spec A: 401 auth.unauthenticated when there is no caller; explanations expose who
        // did what, so nobody anonymous may read them.
        var explain = new RecordingKernelExplainService();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, caller: null, s => s.AddSingleton<KernelExplainService>(explain));
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ContractErrorCodes.Unauthenticated, (await SingleErrorAsync(response)).Code);
        Assert.Empty(explain.Calls);
    }

    [Fact]
    public async Task Without_a_kernel_or_explain_service_explain_is_503_not_available()
    {
        // [SCENARIO] Spec A: with neither a registered NewDay.Kernel.IExplainService nor an IKernel that
        // implements IKernelHistory the server cannot explain; 503 explain.not-available, not a 500.
        await using var app = await StartAsync(kernel: null);
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("INV-0001"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(ContractErrorCodes.ExplainUnavailable, (await SingleErrorAsync(response)).Code);
    }
}

/// <summary><c>GET /history/{category}/{key}</c> (spec #118 section A, slice 1 C2).</summary>
public sealed class ExplainEndpointHistoryTests
{
    [Fact]
    public async Task History_lists_every_change_oldest_first_with_command_actor_time_events_state_and_fields()
    {
        // [SCENARIO] C2: the history of toy.account/A-1 shows each version: the seeded opening (no command,
        // so commandId and command are null, actor null) at 08:00, then the agent's deposit of 100.00 for
        // person-3 at 10:00, then the person's deposit of 25.00 at 11:00. Each change has from/to version,
        // the events, the state before and after, and the changed fields as camelCase paths with canonical
        // text (decimals without trailing zeros: "0" -> "100").
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/toy.account/A-1", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal("toy.account/A-1", Str(body["record"]));
        Assert.Equal(3m, Num(body["version"]));
        var changes = Arr(body["changes"]).Select(Obj).ToArray();
        Assert.Equal(3, changes.Length);

        var opened = changes[0];
        Assert.Equal((0m, 1m), (Num(opened["fromVersion"]), Num(opened["toVersion"])));
        Assert.Null(opened["commandId"]);
        Assert.Null(opened["command"]);
        Assert.Null(opened["actor"]);
        Assert.Equal(ExplainBooks.SeededAt, ExplainBooks.Time(opened["at"]));
        Assert.Equal(new[] { "toy.account-opened" }, Strings(opened["events"]));
        Assert.Null(opened["before"]);
        Assert.Equal("A-1", Str(Obj(opened["after"])["accountNo"]));
        Assert.Equal(0m, Num(Obj(opened["after"])["balance"]));
        var openedFields = Arr(opened["fields"]).Select(Obj).ToArray();
        Assert.Equal(new[] { "accountNo", "name", "kind", "balance" }, openedFields.Select(f => Str(f["field"])).ToArray());
        Assert.All(openedFields, f => Assert.Null(f["before"]));
        Assert.Equal(new[] { "A-1", "Alice" }, openedFields.Take(2).Select(f => Str(f["after"])).ToArray());
        Assert.Equal("0", Str(openedFields[3]["after"]));

        var deposited = changes[1];
        Assert.Equal((1m, 2m), (Num(deposited["fromVersion"]), Num(deposited["toVersion"])));
        Assert.Equal(books.FirstDepositId, Guid.Parse(Str(deposited["commandId"])));
        Assert.Equal("toy.deposit", Str(deposited["command"]));
        Assert.Equal(("agent-7", "agent"), (Str(Obj(deposited["actor"])["id"]), Str(Obj(deposited["actor"])["kind"])));
        Assert.Equal(("person-3", "person"), (Str(Obj(deposited["onBehalfOf"])["id"]), Str(Obj(deposited["onBehalfOf"])["kind"])));
        Assert.Equal(ExplainBooks.FirstDepositAt, ExplainBooks.Time(deposited["at"]));
        Assert.Equal(new[] { "toy.deposited" }, Strings(deposited["events"]));
        Assert.Equal(0m, Num(Obj(deposited["before"])["balance"]));
        Assert.Equal(100.00m, Num(Obj(deposited["after"])["balance"]));
        var depositedField = Obj(Assert.Single(Arr(deposited["fields"])));
        Assert.Equal(("balance", "0", "100"), (Str(depositedField["field"]), Str(depositedField["before"]), Str(depositedField["after"])));

        var topUp = changes[2];
        Assert.Equal((2m, 3m), (Num(topUp["fromVersion"]), Num(topUp["toVersion"])));
        Assert.Equal(books.SecondDepositId, Guid.Parse(Str(topUp["commandId"])));
        Assert.Equal(("person-3", "person"), (Str(Obj(topUp["actor"])["id"]), Str(Obj(topUp["actor"])["kind"])));
        Assert.Null(topUp["onBehalfOf"]);
        Assert.Equal(ExplainBooks.SecondDepositAt, ExplainBooks.Time(topUp["at"]));
        var topUpField = Obj(Assert.Single(Arr(topUp["fields"])));
        Assert.Equal(("balance", "100", "125"), (Str(topUpField["field"]), Str(topUpField["before"]), Str(topUpField["after"])));
    }

    [Fact]
    public async Task The_reason_is_shown_only_when_a_person_asks_for_free_text()
    {
        // [SCENARIO] Spec A / ADR 0002-audit §9: includeFreeText (query, default false) is honoured only
        // for a person. The agent's deposit carried the reason "From the email": a person sees it with
        // ?includeFreeText=true and not without it.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var withText = await client.GetAsync("/history/toy.account/A-1?includeFreeText=true", Ct);
        using var withoutText = await client.GetAsync("/history/toy.account/A-1", Ct);

        Assert.Equal(HttpStatusCode.OK, withText.StatusCode);
        Assert.Equal("From the email", Str(Arr((await BodyAsync(withText))["changes"])[1]?["reason"]));
        Assert.Equal(HttpStatusCode.OK, withoutText.StatusCode);
        Assert.Null(Arr((await BodyAsync(withoutText))["changes"])[1]?["reason"]);
    }

    [Fact]
    public async Task An_agent_never_gets_the_reason_even_when_it_asks_for_free_text()
    {
        // [SCENARIO] Design rule 7 / ADR 0002-audit §9: an agent caller asking ?includeFreeText=true still
        // gets the reason as null; the change itself (command, actor) is still shown.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.AgentCaller);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/toy.account/A-1?includeFreeText=true", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var change = Obj(Arr((await BodyAsync(response))["changes"])[1]);
        Assert.Null(change["reason"]);
        Assert.Equal("toy.deposit", Str(change["command"]));
    }

    [Fact]
    public async Task A_stream_without_events_has_version_0_and_no_changes()
    {
        // [SCENARIO] Spec A: "A stream with no events: 200, version 0, no changes" - an unknown record has
        // an empty history, which is an answer, not an error.
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/toy.account/ZZZ-9", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal("toy.account/ZZZ-9", Str(body["record"]));
        Assert.Equal(0m, Num(body["version"]));
        Assert.Empty(Arr(body["changes"]));
    }

    [Fact]
    public async Task A_category_that_is_not_a_valid_stream_category_is_400_invalid_payload()
    {
        // [SCENARIO] Spec A: category/key that do not make a valid StreamId (category "Bad Category" has an
        // upper-case letter and a space) are a client error, 400 contract.invalid-payload, not a 500.
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/Bad%20Category/A-1", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ContractErrorCodes.InvalidPayload, (await SingleErrorAsync(response)).Code);
    }

    [Fact]
    public async Task Without_a_kernel_or_history_service_history_is_503_not_available()
    {
        // [SCENARIO] Spec A: no registered IRecordHistory and no IKernel implementing IKernelHistory gives
        // 503 explain.not-available.
        await using var app = await StartAsync(kernel: null);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/toy.account/A-1", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(ContractErrorCodes.ExplainUnavailable, (await SingleErrorAsync(response)).Code);
    }

    [Fact]
    public async Task Without_a_caller_history_is_401()
    {
        // [SCENARIO] Spec A: 401 without a caller; a record's history names people and agents.
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, caller: null);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/toy.account/A-1", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ContractErrorCodes.Unauthenticated, (await SingleErrorAsync(response)).Code);
    }
}

/// <summary>The wiring seam: a registered kernel explain or history service wins over the built-in one.</summary>
public sealed class ExplainEndpointSeamTests
{
    [Fact]
    public async Task A_registered_kernel_explain_service_is_used_with_the_callers_context_and_mapped_to_the_wire()
    {
        // [SCENARIO] Spec A "Wiring": a registered NewDay.Kernel.IExplainService wins over the ExplainService
        // built over the kernel, and receives caller.Context. Its result is mapped field by field: party
        // {kind,id}, taxDate, sourceAmount/sourceCurrency, dimensions, facts with source "category/key",
        // reads and events with streams as "category/key", and the contract name as "command".
        var explain = new RecordingKernelExplainService();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller, s => s.AddSingleton<KernelExplainService>(explain));
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("X-1"), maxEntries: 5);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var call = Assert.Single(explain.Calls);
        Assert.Equal(ExplainBooks.PersonContext.Tenant, call.Context.Tenant);
        Assert.Equal(ExplainBooks.PersonContext.Company, call.Context.Company);
        Assert.Equal(ExplainBooks.PersonContext.Actor, call.Context.Actor);
        Assert.Equal(new DocumentTarget("X-1"), call.Request.Target);
        Assert.Equal(5, call.Request.MaxEntries);

        var body = await BodyAsync(response);
        Assert.Equal(("document", "X-1"), (Str(Obj(body["target"])["kind"]), Str(Obj(body["target"])["documentNo"])));
        Assert.Equal((-42.50m, "EUR", 3m, true), (Num(body["amount"]), Str(body["currency"]), Num(body["entryCount"]), Bool(body["truncated"])));
        var entry = Obj(Assert.Single(Arr(body["entries"])));
        Assert.Equal((7m, "2026-11-05", "X-1", "Fake entry"), (Num(entry["sequence"]), Str(entry["postingDate"]), Str(entry["documentNo"]), Str(entry["description"])));
        var line = Obj(Assert.Single(Arr(entry["lines"])));
        Assert.Equal((2m, "2410", -42.50m, "EUR", "VAT"), (Num(line["index"]), Str(line["account"]), Num(line["amount"]), Str(line["currency"]), Str(line["description"])));
        Assert.Equal(("customer", "C"), (Str(Obj(line["party"])["kind"]), Str(Obj(line["party"])["id"])));
        Assert.Equal("2026-11-04", Str(line["taxDate"]));
        Assert.Equal((-50.00m, "USD"), (Num(line["sourceAmount"]), Str(line["sourceCurrency"])));
        Assert.Equal("D1", Str(Obj(line["dimensions"])["global1"]));
        var fact = Obj(Assert.Single(Arr(line["facts"])));
        Assert.Equal(("tax.rate", "Rate (%)", "24", "tax.rate/EE-24"), (Str(fact["code"]), Str(fact["label"]), Str(fact["value"]), Str(fact["source"])));

        var command = Obj(entry["command"]);
        Assert.Equal(RecordingKernelExplainService.CommandId, Guid.Parse(Str(command["commandId"])));
        Assert.Equal(RecordingKernelExplainService.PlanId, Guid.Parse(Str(command["planId"])));
        Assert.Equal("fake.post", Str(command["command"]));
        Assert.Equal(("someone", "person"), (Str(Obj(command["actor"])["id"]), Str(Obj(command["actor"])["kind"])));
        Assert.Null(command["onBehalfOf"]);
        Assert.Equal(RecordingKernelExplainService.At, ExplainBooks.Time(command["committedAt"]));
        var read = Obj(Assert.Single(Arr(command["reads"])));
        Assert.Equal(("value", "tax.rate/EE-24", "24"), (Str(read["kind"]), Str(read["stream"]), Str(read["value"])));
        Assert.Null(read["version"]);
        var appended = Obj(Assert.Single(Arr(command["events"])));
        Assert.Equal(("fake.doc/X-1", 3m, "fake.posted"), (Str(appended["stream"]), Num(appended["version"]), Str(appended["type"])));
    }

    [Fact]
    public async Task A_registered_record_history_is_used_and_an_empty_command_id_becomes_null()
    {
        // [SCENARIO] Spec A "Wiring": a registered IRecordHistory wins and gets
        // HistoryRequest(stream, includeFreeText) with caller.Context; the kernel's Guid.Empty command id
        // (data given without a command) is null on the wire.
        var history = new RecordingRecordHistory();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller, s => s.AddSingleton<IRecordHistory>(history));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/fake.doc/X-1?includeFreeText=true", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var call = Assert.Single(history.Calls);
        Assert.Equal(ExplainBooks.PersonContext.Actor, call.Context.Actor);
        Assert.Equal(ExplainBooks.PersonContext.Company, call.Context.Company);
        Assert.Equal(new HistoryRequest(StreamId.For("fake.doc", "X-1"), IncludeFreeText: true), call.Request);
        var body = await BodyAsync(response);
        Assert.Equal(("fake.doc/X-1", 5m), (Str(body["record"]), Num(body["version"])));
        var change = Obj(Assert.Single(Arr(body["changes"])));
        Assert.Null(change["commandId"]);
        Assert.Equal((0m, 5m), (Num(change["fromVersion"]), Num(change["toVersion"])));
        Assert.Equal(new[] { "fake.created" }, Strings(change["events"]));
        var field = Obj(Assert.Single(Arr(change["fields"])));
        Assert.Equal("number", Str(field["field"]));
        Assert.Null(field["before"]);
        Assert.Equal("X-1", Str(field["after"]));
    }
}

/// <summary>The two routes are part of the generated OpenAPI document.</summary>
public sealed class ExplainEndpointOpenApiTests
{
    [Fact]
    public async Task The_openapi_document_describes_explain_and_history_with_their_schemas()
    {
        // [SCENARIO] Spec A "OpenAPI" / design rule 5 (one contract): /explain (post, operationId explain)
        // and /history/{category}/{key} (get, operationId get_history) are in the generated document, with
        // ExplainRequest, ExplanationResponse and HistoryResponse under components.schemas, so clients are
        // generated from it rather than from a second hand-written definition.
        await using var app = await StartAsync(ToyKernel());
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(ContractEndpoints.OpenApiPath, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        var paths = Obj(body["paths"]);
        Assert.Equal("explain", Str(Obj(Obj(paths[ContractEndpoints.ExplainPath])["post"])["operationId"]));
        Assert.Equal("get_history", Str(Obj(Obj(paths[ContractEndpoints.HistoryPath])["get"])["operationId"]));
        var schemas = Obj(Obj(body["components"])["schemas"]);
        Assert.True(schemas.ContainsKey("ExplainRequest"), "components.schemas must describe the ExplainRequest body.");
        Assert.True(schemas.ContainsKey("ExplanationResponse"), "components.schemas must describe ExplanationResponse.");
        Assert.True(schemas.ContainsKey("HistoryResponse"), "components.schemas must describe HistoryResponse.");
    }
}

/// <summary>
/// The fixture: an in-memory toy kernel with a fixed clock, account A-1 seeded (no command) at 08:00,
/// then committed in the <see cref="FakeCallerContext"/> tenant and company:
/// 09:00 invoice INV-0001 by agent-7 for person-3 with reason "From the email" and the file "invoice.pdf";
/// 10:00 deposit 100.00 to A-1 by the same agent with the same provenance;
/// 11:00 deposit 25.00 to A-1 by person-3 without provenance.
/// </summary>
internal sealed class ExplainBooks
{
    public static readonly DateTimeOffset SeededAt = new(2026, 11, 5, 8, 0, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset InvoicedAt = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset FirstDepositAt = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset SecondDepositAt = new(2026, 11, 5, 11, 0, 0, TimeSpan.Zero);

    public static readonly CompanyId OtherCompany = new(new Guid("00000000-0000-0000-0000-00000000f0c2"));

    public static readonly CommandContext PersonContext = new(FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor("person-3", ActorKind.Person));

    public static readonly SourceReference InvoicePdf = new("file", "blob-7f3a", "sha256:9f86d081", "invoice.pdf");

    /// <summary>The agent committing commands, with a reason and a source that may carry outside text.</summary>
    public static readonly CommandContext AgentWithProvenance = PersonContext with
    {
        Actor = new Actor("agent-7", ActorKind.Agent),
        OnBehalfOf = new Actor("person-3", ActorKind.Person),
        Provenance = new Provenance("From the email", [InvoicePdf]),
    };

    /// <summary>A person calling REST.</summary>
    public static readonly Caller PersonCaller = new(PersonContext, FakeCallerContext.Scopes());

    /// <summary>An agent calling REST (e.g. through a token issued to an agent).</summary>
    public static readonly Caller AgentCaller = new(AgentWithProvenance with { Provenance = null }, FakeCallerContext.Scopes(), "person-3");

    private ExplainBooks()
    {
        Kernel = new InMemoryKernel(ModuleCatalog.Build([new ToyModule()]), Clock)
            .DefineNumberSeries(new NumberSeriesDefinition(ToyModule.InvoiceSeries, "INV-", 4))
            .Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));
    }

    public FixedClock Clock { get; } = new(SeededAt);

    public InMemoryKernel Kernel { get; }

    public Guid InvoiceId { get; } = Guid.NewGuid();

    public Guid FirstDepositId { get; } = Guid.NewGuid();

    public Guid SecondDepositId { get; } = Guid.NewGuid();

    public long InvoiceSequence { get; private set; }

    public long FirstDepositSequence { get; private set; }

    public long SecondDepositSequence { get; private set; }

    /// <summary>Only the seeded account A-1.</summary>
    public static ExplainBooks Empty() => new();

    /// <summary>The seeded account plus the invoice and the two deposits.</summary>
    public static ExplainBooks Posted()
    {
        var books = new ExplainBooks();
        books.InvoiceSequence = books.Run(InvoicedAt, AgentWithProvenance, Payload.Invoice(books.InvoiceId));
        books.FirstDepositSequence = books.Run(FirstDepositAt, AgentWithProvenance, new Deposit(books.FirstDepositId, "A-1", 100.00m));
        books.SecondDepositSequence = books.Run(SecondDepositAt, PersonContext, new Deposit(books.SecondDepositId, "A-1", 25.00m));
        return books;
    }

    /// <summary>Executes one command at <paramref name="at"/>; fails unless it commits. Returns the sequence of the entry it posted.</summary>
    public long Run(DateTimeOffset at, CommandContext context, Command command)
    {
        Clock.Now = at;
        var result = Kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, "Test setup: the command must commit.");
        return Kernel.Journal.Single(e => e.CommandId == command.CommandId).Sequence;
    }

    /// <summary>Starts the host with this kernel and a caller context that always answers <paramref name="caller"/> (null: nobody).</summary>
    public static Task<WebApplication> StartAsAsync(IKernel? kernel, Caller? caller, Action<IServiceCollection>? services = null) =>
        StartAsync(kernel, s =>
        {
            s.AddSingleton<ICallerContext>(new FakeCallerContext(_ => caller));
            services?.Invoke(s);
        });

    public static JsonObject Document(string documentNo) => new() { ["kind"] = "document", ["documentNo"] = documentNo };

    public static JsonObject Balance(string account) => new() { ["kind"] = "balance", ["account"] = account };

    public static JsonObject Entry(long sequence) => new() { ["kind"] = "entry", ["sequence"] = sequence };

    public static JsonObject Line(long sequence, int line) => new() { ["kind"] = "line", ["sequence"] = sequence, ["line"] = line };

    /// <summary>POSTs an explain request; members left null are not sent, so the kernel's defaults apply.</summary>
    public static Task<HttpResponseMessage> PostExplainAsync(HttpClient client, JsonObject target, int? maxEntries = null, long? after = null, bool? includeFreeText = null)
    {
        var body = new JsonObject { ["target"] = target };
        if (maxEntries is int max)
        {
            body["maxEntries"] = max;
        }

        if (after is long afterSequence)
        {
            body["after"] = afterSequence;
        }

        if (includeFreeText is bool freeText)
        {
            body["includeFreeText"] = freeText;
        }

        return PostAsync(client, ContractEndpoints.ExplainPath, body);
    }

    /// <summary>The command of the single entry of an explanation body.</summary>
    public static JsonObject FirstCommand(JsonObject body) => Obj(Obj(Assert.Single(Arr(body["entries"])))["command"]);

    /// <summary>A JSON timestamp as a <see cref="DateTimeOffset"/>.</summary>
    public static DateTimeOffset Time(JsonNode? node) => DateTimeOffset.Parse(Str(node), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static class Payload
    {
        /// <summary>2 x 50.00 + 1.5 x 33.33 = 150.00 EUR on 2026-11-30, like <see cref="Payloads.Invoice"/>.</summary>
        public static IssueInvoice Invoice(Guid id) =>
            new(id, "A-1", new DateOnly(2026, 11, 30), [new InvoiceLine("Consulting", 2m, 50.00m), new InvoiceLine("Travel", 1.5m, 33.33m)]);
    }
}

/// <summary>A clock the test sets; the kernel uses it only for commit times.</summary>
internal sealed class FixedClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>A kernel explain service that records its calls and answers one canned explanation.</summary>
internal sealed class RecordingKernelExplainService : KernelExplainService
{
    public static readonly Guid CommandId = new("00000000-0000-0000-0000-0000000000e1");

    public static readonly Guid PlanId = new("00000000-0000-0000-0000-0000000000e2");

    public static readonly DateTimeOffset At = new(2026, 11, 5, 14, 40, 0, TimeSpan.Zero);

    private static readonly Currency Eur = new("EUR", 2);

    private static readonly Currency Usd = new("USD", 2);

    private readonly ConcurrentQueue<(CommandContext Context, KernelExplainRequest Request)> _calls = new();

    public IReadOnlyList<(CommandContext Context, KernelExplainRequest Request)> Calls => [.. _calls];

    public Task<Explanation?> ExplainAsync(CommandContext context, KernelExplainRequest request, CancellationToken cancellationToken = default)
    {
        _calls.Enqueue((context, request));
        var line = new JournalLine(
            "2410",
            new Money(-42.50m, Eur),
            new Dimensions(Global1: "D1"),
            TaxDate: new DateOnly(2026, 11, 4),
            SourceAmount: new Money(-50.00m, Usd),
            Description: "VAT",
            Party: new PartyRef("customer", "C"));
        var trace = new CommandTrace(
            CommandId,
            "fake.post",
            PlanId,
            new Actor("someone", ActorKind.Person),
            null,
            At,
            null,
            [],
            [],
            [new AuditRead(AuditReadKind.Value, StreamId.For("tax.rate", "EE-24"), null, "24")],
            [new EventRef(StreamId.For("fake.doc", "X-1"), 3, "fake.posted")]);
        var entry = new ExplainedEntry(
            7,
            new DateOnly(2026, 11, 5),
            "X-1",
            "Fake entry",
            -42.50m,
            [new ExplainedLine(2, line, [new ExplainFact("tax.rate", "Rate (%)", "24", StreamId.For("tax.rate", "EE-24"))])],
            trace);
        return Task.FromResult<Explanation?>(new Explanation(new DocumentTarget("X-1"), -42.50m, "EUR", 3, true, [entry]));
    }
}

/// <summary>A record history that records its calls and answers one change without a command.</summary>
internal sealed class RecordingRecordHistory : IRecordHistory
{
    private readonly ConcurrentQueue<(CommandContext Context, HistoryRequest Request)> _calls = new();

    public IReadOnlyList<(CommandContext Context, HistoryRequest Request)> Calls => [.. _calls];

    public Task<RecordHistory> GetHistoryAsync(CommandContext context, HistoryRequest request, CancellationToken cancellationToken = default)
    {
        _calls.Enqueue((context, request));
        var change = new RecordChange(
            0,
            5,
            Guid.Empty,
            null,
            null,
            null,
            null,
            RecordingKernelExplainService.At,
            ["fake.created"],
            null,
            new Dictionary<string, string> { ["number"] = "X-1" },
            [new FieldChange("number", null, "X-1")]);
        return Task.FromResult(new RecordHistory(request.Record, 5, [change]));
    }
}
