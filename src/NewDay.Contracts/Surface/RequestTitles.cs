using System.Globalization;
using System.Reflection;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// What a waiting request or a notice is called, in each language of the queue (spec
/// <c>docs/specs/approval-review-card.md</c>, increment A1): the label of its first command, then how many more it holds.
/// A command without a label in a language has its contract name there (RVA7).
/// </summary>
internal static class RequestTitles
{
    /// <summary>The languages of a title, each with its words for the commands after the first.</summary>
    private static readonly (string Language, Func<string, int, string> Several)[] Languages =
    [
        (ContractSet.DefaultLanguage, (first, more) => string.Create(CultureInfo.InvariantCulture, $"{first} + {more} more")),
        ("et", (first, more) => string.Create(CultureInfo.InvariantCulture, $"{first} + veel {more}")),
    ];

    /// <summary>The title of a request or notice, by language.</summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="commands">Its commands' contract names, in order.</param>
    internal static IReadOnlyDictionary<string, string> Of(ModuleCatalog catalog, IReadOnlyList<string> commands)
    {
        if (commands.Count == 0)
        {
            return Languages.ToDictionary(l => l.Language, _ => "", StringComparer.Ordinal);
        }

        var first = Label(catalog, commands[0]);
        return commands.Count == 1
            ? first
            : Languages.ToDictionary(l => l.Language, l => l.Several(first[l.Language], commands.Count - 1), StringComparer.Ordinal);
    }

    /// <summary>A command's label, by language.</summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="command">The command's contract name.</param>
    internal static IReadOnlyDictionary<string, string> Label(ModuleCatalog catalog, string command)
    {
        // A partner module's command has no type of its own: its manifest holds its labels.
        var labels = catalog.CommandType(command) is { } type
            ? type.GetCustomAttributes<LabelAttribute>(inherit: false).Select(l => (l.Language, l.Text))
            : catalog.PartnerCommands
                .Where(c => string.Equals(c.Name, command, StringComparison.Ordinal))
                .SelectMany(c => c.Labels.Select(l => (Language: l.Key, Text: l.Value)));
        var texts = labels.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToLookup(l => l.Language, l => l.Text, StringComparer.Ordinal);
        return Languages.ToDictionary(l => l.Language, l => texts[l.Language].FirstOrDefault() ?? command, StringComparer.Ordinal);
    }
}
