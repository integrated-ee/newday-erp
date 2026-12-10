using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingKit;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md, the #626 amendment (Model §4 "Number series setup"): the rows of
/// <c>number-series.list</c> and the <c>number-series</c> record carry <c>family</c>, the base of a series the company's
/// prefixes record lists as <c>Member</c>, null for a base, a <c>Legacy</c> code and when the record is absent or not indexed;
/// the list's default order is by code; the grid view lists <c>family</c> after <c>code</c> (RDN106). Rows are read by wire
/// name, as REST answers them.
/// </summary>
public sealed class NumberingFamilyListTests
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    private static JsonObject WireOf(object row) => JsonSerializer.SerializeToNode(row, row.GetType(), Wire)!.AsObject();

    /// <summary>Every row of <c>number-series.list</c> in company A, default order, through the pages (O(page)).</summary>
    private static async Task<List<JsonObject>> ListAsync(InMemoryKernel kernel) =>
        [.. (await PagedReadProbe.AllAsync<object>(kernel, FinanceReadNames.NumberSeriesList, null, QueryDefinition.DefaultLimit, Ct)).Select(WireOf)];

    /// <summary>A small page size, so the family is computed on every page, not only the first.</summary>
    private static async Task<List<JsonObject>> ListInPagesOfTwoAsync(InMemoryKernel kernel) =>
        [.. (await PagedReadProbe.AllAsync<object>(kernel, FinanceReadNames.NumberSeriesList, null, 2, Ct)).Select(WireOf)];

    private static string Code(JsonObject row) => row["code"]!.GetValue<string>();

    /// <summary>The row's <c>family</c>; the member must be on the wire (null when not set).</summary>
    private static string? Family(JsonObject row)
    {
        Assert.True(row.ContainsKey("family"), $"No member family: {row.ToJsonString()}");
        return row["family"] is JsonValue v ? v.GetValue<string>() : null;
    }

    private static async Task<JsonObject> RecordAsync(InMemoryKernel kernel, string code)
    {
        var read = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == FinanceReadNames.NumberSeries);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer()) { Committed = kernel };
        var snapshot = await read.Read(scope, code, Ct) ?? throw new Xunit.Sdk.XunitException($"number-series/{code} must exist.");
        return WireOf(snapshot.Values);
    }

    /// <summary>RDN106's company A: RDN70 (SI.2026), then SI.2027 (SI-2027-) and SO.SHOP (SO-SHOP-) defined.</summary>
    private static NumWorld Rdn106() =>
        World(toys: false, more: [Define("SI.2026", "SI-2026-"), Define("SI.2027", "SI-2027-"), Define("SO.SHOP", "SO-SHOP-")]);

    /// <summary>RDN76's company: SI (SI-) and SI.OLD (OLD-, defined when "." had no meaning), no prefixes record yet.</summary>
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

    // ==== RDN106 ==============================================================================================================

    [Fact]
    public async Task RDN106_members_follow_their_base_in_code_order_with_the_base_as_family_and_bases_have_none()
    {
        // [SCENARIO] RDN106, company A: rows in code order … SI, SI.2026, SI.2027, … SO, SO.SHOP …; family SI for SI.2026 and
        // SI.2027, SO for SO.SHOP, null for every base.
        var w = Rdn106();

        var rows = await ListAsync(w.Kernel);
        var codes = rows.Select(Code).ToArray();

        Assert.Equal(codes.Order(StringComparer.Ordinal), codes);
        var si = Array.IndexOf(codes, "SI");
        var so = Array.IndexOf(codes, "SO");
        Assert.True(si >= 0 && so >= 0, $"SI and SO must be listed: {string.Join(", ", codes)}");
        Assert.Equal(["SI", "SI.2026", "SI.2027"], codes[si..(si + 3)]);
        Assert.Equal(["SO", "SO.SHOP"], codes[so..(so + 2)]);

        var families = rows.ToDictionary(Code, Family, StringComparer.Ordinal);
        Assert.Equal(("SI", "SI", "SO"), (families["SI.2026"], families["SI.2027"], families["SO.SHOP"]));
        var bases = codes.Where(c => !c.Contains('.', StringComparison.Ordinal)).ToArray();
        Assert.True(bases.Length >= 5, $"The pack's series must be listed: {string.Join(", ", codes)}");
        Assert.All(bases, b => Assert.Null(families[b]));
    }

    [Fact]
    public async Task RDN106_the_family_is_the_same_on_every_page()
    {
        // [SCENARIO] RDN106 through pages of two rows: the same rows, the same order, the same families as one long page.
        var w = Rdn106();

        var whole = await ListAsync(w.Kernel);
        var paged = await ListInPagesOfTwoAsync(w.Kernel);

        Assert.Equal(whole.Select(r => r.ToJsonString()), paged.Select(r => r.ToJsonString()));
        Assert.Equal("SO", Family(Assert.Single(paged, r => Code(r) == "SO.SHOP")));
    }

    [Fact]
    public async Task RDN106_the_record_of_SI_2026_has_family_SI_and_the_record_of_SI_has_none()
    {
        // [SCENARIO] RDN106: "The record of SI.2026 has family SI".
        var w = Rdn106();

        Assert.Equal("SI", Family(await RecordAsync(w.Kernel, "SI.2026")));
        Assert.Equal("SO", Family(await RecordAsync(w.Kernel, "SO.SHOP")));
        Assert.Null(Family(await RecordAsync(w.Kernel, "SI")));
    }

    [Fact]
    public async Task RDN106_in_RDN76s_company_the_legacy_SI_OLD_has_no_family_before_and_after_the_index()
    {
        // [SCENARIO] RDN106, RDN76's company: SI.OLD is Legacy, so family null (the code's text before "." is not the family).
        var kernel = BeforeTheChange();

        // Before the host indexes (no prefixes record): the read succeeds and every family is null.
        var before = await ListAsync(kernel);
        Assert.Equal(["SI", "SI.OLD"], before.Select(Code));
        Assert.All(before, r => Assert.Null(Family(r)));

        // After the index (SI Base, SI.OLD Legacy): still null for both.
        Index(kernel, Company);
        Assert.Equal(NumberSeriesKind.Legacy, Assert.Single(Prefixes(kernel)!.Series, s => s.Code == "SI.OLD").Kind);
        var after = await ListAsync(kernel);
        Assert.All(after, r => Assert.Null(Family(r)));
        Assert.Null(Family(await RecordAsync(kernel, "SI.OLD")));

        // A member defined after the index is listed with its family next to the legacy code's null.
        Run(kernel, Define("SI.NEW", "NEW-"));
        var rows = (await ListAsync(kernel)).ToDictionary(Code, Family, StringComparer.Ordinal);
        Assert.Equal(("SI", (string?)null, (string?)null), (rows["SI.NEW"], rows["SI.OLD"], rows["SI"]));
    }

    [Fact]
    public async Task RDN106_in_a_company_whose_prefixes_record_is_not_indexed_every_family_is_null_and_the_read_succeeds()
    {
        // [SCENARIO] RDN106, the unindexed company: the pack's bases wrote the record with Indexed false; a "." code that was
        // defined before (never checked) is there too. Every family is null.
        var w = World(toys: false, indexed: false);
        w.Kernel.Seed(NumberSeries.Definition(Company, "SI.X"), new NumberSeriesDefined("SI.X", "X-", 0, 0));
        w.Kernel.DefineNumberSeries(new NumberSeriesDefinition("SI.X", "X-", 0), company: Company);
        Assert.False(Prefixes(w)?.Indexed ?? false);

        var rows = await ListAsync(w.Kernel);

        Assert.Contains(rows, r => Code(r) == "SI.X");
        Assert.Contains(rows, r => Code(r) == "SI");
        Assert.All(rows, r => Assert.Null(Family(r)));
        Assert.Null(Family(await RecordAsync(w.Kernel, "SI.X")));
    }

    [Fact]
    public async Task RDN106_another_companys_members_do_not_give_a_family_in_this_company()
    {
        // [SCENARIO] RDN106 with G-CO: B defines SI.2026; in A the code is not defined, and A's SI has no family. A's list is
        // read from A's prefixes record only.
        var w = World(toys: false, withB: true);
        Run(w.Kernel, Define("SI.2026", "SI-2026-"), InB);
        Run(w.Kernel, Define("SO.SHOP", "SO-SHOP-"));

        var rows = await ListAsync(w.Kernel);

        Assert.DoesNotContain(rows, r => Code(r) == "SI.2026");
        Assert.Equal("SO", Family(Assert.Single(rows, r => Code(r) == "SO.SHOP")));
        Assert.Null(Family(Assert.Single(rows, r => Code(r) == "SI")));
    }

    [Fact]
    public void RDN106_the_grid_view_lists_family_after_code()
    {
        // [SCENARIO] RDN106: "The grid view lists the column family after code"; the other columns stay as they were.
        var w = World(toys: false);

        var view = w.Kernel.Catalog.Views.Select(v => JsonElement.Parse(v)).Single(v => v.GetProperty("id").GetString() == FinanceReadNames.NumberSeriesList);
        var columns = view.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("field").GetString()).ToArray();

        Assert.Equal(["code", "family", "prefix", "width", "lastNumber", "nextNumber"], columns);
    }

    [Fact]
    public void RDN106_family_is_an_optional_text_member_of_the_row_after_the_existing_ones()
    {
        // Model §4: NumberSeriesRow gains `family` (string, optional), so the generated query metadata has the column and
        // existing positional construction keeps working (U46).
        var row = typeof(NumberSeriesRow).GetConstructors().Single().GetParameters();
        var family = Assert.Single(row, p => p.Name == "Family");

        Assert.Equal(typeof(string), family.ParameterType);
        Assert.True(family.HasDefaultValue && family.DefaultValue is null, "Family is optional with default null.");
        Assert.Equal(row.Length - 1, family.Position);
    }
}
