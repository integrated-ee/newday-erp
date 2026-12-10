using System.Globalization;
using CsCheck;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/kernel-ids-audit.md §1 (#254), K1 and K2: one shared helper derives every module id as a reserved
/// UUID version 8 that names its tenant; the schedule ids, already derived that way, do not change.
/// </summary>
public sealed class DerivedIdTests
{
    private static readonly TenantId T1 = new(new Guid("00000000-0000-0000-0000-0000000000a1"));
    private static readonly TenantId T2 = new(new Guid("00000000-0000-0000-0000-0000000000a2"));
    private static readonly CompanyId C = new(new Guid("00000000-0000-0000-0000-0000000000c1"));

    /// <summary>Text without line feeds (the separator), including empty text and non-ASCII letters.</summary>
    private static readonly Gen<string> Part = Gen.String[Gen.Char[' ', 'ɏ'], 0, 12];

    private static readonly Gen<TenantId> Tenant = Gen.Guid.Select(g => new TenantId(g));

    private static readonly Gen<(TenantId Tenant, string Kind, string[] Parts)> Input =
        Gen.Select(Tenant, Gen.String[Gen.Char['a', 'z'], 1, 8], Part.Array[0, 4]);

    private static void AssertVersion8(Guid id)
    {
        Assert.Equal(8, id.Version);
        Assert.Equal(0b10, (id.ToByteArray(bigEndian: true)[8] >> 6) & 0b11); // RFC 9562 variant
    }

    [Fact]
    public void K1_a_derived_id_is_a_deterministic_version_8_id_and_reserved()
    {
        // [SCENARIO] K1: the same inputs give the same id; it is version 8 with the RFC 9562 variant, so the gateway's
        // reserved-id rule refuses it from clients.
        Input.Sample(input =>
        {
            var id = DerivedIds.For(input.Tenant, input.Kind, input.Parts);
            AssertVersion8(id);
            Assert.Equal(id, DerivedIds.For(input.Tenant, input.Kind, [.. input.Parts]));
            Assert.True(DerivedIds.IsReserved(id));
        });
    }

    [Fact]
    public void K1_ids_differ_when_the_tenant_the_kind_or_any_part_differs()
    {
        // [SCENARIO] K1 / invariant "derived ids are injective": two different inputs never share an id. Pairs are
        // drawn so that they often differ in one place only (the tenant, the kind, one part, or the part count).
        var pairs = Gen.Select(Input, Gen.Int[0, 4], Tenant, Part, (a, change, tenant, part) =>
        {
            var b = change switch
            {
                0 => a with { Tenant = tenant },
                1 => a with { Kind = a.Kind + "x" },
                2 when a.Parts.Length > 0 => a with { Parts = [part, .. a.Parts[1..]] },
                3 => a with { Parts = [.. a.Parts, part] },
                _ => a with { Parts = a.Parts.Length > 0 ? a.Parts[..^1] : ["x"] },
            };
            return (a, b);
        });

        pairs.Sample(p =>
        {
            var same = p.a.Tenant == p.b.Tenant && p.a.Kind == p.b.Kind && p.a.Parts.SequenceEqual(p.b.Parts);
            Assert.Equal(same, DerivedIds.For(p.a.Tenant, p.a.Kind, p.a.Parts) == DerivedIds.For(p.b.Tenant, p.b.Kind, p.b.Parts));
        });
    }

    [Fact]
    public void K1_the_parts_are_not_just_concatenated()
    {
        // A plausible wrong encoding joins without a separator, or puts the tenant after the parts.
        Assert.NotEqual(DerivedIds.For(T1, "k", "ab", "c"), DerivedIds.For(T1, "k", "a", "bc"));
        Assert.NotEqual(DerivedIds.For(T1, "k", "", "a"), DerivedIds.For(T1, "k", "a", ""));
        Assert.NotEqual(DerivedIds.For(T1, "k"), DerivedIds.For(T1, "k", ""));
        Assert.NotEqual(DerivedIds.For(T1, "k", "x"), DerivedIds.For(T2, "k", "x"));
        Assert.NotEqual(DerivedIds.For(T1, "setup-pack-step", "x"), DerivedIds.For(T1, "fiscal-year-period", "x"));
    }

    [Fact]
    public void K1_a_line_feed_in_the_kind_or_a_part_and_an_empty_kind_are_refused()
    {
        // The line feed is the separator; allowing it would make two inputs share an id ("a\nb" vs "a", "b").
        Assert.Throws<ArgumentException>(() => DerivedIds.For(T1, "k", "a\nb"));
        Assert.Throws<ArgumentException>(() => DerivedIds.For(T1, "k\nx", "a"));
        Assert.Throws<ArgumentException>(() => DerivedIds.For(T1, "", "a"));
        Assert.Throws<ArgumentNullException>(() => DerivedIds.For(T1, null!, "a"));
        Assert.Throws<ArgumentNullException>(() => DerivedIds.For(T1, "k", (string)null!));
    }

    [Fact]
    public void K1_client_ids_of_version_4_and_7_are_not_reserved()
    {
        Assert.False(DerivedIds.IsReserved(Guid.NewGuid()));
        Assert.False(DerivedIds.IsReserved(Guid.CreateVersion7()));
        Assert.False(DerivedIds.IsReserved(Guid.Empty));
    }

    [Fact]
    public void K2_schedule_ids_are_the_helpers_ids_and_do_not_change()
    {
        // [SCENARIO] K2: Schedules was the model (currencies decision 15). Its ids are stored as plan and command ids
        // of past occurrences, so the shared helper must produce exactly them.
        var occurrence = new DateTimeOffset(2026, 11, 9, 16, 0, 0, TimeSpan.Zero);
        var key = Schedules.OccurrenceKey(occurrence);
        var company = C.Value.ToString("D");

        Assert.Equal(Schedules.PlanId(T1, C, "ecb-rates", occurrence), DerivedIds.For(T1, "schedule-plan", company, "ecb-rates", key, ""));
        Assert.Equal(Schedules.StepId(T1, C, "ecb-rates", occurrence, 2), DerivedIds.For(T1, "schedule-step", company, "ecb-rates", key, "2"));
        Assert.Equal(Schedules.RecordId(T2, C, "ecb-rates", occurrence), DerivedIds.For(T2, "schedule-record", company, "ecb-rates", key, ""));
        Assert.Equal(
            Schedules.PrecedingStepId(T1, C, "ecb-rates", occurrence, 1, 3),
            DerivedIds.For(T1, "schedule-preceding-step", company, "ecb-rates", key, string.Create(CultureInfo.InvariantCulture, $"{1}/{3}")));
    }
}
