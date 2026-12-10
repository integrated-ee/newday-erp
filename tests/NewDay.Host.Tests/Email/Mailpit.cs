using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace NewDay.Host.Tests.Emails;

/// <summary>
/// Mailpit (MIT), the local mail catcher, in Docker (Testcontainers): SMTP on 1025, its HTTP API on 8025. Recipients
/// outside <c>@acme.ee</c> are refused at <c>RCPT TO</c> with <c>550 5.1.0 Requested action not taken: mailbox
/// unavailable</c> (<c>MP_SMTP_ALLOWED_RECIPIENTS</c>), which is how the tests make a hard bounce.
/// </summary>
public sealed class Mailpit : IAsyncLifetime
{
    /// <summary>The image the AppHost runs too.</summary>
    public const string Image = "axllent/mailpit:v1";

    private IContainer? _container;
    private HttpClient? _api;

    public string Host => _container!.Hostname;

    public int SmtpPort => _container!.GetMappedPublicPort(1025);

    public async ValueTask InitializeAsync()
    {
        _container = new ContainerBuilder(Image)
            .WithEnvironment("MP_SMTP_ALLOWED_RECIPIENTS", @"@acme\.ee")
            .WithPortBinding(1025, assignRandomHostPort: true)
            .WithPortBinding(8025, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/api/v1/info")))
            .Build();
        await _container.StartAsync();
        _api = new HttpClient { BaseAddress = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(8025)}/") };
    }

    /// <summary>The summaries of every message caught so far (<c>GET /api/v1/messages</c>).</summary>
    public async Task<JsonObject[]> MessagesAsync(CancellationToken cancellationToken)
    {
        var body = JsonNode.Parse(await _api!.GetStringAsync(new Uri("api/v1/messages?limit=500", UriKind.Relative), cancellationToken))!;
        return [.. (body["messages"] as JsonArray ?? []).Select(m => m!.AsObject())];
    }

    /// <summary>The summaries of the messages addressed to <paramref name="address"/>.</summary>
    public async Task<JsonObject[]> MessagesToAsync(string address, CancellationToken cancellationToken) =>
        [.. (await MessagesAsync(cancellationToken)).Where(m => (m["To"] as JsonArray ?? []).Any(t => string.Equals((string?)t!["Address"], address, StringComparison.OrdinalIgnoreCase)))];

    /// <summary>The full message (<c>GET /api/v1/message/{id}</c>): headers, text and the attachment list.</summary>
    public async Task<JsonObject> MessageAsync(string id, CancellationToken cancellationToken) =>
        JsonNode.Parse(await _api!.GetStringAsync(new Uri("api/v1/message/" + id, UriKind.Relative), cancellationToken))!.AsObject();

    /// <summary>The bytes of a part, e.g. an attachment (<c>GET /api/v1/message/{id}/part/{partId}</c>).</summary>
    public Task<byte[]> PartAsync(string id, string partId, CancellationToken cancellationToken) =>
        _api!.GetByteArrayAsync(new Uri($"api/v1/message/{id}/part/{partId}", UriKind.Relative), cancellationToken);

    /// <summary>The message as received, headers and body (<c>GET /api/v1/message/{id}/raw</c>), with LF line ends.</summary>
    public async Task<string> RawAsync(string id, CancellationToken cancellationToken) =>
        (await _api!.GetStringAsync(new Uri($"api/v1/message/{id}/raw", UriKind.Relative), cancellationToken)).Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>The header block of the raw message: every line before the first empty line, folded lines joined.</summary>
    public async Task<string[]> HeaderLinesAsync(string id, CancellationToken cancellationToken)
    {
        var raw = await RawAsync(id, cancellationToken);
        var end = raw.IndexOf("\n\n", StringComparison.Ordinal);
        var lines = new List<string>();
        foreach (var line in (end < 0 ? raw : raw[..end]).Split('\n'))
        {
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && lines.Count > 0)
            {
                lines[^1] += line;
            }
            else
            {
                lines.Add(line);
            }
        }

        return [.. lines];
    }

    /// <summary>Waits up to <paramref name="seconds"/> for a message to <paramref name="address"/> and returns the full message.</summary>
    public async Task<JsonObject> WaitForMessageToAsync(string address, CancellationToken cancellationToken, int seconds = 30)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var found = await MessagesToAsync(address, cancellationToken);
            if (found.Length > 0)
            {
                Assert.Single(found);
                return await MessageAsync((string)found[0]["ID"]!, cancellationToken);
            }

            Assert.True(DateTimeOffset.UtcNow < until, $"No message to {address} reached Mailpit within {seconds} s.");
            await Task.Delay(200, cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _api?.Dispose();
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
