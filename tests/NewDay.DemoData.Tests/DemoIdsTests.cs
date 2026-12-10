using System.Security.Cryptography;
using System.Text;
using CsCheck;

namespace NewDay.DemoData.Tests;

/// <summary>DD16, the ids half (docs/specs/demo-data.md 2.1): UUID version 5 of a pinned name, never version 8.</summary>
public sealed class DemoIdsTests
{
    private static readonly DemoIdScope Run = new(406, Demo.CompanyName, "projects-company@1", Demo.Today, "projects@1"); // pinned name, not the shipped version (#508)

    [Fact]
    public void The_test_s_own_version_5_helper_matches_the_RFC_9562_vector()
    {
        // RFC 9562 appendix A.4: version 5 of "www.example.com" in the DNS namespace. Proves the reference below is right.
        var dns = new Guid("6ba7b810-9dad-11d1-80b4-00c04fd430c8");

        Assert.Equal(new Guid("2ed6657d-e927-568b-95e1-2665a8aea6a2"), Uuid5(dns, "www.example.com"));
    }

    [Fact]
    public void DD16_For_is_version_5_of_the_pinned_name_in_the_namespace()
    {
        // [SCENARIO] DD16: the name is {seed}\n{companyName}\n{scenario}@{version}\n{today:yyyy-MM-dd}\n{module}@{version}\n{key}, UTF-8.
        var id = DemoIds.For(Run, "customer/7");

        Assert.Equal(Uuid5(DemoIds.Namespace, "406\nTestimise Konsult OÜ\nprojects-company@1\n2026-12-04\nprojects@1\ncustomer/7"), id);
    }

    [Fact]
    public void DD16_the_name_is_UTF_8_and_the_seed_invariant_decimal()
    {
        // The default company name has non-ASCII letters; a negative seed keeps its sign.
        var run = new DemoIdScope(-12, "Põhjatäht Konsultatsioonid OÜ", "projects-company@1", new DateOnly(2026, 1, 9), "bank@1");

        Assert.Equal(
            Uuid5(DemoIds.Namespace, "-12\nPõhjatäht Konsultatsioonid OÜ\nprojects-company@1\n2026-01-09\nbank@1\nstatement/2026-01-08"),
            DemoIds.For(run, "statement/2026-01-08"));
    }

    [Fact]
    public void DD16_the_company_id_is_version_5_of_the_name_only()
    {
        Assert.Equal(Uuid5(DemoIds.Namespace, "company\nTestimise Konsult OÜ"), DemoIds.Company(Demo.CompanyName));
        Assert.NotEqual(DemoIds.Company(Demo.CompanyName), DemoIds.Company("Testimise Konsult AS"));
    }

    [Fact]
    public void DD16_every_id_is_version_5_with_the_RFC_variant_never_version_8()
    {
        Gen.Select(Gen.Long, Gen.String[1, 100], Gen.Int[2000, 2100], Gen.Int[1, 28], Gen.String[0, 40])
            .Sample(
                (seed, name, year, day, key) =>
                {
                    var id = DemoIds.For(new DemoIdScope(seed, name, "projects-company@1", new DateOnly(year, 1, day), "people@1"), key);
                    var company = DemoIds.Company(name);
                    return IsVersion5(id) && IsVersion5(company);
                },
                iter: 500);
    }

    [Fact]
    public void DD16_the_id_changes_when_any_input_changes()
    {
        var ids = new[]
        {
            DemoIds.For(Run, "k"),
            DemoIds.For(Run with { Seed = 407 }, "k"),
            DemoIds.For(Run with { CompanyName = "Teine OÜ" }, "k"),
            DemoIds.For(Run with { Scenario = "projects-company@2" }, "k"),
            DemoIds.For(Run with { Today = Demo.Today.AddDays(-1) }, "k"),
            DemoIds.For(Run with { Module = "projects@2" }, "k"),
            DemoIds.For(Run with { Module = "bank@1" }, "k"),
            DemoIds.For(Run, "k2"),
            DemoIds.Company(Demo.CompanyName),
        };

        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    public void DD16_the_same_inputs_give_the_same_id()
    {
        Assert.Equal(DemoIds.For(Run, "plan/2026-09-01/people/1/0"), DemoIds.For(Run with { }, "plan/2026-09-01/people/1/0"));
    }

    [Fact]
    public void The_namespace_is_a_fixed_non_empty_id()
    {
        Assert.NotEqual(Guid.Empty, DemoIds.Namespace);
        Assert.Equal(DemoIds.Namespace, DemoIds.Namespace);
    }

    private static bool IsVersion5(Guid id)
    {
        var b = id.ToByteArray(bigEndian: true);
        return (b[6] >> 4) == 5 && (b[8] & 0xC0) == 0x80;
    }

    /// <summary>RFC 9562 section 5.5, written independently of the generator.</summary>
    internal static Guid Uuid5(Guid ns, string name)
    {
        var bytes = ns.ToByteArray(bigEndian: true).Concat(Encoding.UTF8.GetBytes(name)).ToArray();
#pragma warning disable CA5350 // RFC 9562 version 5 is defined on SHA-1; it names ids, it protects nothing.
        var hash = SHA1.HashData(bytes);
#pragma warning restore CA5350
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}
