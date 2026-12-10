using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;
using static NewDay.Modules.Documents.Tests.Emails.EmailTestData;

namespace NewDay.Modules.Documents.Tests.Emails;

/// <summary>Spec docs/specs/slice-4/email.md E1–E11: <c>email.send</c>. Every scenario also proves simulate equals commit.</summary>
public sealed class EmailSendTests
{
    private static DocumentEmailRequested Requested(
        SendDocumentEmail send,
        RecordDocumentRendering rendering,
        string language = DocumentLanguages.Et,
        string subject = EtInvoiceSubject,
        string body = EtInvoiceBody,
        string to = To,
        string? replyTo = ProfileEmail,
        string fileName = "SI-1.pdf",
        int version = 1) =>
        new(send.CommandId, send.DocumentType, send.DocumentNo, to, replyTo, CompanyName, language, subject, body, AttachmentOf(rendering, fileName, version));

    // --- E1 ----------------------------------------------------------------------------------------

    [Fact]
    public void E1_sending_SI_1_requests_one_message_with_the_estonian_subject_body_reply_to_and_the_rendered_pdf()
    {
        var rendering = Rendered();
        var send = Send();

        var result = Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), rendering]).When(send);

        var expected = Requested(send, rendering);
        result.ThenEvents(expected);
        result.ThenEventsIn(MessageStream(send.CommandId), expected);
        Assert.Empty(result.Executed.JournalEntries);
        result.ThenState(MessageStream(send.CommandId), new EmailMessageState(expected, EmailStatus.Requested, null, null, null, null));
    }

    [Fact]
    public void E1_the_message_id_is_the_command_id_and_the_stream_is_keyed_by_company_and_message()
    {
        var send = Send();

        Assert.Equal($"email.message/{Company.Value:D}:{send.CommandId:D}", MessageStream(send.CommandId).ToString());
        Assert.Equal(StreamId.For(EmailStreams.AddressCategory, $"{Company.Value:D}:arved%40acme.ee"), AddressStream(" Arved@Acme.EE "));
    }

    // --- E2 ----------------------------------------------------------------------------------------

    [Fact]
    public void E2_an_english_pdf_is_sent_with_the_english_subject_and_body()
    {
        var rendering = Rendered(language: DocumentLanguages.En);
        var send = Send();

        Scenario.For(AllModules()).GivenExecuted([.. Setup(DocumentLanguages.En), V1Invoice(), rendering]).When(send)
            .ThenEvents(Requested(send, rendering, DocumentLanguages.En, EnInvoiceSubject, EnInvoiceBody));
    }

    [Fact]
    public void E2_the_language_is_the_pdfs_not_the_profiles()
    {
        // The profile says et, but the PDF was rendered with the English template (e.g. a party pinned to en).
        var rendering = Rendered(language: DocumentLanguages.En);
        var send = Send();

        Scenario.For(AllModules()).GivenExecuted([.. Setup(DocumentLanguages.Et), V1Invoice(), rendering]).When(send)
            .ThenEvents(Requested(send, rendering, DocumentLanguages.En, EnInvoiceSubject, EnInvoiceBody));
    }

    // --- E3 ----------------------------------------------------------------------------------------

    [Fact]
    public void E3_a_message_is_trimmed_and_becomes_its_own_paragraph_before_the_signature()
    {
        var rendering = Rendered(language: DocumentLanguages.En);
        var send = Send(message: "  Thank you for your order.  ");

        Scenario.For(AllModules()).GivenExecuted([.. Setup(DocumentLanguages.En), V1Invoice(), rendering]).When(send)
            .ThenEvents(Requested(
                send,
                rendering,
                DocumentLanguages.En,
                EnInvoiceSubject,
                "Hello,\n\nPlease find attached invoice SI-1 of 5 Nov 2026 for 434.00 EUR, due 19 Nov 2026.\n\nThank you for your order.\n\nDemo OÜ"));
    }

    [Fact]
    public void E3_line_breaks_of_the_message_are_kept_as_newlines()
    {
        var rendering = Rendered();
        var send = Send(message: "Rida üks\r\nRida kaks");

        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), rendering]).When(send)
            .ThenEvents(Requested(
                send,
                rendering,
                body: "Tere!\n\nSaadame arve SI-1 (05.11.2026) summas 434,00 EUR, maksetähtaeg 19.11.2026.\n\nRida üks\nRida kaks\n\nDemo OÜ"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" \r\n ")]
    public void E3_a_blank_message_is_no_message(string message)
    {
        var rendering = Rendered();
        var send = Send(message: message);

        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), rendering]).When(send)
            .ThenEvents(Requested(send, rendering));
    }

    [Fact]
    public void E3_a_message_of_2001_characters_is_refused_and_2000_are_accepted()
    {
        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered()]).When(Send(message: new string('x', 2001)))
            .ThenRefused(EmailErrors.MessageTooLong, "message");

        var ok = Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered()]).When(Send(message: new string('x', 2000)));
        Assert.True(ok.Executed.Committed, Json(ok.Executed.Errors));
    }

    // --- E4 ----------------------------------------------------------------------------------------

    [Fact]
    public void E4_a_credit_memo_is_sent_with_its_own_estonian_subject_body_and_pdf()
    {
        var rendering = Rendered("SC-1", DocumentLanguages.Et, DocumentTypes.SalesCreditMemo);
        var send = Send(documentNo: "SC-1", documentType: DocumentTypes.SalesCreditMemo);

        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), CreditMemo("SI-1", Nov6), rendering]).When(send)
            .ThenEvents(Requested(send, rendering, DocumentLanguages.Et, EtCreditMemoSubject, EtCreditMemoBody, fileName: "SC-1.pdf"));
    }

    [Fact]
    public void E4_a_credit_memo_in_english()
    {
        var rendering = Rendered("SC-1", DocumentLanguages.En, DocumentTypes.SalesCreditMemo);
        var send = Send(documentNo: "SC-1", documentType: DocumentTypes.SalesCreditMemo);

        Scenario.For(AllModules()).GivenExecuted([.. Setup(DocumentLanguages.En), V1Invoice(), CreditMemo("SI-1", Nov6), rendering]).When(send)
            .ThenEvents(Requested(send, rendering, DocumentLanguages.En, EnCreditMemoSubject, EnCreditMemoBody, fileName: "SC-1.pdf"));
    }

    [Fact]
    public void E4_amounts_use_the_money_filter_of_the_language_with_group_separators()
    {
        // 10 × 1,000.00 at 24% = 12,400.00 total: en "12,400.00", et "12 400,00" with U+00A0 (the templates' money filter).
        var big = new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(10m, 1000.00m)]);
        var et = Scenario.For(AllModules()).GivenExecuted([.. Setup(), big, Rendered()]).When(Send());
        var en = Scenario.For(AllModules()).GivenExecuted([.. Setup(DocumentLanguages.En), big, Rendered(language: DocumentLanguages.En)]).When(Send());

        Assert.Contains("summas 12 400,00 EUR", Assert.IsType<DocumentEmailRequested>(Assert.Single(et.Executed.Events).Event).Body, StringComparison.Ordinal);
        Assert.Contains("for 12,400.00 EUR", Assert.IsType<DocumentEmailRequested>(Assert.Single(en.Executed.Events).Event).Body, StringComparison.Ordinal);
    }

    // --- E5, E6 --------------------------------------------------------------------------------------

    [Fact]
    public void E5_the_address_is_trimmed_and_lowercased()
    {
        var rendering = Rendered();
        var send = Send(to: "  Arved@ACME.ee ");

        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), rendering]).When(send)
            .ThenEvents(Requested(send, rendering, to: "arved@acme.ee"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void E6_no_recipient_is_refused_as_required(string to) =>
        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered()]).When(Send(to: to))
            .ThenRefused(EmailErrors.RecipientRequired, "to");

    [Theory]
    [InlineData("acme.ee")]
    [InlineData("a@b@acme.ee")]
    [InlineData("a b@acme.ee")]
    [InlineData("arved@acme")]
    [InlineData("Arved <arved@acme.ee>")]
    [InlineData("a@acme.ee;b@acme.ee")]
    [InlineData("a@acme.ee,b@acme.ee")]
    [InlineData("a@-acme.ee")]
    [InlineData("a@acme-.ee")]
    [InlineData(".a@acme.ee")]
    [InlineData("a.@acme.ee")]
    [InlineData("a..b@acme.ee")]
    [InlineData("@acme.ee")]
    [InlineData("a@")]
    [InlineData("a@acme..ee")]
    [InlineData("a@acme.ee\r\nBcc: x@evil.ee")]
    [InlineData("a@acme.ee\nBcc: x@evil.ee")]
    [InlineData("a\u0000@acme.ee")]
    [InlineData("\"a\"@acme.ee")]
    public void E6_a_malformed_address_is_refused(string to) =>
        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered()]).When(Send(to: to))
            .ThenRefused(EmailErrors.AddressInvalid, "to");

    [Fact]
    public void E6_length_limits_of_the_local_part_and_the_whole_address()
    {
        var local64 = new string('a', 64) + "@acme.ee";
        var local65 = new string('a', 65) + "@acme.ee";
        var label63 = "a@" + new string('b', 63) + ".ee";
        var label64 = "a@" + new string('b', 64) + ".ee";
        var long254 = "a@" + string.Join('.', Enumerable.Repeat(new string('c', 60), 4)) + ".eeeeeeee";

        Assert.True(EmailAddresses.IsValid(local64));
        Assert.False(EmailAddresses.IsValid(local65));
        Assert.True(EmailAddresses.IsValid(label63));
        Assert.False(EmailAddresses.IsValid(label64));
        Assert.Equal(254, long254.Length);
        Assert.True(EmailAddresses.IsValid(long254));
        Assert.False(EmailAddresses.IsValid(long254 + "e"));
        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered()]).When(Send(to: local65))
            .ThenRefused(EmailErrors.AddressInvalid, "to");
    }

    [Theory]
    [InlineData("first.last+tag@sub.acme.co.uk")]
    [InlineData("arved@acme.ee")]
    [InlineData("o'brien@acme.ie")]
    [InlineData("x_y-z@a-b.ee")]
    [InlineData("1@2.ee")]
    public void E6_ordinary_addresses_are_accepted(string to)
    {
        Assert.True(EmailAddresses.IsValid(EmailAddresses.Normalize(to)));
        var result = Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered()]).When(Send(to: to));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    [Fact]
    public void E6_errors_are_reported_together()
    {
        var result = Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered()]).When(Send(to: "nope", message: new string('x', 2001)));

        Assert.Contains(result.Executed.Errors, e => e.Code == EmailErrors.AddressInvalid && e.Field == "to");
        Assert.Contains(result.Executed.Errors, e => e.Code == EmailErrors.MessageTooLong && e.Field == "message");
    }

    // --- E7 ----------------------------------------------------------------------------------------

    [Fact]
    public void E7_a_posted_document_without_a_pdf_is_refused_suggesting_a_render()
    {
        var result = Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice()]).When(Send());

        result.ThenRefused(EmailErrors.DocumentNotRendered, "documentNo");
        var error = Refusal(result.Executed, EmailErrors.DocumentNotRendered);
        Assert.Equal("documents.request-render", error.Suggestion?.Command);
    }

    [Fact]
    public void E7_a_document_whose_render_failed_is_not_rendered_either()
    {
        var failure = new RecordDocumentRenderFailure(Id(), DocumentTypes.SalesInvoice, "SI-1", null, DocumentErrors.TemplateLimitExceeded, "Too complex.", "body");

        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), failure]).When(Send())
            .ThenRefused(EmailErrors.DocumentNotRendered, "documentNo");
    }

    [Fact]
    public void E7_a_number_that_is_not_posted_is_an_unknown_document()
    {
        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered()]).When(Send(documentNo: "SI-9"))
            .ThenRefused(DocumentErrors.UnknownDocument, "documentNo");

        // SI-1 is an invoice, not a credit memo.
        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered()]).When(Send(documentNo: "SI-1", documentType: DocumentTypes.SalesCreditMemo))
            .ThenRefused(DocumentErrors.UnknownDocument, "documentNo");
    }

    [Fact]
    public void E7_an_unknown_document_type_is_an_unknown_document()
    {
        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered()]).When(Send(documentType: "purchase-order"))
            .ThenRefused(DocumentErrors.UnknownDocument, "documentNo");
    }

    // --- E8, E9 --------------------------------------------------------------------------------------

    [Fact]
    public void E8_the_latest_rendered_version_is_sent()
    {
        var v1 = Rendered();
        var v2 = Rendered(sha256: new string('c', 64), length: 22_222);
        var send = Send();

        Scenario.For(AllModules())
            .GivenExecuted([.. Setup(), V1Invoice(), v1, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Corrected layout"), v2])
            .When(send)
            .ThenEvents(Requested(send, v2, fileName: "SI-1 (2).pdf", version: 2));
    }

    [Fact]
    public void E9_without_a_profile_e_mail_there_is_no_reply_to()
    {
        var rendering = Rendered();
        var send = Send();

        Scenario.For(AllModules()).GivenExecuted([.. Setup(profileEmail: null), V1Invoice(), rendering]).When(send)
            .ThenEvents(Requested(send, rendering, replyTo: null));
    }

    [Fact]
    public void E9_the_reply_to_is_the_profiles_e_mail_when_sending_not_when_posting()
    {
        var rendering = Rendered();
        var send = Send();
        var changed = new SetCompanyDetails(Id(), CompanyName, Email: "uus@demo.ee"); // #282: the seller's e-mail is in the company details

        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), rendering, changed]).When(send)
            .ThenEvents(Requested(send, rendering, replyTo: "uus@demo.ee"));
    }

    // --- E10 ---------------------------------------------------------------------------------------

    private static Command[] FlaggedByBounce(SendDocumentEmail first) =>
        [.. Setup(), V1Invoice(), Rendered(), first, new RecordEmailDeliveryStatus(Id(), first.CommandId, EmailDeliveryStatus.HardBounce, Bounce550)];

    [Theory]
    [InlineData(To)]
    [InlineData("ARVED@acme.ee")]
    [InlineData(" arved@ACME.EE")]
    public void E10_an_address_flagged_by_a_hard_bounce_is_refused_suggesting_to_clear_the_flag(string to)
    {
        var result = Scenario.For(AllModules()).GivenExecuted(FlaggedByBounce(Send())).When(Send(to: to));

        result.ThenRefused(EmailErrors.AddressSuppressed, "to");
        Assert.Equal("email.clear-address-flag", Refusal(result.Executed, EmailErrors.AddressSuppressed).Suggestion?.Command);
    }

    [Fact]
    public void E10_another_address_is_not_refused()
    {
        var result = Scenario.For(AllModules()).GivenExecuted(FlaggedByBounce(Send())).When(Send(to: "raamat@acme.ee"));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    [Fact]
    public void E10_a_flag_in_another_company_does_not_refuse()
    {
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("0b000000-0000-4000-8000-0000000000b2")) };
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, FlaggedByBounce(Send()));
        foreach (var command in new Command[]
        {
            new CreateCompany(Id(), other.Company.Value, "Beta OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            ApplyPack(),
            NewCustomer(),
            Profile(),
            V1Invoice(),
            Rendered(),
        })
        {
            Ok(kernel, command, other);
        }

        var result = kernel.Execute(other, CommandPlan.Of(Send()));

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
    }

    // --- E11 ---------------------------------------------------------------------------------------

    [Fact]
    public void E11_the_same_command_again_is_a_duplicate_and_requests_one_message()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, [.. Setup(), V1Invoice(), Rendered()]);
        var send = Send();

        var first = Ok(kernel, send);
        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(send));

        Assert.True(again.Duplicate);
        Assert.Equal(Json(first.Events.Select(e => e.Event)), Json(again.Events.Select(e => e.Event)));
        Assert.Single(kernel.Log, e => e.Event is DocumentEmailRequested);
    }

    [Fact]
    public void E11_two_sends_of_the_same_document_are_two_messages()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, [.. Setup(), V1Invoice(), Rendered()]);

        Ok(kernel, Send());
        Ok(kernel, Send());

        Assert.Equal(2, kernel.Log.Count(e => e.Event is DocumentEmailRequested));
    }
}
