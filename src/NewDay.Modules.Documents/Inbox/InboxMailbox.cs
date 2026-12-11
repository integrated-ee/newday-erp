using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>
/// One message as the inbound mail provider hands it over (spec section 4). It carries ids, addresses, the provider's
/// received time and authentication results, the raw bytes (evidence only) and the attachments; deliberately no
/// subject, body or display name, so no mail text can reach a decision (design rule 7).
/// </summary>
/// <param name="MessageId">The provider's message id (the Message-ID header or the provider's own).</param>
/// <param name="From">The sender's address (the envelope or From address, no display name).</param>
/// <param name="To">The company address it was delivered to.</param>
/// <param name="ReceivedAt">When the provider received it (UTC).</param>
/// <param name="Authentication">The provider's SPF, DKIM and DMARC results.</param>
/// <param name="Raw">The raw message (RFC 5322 bytes).</param>
/// <param name="Attachments">The attachments, in order.</param>
public sealed record InboundMail(
    string MessageId,
    string From,
    string To,
    DateTimeOffset ReceivedAt,
    MailAuthentication Authentication,
    ReadOnlyMemory<byte> Raw,
    IReadOnlyList<InboundMailAttachment> Attachments)
{
    /// <summary>The provider's own id of the message, unique per address; what it is acknowledged by (spec IN51). The provider sets it.</summary>
    public string ProviderId { get; init; } = "";
}

/// <summary>One attachment of an inbound message.</summary>
/// <param name="FileName">The file name as the sender gave it (untrusted).</param>
/// <param name="DeclaredMediaType">The media type as the sender declared it (untrusted; the inbox detects its own).</param>
/// <param name="Content">The bytes.</param>
public sealed record InboundMailAttachment(string FileName, string DeclaredMediaType, ReadOnlyMemory<byte> Content);

/// <summary>An EU inbound mail provider: one address per company; a message stays listed until acknowledged.</summary>
public interface IInboundMailProvider
{
    /// <summary>The messages waiting for <paramref name="address"/>, oldest first.</summary>
    /// <param name="address">The company's inbox address.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<InboundMail>> FetchAsync(string address, CancellationToken cancellationToken = default);

    /// <summary>Removes a recorded message from the address's waiting list.</summary>
    /// <param name="address">The address.</param>
    /// <param name="providerId">The provider's own id of the message (<see cref="InboundMail.ProviderId"/>), never its Message-ID (spec IN51).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task AcknowledgeAsync(string address, string providerId, CancellationToken cancellationToken = default);
}

/// <summary>The local, in-memory mail provider (Mailpit-like): no network; tests and <c>aspire run</c> deliver into it.</summary>
public sealed class LocalInboundMailProvider : IInboundMailProvider
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, List<InboundMail>> _waiting = new(StringComparer.OrdinalIgnoreCase);
    private long _delivered;

    /// <summary>
    /// Delivers a message to its <see cref="InboundMail.To"/> address (compared case-insensitively), giving it its own
    /// <see cref="InboundMail.ProviderId"/> (spec IN51): two deliveries with one Message-ID are two messages.
    /// </summary>
    /// <param name="mail">The message.</param>
    public void Deliver(InboundMail mail)
    {
        ArgumentNullException.ThrowIfNull(mail);
        lock (_gate)
        {
            if (!_waiting.TryGetValue(mail.To, out var list))
            {
                _waiting[mail.To] = list = [];
            }

            _delivered++;
            list.Add(mail with { ProviderId = "local-" + _delivered.ToString("D", CultureInfo.InvariantCulture) });
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<InboundMail>> FetchAsync(string address, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<InboundMail>>(_waiting.TryGetValue(address, out var list) ? [.. list] : []);
        }
    }

    /// <inheritdoc />
    public Task AcknowledgeAsync(string address, string providerId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(providerId);
        lock (_gate)
        {
            if (_waiting.TryGetValue(address, out var list))
            {
                list.RemoveAll(m => string.Equals(m.ProviderId, providerId, StringComparison.Ordinal));
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>The settings of company inbox addresses.</summary>
/// <param name="LocalPrefix">The local part's prefix before the slug, e.g. <c>invoices</c>.</param>
/// <param name="Domain">The inbound domain, e.g. <c>in.localhost</c>.</param>
public sealed record InboxAddressOptions(string LocalPrefix = "invoices", string Domain = "in.localhost");

/// <summary>Company inbox addresses (spec IN26, IN52): <c>{prefix}.{name slug}-{suffix}@{domain}</c>.</summary>
public static class InboxAddresses
{
    /// <summary>The longest local part of an address (RFC 5321).</summary>
    public const int MaxLocalPart = 64;

    /// <summary>The words of the slug when the name has none.</summary>
    private const string NoWords = "company";

    /// <summary>The length of <see cref="Suffix"/>.</summary>
    private const int SuffixLength = 12;

    /// <summary>The twelve lowercase hex digits that make a company's address unique: derived from the tenant and the company id, never the name (spec IN52).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    public static string Suffix(TenantId tenant, CompanyId company) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"inbox-address\n{tenant.Value:D}\n{company.Value:D}")))[..SuffixLength];

    /// <summary>A company's address <c>{prefix}.{name slug}-{suffix}@{domain}</c> (local part at most 64 characters); assigned once and stored (spec IN52).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="companyName">The company's name at assignment.</param>
    /// <param name="options">Prefix and domain.</param>
    public static string For(TenantId tenant, CompanyId company, string companyName, InboxAddressOptions options)
    {
        ArgumentNullException.ThrowIfNull(companyName);
        ArgumentNullException.ThrowIfNull(options);
        var prefix = options.LocalPrefix.Trim().ToLowerInvariant();
        var budget = Math.Max(NoWords.Length, MaxLocalPart - prefix.Length - 1 - 1 - SuffixLength);
        var words = Words(companyName);
        if (words.Length > budget)
        {
            words = words[..budget].TrimEnd('-');
        }

        return $"{prefix}.{(words.Length == 0 ? NoWords : words)}-{Suffix(tenant, company)}@{options.Domain.Trim().ToLowerInvariant()}";
    }

    /// <summary>The name folded to lowercase ASCII: accents dropped, every run of other characters one <c>-</c>.</summary>
    private static string Words(string name)
    {
        var folded = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var lower = char.ToLowerInvariant(c);
            folded.Append(lower switch
            {
                '\u00df' => "ss",
                '\u00e6' => "ae",
                '\u0153' => "oe",
                '\u00f8' => "o",
                '\u0111' or '\u00f0' => "d",
                '\u0142' => "l",
                '\u00fe' => "th",
                _ when char.IsAsciiLetterLower(lower) || char.IsAsciiDigit(lower) => lower.ToString(),
                _ => "-",
            });
        }

        return string.Join('-', folded.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
    }
}

/// <summary>What became of one part of a polled message.</summary>
public enum InboxOutcomeKind
{
    /// <summary>A new item was recorded.</summary>
    Received,

    /// <summary>The content already had an item; nothing new.</summary>
    Duplicate,

    /// <summary>Not recorded: not an allowed type or too large (kept inside the raw message).</summary>
    Skipped,

    /// <summary>Could not be recorded now; the message stays listed and is read again.</summary>
    Retry,

    /// <summary>After <see cref="InboundMailWorker.MaxAttempts"/> failed attempts the raw message was recorded as an <see cref="InboundKinds.Unreadable"/> item.</summary>
    Unreadable,

    /// <summary>The raw message is larger than <see cref="InboxLimits.MaxMessageBytes"/>: a <see cref="InboundKinds.TooLarge"/> item, nothing stored.</summary>
    TooLarge,
}

/// <summary>The stored company inbox addresses (spec IN52, IN53).</summary>
public static class InboxMailboxes
{
    /// <summary>The page size of the reads.</summary>
    private const int PageSize = 500;

    /// <summary>Every stored address of the tenant, paging through all of them.</summary>
    /// <param name="state">The state store.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<IReadOnlyList<InboxMailboxState>> AllAsync(IStateStore state, TenantId tenant, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        var all = new List<InboxMailboxState>();
        await foreach (var row in RowsAsync(state, tenant, InboxStreams.MailboxCategory, cancellationToken).ConfigureAwait(false))
        {
            if (row.State is InboxMailboxState mailbox)
            {
                all.Add(mailbox);
            }
        }

        return all;
    }

    /// <summary>
    /// Assigns an address (<c>inbox.assign-address</c>, as <see cref="InboundMailWorker.Actor"/>) to every company of the
    /// tenant (all pages of <c>finance.company</c>) that has none yet and is not archived (spec company-archive CA42), from
    /// its current name; returns the new ones.
    /// </summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="state">The state store.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="options">Prefix and domain.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    public static async Task<IReadOnlyList<InboxMailboxState>> AssignMissingAsync(IKernel kernel, IStateStore state, TenantId tenant, InboxAddressOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(options);
        var assigned = new List<InboxMailboxState>();
        var archived = await CompanyArchive.ArchivedAsync(state, tenant, cancellationToken).ConfigureAwait(false);
        await foreach (var row in RowsAsync(state, tenant, CompanyCategory, cancellationToken).ConfigureAwait(false))
        {
            if (row.State is not Finance.CompanyState company)
            {
                continue;
            }

            var id = new CompanyId(company.CompanyId);
            if (archived.Contains(id) || (await state.GetStateAsync(tenant, InboxStreams.Mailbox(id), cancellationToken).ConfigureAwait(false))?.State is InboxMailboxState)
            {
                continue;
            }

            // A derived command id: a retry, or two servers assigning at once, assign one address.
            var address = InboxAddresses.For(tenant, id, company.Name, options);
            var command = new AssignInboxAddress(DerivedIds.For(tenant, "inbox.assign-address", id.ToString()), address);
            var result = await kernel.ExecuteAsync(new CommandContext(tenant, id, InboundMailWorker.Actor), command, cancellationToken).ConfigureAwait(false);
            if (result.Committed && result.Succeeded && !result.Duplicate)
            {
                assigned.Add(new InboxMailboxState(id.Value, address));
            }
        }

        return assigned;
    }

    /// <summary>The category of companies (the finance module's), named here so the inbox reads it without a hook.</summary>
    private static string CompanyCategory => Finance.FinanceStreams.CompanyCategory;

    private static async IAsyncEnumerable<StateRow> RowsAsync(
        IStateStore state, TenantId tenant, string category, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? after = null;
        while (true)
        {
            var page = await state.ListStatesAsync(tenant, category, "", after, PageSize, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                yield return row;
            }

            if (page.Count < PageSize)
            {
                yield break;
            }

            after = page[^1].Stream.Key;
        }
    }
}

/// <summary>The outcome of one part of a polled message.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="MessageId">The message.</param>
/// <param name="FileName">The part's cleaned file name.</param>
/// <param name="ItemId">The item (new or existing), or null.</param>
/// <param name="Errors">Why it was skipped or must be retried; empty otherwise.</param>
public sealed record InboxOutcome(InboxOutcomeKind Kind, string MessageId, string FileName, Guid? ItemId = null, IReadOnlyList<TypedError>? Errors = null);
