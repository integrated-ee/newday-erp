using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Documents.Inbox.Tests.AttachmentRecordData;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>The givens of the #407 scenarios with purchase invoices, shared by the in-memory and PostgreSQL tests.</summary>
internal static class AttachmentRecordData
{
    public const string RecordNotFound = "attachment.record-not-found";

    public const string AttachableRecord = "attachable-record";

    public const string RecordExists = "record-exists";

    /// <summary>What vendor V's invoice A-1001 holds that a caller attaching a file does not send.</summary>
    public static readonly string[] InvoiceContent =
        [VendorVName, VendorVReg, VendorVVat, VendorV.ToString("D"), "Pärnu mnt 10", "A-1001", "Copy paper A4 80g", "Courier 3 Nov", "421.6", "421,6", "340.0", "340,0", "81.6", "81,6"];

    /// <summary>The stream of our purchase invoice <paramref name="number"/>: what the record read returns as <c>stream</c>.</summary>
    public static string Invoice(string number, CompanyId? company = null) => PurchaseStreams.Invoice(company ?? Company, number).ToString();

    /// <summary>The category guessed on 3 Dec 2026 (the number series' document kind, not a stream category).</summary>
    public static string Guessed(string number, CompanyId? company = null) => $"purchase.invoice/{(company ?? Company).Value:D}:{number}";

    public static AddAttachment Add(string record, Guid? id = null) =>
        new(id ?? Id(), record, NewSha256(), 48_211, "PI-33 arve.pdf", "application/pdf");

    /// <summary>A fresh 64-character lowercase hex hash, so no two adds collide on <c>attachment.duplicate</c>.</summary>
    public static string NewSha256() => Convert.ToHexStringLower([.. Guid.NewGuid().ToByteArray(), .. Guid.NewGuid().ToByteArray()]);

    /// <summary>Demo OÜ (or another company) with the Estonian pack and vendor V; no bank account.</summary>
    public static Command[] CompanySetup(Guid companyId, string name = "Demo OÜ", string registration = "12345678") =>
    [
        new CreateCompany(Id(), companyId, name, registration, "EUR", "EE", new DateOnly(2026, 1, 1)),
        new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
        Vendor(),
    ];

    public static CreateVendor Vendor(Guid? vendorId = null, string name = VendorVName, string registration = VendorVReg, string? vat = VendorVVat) =>
        new(Id(), vendorId ?? VendorV, name, EstonianPostingGroups.Domestic, 14, registration, vat, "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic);

    /// <summary>Vendor V's invoice A-1001 of 3 Nov, posted 5 Nov: 2 × 150.00 "Copy paper A4 80g" + 1 × 40.00 "Courier 3 Nov" at STANDARD, 421.60.</summary>
    public static PostPurchaseInvoice A1001(string vendorInvoiceNo = "A-1001") => new(
        Id(),
        VendorV,
        vendorInvoiceNo,
        Nov3,
        Nov5,
        [
            new PurchaseLine("Copy paper A4 80g", 2m, 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard),
            new PurchaseLine("Courier 3 Nov", 1m, 40.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard),
        ]);

    /// <summary>Vendor V's registration number row of the vendor number index (a stream of a category without attachments).</summary>
    public static StreamId VendorRegistrationRow() =>
        PartyNumberIndex.Row(PurchaseStreams.VendorNumberIndexCategory, Company, PartyNumber.RegistrationNumber, PartyDetails.Key(VendorVReg)!);

    /// <summary>The refusal shows none of <paramref name="content"/>, except what the caller sent in <paramref name="record"/>.</summary>
    public static void AssertNoRecordContent(TypedError error, string record, IEnumerable<string> content)
    {
        string?[] said = [error.Message, error.Suggestion?.Command, error.Suggestion?.Reason, .. error.Args?.Values ?? []];
        foreach (var value in content.Where(v => !record.Contains(v, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var text in said.OfType<string>())
            {
                Assert.False(
                    text.Contains(value, StringComparison.OrdinalIgnoreCase),
                    $"The refusal must not show what a record holds, but it says '{value}': {text}");
            }
        }
    }
}

/// <summary>
/// #407, the case found with real data on 3 Dec 2026: <c>attachment.add</c> with record
/// <c>purchase.invoice/{company}:PI-33</c> was accepted, but the posted invoice's stream is
/// <c>purchasing.invoice/{company}:PI-33</c>, so the file went to no record. Scenarios of the issue's last comment (spec
/// review, decisions on #194), with every module the inbox hand-on installs: the guessed category is refused
/// <c>attachment.record-not-found</c> (rule <c>attachable-record</c>), the posted invoice's own stream is accepted, a number
/// never posted is refused (rule <c>record-exists</c>), an existing stream of a category without attachments (a number
/// index row) is refused without being read, another company's record stays <c>attachment.record-invalid</c>, posting and
/// attaching in one plan commits both, and simulate refuses what execute refuses. No record content in the refusal.
/// </summary>
public sealed class AttachmentRecordTests
{
    private static CommandContext InOther => TestContexts.SignedInNow with { Company = OtherCompany };

    /// <summary>The company with the pack and vendor V, nothing posted.</summary>
    private static Scenario WithVendor() =>
        Scenario.For(HandOnModules()).GivenExecutedAs(TestContexts.SignedInNow, CompanySetup(Company.Value));

    /// <summary>The company without vendor V.</summary>
    private static Scenario WithoutVendor() =>
        Scenario.For(HandOnModules()).GivenExecutedAs(
            TestContexts.SignedInNow,
            new CreateCompany(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode));

    /// <summary>The series PI continues after 32, as in the company where #407 was found.</summary>
    private static Scenario AtPi33() => WithVendor().GivenNumberSeries(PurchaseNumberSeries.Invoice, "PI-", 0, 32);

    /// <summary>A-1001 posted as PI-33.</summary>
    private static Scenario WithPi33() => AtPi33().GivenExecuted(A1001());

    private static void AssertPosted(ScenarioResult result, string number, CompanyId? company = null) =>
        Assert.True(
            result.Kernel.State<PurchaseInvoiceState>(PurchaseStreams.Invoice(company ?? Company, number)) is not null,
            $"Test setup: {number} must be posted.");

    /// <summary>
    /// The plan was refused <c>attachment.record-not-found</c> on <c>record</c> with <paramref name="rule"/>, simulate refused
    /// it with the same errors, and nothing was attached to <paramref name="record"/>.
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

    // --- the case of 3 Dec 2026 ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_guessed_category_purchase_invoice_of_the_posted_PI_33_is_refused_attachable_record()
    {
        // [SCENARIO] #407: purchase.invoice/{c}:PI-33 refused, attachment.record-not-found, field record, rule attachable-record.
        var record = Guessed("PI-33");

        var result = WithPi33().When(Add(record));

        AssertPosted(result, "PI-33");
        var error = Refused(result, record, AttachableRecord);
        AssertNoRecordContent(error, record, InvoiceContent);
        Assert.Null(result.Kernel.State<RecordAttachmentsState>(DocumentStreams.Attachments(Company, Invoice("PI-33"))));
    }

    [Fact]
    public void The_posted_invoice_under_its_own_stream_purchasing_invoice_PI_33_takes_the_attachment()
    {
        // [SCENARIO] #407: posted purchasing.invoice/{c}:PI-33 accepted; the file is on the invoice.
        var record = Invoice("PI-33");
        var add = Add(record);
        var info = new AttachmentInfo(add.CommandId, add.Sha256, add.Length, add.FileName, add.MediaType, AttachmentSource.Upload, RetentionClasses.SourceDocument, Person.Actor.Id);

        WithPi33().When(add)
            .ThenEventsIn(
                DocumentStreams.Attachments(Company, record),
                new AttachmentAdded(add.CommandId, record, add.Sha256, add.Length, add.FileName, add.MediaType, AttachmentSource.Upload, RetentionClasses.SourceDocument, Person.Actor.Id))
            .ThenState(DocumentStreams.Attachments(Company, record), new RecordAttachmentsState(record, [info]));
    }

    [Fact]
    public void An_invoice_number_that_was_never_posted_purchasing_invoice_PI_99_is_refused_record_exists()
    {
        // [SCENARIO] #407: purchasing.invoice/{c}:PI-99 refused, rule record-exists; PI-33 is posted, PI-99 is not.
        var record = Invoice("PI-99");

        var result = WithPi33().When(Add(record));

        var error = Refused(result, record, RecordExists);
        AssertNoRecordContent(error, record, InvoiceContent);
    }

    [Fact]
    public void Simulate_refuses_the_guessed_category_and_the_missing_number_exactly_as_execute_does_and_changes_nothing()
    {
        // [SCENARIO] #407: simulate refuses the same (design rule 3).
        foreach (var (record, rule) in new[] { (Guessed("PI-33"), AttachableRecord), (Invoice("PI-99"), RecordExists) })
        {
            var result = WithPi33().When(Add(record));

            var simulated = Assert.Single(result.Simulated.Errors, e => e.Code == RecordNotFound);
            Assert.Equal(("record", rule), (simulated.Field, simulated.Rule));
            Assert.False(result.Simulated.Committed);
            Assert.Equal(Json(result.Simulated.Errors), Json(result.Executed.Errors));
        }
    }

    // --- a stream that exists but takes no attachments ---------------------------------------------------------------------

    [Fact]
    public void An_existing_number_index_row_is_refused_attachable_record_without_being_read_and_the_same_as_when_it_does_not_exist()
    {
        // [SCENARIO] #407: an existing stream of a non-attachable category (vendor V's registration number index row) is
        // refused with rule attachable-record before any existence read, so the index cannot be probed: without vendor V
        // (no row) the same command text gets the same refusal.
        var row = VendorRegistrationRow();
        var record = row.ToString();
        var commandId = Id();

        var exists = WithVendor().When(Add(record, commandId));
        var absent = WithoutVendor().When(Add(record, commandId));

        Assert.True(exists.Kernel.Streams().ContainsKey(row), "Test setup: vendor V's registration number must have an index row.");
        Assert.False(absent.Kernel.Streams().ContainsKey(row), "Test setup: without vendor V there is no index row.");
        var whenExists = Refused(exists, record, AttachableRecord);
        var whenAbsent = Refused(absent, record, AttachableRecord);
        Assert.Equal(Json(whenAbsent), Json(whenExists));
        Assert.DoesNotContain(exists.Executed.Steps[0].Reads, r => r.Stream == row);
        Assert.DoesNotContain(exists.Simulated.Steps[0].Reads, r => r.Stream == row);
        AssertNoRecordContent(whenExists, record, InvoiceContent);
    }

    [Fact]
    public void The_vendor_itself_takes_attachments_and_a_vendor_that_does_not_exist_is_refused_record_exists()
    {
        // [SCENARIO] #407: vendors are attachable records (versioned master data); the check is existence, not the type.
        var vendor = PurchaseStreams.Vendor(Company, VendorV).ToString();
        var stranger = PurchaseStreams.Vendor(Company, Guid.NewGuid()).ToString();

        var accepted = WithVendor().When(Add(vendor));
        var refused = WithVendor().When(Add(stranger));

        Assert.True(accepted.Executed.Committed, Json(accepted.Executed.Errors));
        var error = Refused(refused, stranger, RecordExists);
        AssertNoRecordContent(error, stranger, InvoiceContent);
    }

    // --- another company ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("purchasing.invoice")]
    [InlineData("purchase.invoice")]
    public void Another_companys_invoice_is_refused_record_invalid_whether_or_not_it_exists(string category)
    {
        // [SCENARIO] #407: other company → attachment.record-invalid (unchanged), checked first: no record-not-found,
        // nothing read of the other company, and the same refusal whether its PI-1 is posted or not.
        var record = $"{category}/{OtherCompany.Value:D}:PI-1";
        var commandId = Id();

        var posted = WithVendor()
            .GivenExecutedAs(InOther, CompanySetup(OtherCompany.Value, "Other OÜ", "87654321"))
            .GivenExecutedAs(InOther, A1001())
            .When(Add(record, commandId));
        var none = WithVendor().When(Add(record, commandId));

        AssertPosted(posted, "PI-1", OtherCompany);
        foreach (var result in new[] { posted, none })
        {
            result.ThenRefused(DocumentErrors.AttachmentRecordInvalid, "record");
            Assert.DoesNotContain(result.Executed.Errors, e => e.Code == RecordNotFound);
            Assert.DoesNotContain(result.Executed.Steps[0].Reads, r => r.Stream.Key.StartsWith(OtherCompany.Value.ToString("D"), StringComparison.Ordinal));
        }

        Assert.Equal(Json(none.Executed.Errors), Json(posted.Executed.Errors));
    }

    // --- create and attach in one plan ----------------------------------------------------------------------------------------

    [Fact]
    public void Posting_the_invoice_and_attaching_its_file_in_one_plan_commits_both()
    {
        // [SCENARIO] #407 (J25 for a purchase invoice): the attachment names the number the posting draws, PI-33.
        var record = Invoice("PI-33");
        var add = Add(record);

        var result = AtPi33().When(A1001(), add);

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        result.ThenNumbers("PI-33");
        AssertPosted(result, "PI-33");
        var attachment = Assert.Single(result.Kernel.State<RecordAttachmentsState>(DocumentStreams.Attachments(Company, record))!.Attachments);
        Assert.Equal(add.CommandId, attachment.AttachmentId);
    }

    [Fact]
    public void Creating_a_vendor_and_attaching_its_contract_in_one_plan_commits_both()
    {
        // [SCENARIO] #407 (J25 for a record category): a vendor saved by an earlier step of the plan exists for the attachment.
        var vendorW = Guid.NewGuid();
        var record = PurchaseStreams.Vendor(Company, vendorW).ToString();

        var result = WithVendor().When(Vendor(vendorW, "Cloudware OÜ", "10000005", null), Add(record));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Single(result.Kernel.State<RecordAttachmentsState>(DocumentStreams.Attachments(Company, record))!.Attachments);
    }

    [Fact]
    public void Attaching_to_the_guessed_category_in_the_posting_plan_refuses_the_whole_plan()
    {
        // [SCENARIO] #407: the wrong record in the same plan as the posting: nothing commits, PI-33 is not drawn.
        var record = Guessed("PI-33");

        var result = AtPi33().When(A1001(), Add(record));

        Refused(result, record, AttachableRecord);
        Assert.Null(result.Kernel.State<PurchaseInvoiceState>(PurchaseStreams.Invoice(Company, "PI-33")));
        Assert.Equal(32L, result.Kernel.LastSequence(Company, PurchaseNumberSeries.Invoice));
    }
}
