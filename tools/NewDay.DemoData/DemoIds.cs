using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NewDay.DemoData;

/// <summary>
/// What a demo id is derived from besides its key (docs/specs/demo-data.md 2.1): the run's options and the module that
/// owns the id.
/// </summary>
/// <param name="Seed">The run's seed (<c>--seed</c>).</param>
/// <param name="CompanyName">The company name (<c>--company-name</c>).</param>
/// <param name="Scenario">The scenario with its version, e.g. <c>projects-company@1</c>.</param>
/// <param name="Today">The run's Today (<c>--today</c>).</param>
/// <param name="Module">The module with its version, e.g. <c>projects@1</c>.</param>
public sealed record DemoIdScope(long Seed, string CompanyName, string Scenario, DateOnly Today, string Module);

/// <summary>
/// Deterministic ids (docs/specs/demo-data.md 2.1): UUID version 5 (RFC 9562, SHA-1) in <see cref="Namespace"/>, never
/// the kernel's reserved version 8.
/// </summary>
public static class DemoIds
{
    /// <summary>The fixed namespace of every demo id. Chosen once; changing it changes every demo id.</summary>
    public static Guid Namespace { get; } = new("3f4b2a7e-9c51-4d0e-8a6b-2e7d1c9f5a40");

    /// <summary>
    /// The id of <paramref name="key"/>: version 5 of the UTF-8 name
    /// <c>{seed}\n{companyName}\n{scenario}\n{today:yyyy-MM-dd}\n{module}\n{key}</c>, with the seed in invariant decimal.
    /// </summary>
    /// <param name="run">The run and module.</param>
    /// <param name="key">The module's key of the id, e.g. <c>customer/7</c>.</param>
    public static Guid For(DemoIdScope run, string key)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(key);
        return Version5(string.Create(
            CultureInfo.InvariantCulture,
            $"{run.Seed}\n{run.CompanyName}\n{run.Scenario}\n{run.Today:yyyy-MM-dd}\n{run.Module}\n{key}"));
    }

    /// <summary>The company id: version 5 of <c>company\n{companyName}</c> only, so one name is one company.</summary>
    /// <param name="companyName">The company name.</param>
    public static Guid Company(string companyName) => Version5("company\n" + companyName);

    /// <summary>RFC 9562 section 5.5: SHA-1 over the namespace in network order and the name; version 5, RFC variant.</summary>
    private static Guid Version5(string name)
    {
        var bytes = Namespace.ToByteArray(bigEndian: true).Concat(Encoding.UTF8.GetBytes(name)).ToArray();
#pragma warning disable CA5350 // Version 5 is defined on SHA-1; it names ids and protects nothing.
        var hash = SHA1.HashData(bytes);
#pragma warning restore CA5350
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}
