using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;
using KernelExplainRequest = NewDay.Kernel.ExplainRequest;
using KernelExplainService = NewDay.Kernel.IExplainService;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Fixes the code review of #118/#119 asked for on <c>POST /explain</c> and <c>GET /history/…</c>:
/// history is per company, malformed parties are client errors, free text is withheld from non-persons
/// by the endpoint itself, the history flag is parsed strictly, and the OpenAPI document lists every
/// status the routes answer.
/// </summary>
public sealed class ExplainReviewFixHistoryCompanyTests
{
    private static readonly CommandContext OtherCompanyPerson = ExplainBooks.PersonContext with { Company = ExplainBooks.OtherCompany };

    private static readonly Caller OtherCompanyCaller = new(OtherCompanyPerson, FakeCallerContext.Scopes());

    /// <summary>A tenant-level command runs with no company: its audit record's company is <see cref="Guid.Empty"/>.</summary>
    private static readonly CommandContext TenantLevelPerson = ExplainBooks.PersonContext with { Company = new CompanyId(Guid.Empty) };

    [Fact]
    public async Task A_stream_changed_by_a_command_of_another_company_is_404_not_found_there_and_200_in_that_company()
    {
        // [SCENARIO] Review finding on #118 (ADR 0002-audit §8, ADR 0005 §4): books are per company, and a
        // record's history shows every value it held and who changed it. Invoice INV-0001 and a deposit on
        // A-1 were committed in the other company of the same tenant, so a caller of this company must not
        // read either history. The answer is 404 explain.not-found, not 403: a 403 would confirm that the
        // record exists in a company the caller cannot see. The caller of that company reads both (200).
        var books = ExplainBooks.Empty();
        books.Run(ExplainBooks.InvoicedAt, OtherCompanyPerson, new IssueInvoice(Guid.NewGuid(), "A-1", new DateOnly(2026, 11, 30), [new InvoiceLine("Consulting", 1m, 80.00m)]));
        books.Run(ExplainBooks.FirstDepositAt, OtherCompanyPerson, new Deposit(Guid.NewGuid(), "A-1", 100.00m));
        string[] paths = ["/history/toy.invoice/INV-0001", "/history/toy.account/A-1"];

        await using (var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller))
        {
            using var client = app.GetTestClient();
            foreach (var path in paths)
            {
                using var response = await client.GetAsync(path, Ct);

                Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{path} changed in another company must be 404 for this company, was {(int)response.StatusCode}.");
                Assert.Equal(ContractErrorCodes.ExplainNotFound, (await SingleErrorAsync(response)).Code);
            }
        }

        await using (var app = await ExplainBooks.StartAsAsync(books.Kernel, OtherCompanyCaller))
        {
            using var client = app.GetTestClient();

            using var invoice = await client.GetAsync(paths[0], Ct);
            using var account = await client.GetAsync(paths[1], Ct);

            Assert.Equal(HttpStatusCode.OK, invoice.StatusCode);
            Assert.Equal("toy.issue-invoice", Str(Obj(Assert.Single(Arr((await BodyAsync(invoice))["changes"])))["command"]));
            Assert.Equal(HttpStatusCode.OK, account.StatusCode);
            Assert.Equal(2, Arr((await BodyAsync(account))["changes"]).Count);
        }
    }

    [Fact]
    public async Task A_stream_changed_only_by_a_tenant_level_command_is_readable_from_every_company()
    {
        // [SCENARIO] Review finding on #118: a tenant-level command (audit company Guid.Empty, like
        // company.create) belongs to no company, so the records it changed are shared by the whole tenant and
        // their history must not be hidden from any of its companies.
        var books = ExplainBooks.Empty();
        var open = new OpenAccount(Guid.NewGuid(), "B-1", "Bob", AccountKind.Current);
        var result = books.Kernel.Execute(TenantLevelPerson, CommandPlan.Of(open));
        Assert.True(result.Committed && result.Succeeded, "Test setup: the tenant-level command must commit.");

        foreach (var caller in new[] { ExplainBooks.PersonCaller, OtherCompanyCaller })
        {
            await using var app = await ExplainBooks.StartAsAsync(books.Kernel, caller);
            using var client = app.GetTestClient();

            using var response = await client.GetAsync("/history/toy.account/B-1", Ct);

            Assert.True(response.StatusCode == HttpStatusCode.OK, $"Company {caller.Context.Company} must read a tenant-level record's history, was {(int)response.StatusCode}.");
            var change = Obj(Assert.Single(Arr((await BodyAsync(response))["changes"])));
            Assert.Equal(open.CommandId, Guid.Parse(Str(change["commandId"])));
        }
    }

    [Fact]
    public async Task A_stream_changed_only_by_seeds_is_readable_from_every_company()
    {
        // [SCENARIO] Review finding on #118: data given without a command (a migration seed) carries no
        // company, so the per-company rule has nothing to hide; account A-1, only seeded, is readable from
        // this company and from the other one.
        var books = ExplainBooks.Empty();

        foreach (var caller in new[] { ExplainBooks.PersonCaller, OtherCompanyCaller })
        {
            await using var app = await ExplainBooks.StartAsAsync(books.Kernel, caller);
            using var client = app.GetTestClient();

            using var response = await client.GetAsync("/history/toy.account/A-1", Ct);

            Assert.True(response.StatusCode == HttpStatusCode.OK, $"Company {caller.Context.Company} must read a seeded record's history, was {(int)response.StatusCode}.");
            var change = Obj(Assert.Single(Arr((await BodyAsync(response))["changes"])));
            Assert.Null(change["commandId"]);
        }
    }
}

/// <summary>Malformed requests are the caller's mistake (400), never a server error (500).</summary>
public sealed class ExplainReviewFixPayloadTests
{
    [Theory]
    [InlineData("{\"target\":{\"kind\":\"balance\",\"party\":{\"kind\":\"\",\"id\":\"C\"}}}")]
    [InlineData("{\"target\":{\"kind\":\"balance\",\"party\":{\"kind\":\"Bad Kind\",\"id\":\"C\"}}}")]
    public async Task A_malformed_party_is_400_invalid_payload_not_500(string body)
    {
        // [SCENARIO] Review finding on #119: PartyRef refuses an empty kind or one with upper case and a
        // space (lowercase letters, digits and hyphens only). That refusal happens while reading the body, so
        // it must surface as 400 contract.invalid-payload like any other malformed request - a 500 tells the
        // client the server is broken when its own request is.
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await PostRawAsync(client, ContractEndpoints.ExplainPath, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ContractErrorCodes.InvalidPayload, (await SingleErrorAsync(response)).Code);
    }

    [Fact]
    public async Task An_include_free_text_query_that_is_not_true_or_false_is_400_invalid_payload_on_that_field()
    {
        // [SCENARIO] Review finding on #118: "?includeFreeText=yes" is not a boolean. Quietly treating it as
        // false (or failing with a framework 400 without our ErrorResponse) leaves the client guessing; the
        // answer is our ErrorResponse with contract.invalid-payload naming the field includeFreeText, and the
        // history is not read.
        var history = new RecordingRecordHistory();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller, s => s.AddSingleton<IRecordHistory>(history));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/fake.doc/X-1?includeFreeText=yes", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(
            string.IsNullOrWhiteSpace(await response.Content.ReadAsStringAsync(Ct)),
            "The 400 must carry our ErrorResponse body, not the framework's empty binding failure.");
        var error = await SingleErrorAsync(response);
        Assert.Equal(ContractErrorCodes.InvalidPayload, error.Code);
        Assert.Equal("includeFreeText", error.Field);
        Assert.Empty(history.Calls);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task An_include_free_text_query_of_true_or_false_is_read_as_that_boolean(string value, bool expected)
    {
        // [SCENARIO] Review finding on #118 (positive control for the strict parse): the two valid values
        // keep working and reach the history service as given for a person caller.
        var history = new RecordingRecordHistory();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller, s => s.AddSingleton<IRecordHistory>(history));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/fake.doc/X-1?includeFreeText=" + value, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Assert.Single(history.Calls).Request.IncludeFreeText);
    }
}

/// <summary>
/// Design rule 7 in depth: the endpoint itself withholds free text from anyone but a person who asked,
/// even when a registered explain or history service ignores the flag.
/// </summary>
public sealed class ExplainReviewFixFreeTextTests
{
    public static TheoryData<ActorKind> NonPersons => new() { ActorKind.Agent, ActorKind.Plugin, ActorKind.System };

    [Theory]
    [MemberData(nameof(NonPersons))]
    public async Task A_non_person_asking_for_free_text_gets_no_reason_or_label_even_from_a_service_that_leaks_them(ActorKind kind)
    {
        // [SCENARIO] Review finding on #119 / design rule 7 / ADR 0005 §2: an agent (or plugin, or system
        // job) must not receive outside text on its way to choosing the next command. A replacement explain
        // service might ignore IncludeFreeText and return the reason "From the email" and the label
        // "invoice.pdf" anyway; the endpoint must pass the reduced flag (false) AND blank both fields itself.
        // Kind, id and content hash are kernel-generated and stay.
        var explain = new FreeTextLeakingExplainService();
        var caller = NonPerson(kind);
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, caller, s => s.AddSingleton<KernelExplainService>(explain));
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("X-1"), includeFreeText: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(Assert.Single(explain.Calls).Request.IncludeFreeText, $"A {kind} caller's request must reach the explain service with IncludeFreeText false.");
        AssertFreeTextHidden(ExplainBooks.FirstCommand(await BodyAsync(response)));
    }

    [Fact]
    public async Task A_person_not_asking_for_free_text_gets_no_reason_or_label_even_from_a_service_that_leaks_them()
    {
        // [SCENARIO] Review finding on #119 / ADR 0002-audit §9: free text is opt-in for people too. A person
        // who did not ask (includeFreeText false) gets no reason and no label, even when the service returns
        // them regardless.
        var explain = new FreeTextLeakingExplainService();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller, s => s.AddSingleton<KernelExplainService>(explain));
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("X-1"), includeFreeText: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertFreeTextHidden(ExplainBooks.FirstCommand(await BodyAsync(response)));
    }

    [Fact]
    public async Task A_person_asking_for_free_text_gets_the_reason_and_label()
    {
        // [SCENARIO] Positive control for the two tests above: the endpoint does not blank free text for
        // everyone - the person reviewing the work who asks for it sees "From the email" and "invoice.pdf".
        var explain = new FreeTextLeakingExplainService();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller, s => s.AddSingleton<KernelExplainService>(explain));
        using var client = app.GetTestClient();

        using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("X-1"), includeFreeText: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(Assert.Single(explain.Calls).Request.IncludeFreeText, "A person who asks must have the flag passed on.");
        var command = ExplainBooks.FirstCommand(await BodyAsync(response));
        Assert.Equal("From the email", Str(command["reason"]));
        var source = Obj(Assert.Single(Arr(command["sources"])));
        Assert.Equal(
            ("file", "blob-7f3a", "sha256:9f86d081", "invoice.pdf"),
            (Str(source["kind"]), Str(source["id"]), Str(source["contentHash"]), Str(source["label"])));
    }

    [Theory]
    [MemberData(nameof(NonPersons))]
    public async Task A_non_person_asking_for_history_free_text_gets_no_reason_even_from_a_service_that_leaks_it(ActorKind kind)
    {
        // [SCENARIO] Review finding on #118 / design rule 7 / ADR 0005 §2: the same defence on history. A
        // replacement history service that returns the reason "From the email" regardless must not reach a
        // non-person through the endpoint; the endpoint passes false and blanks the reason. The change itself
        // (its command) is still shown.
        var history = new FreeTextLeakingRecordHistory();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, NonPerson(kind), s => s.AddSingleton<IRecordHistory>(history));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/fake.doc/X-1?includeFreeText=true", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(Assert.Single(history.Calls).Request.IncludeFreeText, $"A {kind} caller's history request must reach the service with IncludeFreeText false.");
        var change = Obj(Assert.Single(Arr((await BodyAsync(response))["changes"])));
        Assert.Null(change["reason"]);
        Assert.Equal("fake.update", Str(change["command"]));
    }

    [Fact]
    public async Task A_person_not_asking_for_history_free_text_gets_no_reason_even_from_a_service_that_leaks_it()
    {
        // [SCENARIO] Review finding on #118 / ADR 0002-audit §9: without ?includeFreeText=true even a person
        // gets the reason as null, whatever the service returned.
        var history = new FreeTextLeakingRecordHistory();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller, s => s.AddSingleton<IRecordHistory>(history));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/fake.doc/X-1", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Obj(Assert.Single(Arr((await BodyAsync(response))["changes"])))["reason"]);
    }

    [Fact]
    public async Task A_person_asking_for_history_free_text_gets_the_reason()
    {
        // [SCENARIO] Positive control: the person who asks sees the reason the service returned.
        var history = new FreeTextLeakingRecordHistory();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller, s => s.AddSingleton<IRecordHistory>(history));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/history/fake.doc/X-1?includeFreeText=true", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("From the email", Str(Obj(Assert.Single(Arr((await BodyAsync(response))["changes"])))["reason"]));
    }

    private static Caller NonPerson(ActorKind kind) =>
        new(ExplainBooks.PersonContext with { Actor = new Actor("caller-" + kind.ToString().ToLowerInvariant(), kind) }, FakeCallerContext.Scopes(), "person-3");

    private static void AssertFreeTextHidden(System.Text.Json.Nodes.JsonObject command)
    {
        Assert.Null(command["reason"]);
        var source = Obj(Assert.Single(Arr(command["sources"])));
        Assert.Null(source["label"]);
        Assert.Equal(("file", "blob-7f3a", "sha256:9f86d081"), (Str(source["kind"]), Str(source["id"]), Str(source["contentHash"])));
    }
}

/// <summary>Status mapping of read-policy refusals and the statuses the OpenAPI document lists.</summary>
public sealed class ExplainReviewFixStatusTests
{
    [Fact]
    public async Task A_read_policy_refusal_with_auth_unauthenticated_is_401_on_explain_and_history()
    {
        // [SCENARIO] Review finding on #119: identity's read policy may decide the session is not
        // authenticated after all (e.g. an expired grant). auth.unauthenticated means "sign in", so it is 401
        // like the endpoint's own unauthenticated answer - a 403 would tell the client to ask for rights it
        // cannot ask for while signed out. Nothing is read.
        var explain = new RecordingKernelExplainService();
        var history = new RecordingRecordHistory();
        var policy = RecordingReadPolicy.Refusing(new TypedError(ContractErrorCodes.Unauthenticated, "Sign in again.", rule: "test"));
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.PersonCaller, s =>
        {
            s.AddSingleton<IReadAccessPolicy>(policy);
            s.AddSingleton<KernelExplainService>(explain);
            s.AddSingleton<IRecordHistory>(history);
        });
        using var client = app.GetTestClient();

        using (var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Document("X-1")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(ContractErrorCodes.Unauthenticated, (await SingleErrorAsync(response)).Code);
        }

        using (var response = await client.GetAsync("/history/fake.doc/X-1", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(ContractErrorCodes.Unauthenticated, (await SingleErrorAsync(response)).Code);
        }

        Assert.Empty(explain.Calls);
        Assert.Empty(history.Calls);
    }

    [Fact]
    public async Task The_openapi_document_lists_403_and_415_for_explain_and_403_and_404_for_history()
    {
        // [SCENARIO] Review finding on #119 / design rule 5 (one contract): clients are generated from the
        // OpenAPI document, so every status a route answers must be in it. /explain answers 403 (read
        // policy) and 415 (not application/json); /history answers 403 (read policy) and 404 (a record of
        // another company).
        await using var app = await StartAsync(ToyKernel());
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(ContractEndpoints.OpenApiPath, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var paths = Obj((await BodyAsync(response))["paths"]);
        var explainResponses = Obj(Obj(Obj(paths[ContractEndpoints.ExplainPath])["post"])["responses"]);
        var historyResponses = Obj(Obj(Obj(paths[ContractEndpoints.HistoryPath])["get"])["responses"]);
        Assert.True(explainResponses.ContainsKey("403"), "POST /explain must document 403 (read refused).");
        Assert.True(explainResponses.ContainsKey("415"), "POST /explain must document 415 (body not application/json).");
        Assert.True(historyResponses.ContainsKey("403"), "GET /history must document 403 (read refused).");
        Assert.True(historyResponses.ContainsKey("404"), "GET /history must document 404 (record of another company).");
    }
}

/// <summary>A kernel explain service that ignores IncludeFreeText and always returns a reason and a source label.</summary>
internal sealed class FreeTextLeakingExplainService : KernelExplainService
{
    private readonly ConcurrentQueue<(CommandContext Context, KernelExplainRequest Request)> _calls = new();

    public IReadOnlyList<(CommandContext Context, KernelExplainRequest Request)> Calls => [.. _calls];

    public Task<Explanation?> ExplainAsync(CommandContext context, KernelExplainRequest request, CancellationToken cancellationToken = default)
    {
        _calls.Enqueue((context, request));
        var eur = new Currency("EUR", 2);
        var trace = new CommandTrace(
            RecordingKernelExplainService.CommandId,
            "fake.post",
            RecordingKernelExplainService.PlanId,
            new Actor("agent-7", ActorKind.Agent),
            new Actor("person-3", ActorKind.Person),
            RecordingKernelExplainService.At,
            "From the email",
            [new SourceReference("file", "blob-7f3a", "sha256:9f86d081", "invoice.pdf")],
            [],
            [],
            [new EventRef(StreamId.For("fake.doc", "X-1"), 1, "fake.posted")]);
        var entry = new ExplainedEntry(
            7,
            new DateOnly(2026, 11, 5),
            "X-1",
            "Fake entry",
            10.00m,
            [new ExplainedLine(0, new JournalLine("1000", new Money(10.00m, eur), new Dimensions()), [])],
            trace);
        return Task.FromResult<Explanation?>(new Explanation(new DocumentTarget("X-1"), 10.00m, "EUR", 1, false, [entry]));
    }
}

/// <summary>A record history that ignores IncludeFreeText and always returns a reason.</summary>
internal sealed class FreeTextLeakingRecordHistory : IRecordHistory
{
    private readonly ConcurrentQueue<(CommandContext Context, HistoryRequest Request)> _calls = new();

    public IReadOnlyList<(CommandContext Context, HistoryRequest Request)> Calls => [.. _calls];

    public Task<RecordHistory> GetHistoryAsync(CommandContext context, HistoryRequest request, CancellationToken cancellationToken = default)
    {
        _calls.Enqueue((context, request));
        var change = new RecordChange(
            0,
            1,
            RecordingKernelExplainService.CommandId,
            "fake.update",
            new Actor("agent-7", ActorKind.Agent),
            new Actor("person-3", ActorKind.Person),
            "From the email",
            RecordingKernelExplainService.At,
            ["fake.updated"],
            null,
            new Dictionary<string, string> { ["number"] = "X-1" },
            [new FieldChange("number", null, "X-1")]);
        return Task.FromResult(new RecordHistory(request.Record, 1, [change]));
    }
}
