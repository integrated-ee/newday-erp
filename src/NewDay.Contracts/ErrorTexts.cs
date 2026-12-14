using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// A code's English catalogue text filled from args (spec currencies §8 decision 9): the same catalogue the UI metadata's
/// <c>messages</c> are built from (<see cref="MessageCatalog"/> over the generator's code assemblies), so the queue and
/// the screens read one catalogue. <c>{name}</c> and <c>{name:kind}</c> take the arg's raw invariant value whatever the
/// kind (a date as <c>yyyy-MM-dd</c>, a number with a dot, a command or scope as its contract name); an optional part
/// <c>[…]</c> is shown only when it has all its args; a missing arg fills as empty text; a code without a text gives the
/// code itself. Immutable, so one instance serves every read.
/// </summary>
public sealed partial class ErrorTexts
{
    private static readonly IReadOnlyDictionary<string, string> NoArgs = new Dictionary<string, string>(StringComparer.Ordinal);

    private readonly IReadOnlyDictionary<string, string> _texts;

    private ErrorTexts(IReadOnlyDictionary<string, string> texts)
    {
        _texts = texts;
    }

    /// <summary>The texts of the codes the catalog's modules (and the kernel and the surfaces) declare.</summary>
    /// <param name="catalog">The installed modules.</param>
    public static ErrorTexts For(ModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        // Texts that disagree are the contract generator's to report; here the first declaration's text is taken.
        var messages = MessageCatalog.Build(ContractSet.CodeAssemblies(catalog), []);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (code, entry) in messages["errors"] as JsonObject ?? [])
        {
            if (entry?["message"]?[ContractSet.DefaultLanguage] is JsonValue value && value.TryGetValue<string>(out var text))
            {
                texts[code] = text;
            }
        }

        return new ErrorTexts(texts);
    }

    /// <summary>The English text of <paramref name="code"/> filled from <paramref name="args"/>; the code itself when it has no text.</summary>
    /// <param name="code">The error code.</param>
    /// <param name="args">The args by name, or null.</param>
    public string Fill(string code, IReadOnlyDictionary<string, string>? args)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (!_texts.TryGetValue(code, out var text))
        {
            return code;
        }

        var values = args ?? NoArgs;
        var shown = OptionalPart().Replace(
            text,
            part => Placeholder().Matches(part.Value).All(p => values.ContainsKey(p.Groups[1].Value)) ? part.Value[1..^1] : string.Empty);
        return Placeholder().Replace(shown, p => values.TryGetValue(p.Groups[1].Value, out var value) ? value : string.Empty);
    }

    [GeneratedRegex("\\{([A-Za-z][A-Za-z0-9]*)(?::([a-z]+))?\\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex("\\[[^\\[\\]]*\\]", RegexOptions.CultureInvariant)]
    private static partial Regex OptionalPart();
}
