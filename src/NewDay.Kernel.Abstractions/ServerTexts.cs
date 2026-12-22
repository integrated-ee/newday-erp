namespace NewDay.Kernel;

/// <summary>
/// A person's text for a stable code in one language, put on the code's constant: the message of an error code
/// (e.g. on <c>PeriodErrorCodes.NotOpen</c>) or the label of an explain fact code (e.g. on <c>TaxLineFacts.Rate</c>).
/// The contract generator collects them into the <c>messages</c> catalogue of the UI metadata (spec
/// <c>docs/specs/explain-palette-et.md</c> decision 6), so the text is written once, next to the code, and no screen
/// keeps its own copy. Placeholders are <c>{name}</c> or <c>{name:kind}</c>, kind <c>date</c>, <c>number</c>,
/// <c>amount</c>, <c>command</c> or <c>scope</c>, filled from <see cref="TypedError.Args"/>; every language of one
/// code uses the same placeholders. A part in square brackets is optional: it is shown only when the error has every
/// argument the part names, e.g. <c>Account[ {account}] does not exist.</c> (no nesting). The server's own
/// <see cref="TypedError.Message"/> stays English, for logs and agents.
/// </summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true, Inherited = false)]
public sealed class TextAttribute : Attribute
{
    /// <summary>Declares the text in one language.</summary>
    /// <param name="language">An ISO 639 language code: two or three lowercase letters, e.g. <c>et</c>.</param>
    /// <param name="text">The text.</param>
    /// <exception cref="ArgumentException">The language code is malformed or the text is blank.</exception>
    public TextAttribute(string language, string text)
    {
        Language = ContractText.CheckLanguage(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Text = text;
    }

    /// <summary>The language code.</summary>
    public string Language { get; }

    /// <summary>The text.</summary>
    public string Text { get; }
}

/// <summary>
/// The next step a person reads with an error, in one language, on the error code's constant: what the suggested
/// command does for them (shown with its button when they may run it). Same placeholders as
/// <see cref="TextAttribute"/>. Without one, the screen shows the suggestion's own reason.
/// </summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true, Inherited = false)]
public sealed class NextStepAttribute : Attribute
{
    /// <summary>Declares the next step in one language.</summary>
    /// <param name="language">An ISO 639 language code.</param>
    /// <param name="text">The text.</param>
    /// <exception cref="ArgumentException">The language code is malformed or the text is blank.</exception>
    public NextStepAttribute(string language, string text)
    {
        Language = ContractText.CheckLanguage(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Text = text;
    }

    /// <summary>The language code.</summary>
    public string Language { get; }

    /// <summary>The text.</summary>
    public string Text { get; }
}

/// <summary>
/// The words a person reads for one fixed value of an error's argument, in one language, on the error code's constant:
/// <c>[ArgText("column", "prior", "et", "eelmisel aastal")]</c>. The argument itself stays the invariant value
/// (<see cref="TypedError.Args"/>); the message and next step show the words where they name it as <c>{column}</c>, in the
/// form the sentence needs. A value without words is shown as it is.
/// </summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true, Inherited = false)]
public sealed class ArgTextAttribute : Attribute
{
    /// <summary>Declares a value's words in one language.</summary>
    /// <param name="arg">The argument's name.</param>
    /// <param name="value">The argument's invariant value.</param>
    /// <param name="language">An ISO 639 language code.</param>
    /// <param name="text">The words.</param>
    /// <exception cref="ArgumentException">A blank argument, value or text, or a malformed language code.</exception>
    public ArgTextAttribute(string arg, string value, string language, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(arg);
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Arg = arg;
        Value = value;
        Language = ContractText.CheckLanguage(language);
        Text = text;
    }

    /// <summary>The argument's name.</summary>
    public string Arg { get; }

    /// <summary>The value.</summary>
    public string Value { get; }

    /// <summary>The language code.</summary>
    public string Language { get; }

    /// <summary>The words.</summary>
    public string Text { get; }
}

/// <summary>How a screen shows the invariant value of an explain fact.</summary>
public enum FactKind
{
    /// <summary>As it is.</summary>
    Text,

    /// <summary>A <c>yyyy-MM-dd</c> date, shown in the screen's date format.</summary>
    Date,

    /// <summary>A number with a dot, shown in the screen's number format.</summary>
    Number,

    /// <summary>An amount with a dot at its currency's precision, shown in the screen's number format.</summary>
    Amount,

    /// <summary>One of fixed values, shown by its label (<see cref="FactValueAttribute"/>).</summary>
    Enum,
}

/// <summary>
/// Marks an explain fact code's constant and says how its value is shown. With <see cref="TextAttribute"/>s for its
/// label it enters the <c>facts</c> of the messages catalogue; a constant without it is an error code.
/// </summary>
/// <param name="kind">How the value is shown.</param>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
public sealed class FactKindAttribute(FactKind kind) : Attribute
{
    /// <summary>How the value is shown.</summary>
    public FactKind Kind { get; } = kind;
}

/// <summary>
/// The label of one value of an <see cref="FactKind.Enum"/> fact in one language, on the fact code's constant, e.g.
/// <c>[FactValue("normal", "et", "Tavaline")]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true, Inherited = false)]
public sealed class FactValueAttribute : Attribute
{
    /// <summary>Declares a value's label in one language.</summary>
    /// <param name="value">The fact's invariant value.</param>
    /// <param name="language">An ISO 639 language code.</param>
    /// <param name="text">The label.</param>
    /// <exception cref="ArgumentException">A blank value or text, or a malformed language code.</exception>
    public FactValueAttribute(string value, string language, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Value = value;
        Language = ContractText.CheckLanguage(language);
        Text = text;
    }

    /// <summary>The value.</summary>
    public string Value { get; }

    /// <summary>The language code.</summary>
    public string Language { get; }

    /// <summary>The label.</summary>
    public string Text { get; }
}

/// <summary>
/// Extra words a person may type in the command palette to find a command, in one language, e.g.
/// <c>[Keywords("et", "arve", "uus arve")]</c> (spec <c>docs/specs/explain-palette-et.md</c> decision 8). Generated into
/// the command's <c>keywords</c> in the UI metadata.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class KeywordsAttribute : Attribute
{
    /// <summary>Declares the words in one language.</summary>
    /// <param name="language">An ISO 639 language code.</param>
    /// <param name="words">The words or phrases; none blank.</param>
    /// <exception cref="ArgumentException">A malformed language code, no words or a blank one.</exception>
    public KeywordsAttribute(string language, params string[] words)
    {
        Language = ContractText.CheckLanguage(language);
        if (words is null || words.Length == 0 || words.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Keywords need at least one word, none blank.", nameof(words));
        }

        Words = words;
    }

    /// <summary>The language code.</summary>
    public string Language { get; }

    /// <summary>The words.</summary>
    public IReadOnlyList<string> Words { get; }
}

/// <summary>
/// Reads the <see cref="TextAttribute"/> texts of the code constants a class declares, so code that states an error or
/// a fact in English (e.g. an explainer's <see cref="ExplainFact.Label"/>) uses the one text written on the code.
/// </summary>
public static class CodeTexts
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type, string), IReadOnlyDictionary<string, string>> Cache = new();

    /// <summary>The text of <paramref name="code"/> in <paramref name="language"/> as declared on a constant of <paramref name="owner"/>; the code itself when there is none.</summary>
    /// <param name="owner">The static class declaring the code's constant, e.g. <c>typeof(PostingLineFacts)</c>.</param>
    /// <param name="code">The code.</param>
    /// <param name="language">The language; English by default.</param>
    public static string Of(Type owner, string code, string language = "en")
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(code);
        var texts = Cache.GetOrAdd((owner, language), static key => key.Item1
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (Code: (string)f.GetRawConstantValue()!, Text: f.GetCustomAttributes(typeof(TextAttribute), false).Cast<TextAttribute>().LastOrDefault(t => t.Language == key.Item2)?.Text))
            .Where(t => t.Text is not null)
            .GroupBy(t => t.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Text!, StringComparer.Ordinal));
        return texts.TryGetValue(code, out var text) ? text : code;
    }
}
