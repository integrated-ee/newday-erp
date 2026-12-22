using System.Globalization;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.SearchBench;

/// <summary>A generated customer or vendor: made-up words, no real name, number or address.</summary>
internal sealed record Party(int No, bool Vendor, string Name, bool Natural, string Registration, string? Email)
{
    public Guid Id { get; } = new(No, 0, 0x4000, 0x80, 0, 0, 0, 0, 0, 0x81, Vendor ? (byte)2 : (byte)1);

    public string Entity => Vendor ? "vendor" : "customer";

    public CreateCustomer AsCustomer() => new(
        Guid.NewGuid(), Id, Name, EstonianPostingGroups.Domestic, 14, Registration, null, "Näidistee " + (No % 200).ToString(CultureInfo.InvariantCulture), PartyVatTreatment.Domestic,
        Email, PostalCode: Text(10000 + (No % 80000)), City: "Näidislinn", CountryCode: Natural ? null : "EE", NaturalPerson: Natural);

    public CreateVendor AsVendor() => new(
        Guid.NewGuid(), Id, Name, EstonianPostingGroups.Domestic, 14, Registration, null, "Näidistee " + (No % 200).ToString(CultureInfo.InvariantCulture), null, PartyVatTreatment.Domestic,
        Email, PostalCode: Text(10000 + (No % 80000)), City: "Näidislinn", CountryCode: Natural ? null : "EE", NaturalPerson: Natural);

    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The parties of the benchmark, the same for the same number. Names are made of syllables; the first words are skewed
/// (word i is chosen in proportion to 1 / (i + 10)), so some three-character groups are far larger than others, as in a
/// real register. 55 % are companies ("… OÜ" or "… AS"), 45 % natural persons.
/// </summary>
internal static class Parties
{
    private const int Words = 600;

    private static readonly string[] Onsets = ["K", "T", "P", "M", "L", "S", "R", "V", "N", "H", "J", "KR", "TR", "PL", "VÄ"];

    private static readonly string[] Vowels = ["a", "e", "i", "o", "u", "aa", "ei", "õ", "ä", "ü"];

    private static readonly string[] Codas = ["lm", "rt", "nd", "sk", "ll", "mb", "r", "s", "ks", "tt"];

    private static readonly string[] Endings = ["a", "e", "i", "u", "o", "ik", "ar", "us", "el", "is"];

    public static IReadOnlyList<Party> Generate(int customers, int vendors)
    {
        var random = new Random(81);
        var words = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (words.Count < Words)
        {
            var word = Pick(Onsets) + Pick(Vowels) + Pick(Codas) + Pick(Endings);
            word = word[..1] + word[1..].ToLowerInvariant();
            if (known.Add(word))
            {
                words.Add(word);
            }
        }

        var weights = new double[Words];
        var sum = 0d;
        for (var i = 0; i < Words; i++)
        {
            weights[i] = sum += 1d / (i + 10);
        }

        var parties = new List<Party>(customers + vendors);
        for (var no = 1; no <= customers + vendors; no++)
        {
            var natural = random.Next(100) < 45;
            var first = Skewed();
            var second = words[random.Next(Words)];
            var suffix = natural ? "" : random.Next(10) < 8 ? " OÜ" : " AS";
            var registration = natural
                ? (39000000000L + no).ToString(CultureInfo.InvariantCulture)
                : (90000000 + no).ToString(CultureInfo.InvariantCulture);
            var email = random.Next(10) < 7 ? FormattableString.Invariant($"p{no}@example.com") : null;
            parties.Add(new Party(no, no > customers, $"{first} {second}{suffix}", natural, registration, email));
        }

        return parties;

        string Pick(string[] from) => from[random.Next(from.Length)];

        string Skewed()
        {
            var at = Array.BinarySearch(weights, random.NextDouble() * sum);
            return words[Math.Min(at < 0 ? ~at : at, Words - 1)];
        }
    }
}
