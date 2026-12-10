using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/provenance-and-activity-log.md PV70-PV72 and PV76 over REST on the toy host (no Docker), with the
/// explain fixture: 09:00 INV-0001 by agent-7 for person-3 ("From the email", invoice.pdf), 10:00 a deposit by the same
/// agent, 11:00 a deposit by person-3 without provenance; the account seeded without a command. <c>GET
/// /queries/activity.list</c> lists them newest first with who, for whom, why and from what; reasons and source labels
/// only for a person; filters and paging as every query.
/// </summary>
public sealed class ActivityLogQueryTests
{
    private const string Log = "/queries/activity.list";

    private static async Task<JsonArray> RowsAsync(HttpClient client, string path, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.GetAsync(path, ToyHost.Ct);
        var body = await response.Content.ReadAsStringAsync(ToyHost.Ct);
        Assert.True(response.StatusCode == expected, $"GET {path} must answer {expected}; got {response.StatusCode}: {body}");
        return Arr(JsonNode.Parse(body));
    }

    private static string[] Column(JsonArray rows, string name) => [.. rows.Select(r => Obj(r)[name] is JsonValue v ? v.ToString() : null!)];

    private static string?[] Nullable(JsonArray rows, string name) => [.. rows.Select(r => Obj(r)[name] is JsonValue v ? v.ToString() : null)];

    /// <summary>
    /// Each row's sources as the web renders them, <c>{kind}:{id} ({label})</c> joined by <c>, </c>: since agent-redaction
    /// decision 6 the wire carries them as objects <c>{kind, id, label}</c> and the label is null for a redacted reader.
    /// </summary>
    private static string[] Sources(JsonArray rows) =>
    [
        .. rows.Select(r => string.Join(", ", Arr(Obj(r)["sources"]).Select(Obj).Select(s =>
            $"{Str(s["kind"])}:{Str(s["id"])}" + (s["label"] is JsonValue label ? $" ({label})" : "")))),
    ];

    [Fact]
    public async Task PV70_a_person_reads_every_committed_command_newest_first_with_who_for_whom_why_and_from_what()
    {
        // [SCENARIO] PV70: the seeded account (no command) and nothing else of the toy kernel is listed; the agent's rows
        // name the person they acted for; the reason and the source label (free text) are shown to a person.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        var rows = await RowsAsync(client, Log);

        Assert.Equal(
            [books.SecondDepositId.ToString("D"), books.FirstDepositId.ToString("D"), books.InvoiceId.ToString("D")],
            Column(rows, "id"));
        Assert.Equal(["person", "agent", "agent"], Column(rows, "actorKind"));
        Assert.Equal(["person-3", "agent-7", "agent-7"], Column(rows, "actorId"));
        Assert.Equal([null, "person-3", "person-3"], Nullable(rows, "onBehalfOfId"));
        Assert.Equal(["toy.deposit", "toy.deposit", "toy.issue-invoice"], Column(rows, "command"));
        Assert.Equal([null, "From the email", "From the email"], Nullable(rows, "reason"));
        Assert.Equal(["false", "true", "true"], Column(rows, "hasReason").Select(v => v.ToLowerInvariant()));
        Assert.Equal(["", "file:blob-7f3a (invoice.pdf)", "file:blob-7f3a (invoice.pdf)"], Sources(rows));
        Assert.Equal([null, null, "INV-0001"], Nullable(rows, "documentNo"));
        Assert.Equal(
            [ExplainBooks.SecondDepositAt, ExplainBooks.FirstDepositAt, ExplainBooks.InvoicedAt],
            Column(rows, "committedAt").Select(t => DateTimeOffset.Parse(t, CultureInfo.InvariantCulture)));
        Assert.Equal(["2026-11-05", "2026-11-05", "2026-11-05"], Column(rows, "committedOn"));
    }

    [Fact]
    public async Task PV71_an_agent_reads_the_same_rows_without_reasons_or_source_labels()
    {
        // [SCENARIO] PV71, design rule 7: text that may come from outside never reaches an agent through the log; whether
        // a reason was given still does.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.AgentCaller);
        using var client = app.GetTestClient();

        var rows = await RowsAsync(client, Log);

        Assert.Equal(3, rows.Count);
        Assert.All(Nullable(rows, "reason"), Assert.Null);
        Assert.Equal(["false", "true", "true"], Column(rows, "hasReason").Select(v => v.ToLowerInvariant()));
        Assert.Equal(["", "file:blob-7f3a", "file:blob-7f3a"], Sources(rows));
        Assert.DoesNotContain("invoice.pdf", rows.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("From the email", rows.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("?actorKind=agent", new[] { "first", "invoice" })]
    [InlineData("?actorKind=person", new[] { "second" })]
    [InlineData("?actorId=agent-7", new[] { "first", "invoice" })]
    [InlineData("?onBehalfOfId=person-3", new[] { "first", "invoice" })]
    [InlineData("?command=toy.deposit", new[] { "second", "first" })]
    [InlineData("?hasReason=false", new[] { "second" })]
    [InlineData("?hasReason=true&command=toy.issue-invoice", new[] { "invoice" })]
    [InlineData("?committedOnFrom=2026-11-06", new string[0])]
    [InlineData("?committedOnFrom=2026-11-05&committedOnTo=2026-11-05", new[] { "second", "first", "invoice" })]
    public async Task PV72_filters_keep_exactly_the_matching_rows(string filter, string[] expected)
    {
        // [SCENARIO] PV72 over REST, and the date range of PV73 (no company time zone here: UTC dates).
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();
        var ids = new Dictionary<string, string>
        {
            ["second"] = books.SecondDepositId.ToString("D"),
            ["first"] = books.FirstDepositId.ToString("D"),
            ["invoice"] = books.InvoiceId.ToString("D"),
        };

        var rows = await RowsAsync(client, Log + filter);

        Assert.Equal(expected.Select(e => ids[e]), Column(rows, "id"));
    }

    [Theory]
    [InlineData("?actorKind=robot", "actorKind")]
    [InlineData("?hasReason=maybe", "hasReason")]
    [InlineData("?committedOnFrom=5.11.2026", "committedOnFrom")]
    public async Task PV72_a_filter_value_the_log_cannot_take_is_a_typed_400(string filter, string field)
    {
        // [SCENARIO] list-usability open question 5 applied to the log: never an empty list an agent could take for an answer.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(Log + filter, ToyHost.Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await ToyHost.SingleErrorAsync(response);
        Assert.Equal(("query.invalid-filter", field), (error.Code, error.Field));
    }

    [Fact]
    public async Task PV75_paging_by_one_lists_each_row_once_and_a_cursor_only_continues_its_own_query()
    {
        // [SCENARIO] PV75, PV76 over REST: X-Next-After; another filter with the cursor is 400 query.invalid-paging.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();
        var ids = new List<string>();
        string? after = null;
        string? firstCursor = null;
        for (var guard = 0; guard < 10; guard++)
        {
            using var response = await client.GetAsync(Log + "?limit=1" + (after is null ? "" : "&after=" + Uri.EscapeDataString(after)), ToyHost.Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            ids.AddRange(Column(Arr(JsonNode.Parse(await response.Content.ReadAsStringAsync(ToyHost.Ct))), "id"));
            after = response.Headers.TryGetValues(ReadPaths.NextPageHeader, out var next) ? Assert.Single(next) : null;
            firstCursor ??= after;
            if (after is null)
            {
                break;
            }
        }

        Assert.Equal([books.SecondDepositId.ToString("D"), books.FirstDepositId.ToString("D"), books.InvoiceId.ToString("D")], ids);
        Assert.NotNull(firstCursor);
        using var wrong = await client.GetAsync(Log + "?limit=1&actorKind=agent&after=" + Uri.EscapeDataString(firstCursor), ToyHost.Ct);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var error = await ToyHost.SingleErrorAsync(wrong);
        Assert.Equal(("query.invalid-paging", "after"), (error.Code, error.Field));
    }

    [Fact]
    public async Task PV96_a_cursor_made_in_another_company_gets_the_same_answer_as_text_that_is_no_cursor()
    {
        // [SCENARIO] PV96 over REST: the refusal must not tell that the other company's command exists.
        var books = ExplainBooks.Posted();
        var other = ExplainBooks.PersonContext with { Company = ExplainBooks.OtherCompany };
        Assert.True(books.Kernel.Execute(other, CommandPlan.Of(new Toy.Deposit(Guid.NewGuid(), "A-1", 1m))).Committed);
        Assert.True(books.Kernel.Execute(other, CommandPlan.Of(new Toy.Deposit(Guid.NewGuid(), "A-1", 2m))).Committed);
        string theirs;
        await using (var app = await ExplainBooks.StartAsAsync(books.Kernel, new Caller(other, FakeCallerContext.Scopes())))
        using (var client = app.GetTestClient())
        using (var response = await client.GetAsync(Log + "?limit=1", ToyHost.Ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            theirs = Assert.Single(response.Headers.GetValues(ReadPaths.NextPageHeader));
        }

        await using var ours = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var ourClient = ours.GetTestClient();
        using var foreign = await ourClient.GetAsync(Log + "?limit=1&after=" + Uri.EscapeDataString(theirs), ToyHost.Ct);
        using var garbage = await ourClient.GetAsync(Log + "?limit=1&after=not-a-cursor", ToyHost.Ct);

        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, garbage.StatusCode);
        var a = await ToyHost.SingleErrorAsync(foreign);
        var b = await ToyHost.SingleErrorAsync(garbage);
        Assert.Equal(("query.invalid-paging", "after"), (a.Code, a.Field));
        Assert.Equal((b.Code, b.Field, b.Message), (a.Code, a.Field, a.Message));
    }
}
