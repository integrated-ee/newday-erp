using System.Globalization;
using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// Identifies an event stream: one aggregate's history, e.g. <c>customer/3f2a…</c>. The
/// <see cref="Category"/> selects the projection that folds the stream into state (registered with
/// <see cref="IModuleBuilder.Projection{TState}"/>); the <see cref="Key"/> identifies the instance.
/// A stream id is also the unit of locking and of read-set validation in the kernel.
/// </summary>
public readonly partial record struct StreamId
{
    /// <summary>Creates a stream id.</summary>
    /// <param name="category">Lowercase letters, digits, dots and hyphens, e.g. <c>finance.account</c>.</param>
    /// <param name="key">Any non-empty text without '/' (ids, numbers, codes).</param>
    /// <exception cref="ArgumentException">Either part is malformed.</exception>
    public StreamId(string category, string key)
    {
        if (category is null || !CategoryPattern().IsMatch(category))
        {
            throw new ArgumentException($"Stream category '{category}' must be lowercase letters, digits, dots and hyphens.", nameof(category));
        }

        if (string.IsNullOrWhiteSpace(key) || key.Contains('/', StringComparison.Ordinal))
        {
            throw new ArgumentException($"Stream key '{key}' must be non-empty and contain no '/'.", nameof(key));
        }

        Category = category;
        Key = key;
    }

    /// <summary>The stream category; selects the projection.</summary>
    public string Category { get; }

    /// <summary>The instance key within the category.</summary>
    public string Key { get; }

    /// <summary>A stream id keyed by a GUID.</summary>
    /// <param name="category">The stream category.</param>
    /// <param name="id">The instance id.</param>
    public static StreamId For(string category, Guid id) => new(category, id.ToString("D"));

    /// <summary>A stream id keyed by text, e.g. an account number or a currency code.</summary>
    /// <param name="category">The stream category.</param>
    /// <param name="key">The instance key.</param>
    public static StreamId For(string category, string key) => new(category, key);

    /// <summary>Parses the <c>category/key</c> form produced by <see cref="ToString"/>.</summary>
    /// <param name="value">The text form.</param>
    public static StreamId Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var slash = value.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0)
        {
            throw new FormatException($"'{value}' is not a stream id of the form category/key.");
        }

        return new StreamId(value[..slash], value[(slash + 1)..]);
    }

    /// <summary>The <c>category/key</c> form.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Category}/{Key}");

    [GeneratedRegex("^[a-z][a-z0-9.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex CategoryPattern();
}
