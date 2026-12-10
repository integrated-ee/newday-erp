using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace NewDay.Modules.Documents;

/// <summary>An address with an optional display name.</summary>
/// <param name="Address">The address.</param>
/// <param name="DisplayName">The display name, or null.</param>
public sealed record EmailAddress(string Address, string? DisplayName = null);

/// <summary>A file attached to an outgoing message.</summary>
/// <param name="FileName">The file name.</param>
/// <param name="MediaType">The media type, e.g. <c>application/pdf</c>.</param>
/// <param name="Content">The bytes.</param>
public sealed record EmailAttachment(string FileName, string MediaType, byte[] Content);

/// <summary>A message handed to an <see cref="IEmailTransport"/>.</summary>
/// <param name="MessageId">The <c>Message-ID</c> header without angle brackets, e.g. <c>{message id}@newday.test</c>.</param>
/// <param name="From">The sender.</param>
/// <param name="ReplyTo">The Reply-To address, or null.</param>
/// <param name="To">The recipients; all or nothing: if the server refuses one, nothing is sent.</param>
/// <param name="Subject">The subject.</param>
/// <param name="TextBody">The plain-text body.</param>
/// <param name="Attachments">The attachments.</param>
public sealed record OutgoingEmail(
    string MessageId,
    EmailAddress From,
    EmailAddress? ReplyTo,
    IReadOnlyList<EmailAddress> To,
    string Subject,
    string TextBody,
    IReadOnlyList<EmailAttachment> Attachments);

/// <summary>What the transport did with a message.</summary>
public enum EmailSendOutcome
{
    /// <summary>The server accepted the message for every recipient.</summary>
    Accepted,

    /// <summary>The server refused a recipient (at <c>RCPT TO</c>); nothing was sent.</summary>
    RecipientRejected,

    /// <summary>The server refused the message itself (at <c>MAIL FROM</c> or after <c>DATA</c>); nothing was sent.</summary>
    MessageRejected,
}

/// <summary>The transport's answer.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="ProviderMessageId">The provider's id of an accepted message, or null.</param>
/// <param name="Recipient">The refused recipient, for <see cref="EmailSendOutcome.RecipientRejected"/>.</param>
/// <param name="Code">The server's status code (e.g. 550), or null.</param>
/// <param name="Detail">The server's answer as text: the code, the enhanced code and the text, e.g. <c>550 5.1.0 Requested action not taken: mailbox unavailable</c>.</param>
/// <param name="Permanent">True for a 5xx answer; false for a 4xx (try again later).</param>
public sealed record EmailSendResult(
    EmailSendOutcome Outcome,
    string? ProviderMessageId = null,
    string? Recipient = null,
    int? Code = null,
    string? Detail = null,
    bool Permanent = true);

/// <summary>Sends messages (I/O; used by the email worker, never by handlers). The provider is only a pipe: message records, retries and delivery state live in our database.</summary>
public interface IEmailTransport
{
    /// <summary>The transport's name as recorded on <see cref="EmailSent"/>, e.g. <c>smtp</c>.</summary>
    string Name { get; }

    /// <summary>Sends one message.</summary>
    /// <param name="email">The message.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Accepted, or the server's refusal of a recipient or of the message.</returns>
    /// <exception cref="EmailTransportException">The server cannot be reached, the login failed or it did not answer in time.</exception>
    Task<EmailSendResult> SendAsync(OutgoingEmail email, CancellationToken cancellationToken = default);
}

/// <summary>
/// The transport could not be used (unreachable, login failed, timeout: <see cref="IsConnectionFailure"/> true,
/// retried until it works), or the worker defers a message the server answered with a 4xx (false: retried a few
/// times, then recorded as <c>email.send-failed</c>).
/// </summary>
public sealed class EmailTransportException : Exception
{
    /// <summary>True when the transport could not be used at all (the default).</summary>
    public bool IsConnectionFailure { get; init; } = true;

    /// <summary>The server's status code, or null.</summary>
    public int? Code { get; init; }

    /// <summary>Creates the exception.</summary>
    public EmailTransportException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    public EmailTransportException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public EmailTransportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>How the SMTP connection is secured.</summary>
public enum SmtpSecurity
{
    /// <summary>Plain connection upgraded with STARTTLS; refused when the server does not offer it (the default).</summary>
    StartTls,

    /// <summary>TLS from the first byte (port 465).</summary>
    Tls,

    /// <summary>No TLS: only for the local mail catcher.</summary>
    None,
}

/// <summary>The SMTP server to send through.</summary>
/// <param name="Host">The host name.</param>
/// <param name="Port">The port.</param>
/// <param name="Security">How the connection is secured.</param>
/// <param name="UserName">The login, or null for none.</param>
/// <param name="Password">The password, or null.</param>
/// <param name="Timeout">The timeout of each server operation; null for 30 s.</param>
public sealed record SmtpOptions(
    string Host,
    int Port = 25,
    SmtpSecurity Security = SmtpSecurity.StartTls,
    string? UserName = null,
    string? Password = null,
    TimeSpan? Timeout = null)
{
    /// <summary>The options for logs and errors: never the password (spec E55).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append(System.Globalization.CultureInfo.InvariantCulture, $"Host = {Host}, Port = {Port}, Security = {Security}, UserName = {UserName}, ");
        builder.Append(Password is null ? "Password = , " : "Password = ***, ");
        builder.Append(System.Globalization.CultureInfo.InvariantCulture, $"Timeout = {Timeout}");
        return true;
    }
}

/// <summary>
/// <see cref="IEmailTransport"/> over SMTP with MailKit (MIT). Sends a <c>multipart/mixed</c> message with the plain
/// text body and the attachments; the <c>Message-ID</c> header is the one given. A permanent or temporary refusal of a
/// recipient or of the message is returned as a result; an unreachable server, a failed login or a timeout throws
/// <see cref="EmailTransportException"/> with <see cref="EmailTransportException.IsConnectionFailure"/> true.
/// </summary>
public sealed class SmtpEmailTransport : IEmailTransport
{
    /// <summary>Creates the transport.</summary>
    /// <param name="options">The server.</param>
    public SmtpEmailTransport(SmtpOptions options) => Options = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>The server.</summary>
    public SmtpOptions Options { get; }

    /// <summary><c>smtp</c>.</summary>
    public string Name => "smtp";

    /// <inheritdoc />
    /// <remarks>Each message gets its own connection, closed afterwards, so a refusal never leaves a half-finished transaction behind.</remarks>
    public async Task<EmailSendResult> SendAsync(OutgoingEmail email, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        using var message = Message(email);
        using var client = new SmtpClient { Timeout = (int)(Options.Timeout ?? TimeSpan.FromSeconds(30)).TotalMilliseconds };
        try
        {
            await client.ConnectAsync(Options.Host, Options.Port, SocketOptions(Options.Security), cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(Options.UserName))
            {
                await client.AuthenticateAsync(Options.UserName, Options.Password ?? "", cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (IsConnectionFailure(e, cancellationToken))
        {
            throw Unusable(e);
        }

        try
        {
            var answer = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
            await QuitAsync(client).ConfigureAwait(false);
            return new EmailSendResult(EmailSendOutcome.Accepted, ProviderMessageId: string.IsNullOrWhiteSpace(answer) ? null : answer.Trim());
        }
        catch (SmtpCommandException e)
        {
            await QuitAsync(client).ConfigureAwait(false);
            var code = (int)e.StatusCode;
            var detail = Detail(code, e.Message);
            var permanent = code >= 500;
            return e.ErrorCode == SmtpErrorCode.RecipientNotAccepted
                ? new EmailSendResult(EmailSendOutcome.RecipientRejected, Recipient: e.Mailbox?.Address, Code: code, Detail: detail, Permanent: permanent)
                : new EmailSendResult(EmailSendOutcome.MessageRejected, Code: code, Detail: detail, Permanent: permanent);
        }
        catch (Exception e) when (IsConnectionFailure(e, cancellationToken))
        {
            throw Unusable(e);
        }
    }

    /// <summary>A <c>multipart/mixed</c> message: the plain text body and the attachments, with the given Message-ID.</summary>
    private static MimeMessage Message(OutgoingEmail email)
    {
        // Line breaks in a header field become spaces, so no text can add a header or a recipient (spec E57).
        var message = new MimeMessage { MessageId = email.MessageId, Subject = OneLine(email.Subject) };
        message.From.Add(new MailboxAddress(OneLine(email.From.DisplayName), email.From.Address));
        if (email.ReplyTo is { } replyTo)
        {
            message.ReplyTo.Add(new MailboxAddress(OneLine(replyTo.DisplayName), replyTo.Address));
        }

        foreach (var to in email.To)
        {
            message.To.Add(new MailboxAddress(OneLine(to.DisplayName), to.Address));
        }

        var body = new BodyBuilder { TextBody = email.TextBody };
        foreach (var attachment in email.Attachments)
        {
            body.Attachments.Add(OneLine(attachment.FileName), attachment.Content, ContentType.Parse(OneLine(attachment.MediaType)));
        }

        message.Body = body.ToMessageBody();
        return message;
    }

    /// <summary>A header value on one line: CR LF, CR, LF and other control characters become spaces.</summary>
    private static string OneLine(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var single = text.Replace("\r\n", " ", StringComparison.Ordinal);
        return string.Create(single.Length, single, (span, value) =>
        {
            for (var i = 0; i < value.Length; i++)
            {
                span[i] = char.IsControl(value[i]) ? ' ' : value[i];
            }
        });
    }

    private static SecureSocketOptions SocketOptions(SmtpSecurity security) => security switch
    {
        SmtpSecurity.None => SecureSocketOptions.None,
        SmtpSecurity.Tls => SecureSocketOptions.SslOnConnect,

        // Required: a server without STARTTLS is refused (NotSupportedException), never used in clear text.
        _ => SecureSocketOptions.StartTls,
    };

    /// <summary>The server's answer as text: the code, then its text (which starts with the enhanced code when the server sends one).</summary>
    private static string Detail(int code, string text)
    {
        var codeText = code.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var trimmed = (text ?? "").Trim();
        return trimmed.StartsWith(codeText, StringComparison.Ordinal) ? trimmed : (codeText + " " + trimmed).TrimEnd();
    }

    /// <summary>True for a failure of the connection, the TLS handshake, the login or a timeout (not the caller cancelling).</summary>
    private static bool IsConnectionFailure(Exception e, CancellationToken cancellationToken) => e switch
    {
        OperationCanceledException => !cancellationToken.IsCancellationRequested,
        SmtpCommandException or SmtpProtocolException or MailKit.Security.AuthenticationException or SslHandshakeException
            or System.Security.Authentication.AuthenticationException or IOException or System.Net.Sockets.SocketException
            or TimeoutException or NotSupportedException or MailKit.ServiceNotConnectedException or MailKit.ServiceNotAuthenticatedException => true,
        _ => false,
    };

    private EmailTransportException Unusable(Exception e) =>
        new($"The mail server {Options.Host}:{Options.Port} could not be used: {e.Message}", e) { IsConnectionFailure = true };

    /// <summary>Ends the session politely; a server that already hung up is fine.</summary>
    private static async Task QuitAsync(SmtpClient client)
    {
        try
        {
            if (client.IsConnected)
            {
                await client.DisconnectAsync(quit: true, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or SmtpProtocolException or SmtpCommandException or System.Net.Sockets.SocketException or OperationCanceledException or TimeoutException)
        {
            // The message's outcome is known; closing is best effort.
        }
    }
}
