using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The two-letter country codes of ISO 3166-1, and one in common use beside them (spec docs/specs/slice-4/parties.md section 8,
/// ADR 0065, #903): data the module carries (<c>country-codes.txt</c>, with its source and date), the same on every machine,
/// unlike the platform's own culture data. No code is treated differently from another. A module may add codes
/// (<see cref="AddCountryCodes"/>), never take one away.
/// </summary>
public static class CountryCodes
{
    private const string Resource = "NewDay.Modules.Finance.country-codes.txt";

    private static readonly Lazy<IReadOnlyDictionary<string, string>> List = new(Read);

    // Every module's codes, united. Private: a module fills it only through AddCountryCodes, so that none can take a code away.
    private static readonly ProviderSlot<CountryCodesRequest, IReadOnlySet<string>> Added =
        ProviderSlot.Chained<CountryCodesRequest, IReadOnlySet<string>>("finance.country-codes", _ => new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// Adds a module's own codes to the list, e.g. a country module's for a code its parties use (slot
    /// <c>finance.country-codes</c>). The core unites what every module returns, so a module cannot take a code away.
    /// </summary>
    /// <param name="builder">The module's builder.</param>
    /// <param name="provider">Returns the codes.</param>
    public static IModuleBuilder AddCountryCodes(this IModuleBuilder builder, ICountryCodeProvider provider)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(provider);
        return builder.Provide(Added, new Union(provider));
    }

    /// <summary>True when <paramref name="code"/> may be entered as a country: on the list or added by a module, in upper case.</summary>
    /// <param name="code">The code.</param>
    /// <param name="company">The company it is entered in, or the one being created.</param>
    /// <param name="reads">The command's reads.</param>
    public static bool IsKnown(string code, CompanyId company, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return Contains(code) || reads.Provide(Added, new CountryCodesRequest(company)).Contains(code);
    }

    /// <summary>
    /// Reads a list that shows which stored codes are not known. <paramref name="read"/> gets the question to ask of each row's
    /// code. The modules are asked only when a row's code is not on the list itself, and only when they add codes is the list
    /// read again; else the read costs nothing more.
    /// </summary>
    /// <typeparam name="T">What is read.</typeparam>
    /// <param name="scope">The list's scope.</param>
    /// <param name="read">Reads the list; may run twice.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<T> ReadAsync<T>(ReadScope scope, Func<Func<string?, bool>, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(read);
        var unlisted = false;
        var result = await read(code =>
        {
            var missing = code is not null && !Contains(code);
            unlisted |= missing;
            return missing;
        }).ConfigureAwait(false);
        if (!unlisted)
        {
            return result;
        }

        var added = await AddedAsync(scope, cancellationToken).ConfigureAwait(false);
        return added.Count == 0
            ? result
            : await read(code => code is not null && !Contains(code) && !added.Contains(code)).ConfigureAwait(false);
    }

    /// <summary>The lookup <c>country</c>: the list and what modules add, by code; the names are the client's (#1014).</summary>
    internal static async Task<IReadOnlyList<LookupOption>> LookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            All.Union(await AddedAsync(scope, cancellationToken).ConfigureAwait(false)).Order(StringComparer.Ordinal).Select(c => new LookupOption(c, c)),
            text,
            limit);

    private static async Task<IReadOnlySet<string>> AddedAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        if ((scope.Committed ?? scope.ReadModels as ICommittedReads ?? scope.State as ICommittedReads) is not { } committed)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var context = new CommandContext(scope.Tenant, scope.Company, new Actor("read", ActorKind.System));
        return await committed.ReadCommittedAsync(context, reads => reads.Provide(Added, new CountryCodesRequest(scope.Company)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>True when <paramref name="code"/> is on the list itself, in upper case.</summary>
    /// <param name="code">The code.</param>
    public static bool Contains(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return List.Value.TryGetValue(code, out var iso) && iso == code;
    }

    /// <summary>The code of the list for one that is often written instead, any case; null when there is none.</summary>
    /// <param name="code">What was given.</param>
    public static string? Instead(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return List.Value.TryGetValue(code.ToUpperInvariant(), out var iso) && iso != code ? iso : null;
    }

    /// <summary>Every code of the list, in order.</summary>
    public static IReadOnlyList<string> All { get; } = [.. List.Value.Where(c => c.Key == c.Value).Select(c => c.Key).Order(StringComparer.Ordinal)];

    // Each code with itself, and each other spelling with the code it stands for.
    private static Dictionary<string, string> Read()
    {
        using var stream = typeof(CountryCodes).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"The resource {Resource} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith('#'))
            .Select(line => line.Split(" = "))
            .ToDictionary(parts => parts[0], parts => parts[^1], StringComparer.Ordinal);
    }

    // One module's codes beside those before it. Null, and what is not two letters A-Z, count as nothing.
    private sealed class Union(ICountryCodeProvider provider) : IChainedProvider<CountryCodesRequest, IReadOnlySet<string>>
    {
        public IReadOnlySet<string> Provide(CountryCodesRequest request, IReadOnlySet<string> previous, IReadContext reads) =>
            new HashSet<string>(
                previous.Concat((provider.Codes(request, reads) ?? []).Where(c => c is { Length: 2 } && c.All(char.IsAsciiLetterUpper))),
                StringComparer.Ordinal);
    }
}

/// <summary>What a module that adds country codes is asked about.</summary>
/// <param name="Company">The company, or the one being created; empty when the list is read before there is a company.</param>
public sealed record CountryCodesRequest(CompanyId Company);

/// <summary>A module's own country codes beside the list (<see cref="CountryCodes.AddCountryCodes"/>). Pure.</summary>
public interface ICountryCodeProvider
{
    /// <summary>The codes to add, two letters A-Z each; null or empty for none. Anything else is ignored.</summary>
    /// <param name="request">The company.</param>
    /// <param name="reads">The reads of the command, or of the list.</param>
    IReadOnlyCollection<string>? Codes(CountryCodesRequest request, IReadContext reads);
}
