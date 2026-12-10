using System.Net;
using System.Net.Sockets;
using System.Text;
using NewDay.Modules.Documents;

namespace NewDay.Host.Tests.Emails;

/// <summary>Spec docs/specs/slice-4/email.md E35–E37: <see cref="SmtpEmailTransport"/> against Mailpit in Docker.</summary>
public sealed class SmtpTransportTests(Mailpit mailpit) : IClassFixture<Mailpit>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n% fake but binary: \u0001\u0002ÿ\n%%EOF");

    private SmtpEmailTransport Transport() => new(new SmtpOptions(mailpit.Host, mailpit.SmtpPort, SmtpSecurity.None, Timeout: TimeSpan.FromSeconds(10)));

    private static OutgoingEmail Email(params string[] to) => new(
        $"{Guid.NewGuid():D}@newday.test",
        new EmailAddress("invoices@newday.test", "Demo OÜ"),
        new EmailAddress("arved@demo.ee"),
        [.. to.Select(a => new EmailAddress(a))],
        "Arve SI-1 – Demo OÜ",
        "Tere!\n\nSaadame arve SI-1 (05.11.2026) summas 434,00 EUR, maksetähtaeg 19.11.2026.\n\nDemo OÜ",
        [new EmailAttachment("SI-1.pdf", "application/pdf", Pdf)]);

    private static string Unique(string domain) => $"t{Guid.NewGuid():N}@{domain}";

    // --- E35 ---------------------------------------------------------------------------------------

    [Fact]
    public async Task E35_an_accepted_message_arrives_with_its_headers_text_and_identical_attachment_bytes()
    {
        var to = Unique("acme.ee");
        var email = Email(to);

        var result = await Transport().SendAsync(email, Ct);

        Assert.Equal(EmailSendOutcome.Accepted, result.Outcome);
        var message = await mailpit.WaitForMessageToAsync(to, Ct);
        Assert.Equal(email.MessageId, (string?)message["MessageID"]);
        Assert.Equal("invoices@newday.test", (string?)message["From"]?["Address"]);
        Assert.Equal("Demo OÜ", (string?)message["From"]?["Name"]);
        Assert.Equal("arved@demo.ee", (string?)message["ReplyTo"]?[0]?["Address"]);
        Assert.Equal(to, (string?)message["To"]?[0]?["Address"]);
        Assert.Equal("Arve SI-1 – Demo OÜ", (string?)message["Subject"]);
        Assert.Equal(email.TextBody, ((string?)message["Text"])?.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));
        var attachment = Assert.Single(message["Attachments"]!.AsArray())!;
        Assert.Equal("SI-1.pdf", (string?)attachment["FileName"]);
        Assert.Equal("application/pdf", (string?)attachment["ContentType"]);
        Assert.Equal(Pdf, await mailpit.PartAsync((string)message["ID"]!, (string)attachment["PartID"]!, Ct));
    }

    [Fact]
    public void E35_the_transport_is_named_smtp_and_keeps_its_options()
    {
        var options = new SmtpOptions("mail.example.com", 587, SmtpSecurity.StartTls, "user", "secret");

        var transport = new SmtpEmailTransport(options);

        Assert.Equal("smtp", transport.Name);
        Assert.Same(options, transport.Options);
        Assert.Equal((25, SmtpSecurity.StartTls), (new SmtpOptions("h").Port, new SmtpOptions("h").Security));
    }

    // --- E36 ---------------------------------------------------------------------------------------

    [Fact]
    public async Task E36_a_refused_recipient_is_a_permanent_550_and_nothing_is_delivered()
    {
        var to = Unique("bounce.test");

        var result = await Transport().SendAsync(Email(to), Ct);

        Assert.Equal(EmailSendOutcome.RecipientRejected, result.Outcome);
        Assert.Equal(to, result.Recipient);
        Assert.Equal(550, result.Code);
        Assert.True(result.Permanent);
        Assert.NotNull(result.Detail);
        Assert.StartsWith("550", result.Detail, StringComparison.Ordinal);
        Assert.Contains("mailbox unavailable", result.Detail, StringComparison.OrdinalIgnoreCase);
        await Task.Delay(500, Ct);
        Assert.Empty(await mailpit.MessagesToAsync(to, Ct));
    }

    [Fact]
    public async Task E36_with_one_good_and_one_refused_recipient_nothing_is_sent_to_either()
    {
        var good = Unique("acme.ee");
        var bad = Unique("bounce.test");

        var result = await Transport().SendAsync(Email(good, bad), Ct);

        Assert.Equal(EmailSendOutcome.RecipientRejected, result.Outcome);
        Assert.Equal(bad, result.Recipient);
        await Task.Delay(500, Ct);
        Assert.Empty(await mailpit.MessagesToAsync(good, Ct));
        Assert.Empty(await mailpit.MessagesToAsync(bad, Ct));
    }

    [Fact]
    public async Task E36_the_connection_stays_usable_after_a_refusal()
    {
        // A refusal must not leave a half-finished SMTP transaction behind: the next message goes through.
        var transport = Transport();
        await transport.SendAsync(Email(Unique("bounce.test")), Ct);
        var to = Unique("acme.ee");

        var result = await transport.SendAsync(Email(to), Ct);

        Assert.Equal(EmailSendOutcome.Accepted, result.Outcome);
        await mailpit.WaitForMessageToAsync(to, Ct);
    }

    // --- E37 ---------------------------------------------------------------------------------------

    [Fact]
    public async Task E37_a_port_nothing_listens_on_is_a_connection_failure()
    {
        int port;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
        }

        var transport = new SmtpEmailTransport(new SmtpOptions("127.0.0.1", port, SmtpSecurity.None, Timeout: TimeSpan.FromSeconds(5)));

        var error = await Assert.ThrowsAsync<EmailTransportException>(() => transport.SendAsync(Email(Unique("acme.ee")), Ct));

        Assert.True(error.IsConnectionFailure);
    }

    [Fact]
    public async Task E37_requiring_starttls_from_a_server_without_it_is_a_connection_failure_not_a_plain_text_send()
    {
        // Mailpit offers no TLS here: with the default StartTls the transport must refuse to send in clear text.
        var to = Unique("acme.ee");
        var transport = new SmtpEmailTransport(new SmtpOptions(mailpit.Host, mailpit.SmtpPort, SmtpSecurity.StartTls, Timeout: TimeSpan.FromSeconds(10)));

        var error = await Assert.ThrowsAsync<EmailTransportException>(() => transport.SendAsync(Email(to), Ct));

        Assert.True(error.IsConnectionFailure);
        await Task.Delay(500, Ct);
        Assert.Empty(await mailpit.MessagesToAsync(to, Ct));
    }

    // --- E55 ---------------------------------------------------------------------------------------

    [Fact]
    public void E55_the_options_never_print_the_password()
    {
        var options = new SmtpOptions("mail.example.com", 587, SmtpSecurity.StartTls, "demo", "s3cret-Pa55");

        Assert.DoesNotContain("s3cret-Pa55", options.ToString(), StringComparison.Ordinal);
        Assert.Contains("mail.example.com", options.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret-Pa55", $"{options with { Port = 465 }}", StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret-Pa55", new SmtpEmailTransport(options).ToString() ?? "", StringComparison.Ordinal);
        Assert.Equal("s3cret-Pa55", options.Password); // still usable for the login
    }

    // --- E57 ---------------------------------------------------------------------------------------

    [Fact]
    public async Task E57_line_breaks_in_names_subject_and_file_name_add_no_header_and_no_recipient()
    {
        var to = Unique("acme.ee");
        var evil = Unique("acme.ee"); // Mailpit would accept it, so a smuggled recipient would show up
        var email = Email(to) with
        {
            From = new EmailAddress("invoices@newday.test", $"Demo\r\nBcc: {evil}\r\nX-Injected-From: 1"),
            ReplyTo = new EmailAddress("arved@demo.ee", "Arved\nX-Injected-Reply: 1"),
            Subject = "Arve SI-1\r\nX-Injected-Subject: 1\r\n\r\nbody?",
            Attachments = [new EmailAttachment("SI-1.pdf\r\nX-Injected-File: 1", "application/pdf", Pdf)],
        };

        var result = await Transport().SendAsync(email, Ct);

        Assert.Equal(EmailSendOutcome.Accepted, result.Outcome);
        var message = await mailpit.WaitForMessageToAsync(to, Ct);
        var id = (string)message["ID"]!;
        var headers = await mailpit.HeaderLinesAsync(id, Ct);
        Assert.DoesNotContain(headers, h => h.StartsWith("X-Injected", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(headers, h => h.StartsWith("Bcc:", StringComparison.OrdinalIgnoreCase));
        Assert.Equal([to], message["To"]!.AsArray().Select(t => (string?)t!["Address"]).ToArray());
        Assert.Empty(message["Bcc"]?.AsArray() ?? []);
        var subject = (string?)message["Subject"] ?? "";
        Assert.StartsWith("Arve SI-1", subject, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', subject);
        Assert.DoesNotContain('\r', subject);
        Assert.DoesNotContain((await mailpit.RawAsync(id, Ct)).Split('\n'), l => l.StartsWith("X-Injected", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Pdf, await mailpit.PartAsync(id, (string)message["Attachments"]![0]!["PartID"]!, Ct));
        await Task.Delay(500, Ct);
        Assert.Empty(await mailpit.MessagesToAsync(evil, Ct));
    }
}
