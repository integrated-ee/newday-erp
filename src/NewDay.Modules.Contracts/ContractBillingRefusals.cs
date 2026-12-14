using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using NewDay.Contracts;
using NewDay.Kernel;

namespace NewDay.Modules.Contracts;

/// <summary>
/// A contract with an open billing refusal (row of <see cref="ContractBillingRefusals.Model"/>, spec §9 decision 7):
/// keyed <c>{company N}|{code}</c>.
/// </summary>
/// <param name="Code">The contract.</param>
/// <param name="PeriodStart">The refused period's first day.</param>
/// <param name="CreatedAt">The commit time of the first refusal of the open streak.</param>
/// <param name="Error">The latest refusal's first error.</param>
public sealed record ContractBillingRefusalRow(
    string Code,
    DateOnly PeriodStart,
    DateTimeOffset CreatedAt,
    [NotPersonalData("codes, fields, rules and typed args only")] BillingError Error);

/// <summary>
/// The asynchronous read model of open billing refusals (spec §9 decision 7): a contract's row opens with
/// <see cref="ContractBillingRefused"/>, a later refusal of the same period keeps its creation time and takes its first
/// error, and the period's <see cref="ContractPeriodInvoiced"/> or <see cref="ContractBillingRefusalCleared"/> removes it,
/// as the billing ledger's fold does.
/// </summary>
public static class ContractBillingRefusals
{
    /// <summary>The read model's name.</summary>
    public const string Model = "contract.billing-refusals";

    /// <summary>The read model's fold.</summary>
    /// <param name="recorded">The committed event.</param>
    /// <param name="rows">The read model's rows.</param>
    public static void Apply(RecordedEvent recorded, IReadModelRows<ContractBillingRefusalRow> rows)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(rows);
        if (recorded.Stream.Category != ContractStreams.BillingCategory || CompanyOf(recorded.Stream) is not { } company)
        {
            return;
        }

        switch (recorded.Event)
        {
            case ContractBillingRefused refused when refused.Errors.Count > 0:
                var key = Key(company, refused.Code);
                var open = rows.Get(key);
                var createdAt = open is not null && open.PeriodStart == refused.PeriodStart ? open.CreatedAt : recorded.CommittedAt;
                rows.Put(key, new ContractBillingRefusalRow(refused.Code, refused.PeriodStart, createdAt, refused.Errors[0]));
                break;
            case ContractPeriodInvoiced invoiced:
                Close(rows, Key(company, invoiced.Code), invoiced.PeriodStart);
                break;
            case ContractBillingRefusalCleared cleared:
                Close(rows, Key(company, cleared.Code), cleared.PeriodStart);
                break;
        }
    }

    /// <summary>The queue items of the scope's company: one per contract with an open refusal, newest first.</summary>
    /// <param name="scope">The caller's company and stores.</param>
    /// <param name="texts">The catalogue's English texts of error codes.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    internal static async Task<IReadOnlyList<QueueItemResponse>> ItemsAsync(ReadScope scope, ErrorTexts texts, CancellationToken cancellationToken)
    {
        var prefix = CompanyPrefix(scope.Company);
        var rows = new List<ContractBillingRefusalRow>();
        var after = prefix;
        while (true)
        {
            var page = await scope.ReadModels.ListAsync<ContractBillingRefusalRow>(Model, after, QueryDefinition.MaxLimit, cancellationToken).ConfigureAwait(false);
            var mine = page.TakeWhile(r => r.Key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            rows.AddRange(mine.Select(r => r.Row));
            if (mine.Length < page.Count || page.Count < QueryDefinition.MaxLimit)
            {
                break;
            }

            after = page[^1].Key;
        }

        var actor = new QueueActor("system", "Contract billing");
        return
        [
            .. rows
                .Select(r => new QueueItemResponse(
                    "contract-billing:" + r.Code,
                    $"Contract {r.Code} not billed: {texts.Fill(r.Error.Code, r.Error.Args)}",
                    r.Error.SuggestedCommand ?? ContractNameAttribute.Of(typeof(UpdateContract)),
                    actor,
                    r.CreatedAt,
                    "waiting"))
                .OrderByDescending(i => i.CreatedAt)
                .ThenBy(i => i.Id, StringComparer.Ordinal),
        ];
    }

    private static void Close(IReadModelRows<ContractBillingRefusalRow> rows, string key, DateOnly periodStart)
    {
        if (rows.Get(key) is { } open && open.PeriodStart == periodStart)
        {
            rows.Delete(key);
        }
    }

    /// <summary>The company of a billing stream (key <c>{company D}:{code}</c>), or null.</summary>
    private static CompanyId? CompanyOf(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && Guid.TryParse(stream.Key.AsSpan(0, colon), out var company) ? new CompanyId(company) : null;
    }

    private static string CompanyPrefix(CompanyId company) => company.Value.ToString("N") + "|";

    private static string Key(CompanyId company, string code) => CompanyPrefix(company) + code;
}

/// <summary>
/// The home queue's contract billing items (spec §9 decision 7, C68): one per contract with an open billing refusal,
/// <c>contract-billing:{code}</c>, titled in English from the catalogue's text of its first error (as email's items are),
/// with the error's suggested command, else <c>contract.update</c>. Reads only the read model.
/// </summary>
internal sealed class ContractBillingQueueSource : IQueueSource
{
    private readonly ErrorTexts _texts;

    /// <summary>A source that titles items with <paramref name="texts"/>.</summary>
    /// <param name="texts">The catalogue's English texts of the error codes.</param>
    public ContractBillingQueueSource(ErrorTexts texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        _texts = texts;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<QueueItemResponse>> ItemsAsync(ReadScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return ContractBillingRefusals.ItemsAsync(scope, _texts, cancellationToken);
    }
}

/// <summary>
/// The catalogue's English text of an error code (the <see cref="TextAttribute"/> of the public constant that declares
/// it), filled from the error's args: <c>{name}</c> and <c>{name:kind}</c> take the arg's invariant value (dates in ISO
/// form), and an optional part <c>[…]</c> is shown only when it has all its args. Without a text, the code itself.
/// </summary>
internal sealed partial class ErrorTexts
{
    private const string Language = "en";

    private readonly Lazy<ConcurrentDictionary<string, string>> _texts;

    /// <summary>Texts of the codes declared in <paramref name="assemblies"/>, read at first use.</summary>
    /// <param name="assemblies">The assemblies whose public static classes declare error codes.</param>
    public ErrorTexts(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var list = assemblies.Distinct().ToArray();
        _texts = new Lazy<ConcurrentDictionary<string, string>>(() => Read(list));
    }

    /// <summary>The filled text of <paramref name="code"/>.</summary>
    /// <param name="code">The error code.</param>
    /// <param name="args">The error's args, or null.</param>
    public string Fill(string code, IReadOnlyDictionary<string, string>? args)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (!_texts.Value.TryGetValue(code, out var text))
        {
            return code;
        }

        var values = args ?? new Dictionary<string, string>();
        var shown = OptionalPart().Replace(text, part => Placeholder().Matches(part.Value).All(m => values.ContainsKey(m.Groups[1].Value)) ? part.Value[1..^1] : "");
        return Placeholder().Replace(shown, m => values.TryGetValue(m.Groups[1].Value, out var value) ? value : "");
    }

    private static ConcurrentDictionary<string, string> Read(IEnumerable<Assembly> assemblies)
    {
        var texts = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in assemblies
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t is { IsAbstract: true, IsSealed: true })
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)))
        {
            if (field.GetCustomAttributes<TextAttribute>().FirstOrDefault(t => t.Language == Language) is { } text)
            {
                texts.TryAdd((string)field.GetRawConstantValue()!, text.Text);
            }
        }

        return texts;
    }

    [GeneratedRegex("\\{([A-Za-z][A-Za-z0-9]*)(?::([a-z]+))?\\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex("\\[[^\\[\\]]*\\]", RegexOptions.CultureInvariant)]
    private static partial Regex OptionalPart();
}
