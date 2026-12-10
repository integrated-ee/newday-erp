using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;
using static NewDay.Modules.Documents.Tests.Emails.EmailTestData;

namespace NewDay.Modules.Documents.Tests.Emails;

/// <summary>Spec docs/specs/slice-4/email.md E31–E33: the <c>email.list</c> query and the email items of the home queue.</summary>
public sealed class EmailListAndQueueTests
{
    private static readonly DateTimeOffset At10 = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int minute) => At10.AddMinutes(minute);

    private static readonly CompanyId OtherCompany = new(new Guid("0b000000-0000-4000-8000-0000000000b2"));

    /// <summary>
    /// SI-1 and SI-2 posted and rendered at 10:00; 10:01 m1 SI-1 to a@acme.ee, 10:02 sent; 10:03 m2 SI-1 to
    /// b@bounce.test, 10:05 hard bounce; 10:06 m3 SI-2 to c@acme.ee, 10:07 sent.
    /// </summary>
    private sealed class Story
    {
        public Story()
        {
            Clock = new TestClock(At10);
            Kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), Clock);
            DocumentsTestData.Given(Kernel, [.. Setup(), V1Invoice(), Rendered("SI-1"), V1Invoice(), Rendered("SI-2")]);
            Run(1, M1);
            Run(2, new RecordEmailSent(Id(), M1.CommandId, "fake", "fake-1"));
            Run(3, M2);
            Run(5, new RecordEmailDeliveryStatus(Id(), M2.CommandId, EmailDeliveryStatus.HardBounce, Bounce550));
            Run(6, M3);
            Run(7, new RecordEmailSent(Id(), M3.CommandId, "fake", "fake-2"));
        }

        public TestClock Clock { get; }

        public InMemoryKernel Kernel { get; }

        public SendDocumentEmail M1 { get; } = Send(to: "a@acme.ee");

        public SendDocumentEmail M2 { get; } = Send(to: "b@bounce.test");

        public SendDocumentEmail M3 { get; } = Send(to: "c@acme.ee", documentNo: "SI-2");

        public void Run(int minute, Command command)
        {
            Clock.Now = At(minute);
            Ok(Kernel, command);
        }

        public ReadScope Scope(CompanyId? company = null) => new(Tenant, company ?? DocumentsTestData.Company, Kernel, Kernel, Kernel.Explainer());
    }

    private static async Task<QueryPage> ListAsync(Story story, IReadOnlyDictionary<string, string> filters, string? after = null, int limit = 100, CompanyId? company = null)
    {
        var query = Assert.Single(story.Kernel.Catalog.Queries, q => q.Name == EmailReadNames.MessagesQuery);
        return await query.Read(story.Scope(company), new QueryRequest(filters, after, limit), Ct);
    }

    private static Dictionary<string, string> Si1 => new() { ["documentType"] = DocumentTypes.SalesInvoice, ["documentNo"] = "SI-1" };

    // --- E31 ---------------------------------------------------------------------------------------

    [Fact]
    public void E31_the_query_is_registered_with_document_filters()
    {
        var query = Assert.Single(ModuleCatalog.Build(AllModules()).Queries, q => q.Name == EmailReadNames.MessagesQuery);

        Assert.Equal(EmailReadNames.MessageEntity, query.Entity);
        Assert.Equal(typeof(EmailMessageRow), query.RowType);
        Assert.Equal(["documentNo", "documentType"], query.Filters.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task E31_a_documents_messages_in_the_order_requested_with_status_detail_and_times()
    {
        var story = new Story();

        var page = await ListAsync(story, Si1);

        Assert.Equal(
            Json(new[]
            {
                new EmailMessageRow(story.M1.CommandId.ToString("D"), DocumentTypes.SalesInvoice, "SI-1", "a@acme.ee", EtInvoiceSubject, "sent", null, TestContexts.Default.Actor.Id, At(1), At(2)),
                new EmailMessageRow(story.M2.CommandId.ToString("D"), DocumentTypes.SalesInvoice, "SI-1", "b@bounce.test", EtInvoiceSubject, "hard-bounce", Bounce550, TestContexts.Default.Actor.Id, At(3), At(5)),
            }),
            Json(page.Rows.Cast<EmailMessageRow>().ToArray()));
        Assert.Null(page.Next);
    }

    [Fact]
    public async Task E31_without_filters_the_companys_messages_and_another_company_sees_none()
    {
        var story = new Story();

        var all = await ListAsync(story, new Dictionary<string, string>());
        var other = await ListAsync(story, new Dictionary<string, string>(), company: OtherCompany);
        var otherSi1 = await ListAsync(story, Si1, company: OtherCompany);

        Assert.Equal(
            new[] { story.M1.CommandId, story.M2.CommandId, story.M3.CommandId }.Select(i => i.ToString("D")).Order(StringComparer.Ordinal).ToArray(),
            all.Rows.Cast<EmailMessageRow>().Select(r => r.Id).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("Arve SI-2 – Demo OÜ", all.Rows.Cast<EmailMessageRow>().Single(r => r.DocumentNo == "SI-2").Subject);
        Assert.Empty(other.Rows);
        Assert.Empty(otherSi1.Rows);
    }

    [Fact]
    public async Task E31_a_documents_list_pages_without_losing_rows()
    {
        var story = new Story();

        var first = await ListAsync(story, Si1, limit: 1);
        var second = await ListAsync(story, Si1, after: first.Next, limit: 1);

        Assert.Equal([story.M1.CommandId.ToString("D")], first.Rows.Cast<EmailMessageRow>().Select(r => r.Id).ToArray());
        Assert.NotNull(first.Next);
        Assert.Equal([story.M2.CommandId.ToString("D")], second.Rows.Cast<EmailMessageRow>().Select(r => r.Id).ToArray());
        Assert.Null(second.Next);
    }

    [Fact]
    public async Task E31_a_status_change_updates_the_row()
    {
        var story = new Story();
        story.Run(9, new RecordEmailDeliveryStatus(Id(), story.M1.CommandId, EmailDeliveryStatus.Delivered));

        var row = (await ListAsync(story, Si1)).Rows.Cast<EmailMessageRow>().First();

        Assert.Equal(("delivered", At(9)), (row.Status, row.UpdatedAt));
    }

    // --- E32 ---------------------------------------------------------------------------------------

    [Fact]
    public async Task E32_a_hard_bounce_is_a_waiting_queue_item_suggesting_to_send_again()
    {
        var story = new Story();

        var items = await new EmailQueueSource { Clock = story.Clock }.ItemsAsync(story.Scope(), Ct);

        var item = Assert.Single(items);
        Assert.Equal(
            new QueueItemResponse(
                "email:" + story.M2.CommandId.ToString("D"),
                "Email of SI-1 to b@bounce.test bounced",
                "email.send",
                new QueueActor("system", "Email"),
                At(5),
                "waiting"),
            item);
    }

    [Theory]
    [InlineData("complaint", "Email of SI-2 to c@acme.ee was marked as spam")]
    [InlineData("suppressed", "Email of SI-2 to c@acme.ee was not sent: the address is blocked")]
    [InlineData("failed", "Email of SI-2 to c@acme.ee could not be sent")]
    public async Task E32_complaints_suppressions_and_failures_are_items_too(string what, string title)
    {
        var story = new Story();
        var m4 = Send(to: "c@acme.ee", documentNo: "SI-2");
        story.Run(8, m4);
        story.Run(10, what switch
        {
            "complaint" => new RecordEmailDeliveryStatus(Id(), m4.CommandId, EmailDeliveryStatus.Complaint),
            "suppressed" => new RecordEmailDeliveryStatus(Id(), m4.CommandId, EmailDeliveryStatus.Suppressed),
            _ => new RecordEmailFailure(Id(), m4.CommandId, EmailErrors.SendFailed, "451 later"),
        });

        var items = await new EmailQueueSource { Clock = story.Clock }.ItemsAsync(story.Scope(), Ct);

        Assert.Equal(
            [("email:" + m4.CommandId.ToString("D"), title, At(10)), ("email:" + story.M2.CommandId.ToString("D"), "Email of SI-1 to b@bounce.test bounced", At(5))],
            items.Select(i => (i.Id, i.Title, i.CreatedAt)).ToArray());
    }

    [Fact]
    public async Task E32_requested_sent_delivered_and_soft_bounced_messages_are_no_items()
    {
        var story = new Story();
        var requested = Send(documentNo: "SI-2");
        var soft = Send(documentNo: "SI-2");
        story.Run(8, requested);
        story.Run(9, soft);
        story.Run(10, new RecordEmailSent(Id(), soft.CommandId, "fake", "fake-3"));
        story.Run(11, new RecordEmailDeliveryStatus(Id(), soft.CommandId, EmailDeliveryStatus.SoftBounce, "452 full"));
        story.Run(12, new RecordEmailDeliveryStatus(Id(), story.M3.CommandId, EmailDeliveryStatus.Delivered));

        var items = await new EmailQueueSource { Clock = story.Clock }.ItemsAsync(story.Scope(), Ct);

        Assert.Equal(["email:" + story.M2.CommandId.ToString("D")], items.Select(i => i.Id).ToArray());
    }

    // --- E33 ---------------------------------------------------------------------------------------

    [Fact]
    public async Task E33_a_later_message_of_the_same_document_that_is_sent_closes_the_item()
    {
        var story = new Story();
        var later = Send(to: "arved@acme.ee");
        story.Run(20, later);
        Assert.Single(await new EmailQueueSource { Clock = story.Clock }.ItemsAsync(story.Scope(), Ct)); // requested only: still open
        story.Run(21, new RecordEmailSent(Id(), later.CommandId, "fake", "fake-9"));

        var items = await new EmailQueueSource { Clock = story.Clock }.ItemsAsync(story.Scope(), Ct);

        Assert.Empty(items);
    }

    [Fact]
    public async Task E33_a_later_delivered_message_closes_it_and_a_later_bounce_does_not()
    {
        var story = new Story();
        var bounced = Send(to: "x@bounce.test");
        story.Run(20, bounced);
        story.Run(21, new RecordEmailDeliveryStatus(Id(), bounced.CommandId, EmailDeliveryStatus.HardBounce, Bounce550));

        var both = await new EmailQueueSource { Clock = story.Clock }.ItemsAsync(story.Scope(), Ct);
        Assert.Equal(["email:" + bounced.CommandId.ToString("D"), "email:" + story.M2.CommandId.ToString("D")], both.Select(i => i.Id).ToArray());

        var delivered = Send(to: "y@acme.ee");
        story.Run(22, delivered);
        story.Run(23, new RecordEmailDeliveryStatus(Id(), delivered.CommandId, EmailDeliveryStatus.Delivered));

        Assert.Empty(await new EmailQueueSource { Clock = story.Clock }.ItemsAsync(story.Scope(), Ct));
    }

    [Fact]
    public async Task E33_a_message_sent_before_the_bounce_or_of_another_document_does_not_close_it_and_another_company_never_sees_it()
    {
        // In the story m1 (SI-1) was sent before m2 bounced and m3 (SI-2) was sent after: the item stays.
        var story = new Story();

        Assert.Single(await new EmailQueueSource { Clock = story.Clock }.ItemsAsync(story.Scope(), Ct));
        Assert.Empty(await new EmailQueueSource { Clock = story.Clock }.ItemsAsync(story.Scope(OtherCompany), Ct));
    }

    [Fact]
    public async Task E33_clearing_the_address_flag_does_not_close_the_item()
    {
        // The item is about the document not reaching the customer, not about the address.
        var story = new Story();
        story.Run(30, new ClearEmailAddressFlag(Id(), "b@bounce.test", "Typo fixed"));

        Assert.Single(await new EmailQueueSource { Clock = story.Clock }.ItemsAsync(story.Scope(), Ct));
    }
}
