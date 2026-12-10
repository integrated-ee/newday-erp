using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Documents;

/// <summary>The email command handlers (spec E1–E11, E20–E30). Pure: state in, a decision out.</summary>
internal static class EmailHandlers
{
    /// <summary>The longest optional message, in characters after trimming.</summary>
    public const int MaxMessageLength = 2000;

    public static Decision Send(SendDocumentEmail command, IReadContext reads)
    {
        // Only a person sends email until the autonomy ladder (#32): an agent may draft it (spec E45).
        if (reads.Context.Actor.Kind == ActorKind.Agent)
        {
            return Decision.Refuse(new TypedError(EmailErrors.PersonOnly, "Only a person can send email; an agent may prepare it for a person to send.", null, "person-only"));
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        var to = EmailAddresses.Normalize(command.To);
        var validTo = to.Length > 0 && EmailAddresses.IsValid(to);
        if (to.Length == 0)
        {
            errors.Add(new TypedError(EmailErrors.RecipientRequired, "Enter the recipient's address.", "to", "recipient-required"));
        }
        else if (!validTo)
        {
            errors.Add(AddressInvalid("to"));
        }

        var message = (command.Message ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
        if (message.Length > MaxMessageLength)
        {
            errors.Add(new TypedError(
                EmailErrors.MessageTooLong,
                string.Create(CultureInfo.InvariantCulture, $"The message is {message.Length} characters; at most {MaxMessageLength} are allowed."),
                "message",
                "message-length"));
        }

        var document = Document(reads, company, command.DocumentType, command.DocumentNo);
        DocumentRendered? pdf = null;
        if (document is null)
        {
            errors.Add(new TypedError(
                DocumentErrors.UnknownDocument, $"No {command.DocumentType} numbered '{command.DocumentNo}' is posted.", "documentNo", "document-posted"));
        }
        else
        {
            pdf = reads.Get<DocumentRenderState>(DocumentStreams.Document(company, command.DocumentType, command.DocumentNo))?.Rendered;
            if (pdf is null)
            {
                errors.Add(new TypedError(
                    EmailErrors.DocumentNotRendered,
                    $"{command.DocumentNo} has no PDF yet, so it cannot be sent.",
                    "documentNo",
                    "document-rendered",
                    new SuggestedCommand("documents.request-render", "Render the document, then send it.")));
            }
        }

        if (validTo && reads.Get<EmailAddressState>(EmailStreams.Address(company, to)) is { Flagged: true } flag)
        {
            errors.Add(new TypedError(
                EmailErrors.AddressSuppressed,
                $"Email to {to} was not delivered earlier ({Kebab(flag.Reason)}), so it is not sent again until the address is allowed.",
                "to",
                "address-not-flagged",
                new SuggestedCommand("email.clear-address-flag", "Check the address with the customer, then allow it again.")));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var companyName = reads.Get<CompanyState>(FinanceStreams.Company(company))?.Name ?? "";
        // The Reply-To is the seller's e-mail: the company details' (#282), else a legacy document profile's.
        var replyTo = EmailAddresses.Normalize(
            reads.Get<CompanyDetails>(FinanceStreams.CompanyDetails(company)) is { } details
                ? details.Email
                : reads.Get<CompanyDocumentProfile>(DocumentStreams.CompanyProfile(company))?.Email);
        if (!EmailAddresses.IsValid(replyTo))
        {
            replyTo = ""; // an e-mail saved before it was checked (E50): no Reply-To rather than a broken one
        }

        var language = pdf!.Template.Language;
        var decimals = Decimals(reads, company, document!.Currency);
        var (subject, body) = Texts(document, companyName, language, decimals, message);
        return Decision.Emit(EmailStreams.Message(company, command.CommandId), new DocumentEmailRequested(
            command.CommandId,
            command.DocumentType,
            command.DocumentNo,
            to,
            replyTo.Length == 0 ? null : replyTo,
            companyName,
            language,
            subject,
            body,
            new EmailAttachmentRef(pdf.AttachmentId, pdf.Sha256, pdf.Length, pdf.FileName, pdf.MediaType, pdf.Version)));
    }

    public static Decision RecordSent(RecordEmailSent command, IReadContext reads)
    {
        var stream = EmailStreams.Message(reads.Context.Company, command.MessageId);
        if (Outcome(reads.Get<EmailMessageState>(stream), command.MessageId) is { } refusal)
        {
            return Decision.Refuse(refusal);
        }

        var decision = Decision.Emit(stream, new EmailSent(command.MessageId, command.Transport, string.IsNullOrWhiteSpace(command.ProviderMessageId) ? null : command.ProviderMessageId));
        return command.SentOn is { } day
            ? decision.AndEmit(EmailStreams.Daily(reads.Context.Company, day), new EmailSendCounted(day, command.MessageId))
            : decision;
    }

    public static Decision RecordFailure(RecordEmailFailure command, IReadContext reads)
    {
        var stream = EmailStreams.Message(reads.Context.Company, command.MessageId);
        if (Outcome(reads.Get<EmailMessageState>(stream), command.MessageId) is { } refusal)
        {
            return Decision.Refuse(refusal);
        }

        return Decision.Emit(stream, new EmailFailed(command.MessageId, command.Code, command.Message));
    }

    public static Decision RecordDeliveryStatus(RecordEmailDeliveryStatus command, IReadContext reads)
    {
        var company = reads.Context.Company;
        var stream = EmailStreams.Message(company, command.MessageId);
        var state = reads.Get<EmailMessageState>(stream);
        if (state is null)
        {
            return Decision.Refuse(UnknownMessage(command.MessageId));
        }

        if (state.Status == EmailStatus.Failed)
        {
            return Decision.Refuse(AlreadyRecorded(command.MessageId, "It could not be sent, so no delivery status applies."));
        }

        if (state.LastDeliveryStatus == command.Status)
        {
            return Decision.None;
        }

        var detail = string.IsNullOrWhiteSpace(command.Detail) ? null : command.Detail;
        var recipient = state.Request.To;
        var decision = Decision.Emit(stream, new EmailDeliveryStatusRecorded(command.MessageId, command.Status, recipient, detail));
        if (Flags(command.Status))
        {
            var address = EmailStreams.Address(company, recipient);
            if (reads.Get<EmailAddressState>(address) is not { Flagged: true })
            {
                decision = decision.AndEmit(address, new EmailAddressFlagged(recipient, command.Status, command.MessageId, detail));
            }
        }

        return decision;
    }

    public static Decision ClearAddressFlag(ClearEmailAddressFlag command, IReadContext reads)
    {
        var errors = new List<TypedError>();
        var reason = (command.Reason ?? "").Trim();
        if (reason.Length == 0)
        {
            errors.Add(new TypedError(EmailErrors.ReasonRequired, "Say why the address may be used again.", "reason", "reason-required"));
        }

        var address = EmailAddresses.Normalize(command.Address);
        if (!EmailAddresses.IsValid(address))
        {
            errors.Add(AddressInvalid("address"));
        }
        else if (reads.Get<EmailAddressState>(EmailStreams.Address(reads.Context.Company, address)) is not { Flagged: true })
        {
            errors.Add(new TypedError(EmailErrors.AddressNotFlagged, $"{address} is not blocked.", "address", "address-flagged"));
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Emit(EmailStreams.Address(reads.Context.Company, address), new EmailAddressFlagCleared(address, reason));
    }

    /// <summary>The fold of a message's stream.</summary>
    public static EmailMessageState? FoldMessage(EmailMessageState? state, Event @event) => @event switch
    {
        DocumentEmailRequested requested => new EmailMessageState(requested, EmailStatus.Requested, null, null, null, null),
        EmailSent sent when state is not null => state with { Status = EmailStatus.Sent, Transport = sent.Transport, ProviderMessageId = sent.ProviderMessageId },
        EmailFailed failed when state is not null => state with { Status = EmailStatus.Failed, Code = failed.Code, Detail = failed.Message },
        EmailDeliveryStatusRecorded recorded when state is not null && Keeps(state.Status, recorded.Status) => state with { LastDeliveryStatus = recorded.Status },
        EmailDeliveryStatusRecorded recorded when state is not null => state with
        {
            Status = StatusOf(recorded.Status),
            Detail = recorded.Detail,
            LastDeliveryStatus = recorded.Status,
        },
        _ => state,
    };

    /// <summary>The fold of an address's stream.</summary>
    public static EmailAddressState? FoldAddress(EmailAddressState? state, Event @event) => @event switch
    {
        EmailAddressFlagged flagged => new EmailAddressState(flagged.Address, true, flagged.Reason, flagged.MessageId, flagged.Detail),
        EmailAddressFlagCleared cleared => (state ?? new EmailAddressState(cleared.Address, false, null, null, null)) with { Flagged = false },
        _ => state,
    };

    /// <summary>The fold of a company's daily send count.</summary>
    public static EmailDailyCount? FoldDaily(EmailDailyCount? state, Event @event) => @event switch
    {
        EmailSendCounted counted => new EmailDailyCount(counted.Day, (state?.Sent ?? 0) + 1),
        _ => state,
    };

    /// <summary>The query <see cref="EmailReadNames.MessagesQuery"/>.</summary>
    public static Task<QueryPage> MessagesAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken) =>
        EmailMessages.ListAsync(scope, request, cancellationToken);

    /// <summary>The status a delivery status sets.</summary>
    public static EmailStatus StatusOf(EmailDeliveryStatus status) => status switch
    {
        EmailDeliveryStatus.Delivered => EmailStatus.Delivered,
        EmailDeliveryStatus.SoftBounce => EmailStatus.SoftBounce,
        EmailDeliveryStatus.HardBounce => EmailStatus.HardBounce,
        EmailDeliveryStatus.Complaint => EmailStatus.Complaint,
        _ => EmailStatus.Suppressed,
    };

    /// <summary>True for the statuses that flag the address: a hard bounce, a complaint, a suppression.</summary>
    public static bool Flags(EmailDeliveryStatus status) =>
        status is EmailDeliveryStatus.HardBounce or EmailDeliveryStatus.Complaint or EmailDeliveryStatus.Suppressed;

    /// <summary>An enum value on the wire in kebab case: <c>hard-bounce</c>, <c>sent</c>, …; empty for null.</summary>
    public static string Kebab<TEnum>(TEnum? value)
        where TEnum : struct, Enum
    {
        if (value is not { } v)
        {
            return "";
        }

        var name = v.ToString();
        var text = new System.Text.StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]))
            {
                text.Append('-');
            }

            text.Append(char.ToLowerInvariant(name[i]));
        }

        return text.ToString();
    }

    /// <summary>A delivered or soft-bounce report never hides a hard bounce, complaint or suppression (spec E23).</summary>
    private static bool Keeps(EmailStatus current, EmailDeliveryStatus reported) =>
        reported is EmailDeliveryStatus.Delivered or EmailDeliveryStatus.SoftBounce
        && current is EmailStatus.HardBounce or EmailStatus.Complaint or EmailStatus.Suppressed;

    /// <summary>Null when an outcome (sent or failed) may be recorded: the message exists and nothing happened to it yet.</summary>
    private static TypedError? Outcome(EmailMessageState? state, Guid messageId) => state switch
    {
        null => UnknownMessage(messageId),
        { Status: EmailStatus.Requested } => null,
        _ => AlreadyRecorded(messageId, $"It is {Kebab<EmailStatus>(state.Status)} already."),
    };

    private static TypedError UnknownMessage(Guid messageId) =>
        new(EmailErrors.UnknownMessage, $"This company has no email {messageId:D}.", "messageId", "message-exists");

    private static TypedError AlreadyRecorded(Guid messageId, string why) =>
        new(EmailErrors.AlreadyRecorded, $"The outcome of email {messageId:D} is recorded already. {why}", "messageId", "one-outcome");

    private static TypedError AddressInvalid(string field) =>
        new(EmailErrors.AddressInvalid, "Enter one address like name@example.com, without a name or spaces.", field, "address-format");

    /// <summary>What the texts of a posted document need.</summary>
    private sealed record PostedDocument(bool IsCreditMemo, string No, DateOnly Date, DateOnly? DueDate, decimal Total, string Currency, string? InvoiceNo);

    private static PostedDocument? Document(IReadContext reads, CompanyId company, string? documentType, string? documentNo)
    {
        if (string.IsNullOrWhiteSpace(documentNo))
        {
            return null;
        }

        return documentType switch
        {
            DocumentTypes.SalesInvoice when reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, documentNo)) is { } invoice =>
                new PostedDocument(false, invoice.Invoice.No, invoice.Invoice.DocumentDate, invoice.Invoice.DueDate, invoice.Invoice.Total, invoice.Invoice.Currency, null),

            // A credit memo's total is printed negative, as on its PDF.
            DocumentTypes.SalesCreditMemo when reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(company, documentNo)) is { } memo =>
                new PostedDocument(true, memo.CreditMemo.No, memo.CreditMemo.DocumentDate, null, -memo.CreditMemo.Total, memo.CreditMemo.Currency, memo.CreditMemo.InvoiceNo),
            _ => null,
        };
    }

    /// <summary>The currency's precision, as the templates' <c>money</c> filter prints it.</summary>
    private static int Decimals(IReadContext reads, CompanyId company, string currency)
    {
        var companyState = reads.Get<CompanyState>(FinanceStreams.Company(company));
        if (companyState is not null && string.Equals(currency, companyState.BaseCurrency, StringComparison.Ordinal))
        {
            return companyState.BaseCurrencyDecimals;
        }

        return reads.Get<CurrencyState>(FinanceStreams.Currency(company, currency))?.Decimals ?? 2;
    }

    /// <summary>The subject and plain-text body in the PDF's language (spec "Subject and body").</summary>
    private static (string Subject, string Body) Texts(PostedDocument document, string companyName, string language, int decimals, string message)
    {
        var amount = DocumentFormatting.Money(document.Total, language, Math.Clamp(decimals, 0, 10)) + " " + document.Currency;
        var date = DocumentFormatting.Date(document.Date, language);
        var inEt = language == DocumentLanguages.Et;
        string subject;
        string text;
        if (document.IsCreditMemo)
        {
            subject = inEt ? $"Kreeditarve {document.No} – {companyName}" : $"Credit memo {document.No} from {companyName}";
            text = inEt
                ? $"Saadame kreeditarve {document.No} ({date}) summas {amount} arvele {document.InvoiceNo}."
                : $"Please find attached credit memo {document.No} of {date} for {amount}, crediting invoice {document.InvoiceNo}.";
        }
        else
        {
            var due = DocumentFormatting.Date(document.DueDate!.Value, language);
            subject = inEt ? $"Arve {document.No} – {companyName}" : $"Invoice {document.No} from {companyName}";
            text = inEt
                ? $"Saadame arve {document.No} ({date}) summas {amount}, maksetähtaeg {due}."
                : $"Please find attached invoice {document.No} of {date} for {amount}, due {due}.";
        }

        var greeting = inEt ? "Tere!" : "Hello,";
        var body = greeting + "\n\n" + text + "\n\n" + (message.Length > 0 ? message + "\n\n" : "") + companyName;
        return (subject, body);
    }
}
