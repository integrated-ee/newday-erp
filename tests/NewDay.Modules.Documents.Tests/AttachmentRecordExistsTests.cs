using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// #407 (the scenarios of the issue's last comment, from the spec review; decisions logged on #194): <c>attachment.add</c>
/// refuses a record that does not exist or does not take attachments. A record takes attachments when a module's record
/// read of its category says so (<see cref="RecordReadDefinition.Attachments"/>; per module, no list in core). In order,
/// the same in simulate and execute: malformed or another company's record, <c>attachment.record-invalid</c> (unchanged);
/// a category that takes no attachments, <c>attachment.record-not-found</c> with rule <c>attachable-record</c>, decided
/// before any existence read so an index or personal-data stream cannot be probed; an attachable category without such a
/// record, the same code with rule <c>record-exists</c>. The existence read goes through the plan (a record created by an
/// earlier step counts) and is recorded as a predicate, not as the record's version. No record content in the refusal.
/// </summary>
public sealed class AttachmentRecordExistsTests
{
    private const string RecordNotFound = "attachment.record-not-found";

    private const string AttachableRecord = "attachable-record";

    private const string RecordExists = "record-exists";

    /// <summary>What customer C's records hold that the caller did not send: a refusal must show none of it.</summary>
    private static readonly string[] CustomerContent =
        [CustomerName, CustomerRegNo, CustomerVatNo, CustomerAddress, CustomerC.ToString("D"), "434.00", "434,00", "350.00", "350,00", "Consulting", "Travel"];

    private static AddAttachment Add(string record, Guid? id = null) =>
        new(id ?? Id(), record, NewSha256(), 2048, "contract.pdf", "application/pdf");

    /// <summary>A fresh 64-character lowercase hex hash, so no two adds collide on <c>attachment.duplicate</c>.</summary>
    private static string NewSha256() => Convert.ToHexStringLower([.. Guid.NewGuid().ToByteArray(), .. Guid.NewGuid().ToByteArray()]);

    private static string CustomerRecord(Guid customerId) => SalesStreams.Customer(Company, customerId).ToString();

    private static string CompanyPrefix => Company.Value.ToString("D") + ":";

    /// <summary>A legal-person customer other than C (its own registration number, no VAT number), so no duplicate warning.</summary>
    private static CreateCustomer OtherCustomer(Guid customerId, string registrationNumber = "10000003") =>
        new(Id(), customerId, "Beta OÜ", EstonianPostingGroups.Domestic, 14, registrationNumber, null, "Pärnu mnt 1, Tallinn", VatTreatment: PartyVatTreatment.Domestic);

    /// <summary>
    /// The plan was refused with <c>attachment.record-not-found</c> on <c>record</c> with <paramref name="rule"/>, simulate
    /// refused it the same, and nothing was attached to <paramref name="record"/>.
    /// </summary>
    private static TypedError Refused(ScenarioResult result, string record, string rule)
    {
        result.ThenRefused(RecordNotFound, "record");
        var error = Assert.Single(result.Executed.Errors, e => e.Code == RecordNotFound);
        Assert.Equal(("record", rule), (error.Field, error.Rule));
        Assert.False(result.Simulated.Succeeded, "Simulate must refuse what execute refuses.");
        Assert.Equal(Json(result.Executed.Errors), Json(result.Simulated.Errors));
        Assert.Null(result.Kernel.State<RecordAttachmentsState>(DocumentStreams.Attachments(Company, record)));
        return error;
    }

    /// <summary>
    /// The refusal's message, suggestion and arguments show none of <paramref name="content"/> (values the record holds),
    /// except what the caller sent in <paramref name="record"/> itself.
    /// </summary>
    private static void AssertNoRecordContent(TypedError error, string record, IEnumerable<string> content)
    {
        string?[] said = [error.Message, error.Suggestion?.Command, error.Suggestion?.Reason, .. error.Args?.Values ?? []];
        foreach (var value in content.Where(v => !record.Contains(v, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var text in said.OfType<string>())
            {
                Assert.False(
                    text.Contains(value, StringComparison.OrdinalIgnoreCase),
                    $"The refusal must not show what the record holds, but it says '{value}': {text}");
            }
        }
    }

    // --- an attachable category without such a record ---------------------------------------------------------------------

    [Fact]
    public void An_invoice_number_that_was_never_posted_is_refused_record_exists()
    {
        // [SCENARIO] #407: an attachable category (sales.invoice) but no such record; SI-1 is posted, SI-2 is not.
        var record = InvoiceRecord("SI-2");

        var result = WithCompany().GivenExecuted(V1Invoice()).When(Add(record));

        var error = Refused(result, record, RecordExists);
        AssertNoRecordContent(error, record, CustomerContent);
    }

    [Fact]
    public void A_customer_that_does_not_exist_is_refused_record_exists()
    {
        // [SCENARIO] #407: a record category (versioned master data) without that record; customer C exists, this one not.
        var record = CustomerRecord(Guid.NewGuid());

        var result = WithCompany().When(Add(record));

        var error = Refused(result, record, RecordExists);
        AssertNoRecordContent(error, record, CustomerContent);
    }

    [Fact]
    public void An_existing_record_is_still_accepted_and_the_file_is_on_that_record()
    {
        // [SCENARIO] #407: the right record is accepted (regression guard for the check): a posted invoice and customer C.
        foreach (var record in new[] { InvoiceRecord("SI-1"), CustomerRecord(CustomerC) })
        {
            var add = Add(record);

            WithCompany().GivenExecuted(V1Invoice()).When(add)
                .ThenEventsIn(
                    DocumentStreams.Attachments(Company, record),
                    new AttachmentAdded(add.CommandId, record, add.Sha256, add.Length, add.FileName, add.MediaType, AttachmentSource.Upload, RetentionClasses.SourceDocument, TestContexts.Default.Actor.Id));
        }
    }

    // --- create and attach in one plan ----------------------------------------------------------------------------------------

    [Fact]
    public void A_customer_created_by_an_earlier_step_of_the_same_plan_takes_the_attachment()
    {
        // [SCENARIO] #407 (J25 for a record category): the existence read sees the plan's earlier steps.
        var customer = Guid.NewGuid();
        var record = CustomerRecord(customer);
        var add = Add(record);

        var result = WithCompany().When(OtherCustomer(customer), add);

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var attachment = Assert.Single(result.Kernel.State<RecordAttachmentsState>(DocumentStreams.Attachments(Company, record))!.Attachments);
        Assert.Equal((add.CommandId, add.Sha256), (attachment.AttachmentId, attachment.Sha256));
    }

    [Fact]
    public void An_invoice_posted_by_an_earlier_step_of_the_same_plan_takes_the_attachment()
    {
        // [SCENARIO] #407 (J25 for an event stream): post SI-1 and attach its signed copy in one plan.
        var record = InvoiceRecord("SI-1");

        var result = WithCompany().When(V1Invoice(), Add(record));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        result.ThenNumbers("SI-1");
        Assert.Single(result.Kernel.State<RecordAttachmentsState>(DocumentStreams.Attachments(Company, record))!.Attachments);
    }

    [Fact]
    public void An_attachment_before_the_step_that_creates_its_record_is_refused_record_exists_and_the_plan_commits_nothing()
    {
        // [SCENARIO] #407: the existence read is the plan as it stands at the step, not the plan's end.
        var customer = Guid.NewGuid();
        var record = CustomerRecord(customer);

        var result = WithCompany().When(Add(record), OtherCustomer(customer));

        Refused(result, record, RecordExists);
        Assert.Null(result.Kernel.State<object>(SalesStreams.Customer(Company, customer)));
    }

    // --- categories that take no attachments ----------------------------------------------------------------------------------

    /// <summary>Streams of customer C's company that exist after SI-1 is posted and attached to, in categories without attachments.</summary>
    public static TheoryData<string> NonAttachableStreams => new() { "open-item", "customer-number-index", "attachments-of-a-record" };

    private static StreamId NonAttachable(string kind) => kind switch
    {
        "open-item" => PaymentStreams.OpenItem(Company, "SI-1"),
        "customer-number-index" => PartyNumberIndex.Row(SalesStreams.CustomerNumberIndexCategory, Company, PartyNumber.RegistrationNumber, PartyDetails.Key(CustomerRegNo)!),
        "attachments-of-a-record" => DocumentStreams.Attachments(Company, InvoiceRecord("SI-1")),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    [Theory]
    [MemberData(nameof(NonAttachableStreams))]
    public void An_existing_stream_of_a_category_without_attachments_is_refused_attachable_record_without_reading_it(string kind)
    {
        // [SCENARIO] #407: an existing stream (an open item, a number index row, an attachment list) is no attachable record.
        var stream = NonAttachable(kind);
        var record = stream.ToString();

        var result = WithCompany().GivenExecuted(V1Invoice(), Add(InvoiceRecord("SI-1"))).When(Add(record));

        Assert.True(result.Kernel.Streams().ContainsKey(stream), $"Test setup: {record} must exist.");
        var error = Refused(result, record, AttachableRecord);
        Assert.DoesNotContain(result.Executed.Steps[0].Reads, r => r.Stream == stream);
        Assert.DoesNotContain(result.Simulated.Steps[0].Reads, r => r.Stream == stream);
        AssertNoRecordContent(error, record, [.. CustomerContent, "C-0001"]);
    }

    [Fact]
    public void A_category_without_attachments_is_refused_the_same_whether_or_not_the_stream_exists()
    {
        // [SCENARIO] #407: no existence oracle. Customer D's registration number 10000009 has an index row in one world
        // and none in the other; the same command text gets the same refusal in both.
        var customerD = Guid.NewGuid();
        var row = PartyNumberIndex.Row(SalesStreams.CustomerNumberIndexCategory, Company, PartyNumber.RegistrationNumber, PartyDetails.Key("10000009")!);
        var record = row.ToString();
        var commandId = Id();

        var exists = WithCompany().GivenExecuted(OtherCustomer(customerD, "10000009")).When(Add(record, commandId));
        var absent = WithCompany().When(Add(record, commandId));

        Assert.True(exists.Kernel.Streams().ContainsKey(row), "Test setup: D's registration number must have an index row.");
        Assert.False(absent.Kernel.Streams().ContainsKey(row), "Test setup: without D there is no index row.");
        var whenExists = Refused(exists, record, AttachableRecord);
        var whenAbsent = Refused(absent, record, AttachableRecord);
        Assert.Equal(Json(whenAbsent), Json(whenExists));
        AssertNoRecordContent(whenExists, record, ["Beta OÜ", "10000009", customerD.ToString("D")]);
    }

    [Theory]
    [InlineData("purchase.invoice")] // the category guessed on 3 Dec 2026: no module has it
    [InlineData("sales.invoices")]
    [InlineData("payments.open-item")] // a record read without attachments
    [InlineData("documents.attachments")]
    public void A_category_that_takes_no_attachments_is_refused_attachable_record_for_an_invoice_number_that_exists(string category)
    {
        // [SCENARIO] #407: the wrong category of a posted document; the number exists, the record named does not take files.
        var record = $"{category}/{CompanyPrefix}SI-1";

        var result = WithCompany().GivenExecuted(V1Invoice()).When(Add(record));

        var error = Refused(result, record, AttachableRecord);
        AssertNoRecordContent(error, record, CustomerContent);
    }

    [Theory]
    [InlineData("sales.invoice/0d000000-0000-4000-8000-0000000000e2:SI-1")] // attachable category, another company
    [InlineData("purchase.invoice/0d000000-0000-4000-8000-0000000000e2:SI-1")] // no attachments and another company
    [InlineData("purchase.invoice/")]
    [InlineData("purchase.invoice")]
    public void A_malformed_record_or_one_of_another_company_is_still_record_invalid_before_the_category_is_looked_at(string record)
    {
        // [SCENARIO] #407: malformed or another company's record → attachment.record-invalid (unchanged), first.
        var result = WithCompany().GivenExecuted(V1Invoice()).When(Add(record));

        result.ThenRefused(DocumentErrors.AttachmentRecordInvalid, "record");
        Assert.DoesNotContain(result.Executed.Errors, e => e.Code == RecordNotFound);
    }

    // --- the rule is the record read's flag --------------------------------------------------------------------------------

    [Fact]
    public void Whether_a_category_takes_attachments_is_its_record_reads_flag_not_a_list_in_the_documents_module()
    {
        // [SCENARIO] #407: "attachable records are those whose RecordReadDefinition.Attachments is set (per module, no list
        // in core)". The same toy widget W-1 is accepted when its record read says Attachments and refused when it does not.
        var record = AttachToyModule.Widget(Company, "W-1").ToString();

        var takes = AttachToy(attachments: true).GivenExecuted(new SaveAttachToyWidget(Id(), "W-1")).When(Add(record));
        var doesNot = AttachToy(attachments: false).GivenExecuted(new SaveAttachToyWidget(Id(), "W-1")).When(Add(record));

        Assert.True(takes.Executed.Committed, Json(takes.Executed.Errors));
        Refused(doesNot, record, AttachableRecord);
    }

    [Fact]
    public void A_toy_category_with_attachments_refuses_a_widget_that_was_never_saved_and_a_category_without_a_record_read()
    {
        // [SCENARIO] #407: record-exists for the flagged category; attachable-record for a category no record read names.
        var missing = AttachToyModule.Widget(Company, "W-2").ToString();
        var index = AttachToyModule.IndexRow(Company, "W-1").ToString();

        var noWidget = AttachToy(attachments: true).GivenExecuted(new SaveAttachToyWidget(Id(), "W-1")).When(Add(missing));
        var indexRow = AttachToy(attachments: true).GivenExecuted(new SaveAttachToyWidget(Id(), "W-1"), new SaveAttachToyIndexRow(Id(), "W-1")).When(Add(index));

        Refused(noWidget, missing, RecordExists);
        Assert.True(indexRow.Kernel.Streams().ContainsKey(AttachToyModule.IndexRow(Company, "W-1")), "Test setup: the index row must exist.");
        Refused(indexRow, index, AttachableRecord);
    }

    private static Scenario AttachToy(bool attachments) =>
        Scenario.For([.. AllModules(), new AttachToyModule(attachments)]).GivenExecutedAs(TestContexts.SignedInNow, NewCompany(), ApplyPack());

    // --- the read ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_record_is_read_as_existing_not_at_its_version()
    {
        // [SCENARIO] #407 (spec review): the existence read is a predicate (exists = true), not the stream version, so a
        // later event on the invoice or a new version of the customer does not invalidate the attachment's decision.
        foreach (var stream in new[] { SalesStreams.Invoice(Company, "SI-1"), SalesStreams.Customer(Company, CustomerC) })
        {
            var result = WithCompany().GivenExecuted(V1Invoice()).When(Add(stream.ToString()));

            Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
            var reads = result.Executed.Steps[0].Reads;
            Assert.Contains(reads, r => r.Stream == stream);
            Assert.DoesNotContain(reads, r => r.Stream == stream && r is VersionRead);
        }
    }

    // --- property ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void Every_stream_of_the_company_takes_an_attachment_exactly_when_it_exists_and_a_record_read_of_its_category_says_attachments()
    {
        // [PROPERTY] #407 over every stream a sales company with SI-1, SC-1 and an attachment has: an existing stream of an
        // attachable category is accepted; an existing stream of any other category is refused attachable-record without
        // being read; a key that does not exist is refused record-exists in an attachable category and attachable-record
        // in any other. Simulated (the same code path as execute, nothing committed).
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6));
        Given(kernel, Add(InvoiceRecord("SI-1")));
        var attachable = kernel.Catalog.RecordReads.Where(r => r.Attachments).Select(r => r.Category).ToHashSet(StringComparer.Ordinal);
        var streams = kernel.Streams()
            .Where(s => s.Key.Key.StartsWith(CompanyPrefix, StringComparison.Ordinal) && s.Value.State is not null)
            .Select(s => s.Key)
            .ToArray();
        Assert.Contains(streams, s => attachable.Contains(s.Category));
        Assert.Contains(streams, s => !attachable.Contains(s.Category));
        var failures = new List<string>();

        void Check(StreamId stream, bool exists)
        {
            var record = stream.ToString();
            var result = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Add(record)));
            var takes = attachable.Contains(stream.Category);
            if (takes && exists)
            {
                if (!result.Succeeded)
                {
                    failures.Add($"{record} exists and its category takes attachments, but was refused: {Json(result.Errors)}");
                }

                return;
            }

            var rule = takes ? RecordExists : AttachableRecord;
            if (!result.Errors.Any(e => e.Code == RecordNotFound && e.Field == "record" && e.Rule == rule))
            {
                failures.Add($"{record} (exists: {exists}) must be refused {RecordNotFound} rule {rule}, got {Json(result.Errors)}");
            }

            if (!takes && result.Steps[0].Reads.Any(r => r.Stream == stream))
            {
                failures.Add($"{record}: the stream of a category without attachments was read.");
            }
        }

        foreach (var stream in streams)
        {
            Check(stream, exists: true);
        }

        foreach (var category in streams.Select(s => s.Category).Distinct(StringComparer.Ordinal))
        {
            Check(StreamId.For(category, CompanyPrefix + "no-such-record-" + Guid.NewGuid().ToString("N")), exists: false);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} of {streams.Length} streams:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}

// --- a toy module whose record read takes attachments or not (#407) ---------------------------------------------------------

[ContractName("attach-toy.save-widget")]
public sealed record SaveAttachToyWidget(Guid CommandId, string Code) : Command(CommandId);

[ContractName("attach-toy.save-index-row")]
public sealed record SaveAttachToyIndexRow(Guid CommandId, string Code) : Command(CommandId);

[ContractName("attach-toy.widget-saved")]
public sealed record AttachToyWidgetSaved(string Code) : Event;

[ContractName("attach-toy.index-row-saved")]
public sealed record AttachToyIndexRowSaved(string Code) : Event;

public sealed record AttachToyWidget(string Code);

public sealed record AttachToyIndexRow(string Code);

public sealed record AttachToyWidgetView(string Code);

/// <summary>
/// Widgets (category <c>attach-toy.widget</c>, record read <c>attach-toy-widget</c> with <see cref="RecordReadDefinition.Attachments"/>
/// as constructed) and index rows (category <c>attach-toy.index</c>, no record read), both keyed <c>{company}:{code}</c>.
/// </summary>
public sealed class AttachToyModule(bool attachments) : IModule
{
    public const string WidgetCategory = "attach-toy.widget";

    public const string IndexCategory = "attach-toy.index";

    public string Name => "attach-toy";

    public static StreamId Widget(CompanyId company, string code) => StreamId.For(WidgetCategory, company.Value.ToString("D") + ":" + Uri.EscapeDataString(code));

    public static StreamId IndexRow(CompanyId company, string code) => StreamId.For(IndexCategory, company.Value.ToString("D") + ":" + Uri.EscapeDataString(code));

    public void Register(IModuleBuilder builder) => builder
        .Event<AttachToyWidgetSaved>()
        .Event<AttachToyIndexRowSaved>()
        .Projection<AttachToyWidget>(WidgetCategory, (state, e) => e is AttachToyWidgetSaved s ? new AttachToyWidget(s.Code) : state)
        .Projection<AttachToyIndexRow>(IndexCategory, (state, e) => e is AttachToyIndexRowSaved s ? new AttachToyIndexRow(s.Code) : state)
        .Handle<SaveAttachToyWidget>((c, reads) => Decision.Emit(Widget(reads.Context.Company, c.Code), new AttachToyWidgetSaved(c.Code)))
        .Handle<SaveAttachToyIndexRow>((c, reads) => Decision.Emit(IndexRow(reads.Context.Company, c.Code), new AttachToyIndexRowSaved(c.Code)))
        .RecordRead(RecordReadDefinition.For<AttachToyWidgetView>("attach-toy-widget", WidgetCategory, ReadAsync) with { TitleField = "code", Attachments = attachments });

    private static async Task<RecordSnapshot?> ReadAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var stream = Widget(scope.Company, id);
        return await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { State: AttachToyWidget widget } row
            ? new RecordSnapshot(stream, row.Version, new AttachToyWidgetView(widget.Code))
            : null;
    }
}
