namespace NewDay.DemoData;

/// <summary>The hand-written name lists of <c>tools/NewDay.DemoData/Data/</c> (docs/specs/demo-data.md 5.1).</summary>
public static class DemoNameLists
{
    private static readonly Lazy<IReadOnlyList<string>> First = new(() => Load("first-names"));
    private static readonly Lazy<IReadOnlyList<string>> Last = new(() => Load("surnames"));
    private static readonly Lazy<IReadOnlyList<string>> Words = new(() => Load("company-words"));
    private static readonly Lazy<IReadOnlyList<string>> StreetNames = new(() => Load("streets"));
    private static readonly Lazy<IReadOnlyList<string>> Trade = new(() => Load("trade-items"));

    /// <summary>Every first name a generated person may have (Estonian, Finnish, Latvian, Swedish).</summary>
    public static IReadOnlySet<string> FirstNames => new HashSet<string>(First.Value, StringComparer.Ordinal);

    /// <summary>Every surname a generated person may have.</summary>
    public static IReadOnlySet<string> Surnames => new HashSet<string>(Last.Value, StringComparer.Ordinal);

    /// <summary>The first names in file order, for draws.</summary>
    internal static IReadOnlyList<string> FirstNameList => First.Value;

    /// <summary>The surnames in file order, for draws.</summary>
    internal static IReadOnlyList<string> SurnameList => Last.Value;

    /// <summary>The company-name words in file order.</summary>
    internal static IReadOnlyList<string> CompanyWords => Words.Value;

    /// <summary>The street names in file order.</summary>
    internal static IReadOnlyList<string> Streets => StreetNames.Value;

    /// <summary>The item descriptions of <c>trading-company@1</c> as <c>{group}|{description}</c>, in file order (4.7).</summary>
    internal static IReadOnlyList<string> TradeItems => Trade.Value;

    private static string[] Load(string name)
    {
        using var stream = typeof(DemoNameLists).Assembly.GetManifestResourceStream($"NewDay.DemoData.Data.{name}.txt")
            ?? throw new InvalidOperationException($"The name list {name}.txt is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToArray();
    }
}
