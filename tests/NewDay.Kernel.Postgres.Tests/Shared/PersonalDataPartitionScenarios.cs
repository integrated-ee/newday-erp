using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// The row of the toy list query: it declares the filter names (<c>status</c>, <c>kind</c>), option codes (<c>open</c>,
/// <c>closed</c> of status; <c>sales-invoice</c>, <c>payment</c>, <c>person</c> of kind), a date range (<c>postingDate</c>) and sort columns (<c>number</c>,
/// <c>partyName</c>, <c>postingDate</c>, <c>name</c>) the kernel may mask in a partition (LV73, LV78). Nothing declares
/// <c>maasikas</c>.
/// </summary>
public sealed record PdPartitionRow(
    [Hidden] string Id,
    [Label("en", "Status"), Label("et", "Olek"), Filter, Option("open", "en", "Open"), Option("open", "et", "Avatud"), Option("closed", "en", "Closed"), Option("closed", "et", "Suletud")] string Status,
    [Label("en", "Kind"), Label("et", "Liik"), Filter, Option("sales-invoice", "en", "Sales invoice"), Option("sales-invoice", "et", "Müügiarve"), Option("payment", "en", "Payment"), Option("payment", "et", "Makse"), Option("person", "en", "Person"), Option("person", "et", "Isik")] string Kind,
    [Label("en", "Number"), Label("et", "Number"), Sortable] string Number,
    [Label("en", "Party"), Label("et", "Osapool"), Sortable] string PartyName,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Name"), Label("et", "Nimi"), Sortable] string Name);

/// <summary>
/// A module that lists people in one list index whose partition is built by <paramref name="partition"/> from the person
/// (docs/specs/list-usability-2.md LV70-LV74, LV78): how a module could put a person's text into a partition. It also
/// installs a list query over <see cref="PdPartitionRow"/>, so its filter names, sort columns and option codes are declared.
/// </summary>
public sealed class PdPartitionModule(Func<PdPerson, string> partition) : IModule
{
    public const string Index = "pd-part.people";

    public string Name => "pd-part";

    public void Register(IModuleBuilder builder) => builder
        .ListIndex<PdPerson>(Index, PdModule.PersonCategory, (_, p) => [new ListIndexEntry(partition(p), PersonalDataSortKey.Prefix(p.Name))])
        .Query(QueryDefinition.For<PdPartitionRow>("pd-part.list", "pd-part-row", (_, _, _) => Task.FromResult(new QueryPage([], null))));
}

/// <summary>
/// docs/specs/list-usability-2.md "Personal data in list index partitions" (LV70-LV74; re-review M1 of #364, orchestrator
/// decision) and personal-data decision 3, on both kernels. The kernel masks only the fixed labels of a partition (the
/// <c>|sort:{identifier}</c> part, the <c>|{identifier}:</c> filter names, the <c>|words</c> part) and GUIDs, then looks for
/// each sealed text of the state (longer than the three-character prefix) anywhere in what remains. A person's text is
/// refused wherever it stands: as a filter value, with a <c>|</c> inside it, as a part without a colon, or first. A name
/// that only looks like a label or like GUID hex is accepted.
/// </summary>
public abstract class PersonalDataPartitionScenarios(IPdReviewKernelFactory factory)
{
    /// <summary>A company id whose text holds the hex words "abba" and "abbacade".</summary>
    private const string Company = "abbacade-0000-4000-8000-00000000abba";

    private readonly PdClock _clock = new() { Now = PdData.Nov5 };

    private static RegisterPerson Register(Guid id, string name, string? email = null) =>
        new(PdData.Id(), id, name, email, null, null, PdData.Segment);

    private async Task<(ExecutionResult Result, PdKernel Kernel, Guid Person)> RegisterAsync(Func<PdPerson, string> partition, string name, string? email = null)
    {
        var kernel = await factory.StartAsync(_clock, new PdModule(), new PdPartitionModule(partition));
        var person = Guid.NewGuid();
        var result = await kernel.Under.ExecuteAsync(Register(person, name, email));
        return (result, kernel, person);
    }

    private static async Task AssertRefusedAsync(ExecutionResult result, PdKernel kernel, Guid person)
    {
        Assert.False(result.Committed, "the commit must be refused");
        Assert.Equal(PersonalDataErrorCodes.InListIndex, Assert.Single(result.Errors).Code);
        Assert.Null(await kernel.Under.StateAsync<PdPerson>(PdModule.Person(person)));
    }

    private static async Task AssertListedAsync(ExecutionResult result, PdKernel kernel, Guid person, string partition)
    {
        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        var rows = await kernel.States.ListIndexAsync(Ctx.Tenant, new ListIndexRead(PdPartitionModule.Index, partition, 10), Ct);
        Assert.Equal(PdModule.Person(person), Assert.Single(rows).Row.Stream);
    }

    // --- LV70-LV72: refused wherever the text stands -----------------------------------------------------------------

    [Fact]
    public async Task LV70_a_filter_partition_whose_value_is_a_whole_personal_text_is_refused()
    {
        // [SCENARIO] LV70: {company}|email:jane.doe@example.com.
        var (result, kernel, person) = await RegisterAsync(p => $"{Company}|email:{p.Email}", "Jane Doe", "jane.doe@example.com");
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Fact]
    public async Task LV70_a_personal_text_inside_a_filter_value_is_refused()
    {
        // [SCENARIO] LV70: the text need not be the whole value: {company}|owner:x-Jane Doe-y.
        var (result, kernel, person) = await RegisterAsync(p => $"{Company}|owner:x-{p.Name}-y", "Jane Doe");
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("kind")]
    public async Task LV70_the_value_of_a_declared_filter_is_still_searched(string filter)
    {
        // [SCENARIO] LV70 (security re-review M1): status and kind are declared filters, so their names are masked; their
        // values are not, unless a value is exactly one of that filter's option codes. {company}|status:Mari Maasikas and
        // {company}|kind:x-Mari Maasikas are refused.
        var whole = await RegisterAsync(p => $"{Company}|{filter}:{p.Name}", PdData.PName);
        await using (whole.Kernel)
        {
            await AssertRefusedAsync(whole.Result, whole.Kernel, whole.Person);
        }

        var inside = await RegisterAsync(p => $"{Company}|{filter}:x-{p.Name}", PdData.PName);
        await using var _ = inside.Kernel;
        await AssertRefusedAsync(inside.Result, inside.Kernel, inside.Person);
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("status")]
    public async Task LV79_an_option_code_is_masked_only_as_a_value_of_its_own_filter(string filter)
    {
        // [SCENARIO] LV79 (security re-review M1): "person" is an option of kind only. As the value of owner (undeclared)
        // or of status (declared, options open and closed) it is a person named "Person": refused. As kind's value it is
        // the option code: accepted.
        var elsewhere = await RegisterAsync(_ => $"{Company}|{filter}:person", "Person");
        await using (elsewhere.Kernel)
        {
            await AssertRefusedAsync(elsewhere.Result, elsewhere.Kernel, elsewhere.Person);
        }

        var own = $"{Company}|kind:person";
        var asKind = await RegisterAsync(_ => own, "Person");
        await using var _ = asKind.Kernel;
        await AssertListedAsync(asKind.Result, asKind.Kernel, asKind.Person, own);
    }

    [Fact]
    public async Task LV71_a_personal_text_with_a_pipe_inside_is_refused()
    {
        // [SCENARIO] LV71: an e-mail jane|doe@example.com as a filter value: split on "|" it would look like the value
        // "jane" and a colon-less part "doe@example.com"; the whole text is still in the partition.
        var (result, kernel, person) = await RegisterAsync(p => $"{Company}|email:{p.Email}", "Jane Doe", "jane|doe@example.com");
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Fact]
    public async Task LV72_a_personal_text_as_a_part_without_a_colon_is_refused()
    {
        // [SCENARIO] LV72: {company}|Mari Maasikas.
        var (result, kernel, person) = await RegisterAsync(p => $"{Company}|{p.Name}", PdData.PName);
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Fact]
    public async Task LV72_a_personal_text_as_the_first_part_is_refused()
    {
        // [SCENARIO] LV72: Mari Maasikas|sort:name, and Mari Maasikas alone; the first part is no company id.
        var (first, kernel, person) = await RegisterAsync(p => $"{p.Name}|sort:name", PdData.PName);
        await using (kernel)
        {
            await AssertRefusedAsync(first, kernel, person);
        }

        var (alone, kernel2, person2) = await RegisterAsync(p => p.Name, PdData.PName);
        await using var _ = kernel2;
        await AssertRefusedAsync(alone, kernel2, person2);
    }

    // --- LV78: only declared filter names and sort columns are masked ----------------------------------------------

    [Fact]
    public async Task LV78_a_personal_word_in_a_filter_name_position_is_refused()
    {
        // [SCENARIO] LV78: {company}|maasikas:x looks like a filter, but no installed query declares a filter "maasikas", so
        // it is not masked and is Mari Maasikas's text.
        var (result, kernel, person) = await RegisterAsync(p => $"{Company}|{p.Name.Split(' ')[1].ToLowerInvariant()}:x", PdData.PName);
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Fact]
    public async Task LV78_a_personal_word_in_a_sort_column_position_is_refused()
    {
        // [SCENARIO] LV78: {company}|sort:maasikas; no installed query declares a sortable column "maasikas".
        var (result, kernel, person) = await RegisterAsync(p => $"{Company}|sort:{p.Name.Split(' ')[1].ToLowerInvariant()}", PdData.PName);
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }

    [Theory]
    [InlineData("Status")]
    [InlineData("Postingdate")]
    [InlineData("Partyname")]
    public async Task LV78_declared_filter_names_and_sort_columns_stay_masked(string name)
    {
        // [SCENARIO] LV78: status, kind and postingDate are declared filters or ranges, number, partyName, postingDate and
        // name declared sort columns, open and sales-invoice declared options: masked, so a person named like them is listed.
        var partition = $"{Company}|status:open|kind:sales-invoice|postingDate:2026-11-05|sort:postingDate|sort:partyName|sort:name";
        var (result, kernel, person) = await RegisterAsync(_ => partition, name);
        await using var _ = kernel;

        await AssertListedAsync(result, kernel, person, partition);
    }

    // --- LV73-LV74: accepted ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Status")]
    [InlineData("Kind")]
    [InlineData("Number")]
    [InlineData("Posting")]
    [InlineData("Party")]
    [InlineData("Words")]
    public async Task LV73_a_name_that_is_only_a_fixed_label_is_accepted(string name)
    {
        // [SCENARIO] LV73: the labels of {company}|status:open|kind:sales-invoice|sort:partyName|sort:postingDate|sort:number
        // and |words are masked before the search, so a person named like one is listed.
        var partition = $"{Company}|status:open|kind:sales-invoice|sort:partyName|sort:postingDate|sort:number|words";
        var (result, kernel, person) = await RegisterAsync(_ => partition, name);
        await using var _ = kernel;

        await AssertListedAsync(result, kernel, person, partition);
    }

    [Theory]
    [InlineData("Abba")]
    [InlineData("abba")]
    [InlineData("abbacade")]
    public async Task LV74_a_name_of_hex_letters_is_accepted_although_the_company_id_spells_it(string name)
    {
        // [SCENARIO] LV74: GUIDs are masked first, so "abba" in the company id is not the person's name.
        var partition = $"{Company}|sort:name";
        var (result, kernel, person) = await RegisterAsync(_ => partition, name);
        await using var _ = kernel;

        await AssertListedAsync(result, kernel, person, partition);
    }

    [Fact]
    public async Task LV74_a_name_of_hex_letters_outside_a_guid_is_still_refused()
    {
        // [SCENARIO] LV74: masking takes whole GUIDs only; the same letters as a filter value are the person's text.
        var (result, kernel, person) = await RegisterAsync(p => $"{Company}|owner:{p.Name}", "abbacade");
        await using var _ = kernel;

        await AssertRefusedAsync(result, kernel, person);
    }
}

public sealed class InMemoryPersonalDataPartitionScenarios() : PersonalDataPartitionScenarios(new InMemoryPdReviewKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPersonalDataPartitionScenarios(PostgresServer server) : PersonalDataPartitionScenarios(new PostgresPdReviewKernelFactory(server));
