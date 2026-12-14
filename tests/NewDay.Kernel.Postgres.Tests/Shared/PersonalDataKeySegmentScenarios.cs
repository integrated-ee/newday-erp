using System.Globalization;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A module that lists people in the partition <c>all</c> at the sort key <paramref name="key"/> builds from the person.</summary>
public sealed class PdKeyedModule(Func<PdPerson, string> key) : IModule
{
    public const string Index = "pd-keyed.people";

    public const string Partition = "all";

    public string Name => "pd-keyed";

    public void Register(IModuleBuilder builder) =>
        builder.ListIndex<PdPerson>(Index, PdModule.PersonCategory, (_, p) => [new ListIndexEntry(Partition, key(p))]);
}

/// <summary>
/// A module that offers people in a lookup (<see cref="ListKeys.Lookup"/>, not the personal variant) with the option
/// <paramref name="option"/> builds from the person, displayed at <c>ListKeys.Number</c> of the option's id.
/// </summary>
public sealed class PdLookupModule(Func<PdPerson, LookupOption> option) : IModule
{
    public const string Index = "pd-lookup.people";

    public const string Partition = "all";

    public string Name => "pd-lookup";

    public void Register(IModuleBuilder builder) =>
        builder.ListIndex<PdPerson>(Index, PdModule.PersonCategory, (_, p) => ListKeys.Lookup(Partition, ListKeys.Number(option(p).Id), option(p)));
}

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD92-PD94 (decisions 13 and 15), on both kernels. The key helpers
/// <see cref="ListKeys.Number"/>, <see cref="ListKeys.Date"/>, <see cref="ListKeys.DateDescending"/> and
/// <see cref="ListKeys.Moment"/> write digits that are not personal data, so a person's letterless text (here the toy
/// person's phone) that happens to be among those digits is listed. A key built by hand, and any text with a letter, is
/// still searched and refused. A journal text holding a letterless sealed text by chance is posted; one naming the person
/// is still refused.
/// </summary>
public abstract class PersonalDataKeySegmentScenarios(IPdReviewKernelFactory factory)
{
    private static readonly DateOnly Day = new(2026, 11, 5);

    private static readonly DateTimeOffset Moment = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    private readonly PdClock _clock = new() { Now = PdData.Nov5 };

    /// <summary>The seven digits of <see cref="ListKeys.DateDescending"/> for <see cref="Day"/>, computed apart from the helper.</summary>
    private static string DescendingDigits => (DateOnly.MaxValue.DayNumber - Day.DayNumber).ToString("D7", CultureInfo.InvariantCulture);

    /// <summary>Five digits from the middle of <see cref="Moment"/>'s 19-digit UTC ticks, computed apart from the helper.</summary>
    private static string MomentDigits => Moment.UtcTicks.ToString("D19", CultureInfo.InvariantCulture).Substring(6, 5);

    private async Task<(ExecutionResult Result, PdKernel Kernel, Guid Person)> RegisterAsync(Func<PdPerson, string> key, string name, string? phone, string? address = null)
    {
        var kernel = await factory.StartAsync(_clock, new PdModule(), new PdKeyedModule(key));
        var person = Guid.NewGuid();
        var result = await kernel.Under.ExecuteAsync(new RegisterPerson(PdData.Id(), person, name, null, phone, address, PdData.Segment));
        return (result, kernel, person);
    }

    private static async Task AssertListedAsync(ExecutionResult result, PdKernel kernel, Guid person)
    {
        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        var rows = await kernel.States.ListIndexAsync(Ctx.Tenant, new ListIndexRead(PdKeyedModule.Index, PdKeyedModule.Partition, 10), Ct);
        Assert.Equal(PdModule.Person(person), Assert.Single(rows).Row.Stream);
    }

    private static async Task AssertRefusedAsync(ExecutionResult result, PdKernel kernel, Guid person)
    {
        Assert.False(result.Committed, "the commit must be refused");
        Assert.Equal(PersonalDataErrorCodes.InListIndex, Assert.Single(result.Errors).Code);
        Assert.Null(await kernel.Under.StateAsync<PdPerson>(PdModule.Person(person)));
    }

    // --- PD92: digits the helpers write are not personal data ------------------------------------------------------

    [Theory]
    [InlineData("number")]
    [InlineData("date")]
    [InlineData("descending")]
    [InlineData("moment")]
    public async Task PD92_a_letterless_text_among_the_digits_a_key_helper_writes_is_listed(string helper)
    {
        // [SCENARIO] PD92: phone 0150 in Number("P-150") (…0000000000000000150), 2026 in Date(5 Nov 2026), the seven digits
        // of DateDescending(5 Nov 2026), five digits of Moment(5 Nov 2026 10:00 UTC)'s ticks.
        (string Phone, Func<PdPerson, string> Key) setup = helper switch
        {
            "number" => ("0150", _ => ListKeys.Number("P-150")),
            "date" => ("2026", _ => ListKeys.Date(Day)),
            "descending" => (DescendingDigits, _ => ListKeys.DateDescending(Day)),
            "moment" => (MomentDigits, _ => ListKeys.Moment(Moment)),
            _ => throw new ArgumentOutOfRangeException(nameof(helper)),
        };
        Assert.Matches("^[0-9]{4,}$", setup.Phone); // guards the setup: a letterless text longer than the prefix

        var (result, kernel, person) = await RegisterAsync(setup.Key, PdData.PName, setup.Phone);
        await using var _ = kernel;

        await AssertListedAsync(result, kernel, person);
    }

    [Fact]
    public async Task PD92_the_helpers_joined_into_one_document_key_list_the_person()
    {
        // [SCENARIO] PD92: a document list's key Date ␁ Number, with the phone in the date and another sealed text (the
        // address) in the padded number.
        var (result, kernel, person) = await RegisterAsync(_ => ListKeys.Join(ListKeys.Date(Day), ListKeys.Number("P-150")), PdData.PName, "2026", "0150");
        await using var _ = kernel;

        await AssertListedAsync(result, kernel, person);
    }

    // --- PD93: only the marked digits are masked ------------------------------------------------------------------

    [Fact]
    public async Task PD93_a_padded_number_built_by_hand_is_still_searched()
    {
        // [SCENARIO] PD93: P-␁0000000000000000150 written without the helper carries no mark: phone 0150 in it is refused.
        var (result, kernel, person) = await RegisterAsync(_ => "P-" + ListKeys.Separator + "0000000000000000150", PdData.PName, "0150");
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Fact]
    public async Task PD93_a_name_after_a_date_is_still_refused()
    {
        // [SCENARIO] PD93: Join(Date(d), Text(name)): the date is masked, the name is not.
        var (result, kernel, person) = await RegisterAsync(p => ListKeys.Join(ListKeys.Date(Day), ListKeys.Text(p.Name)), PdData.PName, null);
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Fact]
    public async Task PD93_letters_in_the_text_part_of_a_number_are_still_refused()
    {
        // [SCENARIO] PD93: Number("Mari Maasikas 150"): the trailing digits are masked, the letters before them are not.
        var (result, kernel, person) = await RegisterAsync(p => ListKeys.Number(p.Name + " 150"), PdData.PName, null);
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Fact]
    public async Task PD93_digits_written_straight_after_a_marked_run_are_still_searched()
    {
        // [SCENARIO] PD93 (review M5): Date(d) + "55550101" without a separator: the date's run is closed by its mark, so the
        // phone written after it is not part of it and is refused.
        var (result, kernel, person) = await RegisterAsync(p => ListKeys.Date(Day) + p.Phone, PdData.PName, "55550101");
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Fact]
    public async Task PD93_a_phone_between_a_lookup_prefix_and_a_date_is_still_refused()
    {
        // [SCENARIO] PD93 (implementation review minor 1): LookupPrefix("SI-101") ends in an open run; a phone and a date
        // written after it with + make ␃10155550101␃, a closed run the mask would hide. The masked key still holds a mark
        // (the date's closing one), so the check also searches the raw key for letterless texts and refuses it.
        var (result, kernel, person) = await RegisterAsync(p => ListKeys.LookupPrefix("SI-101") + p.Phone + ListKeys.Date(Day), PdData.PName, "55550101");
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Fact]
    public async Task PD93_a_sealed_text_holding_the_mark_written_into_a_key_by_hand_is_refused()
    {
        // [SCENARIO] PD93 (review M5): a person's phone holds U+0003 around its digits; a key built by hand from it holds a
        // well-formed marked run, which the mask would hide; the check also searches the raw key for a sealed text holding
        // the mark, so it is refused.
        var (result, kernel, person) = await RegisterAsync(p => "P" + ListKeys.Separator + p.Phone, PdData.PName, "\u000355550101\u0003");
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    // --- PD98: lookup keys mark only the digits of the id ----------------------------------------------------------

    private async Task<(ExecutionResult Result, PdKernel Kernel, Guid Person)> OfferAsync(Func<PdPerson, LookupOption> option, string phone)
    {
        var kernel = await factory.StartAsync(_clock, new PdModule(), new PdLookupModule(option));
        var person = Guid.NewGuid();
        var result = await kernel.Under.ExecuteAsync(new RegisterPerson(PdData.Id(), person, PdData.PName, null, phone, null, PdData.Segment));
        return (result, kernel, person);
    }

    [Fact]
    public async Task PD98_a_lookup_detail_repeating_the_document_number_lists_the_person()
    {
        // [SCENARIO] PD98 (round 2 MA4): phone 10115 equals the option's number P-10115, which its label and detail repeat;
        // the run is in the id's key, so it is marked in every key and masked.
        var (result, kernel, person) = await OfferAsync(_ => new LookupOption("P-10115", "P-10115", "P-10115 · 10115"), "10115");
        await using var _ = kernel;

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        var rows = await kernel.States.ListIndexAsync(Ctx.Tenant, new ListIndexRead(PdLookupModule.Index, PdLookupModule.Partition, 10), Ct);
        Assert.Equal(PdModule.Person(person), Assert.Single(rows).Row.Stream);
    }

    [Fact]
    public async Task PD98_a_phone_in_a_lookup_detail_is_still_refused()
    {
        // [SCENARIO] PD98 (round 2 MA4): the detail shows the person's phone 55550101, which the id P-1 does not hold; it is
        // not marked, so the check finds it.
        var (result, kernel, person) = await OfferAsync(p => new LookupOption("P-1", "P-1", "call " + p.Phone), "55550101");
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    // --- PD94: ledger texts compare only texts with a letter ------------------------------------------------------

    [Fact]
    public async Task PD94_a_sale_number_equal_to_a_letterless_address_posts_and_a_text_naming_the_person_is_refused()
    {
        // [SCENARIO] PD94: P's address is 1500 (the sale's snapshot seals it); the entry's texts are "S-1500" and
        // "S-1500 Sales". The named sale writes "S-1501 Mari Maasikas": still refused (PD10).
        var kernel = await factory.StartAsync(_clock, new PdModule());
        await using var _ = kernel;
        Assert.True((await kernel.Under.ExecuteAsync(new RegisterPerson(PdData.Id(), PdData.P, PdData.PName, null, null, "1500", PdData.Segment))).Committed);

        var posted = await kernel.Under.ExecuteAsync(new PostPersonSale(PdData.Id(), PdData.P, "S-1500", PdData.S1Date, 100m));
        var named = await kernel.Under.ExecuteAsync(new PostPersonSaleNamed(PdData.Id(), PdData.P, "S-1501", PdData.S1Date, 100m));

        Assert.True(posted.Committed && posted.Succeeded, Canon.Json(posted.Errors));
        Assert.False(named.Committed);
        Assert.Equal(PersonalDataErrorCodes.InLedgerText, Assert.Single(named.Errors).Code);
    }
}

public sealed class InMemoryPersonalDataKeySegmentScenarios() : PersonalDataKeySegmentScenarios(new InMemoryPdReviewKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPersonalDataKeySegmentScenarios(PostgresServer server) : PersonalDataKeySegmentScenarios(new PostgresPdReviewKernelFactory(server));
