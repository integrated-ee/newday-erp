using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Documents;
using static NewDay.Host.Tests.Identity.ReadSurface;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Emails;

/// <summary>Spec docs/specs/slice-4/email.md E38: the email commands' scopes. No Docker.</summary>
public sealed class EmailCommandScopeTests
{
    [Theory]
    [InlineData("email.send", "email.send")]
    [InlineData("email.clear-address-flag", NewDayScopes.DocumentsWrite)]
    public void E38_E46_sending_has_its_own_scope_and_clearing_a_flag_is_documents_write(string command, string scope) =>
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(command));

    [Fact]
    public void E46_the_email_send_scope_is_declared_with_english_and_estonian_labels_and_covers_only_sending()
    {
        var scope = Assert.Single(ScopeCatalog.Default.Scopes, s => s.Name == "email.send");

        Assert.Equal(["email.send"], scope.Commands);
        Assert.Equal("Send email", ScopeCatalog.Default.Labels["email.send"]["en"]);
        Assert.Equal("E-kirjade saatmine", ScopeCatalog.Default.Labels["email.send"]["et"]);
        Assert.DoesNotContain("email.send", ScopeCatalog.Default.CommandsOf(NewDayScopes.DocumentsWrite));
    }

    [Theory]
    [InlineData("email.record-sent")]
    [InlineData("email.record-failure")]
    [InlineData("email.record-delivery-status")]
    public void E38_the_record_commands_have_no_scope_so_only_the_worker_runs_them(string command) =>
        Assert.Null(ScopeCatalog.Default.ScopeFor(command));

    [Fact]
    public void E38_every_email_command_is_one_of_the_listed_ones()
    {
        // Guards the theories above: a new email command must be given a scope (or be internal) on purpose.
        var commands = ModuleCatalog.Build(DocumentsHost.Modules()).Commands.Values
            .Where(n => n.StartsWith("email.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["email.clear-address-flag", "email.record-delivery-status", "email.record-failure", "email.record-sent", "email.send"], commands);
    }
}

/// <summary>Spec E39: the transport and sender come from configuration; nothing is sent without a host. No Docker.</summary>
public sealed class EmailConfigurationTests
{
    private static ServiceProvider Services(params string[] args)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing", .. args], DocumentsHost.Modules());
        return builder.Services.BuildServiceProvider();
    }

    [Fact]
    public void E39_with_a_host_and_a_sender_the_transport_is_smtp_with_the_defaults()
    {
        var services = Services("--Email:Smtp:Host=mail.example.com", "--Email:From=invoices@newday.test");

        var transport = Assert.IsType<SmtpEmailTransport>(services.GetRequiredService<IEmailTransport>());
        Assert.Equal(("mail.example.com", 25, SmtpSecurity.StartTls, (string?)null), (transport.Options.Host, transport.Options.Port, transport.Options.Security, transport.Options.UserName));
        Assert.Equal(new EmailSender("invoices@newday.test"), services.GetRequiredService<EmailSender>());
    }

    [Fact]
    public void E39_port_security_and_login_are_read()
    {
        var services = Services(
            "--Email:Smtp:Host=localhost", "--Email:Smtp:Port=587", "--Email:Smtp:Security=StartTls",
            "--Email:Smtp:UserName=demo", "--Email:Smtp:Password=secret", "--Email:From=invoices@newday.test");

        var transport = Assert.IsType<SmtpEmailTransport>(services.GetRequiredService<IEmailTransport>());
        Assert.Equal(("localhost", 587, SmtpSecurity.StartTls, "demo", "secret"), (transport.Options.Host, transport.Options.Port, transport.Options.Security, transport.Options.UserName, transport.Options.Password));
    }

    [Fact]
    public void E39_no_tls_without_a_login_is_allowed_for_the_local_catcher()
    {
        var services = Services("--Email:Smtp:Host=localhost", "--Email:Smtp:Port=1025", "--Email:Smtp:Security=None", "--Email:From=invoices@newday.test");

        Assert.Equal(SmtpSecurity.None, Assert.IsType<SmtpEmailTransport>(services.GetRequiredService<IEmailTransport>()).Options.Security);
    }

    private static ServiceProvider ServicesIn(string environment, params string[] args)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=" + environment, .. args], DocumentsHost.Modules());
        return builder.Services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("Testing", "--Email:Smtp:UserName=demo")]
    [InlineData("Testing", "--Email:Smtp:Password=secret")]
    [InlineData("Production", "--Email:Smtp:UserName=demo")]
    public void E55_a_login_without_tls_stops_start_up_outside_development(string environment, string login)
    {
        var error = Assert.ThrowsAny<Exception>(() =>
            ServicesIn(environment, "--Email:Smtp:Host=mail.example.com", "--Email:Smtp:Security=None", login, "--Email:From=invoices@newday.test")
                .GetRequiredService<IEmailTransport>());

        Assert.Contains("Email:Smtp:Security", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void E55_in_development_a_login_without_tls_is_allowed()
    {
        var services = ServicesIn("Development", "--Email:Smtp:Host=localhost", "--Email:Smtp:Security=None", "--Email:Smtp:UserName=demo", "--Email:Smtp:Password=secret", "--Email:From=invoices@newday.test");

        Assert.Equal("demo", Assert.IsType<SmtpEmailTransport>(services.GetRequiredService<IEmailTransport>()).Options.UserName);
    }

    [Fact]
    public void E39_without_a_host_there_is_no_transport() =>
        Assert.Null(Services().GetService<IEmailTransport>());

    [Fact]
    public void E39_a_host_without_a_sender_stops_start_up_naming_the_setting()
    {
        var error = Assert.ThrowsAny<Exception>(() =>
        {
            var services = Services("--Email:Smtp:Host=mail.example.com");
            _ = services.GetRequiredService<IEmailTransport>();
            _ = services.GetRequiredService<EmailSender>();
        });

        Assert.Contains("Email:From", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void E39_an_unknown_security_value_stops_start_up_naming_the_setting_and_the_value()
    {
        var error = Assert.ThrowsAny<Exception>(() =>
            Services("--Email:Smtp:Host=mail.example.com", "--Email:From=invoices@newday.test", "--Email:Smtp:Security=Bogus").GetRequiredService<IEmailTransport>());

        Assert.Contains("Email:Smtp:Security", error.Message, StringComparison.Ordinal);
        Assert.Contains("Bogus", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void E34_the_documents_module_adds_its_email_queue_source()
    {
        var sources = Services().GetServices<NewDay.Contracts.IQueueSource>();

        Assert.Contains(sources, s => s is EmailQueueSource);
    }
}

/// <summary>Spec E40: the local topology has the mail catcher. Builds the Aspire model without starting containers.</summary>
public sealed class EmailAppHostTests
{
    [Fact]
    public async Task E40_the_local_topology_has_mailpit_for_the_server_to_send_to()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.NewDay_AppHost>(TestContext.Current.CancellationToken);
        await using var app = await builder.BuildAsync(TestContext.Current.CancellationToken);
        var resources = builder.Resources.ToDictionary(r => r.Name, StringComparer.Ordinal);

        Assert.True(resources.ContainsKey("mailpit"), "The AppHost needs a 'mailpit' container.");
        Assert.Equal("axllent/mailpit", resources["mailpit"].Annotations.OfType<ContainerImageAnnotation>().Single().Image);
        var endpoints = resources["mailpit"].Annotations.OfType<EndpointAnnotation>().ToArray();
        Assert.Contains(endpoints, e => e.TargetPort == 1025);
        Assert.Contains(endpoints, e => e.TargetPort == 8025);
    }
}

/// <summary>
/// Spec E41, E42, E38 end to end (needs Docker): the host with PostgreSQL, a fake PDF renderer and Mailpit; SI-1 is
/// rendered by the hosted render worker, sent by the hosted email worker, and a refused recipient shows up on the
/// email list and in the queue.
/// </summary>
public sealed class EmailEndToEndTests(Postgres postgres, Mailpit mailpit) : IClassFixture<Postgres>, IClassFixture<Mailpit>
{
    private const string AdminScopes = "openid customer.write sales.post setup.admin documents.admin documents.write email.send";

    private sealed class FakePdf : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7 " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)))), "fake 1.0"));
    }

    private sealed record Started(WebApplication App, HttpClient Client, string Token) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private async Task<Started> StartAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
                "--Documents:PollInterval=00:00:00.200",
                $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-email-host-" + Guid.NewGuid().ToString("N"))}",
                $"--Email:Smtp:Host={mailpit.Host}",
                $"--Email:Smtp:Port={mailpit.SmtpPort}",
                "--Email:Smtp:Security=None",
                "--Email:From=invoices@newday.test",
                "--Email:PollInterval=00:00:00.200",
            ],
            DocumentsHost.Modules());
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IPdfRenderer>(new FakePdf());
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var client = app.GetTestClient();
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        await GivenAsync(kernel, Demo, NewDay.Localization.EE.EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            kernel,
            Demo,
            Customer(SeededReadHost.AcmeId, "Acme OÜ", "10000001"),
            new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
            new SetCompanyDetails(Guid.NewGuid(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", City: "Tallinn"), "arved@demo.ee"), // #282: the seller is in the company details
            V1Invoice(SeededReadHost.AcmeId));
        var browser = new TestBrowser(client);
        var request = IdentityTestHost.WebRequest(AdminScopes);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: null);
        var token = (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
        return new Started(app, client, token);
    }

    private static async Task<HttpResponseMessage> SendAsync(Started host, HttpMethod method, string path, JsonObject? body = null)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonNode> GetOkAsync(Started host, string path)
    {
        using var response = await SendAsync(host, HttpMethod.Get, path);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>Waits until SI-1 has its PDF (the hosted render worker runs after commit) and returns its status.</summary>
    private static async Task<JsonObject> RenderedAsync(Started host)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            var status = (await GetOkAsync(host, "/documents/sales-invoice/SI-1")).AsObject();
            if ((string?)status["status"] == "rendered")
            {
                return status;
            }

            Assert.True(DateTimeOffset.UtcNow < until, "SI-1 was not rendered within 30 s: " + status.ToJsonString());
            await Task.Delay(200, Ct);
        }
    }

    private static JsonObject SendBody(string to) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["documentType"] = "sales-invoice",
        ["documentNo"] = "SI-1",
        ["to"] = to,
    };

    /// <summary>Waits until the email list of SI-1 has a row for <paramref name="to"/> with <paramref name="status"/>.</summary>
    private static async Task<JsonObject> ListedAsync(Started host, string to, string status)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            var rows = Arr(await GetOkAsync(host, "/queries/email.list?documentType=sales-invoice&documentNo=SI-1"));
            if (rows.Select(r => Obj(r)).FirstOrDefault(r => Str(r["to"]) == to && Str(r["status"]) == status) is { } row)
            {
                return row;
            }

            Assert.True(DateTimeOffset.UtcNow < until, $"No '{status}' row for {to} within 30 s: {rows.ToJsonString()}");
            await Task.Delay(200, Ct);
        }
    }

    [Fact]
    public async Task E41_a_person_sends_SI_1_and_the_hosted_worker_delivers_the_stored_pdf_to_the_mail_catcher()
    {
        await using var host = await StartAsync();
        var pdf = await RenderedAsync(host);
        var to = $"e41-{Guid.NewGuid():N}@acme.ee";

        using (var response = await SendAsync(host, HttpMethod.Post, "/commands/email.send", SendBody(to)))
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        }

        var message = await mailpit.WaitForMessageToAsync(to, Ct);
        Assert.StartsWith("Arve SI-1 – ", (string?)message["Subject"], StringComparison.Ordinal);
        Assert.Equal("invoices@newday.test", (string?)message["From"]?["Address"]);
        Assert.Equal("arved@demo.ee", (string?)message["ReplyTo"]?[0]?["Address"]);
        var attachment = Assert.Single(message["Attachments"]!.AsArray())!;
        Assert.Equal("SI-1.pdf", (string?)attachment["FileName"]);
        using var stored = await SendAsync(host, HttpMethod.Get, $"/attachments/{(string?)pdf["attachmentId"]}/content");
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        Assert.Equal(await stored.Content.ReadAsByteArrayAsync(Ct), await mailpit.PartAsync((string)message["ID"]!, (string)attachment["PartID"]!, Ct));

        var row = await ListedAsync(host, to, "sent");
        Assert.Null(Str(row["detail"]));
        Assert.Empty(Arr(await GetOkAsync(host, "/queue")));
    }

    [Fact]
    public async Task E42_a_refused_recipient_is_listed_as_bounced_appears_in_the_queue_and_blocks_the_next_send()
    {
        await using var host = await StartAsync();
        await RenderedAsync(host);
        var to = $"e42-{Guid.NewGuid():N}@bounce.test";
        var body = SendBody(to);

        using (var response = await SendAsync(host, HttpMethod.Post, "/commands/email.send", body))
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        }

        var row = await ListedAsync(host, to, "hard-bounce");
        Assert.StartsWith("550", Str(row["detail"]) ?? "", StringComparison.Ordinal);
        var item = Obj(Assert.Single(Arr(await GetOkAsync(host, "/queue"))));
        Assert.Equal("email:" + body["commandId"]!.GetValue<Guid>().ToString("D"), Str(item["id"]));
        Assert.Equal($"Email of SI-1 to {to} bounced", Str(item["title"]));
        Assert.Equal("email.send", Str(item["command"]));
        Assert.Equal("waiting", Str(item["status"]));

        using var again = await SendAsync(host, HttpMethod.Post, "/commands/email.send", SendBody(to));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
        Assert.Contains(EmailErrors.AddressSuppressed, await again.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty(await mailpit.MessagesToAsync(to, Ct));
    }

    [Fact]
    public async Task E38_the_record_commands_are_refused_over_rest_even_for_an_admin()
    {
        await using var host = await StartAsync();
        var forged = new JsonObject { ["commandId"] = Guid.NewGuid(), ["messageId"] = Guid.NewGuid(), ["transport"] = "forged" };

        using var response = await SendAsync(host, HttpMethod.Post, "/commands/email.record-sent", forged);

        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"Expected a refusal; got {(int)response.StatusCode}.");
        // Integration with #319: the record commands are [InternalCommand], so the gateway names them internal.
        Assert.Contains("auth.internal-command", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }
}

/// <summary>Spec E46 on the token service (needs Docker): Bookkeeping covers sending, so the accountant gets the scope when asked.</summary>
public sealed class EmailScopeGrantTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Fact]
    public async Task E46_the_bookkeeping_permission_set_covers_email_send()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        await host.UpdateIdentityAsync(async db =>
        {
            var bookkeeping = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                db.PermissionSets, p => p.TenantId == DevTenant.TenantId && p.Name == "Bookkeeping", TestContext.Current.CancellationToken);
            Assert.Contains(bookkeeping.Commands, pattern => CommandPattern.Matches(pattern, "email.send"));
            Assert.DoesNotContain(bookkeeping.Commands, pattern => CommandPattern.Matches(pattern, "email.record-sent"));
        });
    }

    [Fact]
    public async Task E46_the_accountant_is_granted_email_send()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write sales.post email.send");

        Assert.Contains("email.send", token.Scopes);
    }
}
