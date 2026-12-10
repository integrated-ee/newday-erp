using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>Spec section 3 (IN14-IN16): the inbox list, the item record and the view, as data.</summary>
public sealed class InboxReadTests
{
    private static readonly DateTimeOffset Eleven = At.AddHours(1);

    /// <summary>IN14's givens: P1 uploaded at 10:00 and dismissed; S1 by mail at 11:00; C1 in another company.</summary>
    private static InMemoryKernel Given14()
    {
        var kernel = NewKernel();
        Given(kernel, Person, Upload(P1), new DismissInboxItem(Id(), ItemOf(P1), "spam"));
        Given(kernel, Mailbox, FromMail(S1, fileName: "statement.xml", mediaType: InboundMediaTypes.Xml, kind: InboundKinds.BankStatement, format: "camt.053", receivedAt: Eleven));
        Given(kernel, Person with { Company = OtherCompany }, Upload(C1, fileName: "other.csv", mediaType: InboundMediaTypes.Csv));
        return kernel;
    }

    private static InboxItemRow RowS1() => new(
        ItemOf(S1).ToString("D"), "statement.xml", "new", InboundKinds.BankStatement, "camt.053", "mailbox", VendorAddress, InboundMailWorker.Actor.Id,
        Eleven, InboundMediaTypes.Xml, S1.Length, Sha(S1), "pass");

    private static InboxItemRow RowP1() => new(
        ItemOf(P1).ToString("D"), "p1.pdf", "dismissed", InboundKinds.Other, null, "upload", null, Person.Actor.Id,
        At, InboundMediaTypes.Pdf, P1.Length, Sha(P1), null);

    private static async Task<InboxItemRow[]> QueryAsync(InMemoryKernel kernel, CompanyId company, params (string Name, string Value)[] filters)
    {
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == InboxReadNames.ItemsQuery);
        var scope = new ReadScope(Tenant, company, kernel, kernel, kernel.Explainer());
        var page = await query.Read(scope, new QueryRequest(filters.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal), null, 100), Ct);
        return [.. page.Rows.Cast<InboxItemRow>()];
    }

    [Fact]
    public void IN14_the_query_is_registered_for_the_inbox_item_entity_with_status_and_kind_filters()
    {
        var query = Assert.Single(NewKernel().Catalog.Queries, q => q.Name == InboxReadNames.ItemsQuery);

        Assert.Equal((InboxReadNames.ItemEntity, typeof(InboxItemRow)), (query.Entity, query.RowType));
        Assert.Contains("status", query.Filters);
        Assert.Contains("kind", query.Filters);
    }

    [Fact]
    public async Task IN14_the_list_shows_the_companys_items_newest_first_with_their_provenance()
    {
        // [SCENARIO] IN14
        var rows = await QueryAsync(Given14(), Company);

        Assert.Equal([RowS1(), RowP1()], rows);
    }

    [Fact]
    public async Task IN14_filters_by_status_and_kind()
    {
        var kernel = Given14();

        Assert.Equal([RowS1()], await QueryAsync(kernel, Company, ("status", "new")));
        Assert.Equal([RowP1()], await QueryAsync(kernel, Company, ("status", "dismissed")));
        Assert.Equal([RowS1()], await QueryAsync(kernel, Company, ("kind", InboundKinds.BankStatement)));
        Assert.Empty(await QueryAsync(kernel, Company, ("status", "done")));
    }

    [Fact]
    public async Task IN14_another_companys_items_never_show()
    {
        var kernel = Given14();

        var other = await QueryAsync(kernel, OtherCompany);

        Assert.Equal([ItemOf(C1, OtherCompany).ToString("D")], other.Select(r => r.Id).ToArray());
        Assert.DoesNotContain(await QueryAsync(kernel, Company), r => r.FileName == "other.csv");
    }

    [Fact]
    public async Task IN14_a_reopened_item_shows_as_new_again()
    {
        var kernel = Given14();
        Given(kernel, Person, new ReopenInboxItem(Id(), ItemOf(P1), "not spam"));

        Assert.Equal([RowS1(), RowP1() with { Status = "new" }], await QueryAsync(kernel, Company));
    }

    private static RecordReadDefinition ItemRecord(InMemoryKernel kernel) =>
        Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == InboxReadNames.ItemEntity);

    [Fact]
    public async Task IN15_the_record_read_shows_the_item_with_its_full_provenance()
    {
        // [SCENARIO] IN15
        var kernel = NewKernel();
        Given(kernel, Mailbox, FromMail(P1));
        var record = ItemRecord(kernel);

        var snapshot = await record.Read(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), ItemOf(P1).ToString("D"), Ct);

        Assert.NotNull(snapshot);
        Assert.Equal(StreamOf(P1), snapshot.Stream);
        Assert.Equal(
            new InboxItemView("invoice-a-1001.pdf", "new", InboundKinds.Other, null, InboundMediaTypes.Pdf, P1.Length, Sha(P1), "mailbox", At, InboundMailWorker.Actor.Id,
                VendorAddress, CompanyAddress, M1Id, "pass", "pass", "pass", null, null),
            snapshot.Values);
    }

    [Fact]
    public async Task IN15_the_record_shows_the_dismissal_reason_and_lowercase_results()
    {
        var kernel = NewKernel();
        Given(kernel, Mailbox, FromMail(P1, authentication: new MailAuthentication(MailAuthResult.SoftFail, MailAuthResult.None, MailAuthResult.TempError)));
        Given(kernel, Person, new DismissInboxItem(Id(), ItemOf(P1), "spam"));

        var snapshot = await ItemRecord(kernel).Read(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), ItemOf(P1).ToString("D"), Ct);

        var view = Assert.IsType<InboxItemView>(snapshot?.Values);
        Assert.Equal(("dismissed", "spam", "softfail", "none", "temperror"), (view.Status, view.Reason, view.Spf, view.Dkim, view.Dmarc));
    }

    [Fact]
    public void IN15_the_record_has_its_title_status_and_actions()
    {
        var record = ItemRecord(NewKernel());

        Assert.Equal((InboxStreams.ItemCategory, typeof(InboxItemView), "fileName", "status"), (record.Category, record.ViewType, record.TitleField, record.StatusField));
        var complete = Assert.Single(record.Actions, a => a.Command == "inbox.complete");
        var dismiss = Assert.Single(record.Actions, a => a.Command == "inbox.dismiss");
        Assert.Equal(("status", "new"), (complete.WhenField, complete.WhenEquals));
        Assert.Equal(("status", "new"), (dismiss.WhenField, dismiss.WhenEquals));
        Assert.Contains(record.Actions, a => a.Command == "inbox.reopen");
        Assert.Null(record.Restore);
    }

    [Fact]
    public async Task IN15_another_companys_item_reads_as_none()
    {
        var kernel = NewKernel();
        Given(kernel, Person with { Company = OtherCompany }, Upload(P1));

        var mine = await ItemRecord(kernel).Read(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), ItemOf(P1, OtherCompany).ToString("D"), Ct);
        var garbage = await ItemRecord(kernel).Read(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), "not-a-guid", Ct);

        Assert.Null(mine);
        Assert.Null(garbage);
    }

    [Fact]
    public void IN16_the_inbox_is_a_grid_view_over_the_items_query()
    {
        // [SCENARIO] IN16
        var json = Assert.Single(NewKernel().Catalog.Views, v => (string?)JsonElement.Parse(v).GetProperty("id").GetString() == InboxReadNames.ItemsView);
        var view = JsonElement.Parse(json);

        Assert.Equal("grid", view.GetProperty("kind").GetString());
        Assert.Equal(InboxReadNames.ItemsQuery, view.GetProperty("query").GetString());
        Assert.Equal("Inbox", view.GetProperty("title").GetProperty("en").GetString());
        Assert.Equal("Sisendkaust", view.GetProperty("title").GetProperty("et").GetString());
        Assert.Equal(
            ["receivedAt", "fileName", "kind", "channel", "sender", "status"],
            view.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("field").GetString()).ToArray());
    }
}
