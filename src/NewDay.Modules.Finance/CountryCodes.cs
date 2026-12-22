using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The two-letter country codes of ISO 3166-1, and one in common use beside them (spec docs/specs/slice-4/parties.md decision 2, #903): data the module carries
/// (<c>country-codes.txt</c>, with its source and date), the same on every machine, unlike the platform's own culture data.
/// No code is treated differently from another. A module may add codes (<see cref="Added"/>), never take one away.
/// </summary>
public static class CountryCodes
{
    private const string Resource = "NewDay.Modules.Finance.country-codes.txt";

    private static readonly Lazy<IReadOnlyDictionary<string, string>> List = new(Read);

    /// <summary>
    /// The codes modules add to the list, e.g. a country module for a code its parties use; chained, starting from none. A
    /// provider can only add to what it is given (<see cref="AddedCountryCodes.With"/>). Asked by the commands that check a
    /// country, and by the customer and vendor lists.
    /// </summary>
    public static readonly ProviderSlot<CountryCodesRequest, AddedCountryCodes> Added =
        ProviderSlot.Chained<CountryCodesRequest, AddedCountryCodes>("finance.country-codes", _ => AddedCountryCodes.None);

    /// <summary>True when <paramref name="code"/> may be entered as a country: on the list or added by a module, in upper case.</summary>
    /// <param name="code">The code.</param>
    /// <param name="company">The company it is entered in, or the one being created.</param>
    /// <param name="reads">The command's reads.</param>
    public static bool IsKnown(string code, CompanyId company, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return Contains(code) || reads.Provide(Added, new CountryCodesRequest(company)).Contains(code);
    }

    /// <summary>The codes modules add, for a list that shows which stored codes are not known.</summary>
    /// <param name="scope">The list's scope.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<AddedCountryCodes> AddedAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if ((scope.Committed ?? scope.ReadModels as ICommittedReads ?? scope.State as ICommittedReads) is not { } committed)
        {
            return AddedCountryCodes.None;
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
}

/// <summary>What <see cref="CountryCodes.Added"/> is asked about.</summary>
/// <param name="Company">The company, or the one being created.</param>
public sealed record CountryCodesRequest(CompanyId Company);

/// <summary>Country codes added to the list. Only <see cref="With"/> makes another one, so a provider never takes a code away.</summary>
public sealed class AddedCountryCodes
{
    private readonly HashSet<string> _codes;

    private AddedCountryCodes(HashSet<string> codes) => _codes = codes;

    /// <summary>No code added.</summary>
    internal static AddedCountryCodes None { get; } = new([]);

    /// <summary>These codes and <paramref name="codes"/>.</summary>
    /// <param name="codes">Two letters A-Z each.</param>
    /// <exception cref="ArgumentException">A code is not two letters A-Z.</exception>
    public AddedCountryCodes With(params string[] codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        return codes.FirstOrDefault(c => c is not { Length: 2 } || !c.All(char.IsAsciiLetterUpper)) is { } wrong
            ? throw new ArgumentException($"'{wrong}' is not a country code of two letters A-Z.", nameof(codes))
            : new AddedCountryCodes([.. _codes, .. codes]);
    }

    /// <summary>True when <paramref name="code"/> was added.</summary>
    /// <param name="code">The code.</param>
    public bool Contains(string code) => _codes.Contains(code);
}
