using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>Identifies a tenant: one customer of the service, with its own database.</summary>
/// <param name="Value">The tenant's id.</param>
public readonly record struct TenantId(Guid Value)
{
    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}

/// <summary>Identifies a company (legal entity) within a tenant. Books, numbering and periods are per company.</summary>
/// <param name="Value">The company's id.</param>
public readonly record struct CompanyId(Guid Value)
{
    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}

/// <summary>What kind of principal issued a command.</summary>
public enum ActorKind
{
    /// <summary>A signed-in person.</summary>
    Person,

    /// <summary>An AI agent acting on a person's or the tenant's behalf.</summary>
    Agent,

    /// <summary>A partner plugin (WebAssembly) or integration.</summary>
    Plugin,

    /// <summary>The system itself, e.g. a scheduled job or a reactor.</summary>
    System,
}

/// <summary>Who issued a command. Recorded with every committed command for the audit trail.</summary>
/// <param name="Id">A stable id of the principal (user id, agent id, plugin id).</param>
/// <param name="Kind">The kind of principal.</param>
public sealed record Actor(string Id, ActorKind Kind);

/// <summary>
/// The context a command runs in. It comes from the caller's authenticated session, never from the
/// command payload, so a command contract never contains a tenant or company field.
/// </summary>
/// <param name="Tenant">The tenant whose data the command changes.</param>
/// <param name="Company">The company within the tenant.</param>
/// <param name="Actor">Who issued the command.</param>
/// <param name="CorrelationId">Groups commands that belong to one user or agent intent; optional.</param>
/// <param name="OnBehalfOf">
/// The person the <paramref name="Actor"/> acts for, e.g. the user an agent connected over MCP works
/// for. Null when the actor acts on its own account. Comes from the authenticated session, like the
/// actor. Recorded in the audit trail; handlers must not decide on it.
/// </param>
/// <param name="Provenance">
/// Why the command was issued and which inputs it came from (an email, a PDF, an event), for the audit
/// trail and explain. Null when the caller gave none. Never used to decide the command.
/// </param>
/// <param name="AuthenticationMethods">
/// How the person behind the actor proved who they are, as the identity provider reported it in the
/// <c>amr</c> claim (RFC 8176, e.g. <c>pwd</c>, <c>mfa</c>); null when nothing was proved (a system actor,
/// a service client, a sign-in without a provider). Comes from the authenticated session, like the
/// actor. Recorded in the audit trail; handlers must not decide on it.
/// </param>
/// <param name="Scopes">
/// The OAuth scopes the caller's token was granted, filled by the gateway from the token (never from the
/// payload); null for an in-process caller without a token (a seed, a test). A schedule stores them, so its
/// runs never exceed what its saver's token allowed (spec currencies X7, X27).
/// </param>
/// <param name="SignedInAt">
/// When the person behind the actor last signed in interactively (UTC): the token's <c>auth_time</c>, filled by the
/// gateway from the token, never from the payload; null when unknown (a service client, an agent, an in-process
/// caller). The kernel compares it with its clock for commands marked <see cref="RequiresRecentSignInAttribute"/>
/// (step-up, spec docs/specs/slice-3/bank.md); handlers must not decide on it.
/// </param>
public sealed record CommandContext(
    TenantId Tenant,
    CompanyId Company,
    Actor Actor,
    Guid? CorrelationId = null,
    Actor? OnBehalfOf = null,
    Provenance? Provenance = null,
    IReadOnlyList<string>? AuthenticationMethods = null,
    IReadOnlyCollection<string>? Scopes = null,
    DateTimeOffset? SignedInAt = null);

/// <summary>
/// Where a command came from: the reason the issuer gave and the inputs it was derived from. Stored
/// with the command's audit record and shown by explain as the command's evidence. It is data about
/// the command, never input to the decision (design rule 7).
/// </summary>
public sealed record Provenance
{
    /// <summary>Creates a provenance.</summary>
    /// <param name="reason">
    /// The reason in plain text, e.g. an agent's explanation; optional. It cannot hold U+0000, which PostgreSQL text
    /// cannot store (#201); text from outside goes through <see cref="ProvenanceText.WithoutNul"/> first.
    /// </param>
    /// <param name="sources">The inputs the command was derived from; null for none.</param>
    /// <exception cref="ArgumentException">The reason holds U+0000, or a source is null.</exception>
    public Provenance(string? reason = null, IReadOnlyList<SourceReference>? sources = null)
    {
        ProvenanceText.RefuseNul(reason, nameof(reason));
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason;
        Sources = sources is null ? [] : [.. sources];
        if (Sources.Any(s => s is null))
        {
            throw new ArgumentException("A provenance source cannot be null.", nameof(sources));
        }
    }

    /// <summary>No reason and no sources.</summary>
    public static Provenance None { get; } = new();

    /// <summary>The reason in plain text, or null.</summary>
    [UntrustedText("a principal's or outside channel's free text (provenance, persons only)")]
    public string? Reason { get; }

    /// <summary>The inputs the command was derived from, in the order given.</summary>
    public IReadOnlyList<SourceReference> Sources { get; }

    /// <summary>
    /// True when the kernel or a trusted in-process worker built this provenance from its own inputs and vouches that the
    /// sources are what they say. A surface (REST, MCP, UI) never sets it, and the scheduler does not (a schedule's steps
    /// come from whoever saved it). An unvouched or absent provenance counts as a document for consequence classes (spec
    /// docs/specs/slice-4/policy-engine.md decision 7, fail closed).
    /// </summary>
    public bool Vouched { get; init; }
}

/// <summary>
/// A reference to an input or document behind a command: an email, a stored file, an e-invoice, an
/// event, or a business document such as an invoice. Evidence files are content-addressed, so
/// <see cref="ContentHash"/> pins the exact bytes.
/// </summary>
public sealed partial record SourceReference
{
    private readonly string _kind = null!;
    private readonly string _id = null!;
    private readonly string? _contentHash;
    private readonly string? _label;

    /// <summary>Creates a reference.</summary>
    /// <param name="Kind">What is referenced: lowercase letters, digits and hyphens, e.g. <c>email</c>, <c>file</c>, <c>e-invoice</c>, <c>event</c>, <c>document</c>.</param>
    /// <param name="Id">Its id within its kind, e.g. a message id, a blob key or a document number; non-empty, without U+0000.</param>
    /// <param name="ContentHash">The content hash of the referenced bytes, e.g. <c>sha256:…</c>; null when not a file; without U+0000.</param>
    /// <param name="Label">
    /// A short display text, e.g. the file name; optional, without U+0000. It may come from outside (a sender's file
    /// name), so explain returns it only when free text is requested; such text goes through
    /// <see cref="ProvenanceText.WithoutNul"/> first.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The kind or id is malformed, or the id, content hash or label holds U+0000 (PostgreSQL text cannot store it, #201).
    /// A <c>with</c> copy runs the same checks: it sets the members through their <c>init</c> accessors.
    /// </exception>
    public SourceReference(string Kind, string Id, string? ContentHash = null, string? Label = null)
    {
        this.Kind = Kind;
        this.Id = Id;
        this.ContentHash = ContentHash;
        this.Label = Label;
    }

    /// <summary>What is referenced.</summary>
    public string Kind
    {
        get => _kind;
        init => _kind = value is not null && KindPattern().IsMatch(value)
            ? value
            : throw new ArgumentException($"Source kind '{value}' must be lowercase letters, digits and hyphens, e.g. 'email'.", nameof(Kind));
    }

    /// <summary>The id within its kind.</summary>
    public string Id
    {
        get => _id;
        init => _id = !string.IsNullOrWhiteSpace(value)
            ? ProvenanceText.RefuseNul(value, nameof(Id))!
            : throw new ArgumentException("A source needs an id.", nameof(Id));
    }

    /// <summary>The content hash of the referenced bytes, or null.</summary>
    public string? ContentHash
    {
        get => _contentHash;
        init => _contentHash = ProvenanceText.RefuseNul(value, nameof(ContentHash));
    }

    /// <summary>A short display text, or null. Untrusted: it may come from outside.</summary>
    [UntrustedText("a principal's or outside channel's free text (provenance, persons only)")]
    public string? Label
    {
        get => _label;
        init => _label = ProvenanceText.RefuseNul(value, nameof(Label));
    }

    [GeneratedRegex("^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KindPattern();
}

/// <summary>
/// The one rule for U+0000 in provenance text (#201). PostgreSQL <c>text</c> and <c>jsonb</c> cannot hold it, so
/// <see cref="Provenance.Reason"/> and a <see cref="SourceReference"/>'s id, content hash and label refuse it when they
/// are built, before a command reaches the commit. Text from outside that is only shown (a sender's file name as a
/// label) goes through <see cref="WithoutNul"/> first; a surface refuses U+0000 in a caller's input with a typed error.
/// Every other character, other control characters included, is kept as given.
/// </summary>
public static class ProvenanceText
{
    /// <summary>What stands in for U+0000 in text from outside: U+FFFD REPLACEMENT CHARACTER.</summary>
    public const char Replacement = '\uFFFD';

    /// <summary>True when <paramref name="text"/> holds U+0000.</summary>
    /// <param name="text">The text, or null.</param>
    public static bool HasNul(string? text) => text is not null && text.Contains('\0', StringComparison.Ordinal);

    /// <summary>
    /// The text with every U+0000 replaced by <see cref="Replacement"/>: the same length, otherwise unchanged; null stays
    /// null. For text from outside that becomes provenance (a sender's file name as a label), so it can be kept.
    /// </summary>
    /// <param name="text">The text, or null.</param>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    public static string? WithoutNul(string? text) => HasNul(text) ? text!.Replace('\0', Replacement) : text;

    /// <summary>The text as given, or an <see cref="ArgumentException"/> naming <paramref name="parameter"/> when it holds U+0000.</summary>
    /// <param name="text">The text, or null.</param>
    /// <param name="parameter">The parameter or member the text is for.</param>
    /// <exception cref="ArgumentException">The text holds U+0000.</exception>
    internal static string? RefuseNul(string? text, string parameter) => HasNul(text)
        ? throw new ArgumentException($"Provenance text cannot hold the NUL character (U+0000); {parameter} has one.", parameter)
        : text;
}

/// <summary>
/// The ids of sources whose natural id is text from outside: an e-mail is named by the SHA-256 of its <c>Message-ID</c>
/// header, never the header itself, which the sender writes (spec docs/specs/agent-redaction.md decision 8).
/// </summary>
public static class SourceIds
{
    /// <summary>The source kind of an e-mail.</summary>
    public const string Email = "email";

    private const string HashPrefix = "sha256:";

    private static readonly System.Buffers.SearchValues<char> LowerHex = System.Buffers.SearchValues.Create("0123456789abcdef");

    /// <summary>
    /// The id of an e-mail source: <c>sha256:</c> and the lower-case hex SHA-256 of the <c>Message-ID</c>'s UTF-8, or
    /// <c>sha256:</c> and the raw message's hash when it has none.
    /// </summary>
    /// <param name="messageId">The <c>Message-ID</c> header, or null.</param>
    /// <param name="rawSha256">The lower-case hex SHA-256 of the raw message.</param>
    public static string OfEmail(string? messageId, string rawSha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawSha256);
        return string.IsNullOrEmpty(messageId) ? HashPrefix + rawSha256 : HashPrefix + Hash(messageId);
    }

    /// <summary>
    /// A stored source id as every reader sees it: an <c>email</c> id recorded before ids were hashed (the raw header) in
    /// its hashed form, so old and new look the same; any other id as stored.
    /// </summary>
    /// <param name="kind">The source kind.</param>
    /// <param name="id">The stored id.</param>
    public static string Shown(string kind, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return string.Equals(kind, Email, StringComparison.Ordinal) && !IsHashed(id)
            ? HashPrefix + Hash(id)
            : id;
    }

    /// <summary>True for <c>sha256:</c> and 64 lower-case hex digits; a raw Message-ID that only starts with the prefix is hashed too.</summary>
    private static bool IsHashed(string id) =>
        id.Length == HashPrefix.Length + 64
        && id.StartsWith(HashPrefix, StringComparison.Ordinal)
        && id.AsSpan(HashPrefix.Length).IndexOfAnyExcept(LowerHex) < 0;

    private static string Hash(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
}
