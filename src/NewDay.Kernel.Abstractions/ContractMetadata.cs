using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// UI text for a command, an event or one of their members in one language, e.g.
/// <c>[Label("en", "Deposit"), Label("et", "Sissemakse")]</c>. Labels flow into the generated JSON
/// Schemas (<c>title</c>, <c>x-labels</c>), the MCP tool titles and the UI metadata, so the record
/// stays the one definition of its contract. Without an English label the generator derives one from
/// the member or type name. Put it on the record, or on a positional parameter or property.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = true, Inherited = false)]
public sealed class LabelAttribute : Attribute
{
    /// <summary>Declares a label.</summary>
    /// <param name="language">An ISO 639 language code: two or three lowercase letters, e.g. <c>en</c>.</param>
    /// <param name="text">The label.</param>
    /// <exception cref="ArgumentException">The language code is malformed or the text is blank.</exception>
    public LabelAttribute(string language, string text)
    {
        Language = ContractText.CheckLanguage(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Text = text;
    }

    /// <summary>The language code.</summary>
    public string Language { get; }

    /// <summary>The label.</summary>
    public string Text { get; }
}

/// <summary>
/// A hint in one language: the description of a command or event, or the help text of a field. Flows
/// into <c>description</c> and <c>x-hints</c> of the generated schemas and the MCP tool descriptions.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = true, Inherited = false)]
public sealed class HintAttribute : Attribute
{
    /// <summary>Declares a hint.</summary>
    /// <param name="language">An ISO 639 language code: two or three lowercase letters, e.g. <c>en</c>.</param>
    /// <param name="text">The hint.</param>
    /// <exception cref="ArgumentException">The language code is malformed or the text is blank.</exception>
    public HintAttribute(string language, string text)
    {
        Language = ContractText.CheckLanguage(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Text = text;
    }

    /// <summary>The language code.</summary>
    public string Language { get; }

    /// <summary>The hint.</summary>
    public string Text { get; }
}

/// <summary>The most characters a text member takes; the generated schema carries it as <c>maxLength</c>.</summary>
/// <param name="length">The most characters; at least 1.</param>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class MaxTextLengthAttribute(int length) : Attribute
{
    /// <summary>The most characters.</summary>
    public int Length { get; } = length > 0 ? length : throw new ArgumentOutOfRangeException(nameof(length), length, "A text takes at least one character.");
}

/// <summary>
/// The precision of a <see cref="decimal"/> member: amounts at currency precision (usually 2), unit
/// costs at 6. The generated schema carries it as <c>x-scale</c> and, in the full contract,
/// <c>multipleOf</c>; MCP tool schemas drop <c>multipleOf</c> because binary floating-point
/// validators refuse valid amounts against it.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class ScaleAttribute : Attribute
{
    /// <summary>Declares the precision.</summary>
    /// <param name="decimals">Decimals, 0 to 28.</param>
    /// <exception cref="ArgumentOutOfRangeException">Out of range.</exception>
    public ScaleAttribute(int decimals)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 28);
        Decimals = decimals;
    }

    /// <summary>The number of decimals.</summary>
    public int Decimals { get; }
}

/// <summary>
/// Marks a member the generated contract requires although the C# member is nullable with a default, e.g. a party's
/// VAT treatment on create (spec vat-from-item decision 5): API, MCP and form callers must send it, while stored states
/// and typed callers may still hold null, which the handler refuses with its own typed error. The record stays the one
/// definition of the contract (design rule 5): the schema's <c>required</c> list is generated from this attribute.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class RequiredInContractAttribute : Attribute;

/// <summary>
/// Marks a nullable member the generated contract does not require although its record's constructor has no default for
/// it, e.g. the invoice a credit memo credits, which a standalone credit memo has none of (docs/specs/standalone-credit-memos.md
/// SCM63): the schema leaves it out of <c>required</c>, so a reader of the contract knows it may be absent or null.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class OptionalInContractAttribute : Attribute;

/// <summary>Checks shared by the contract metadata attributes.</summary>
internal static partial class ContractText
{
    internal static string CheckLanguage(string language) =>
        language is not null && LanguagePattern().IsMatch(language)
            ? language
            : throw new ArgumentException($"Language '{language}' must be an ISO 639 code of two or three lowercase letters, e.g. 'en'.", nameof(language));

    [GeneratedRegex("^[a-z]{2,3}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex LanguagePattern();
}
