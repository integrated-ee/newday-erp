using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingKit;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md §7 "Numbering: the kernel's families" in memory (RDN70–RDN74) and
/// the index of §8 (RDN76–RDN78): <c>number-series.define</c> with family members, the company-wide prefixes record
/// <c>number-series.prefixes/{company}</c>, <c>number-series.prefix-collides</c>, <c>number-series.prefixes-not-indexed</c>,
/// the legacy "." codes and the system command <c>number-series.index-prefixes</c>. RDN75 is on PostgreSQL
/// (<see cref="NumberingPostgresTests"/>); RDN74's host half is NewDay.Host.Tests' NumberingHostTests.
/// </summary>
public sealed class NumberingFamilyTests
{
    /// <summary>The company's definitions as <c>code|prefix</c>, from the definition streams (not from the prefixes record).</summary>
    private static string[] Definitions(InMemoryKernel kernel, CompanyId? company = null) =>
    [
        .. kernel.Streams()
            .Where(s => s.Key.Category == NumberSeries.DefinitionCategory && NumberSeries.ParseDefinition(s.Key).Company == (company ?? Company))
            .Select(s => (NumberSeriesState)s.Value.State!)
            .Select(d => d.Code + "|" + d.Prefix)
            .Order(StringComparer.Ordinal),
    ];

    // ==== G-NUM ===============================================================================================================

    [Fact]
    public void G_NUM_the_index_then_the_pack_give_an_indexed_record_listing_every_pack_series_as_Base()
    {
        // G-NUM: "number-series.prefixes/{A} indexed (Indexed true, the pack's series as Base in pack order)".
        var w = World(toys: false);

        var record = Prefixes(w);

        Assert.NotNull(record);
        Assert.True(record.Indexed);
        Assert.All(record.Series, s => Assert.Equal(NumberSeriesKind.Base, s.Kind));
        Assert.Equal(Definitions(w.Kernel), record.Series.Select(s => s.Code + "|" + s.Prefix).Order(StringComparer.Ordinal));
        Assert.Contains("SI|SI-|Base", Entries(record));
        Assert.Contains("PI|PI-|Base", Entries(record));
        Assert.Contains("SO|SO-|Base", Entries(record));
    }

    // ==== RDN70 ===============================================================================================================

    [Fact]
    public void RDN70_defining_SI_2026_adds_it_to_the_prefixes_record_as_a_Member_and_reads_both_streams()
    {
        // [SCENARIO] RDN70
        var w = World(toys: false);
        var before = Entries(Prefixes(w));
        var version = w.Kernel.Load(PendingNumbering.PrefixesOf(Company)).Version;

        var result = Commit(w, Define("SI.2026", "SI-2026-"));

        var defined = Assert.Single(result.Events);
        Assert.Equal(NumberSeries.Definition(Company, "SI.2026"), defined.Stream);
        Assert.Equal(new NumberSeriesDefined("SI.2026", "SI-2026-", 0, 0), defined.Event);
        Assert.Equal([.. before, "SI.2026|SI-2026-|Member"], Entries(Prefixes(w)));
        Assert.True(Prefixes(w)!.Indexed);
        Assert.Equal(version + 1, w.Kernel.Load(PendingNumbering.PrefixesOf(Company)).Version);
        Assert.Contains(NumberSeries.Definition(Company, "SI.2026") + "@0", Reads(result));
        Assert.Contains(PendingNumbering.PrefixesOf(Company) + "@" + version, Reads(result));
    }

    [Fact]
    public void RDN70_a_member_draws_from_its_own_counter_and_formats_with_its_own_prefix()
    {
        // Decision 15: the kernel draws from the member as from any series; SI's counter is untouched.
        var w = World(toys: false, more: Define("SI.2026", "SI-2026-", 3));

        Assert.Equal(new NumberSeriesDefinition("SI.2026", "SI-2026-", 3), w.Kernel.Find("SI.2026"));
        Assert.Equal(0L, w.Kernel.LastSequence(Company, "SI.2026"));
    }

    // ==== RDN71 ===============================================================================================================

    [Theory]
    [InlineData("SI-", "SI")]
    [InlineData("SI-0", "SI")]
    [InlineData("PI-", "PI")]
    [InlineData("PI-7", "PI")]
    [InlineData("SI-2026-", "SI.2026")]
    [InlineData("SI-2026-1", "SI.2026")]
    public void RDN71_a_member_prefix_that_collides_with_any_series_of_the_company_is_refused_naming_the_first_colliding_code(string prefix, string series)
    {
        // [SCENARIO] RDN71: PI- collides across families (review B1).
        var w = Rdn70();
        var before = Entries(Prefixes(w));

        var result = Refuse(w, Define("SI.SHOP", prefix));

        var error = DefineRefusal(result, PendingNumbering.PrefixCollides, "prefix", PendingNumbering.PrefixCollidesRule);
        Assert.Equal(series, ArgOf(error, "series"));
        Assert.Equal(before, Entries(Prefixes(w)));
        Assert.Null(w.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, "SI.SHOP")));
    }

    [Fact]
    public void RDN71_SI_S_does_not_collide_and_is_defined()
    {
        // [SCENARIO] RDN71, last: SI-S is neither SI- nor SI- followed by digits.
        var w = Rdn70();
        foreach (var prefix in new[] { "SI-", "SI-0", "PI-", "PI-7", "SI-2026-", "SI-2026-1" })
        {
            Refuse(w, Define("SI.SHOP", prefix));
        }

        Commit(w, Define("SI.SHOP", "SI-S"));

        Assert.Equal("SI.SHOP|SI-S|Member", Entries(Prefixes(w))[^1]);
    }

    [Theory]
    [InlineData("SI.X", "SI-0")]
    [InlineData("SI.X", "SI-00")]
    [InlineData("SO.X", "SI-123")]
    [InlineData("SI.X", "S")]
    public void RDN71_a_prefix_that_is_another_one_followed_by_digits_collides_either_way(string code, string prefix)
    {
        // Model §3 Collision: Person = Q, or one equals the other followed by one or more ASCII digits. "S" collides with no
        // series (no prefix is "S" + digits), so it is defined; the others collide with SI's "SI-".
        var w = World(toys: false);

        var result = w.Kernel.Execute(Person, CommandPlan.Of(Define(code, prefix)));

        if (prefix == "S")
        {
            Assert.True(result.Committed, Json(result.Errors));
        }
        else
        {
            Assert.Equal("SI", ArgOf(DefineRefusal(result, PendingNumbering.PrefixCollides, "prefix"), "series"));
        }
    }

    [Fact]
    public void RDN71_a_shorter_member_prefix_collides_with_a_longer_existing_one_that_is_it_followed_by_digits()
    {
        // Model §3 Collision is symmetric: a member "Q" when "Q7" exists collides, and so does "Q78".
        var w = World(toys: false, more: Define("SI.A", "Q7"));

        var shorter = DefineRefusal(Refuse(w, Define("SO.B", "Q")), PendingNumbering.PrefixCollides, "prefix");
        var longer = DefineRefusal(Refuse(w, Define("SO.B", "Q78")), PendingNumbering.PrefixCollides, "prefix");
        Commit(w, Define("SO.B", "Q7-"));

        Assert.Equal(("SI.A", "SI.A"), (ArgOf(shorter, "series"), ArgOf(longer, "series")));
    }

    [Fact]
    public void RDN71_digits_inside_a_prefix_are_not_a_collision()
    {
        // Known limits: "the prefix check does not look at digits inside prefixes": SI-2026- does not collide with SI-.
        var w = World(toys: false);

        Commit(w, Define("SI.2026", "SI-2026-"));
        Commit(w, Define("SI.2027", "SI-2027-"));

        Assert.Equal(["SI.2026|SI-2026-|Member", "SI.2027|SI-2027-|Member"], Entries(Prefixes(w))[^2..]);
    }

    // ==== RDN72 ===============================================================================================================

    [Theory]
    [InlineData("SI.")]
    [InlineData(".X")]
    [InlineData("SI.a b")]
    [InlineData("SI.a.b")]
    [InlineData("SI.abcdefghijklmnopqrstu")]
    public void RDN72_a_code_with_a_dot_that_is_not_base_dot_suffix_is_an_invalid_code(string code)
    {
        // [SCENARIO] RDN72: the suffix is 1–20 characters of [A-Za-z0-9_-]; the base is non-empty and has no ".".
        var w = World(toys: false);
        var before = Entries(Prefixes(w));

        var result = Refuse(w, Define(code, "ZZ-"));

        DefineRefusal(result, NumberSeriesErrorCodes.InvalidCode, "code");
        Assert.Equal(before, Entries(Prefixes(w)));
    }

    [Theory]
    [InlineData("SI.abcdefghijklmnopqrst")]
    [InlineData("SI.A-b_9")]
    [InlineData("XX.1")]
    public void RDN72_a_well_formed_member_code_is_accepted(string code)
    {
        // The other side of RDN72: 20 characters, and every allowed character class.
        var w = World(toys: false);

        Commit(w, Define(code, "ZZ-"));

        Assert.Equal(code + "|ZZ-|Member", Entries(Prefixes(w))[^1]);
    }

    // ==== RDN73 ===============================================================================================================

    [Fact]
    public void RDN73_in_an_empty_indexed_company_a_member_needs_no_base_and_a_base_may_not_collide_with_it()
    {
        // [SCENARIO] RDN73
        var w = new NumWorld(new InMemoryKernel(ModuleCatalog.Build(TestModules())), new NumberingSpy());
        Run(w.Kernel, NewCompany());
        Index(w.Kernel, Company);
        Assert.Equal((true, 0), (Prefixes(w)!.Indexed, Prefixes(w)!.Series.Count));

        Commit(w, Define("XX.1", "Y1"));
        var xx = DefineRefusal(Refuse(w, Define("XX", "Y")), PendingNumbering.PrefixCollides, "prefix");
        var zz = DefineRefusal(Refuse(w, Define("ZZ", "Y1")), PendingNumbering.PrefixCollides, "prefix");
        Commit(w, Define("XX", "Z"));

        Assert.Equal("XX.1", ArgOf(xx, "series"));
        Assert.Equal("XX.1", ArgOf(zz, "series"));
        Assert.Equal(["XX.1|Y1|Member", "XX|Z|Base"], Entries(Prefixes(w)));
    }

    [Fact]
    public void RDN73_bases_among_themselves_keep_todays_behaviour_even_when_their_prefixes_collide()
    {
        // Decision 17, last: "a base is refused only when it collides with a checked member".
        var w = World(toys: false);

        Commit(w, Define("ZA", "SI-"));
        Commit(w, Define("ZB", "SI-7"));

        Assert.Equal(["ZA|SI-|Base", "ZB|SI-7|Base"], Entries(Prefixes(w))[^2..]);
    }

    [Fact]
    public void RDN73_an_existing_code_is_still_refused_exists_and_the_record_is_unchanged()
    {
        // Review m9: create-only, so a prefix never changes.
        var w = Rdn70();
        var before = Entries(Prefixes(w));

        DefineRefusal(Refuse(w, Define("SI.2026", "OTHER-")), NumberSeriesErrorCodes.Exists, "code");

        Assert.Equal(before, Entries(Prefixes(w)));
    }

    // ==== RDN74 ===============================================================================================================

    [Fact]
    public void RDN74_a_new_company_is_indexed_empty_then_each_pack_define_adds_its_series_as_Base_and_the_simulation_lists_the_record()
    {
        // [SCENARIO] RDN74 (and slice-1 S2 as amended: the pack's simulation also lists number-series.prefixes/{company}).
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TestModules()));
        Run(kernel, NewCompany());
        Index(kernel, Company);
        Assert.Equal((true, 0), (Prefixes(kernel)!.Indexed, Prefixes(kernel)!.Series.Count));
        var pack = ApplyPack();

        var simulated = kernel.Simulate(Person, CommandPlan.Of(pack));
        Assert.Null(kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, "SI")));
        Assert.Contains(simulated.Records, r => r.Record == PendingNumbering.PrefixesOf(Company));
        var executed = kernel.Execute(Person, CommandPlan.Of(pack));

        Assert.True(executed.Committed, Json(executed.Errors));
        var defined = executed.Events.Select(e => e.Event).OfType<NumberSeriesDefined>().ToArray();
        Assert.NotEmpty(defined);
        Assert.Equal(
            defined.Select(d => d.Code + "|" + d.Prefix + "|Base").Order(StringComparer.Ordinal),
            Entries(Prefixes(kernel)).Order(StringComparer.Ordinal));
        Assert.True(Prefixes(kernel)!.Indexed);
        Assert.Equal(
            [.. defined.Select(d => d.Code)],
            Prefixes(kernel)!.Series.Select(s => s.Code).ToArray());
    }

    [Fact]
    public void RDN74_a_base_define_in_a_company_never_indexed_creates_the_record_not_indexed()
    {
        // Model §3: "A base definition adds itself whether or not the record is indexed (creating it with Indexed false when absent)."
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TestModules()));
        Run(kernel, NewCompany());
        Assert.Null(Prefixes(kernel));

        Run(kernel, Define("AA", "AA-"));

        Assert.False(Prefixes(kernel)!.Indexed);
        Assert.Equal(["AA|AA-|Base"], Entries(Prefixes(kernel)));
    }

    // ==== RDN76 ===============================================================================================================

    /// <summary>A company created before this change: SI (SI-) and SI.OLD (OLD-) defined, no prefixes record.</summary>
    private static InMemoryKernel BeforeTheChange()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TestModules()));
        Run(kernel, NewCompany());
        kernel.Seed(NumberSeries.Definition(Company, "SI"), new NumberSeriesDefined("SI", "SI-", 0, 0));
        kernel.Seed(NumberSeries.Definition(Company, "SI.OLD"), new NumberSeriesDefined("SI.OLD", "OLD-", 0, 0));
        kernel.DefineNumberSeries(new NumberSeriesDefinition("SI", "SI-", 0), company: Company);
        kernel.DefineNumberSeries(new NumberSeriesDefinition("SI.OLD", "OLD-", 0), company: Company);
        return kernel;
    }

    [Fact]
    public void RDN76_before_the_index_a_member_is_refused_prefixes_not_indexed()
    {
        // [SCENARIO] RDN76: "Before that, defining SI.NEW was refused number-series.prefixes-not-indexed (code)".
        var w = new NumWorld(BeforeTheChange(), new NumberingSpy());
        Assert.Null(Prefixes(w));

        var result = Refuse(w, Define("SI.NEW", "NEW-"));

        DefineRefusal(result, PendingNumbering.PrefixesNotIndexed, "code", PendingNumbering.PrefixesNotIndexedRule);
        Assert.Null(Prefixes(w));
    }

    [Fact]
    public void RDN76_the_index_lists_SI_as_Base_and_SI_OLD_as_Legacy_and_then_a_member_can_be_defined()
    {
        // [SCENARIO] RDN76: the host starts and runs number-series.index-prefixes with the codes of the definition streams.
        var w = new NumWorld(BeforeTheChange(), new NumberingSpy());

        var indexed = Index(w.Kernel, Company);

        Assert.True(Prefixes(w)!.Indexed);
        Assert.Equal(["SI.OLD|OLD-|Legacy", "SI|SI-|Base"], Entries(Prefixes(w)).Order(StringComparer.Ordinal));
        Assert.Contains(NumberSeries.Definition(Company, "SI") + "@1", Reads(indexed));
        Assert.Contains(NumberSeries.Definition(Company, "SI.OLD") + "@1", Reads(indexed));
        Assert.Contains(PendingNumbering.PrefixesOf(Company) + "@0", Reads(indexed));
        Commit(w, Define("SI.NEW", "NEW-"));
        Assert.Equal("SI.NEW|NEW-|Member", Entries(Prefixes(w))[^1]);
    }

    [Fact]
    public void RDN76_a_legacy_prefix_counts_for_collisions()
    {
        // Model §3 Collision: a member's prefix may not collide with legacy codes either.
        var w = new NumWorld(BeforeTheChange(), new NumberingSpy());
        Index(w.Kernel, Company);

        var error = DefineRefusal(Refuse(w, Define("SI.NEW", "OLD-1")), PendingNumbering.PrefixCollides, "prefix");

        Assert.Equal("SI.OLD", ArgOf(error, "series"));
    }

    [Fact]
    public void RDN76_with_the_pack_applied_before_the_change_the_record_is_not_indexed_until_the_host_runs_the_index()
    {
        // RDN76 with a real pack: the pack's bases created the record with Indexed false (no host ran); a member waits.
        var w = World(toys: false, indexed: false);
        Assert.False(Prefixes(w)!.Indexed);
        DefineRefusal(Refuse(w, Define("SI.2026", "SI-2026-")), PendingNumbering.PrefixesNotIndexed, "code");

        Index(w.Kernel, Company);

        Assert.True(Prefixes(w)!.Indexed);
        Commit(w, Define("SI.2026", "SI-2026-"));
    }

    [Fact]
    public void RDN76_the_index_is_idempotent()
    {
        // Model §3: "system actor only; idempotent".
        var w = new NumWorld(BeforeTheChange(), new NumberingSpy());
        Index(w.Kernel, Company);
        var once = Entries(Prefixes(w));

        Index(w.Kernel, Company);

        Assert.Equal(once, Entries(Prefixes(w)));
        Assert.True(Prefixes(w)!.Indexed);
    }

    // ==== RDN77 ===============================================================================================================

    [Fact]
    public void RDN77_a_legacy_code_is_never_a_rules_answer()
    {
        // [SCENARIO] RDN77 (review B1b): SI.OLD passes the family's shape but is not a checked member.
        var w = World(indexed: false);
        w.Kernel.Seed(NumberSeries.Definition(Company, "SI.OLD"), new NumberSeriesDefined("SI.OLD", "OLD-", 0, 0));
        w.Kernel.DefineNumberSeries(new NumberSeriesDefinition("SI.OLD", "OLD-", 0), company: Company);
        Index(w.Kernel, Company);
        Assert.Contains("SI.OLD|OLD-|Legacy", Entries(Prefixes(w)));
        Bind(w, NumberingToys.Legacy);

        var result = Refuse(w, V1Invoice());

        var error = RuleRefusal(result, KernelErrorCodes.RuleResultInvalid, NumberingToys.Legacy);
        Assert.Equal(PendingNumbering.NotCheckedMember, ArgOf(error, "problem"));
        Assert.Equal((0L, 0L), (w.Kernel.LastSequence(Company, "SI"), w.Kernel.LastSequence(Company, "SI.OLD")));
    }

    // ==== RDN78 ===============================================================================================================

    [Fact]
    public void RDN78_a_person_or_an_agent_running_the_index_is_refused_and_the_record_stays_not_indexed()
    {
        // [SCENARIO] RDN78: a system-only command (the spec does not name the refusal code; any refusal that writes nothing).
        var w = World(toys: false, indexed: false);
        var command = PendingNumbering.IndexPrefixes(Id(), DefinitionCodes(w.Kernel, Company));

        Assert.True(InternalCommandAttribute.IsOn(command.GetType()));
        Assert.Equal(PendingNumbering.IndexPrefixesContract, ContractNameAttribute.Of(command.GetType()));
        foreach (var context in new[] { Person, TestContexts.AgentForUser })
        {
            var result = w.Kernel.Execute(context, CommandPlan.Of(command with { CommandId = Id() }));
            Assert.False(result.Committed);
            Assert.NotEmpty(result.Errors);
        }

        Assert.False(Prefixes(w)!.Indexed);
    }
}
