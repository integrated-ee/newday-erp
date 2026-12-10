using System.Globalization;
using System.Text;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns.Tests.History;

/// <summary>
/// The core test definition <c>TESTV</c> of spec docs/specs/vat-returns-history.md ("Test data"), written by the test
/// author as a localization would write it: a monthly return with two versions, v1 from 2026-01-01 (format
/// <c>testv-1</c>: box S, sales base at 24 %, and X = S × 0.24) and v2 from 2026-07-01 (format <c>testv-2</c>: S at 25 %,
/// S0 at 24 %, X = S × 0.25 + S0 × 0.24), both due one month after the period on day 20, nil returns required. Offered
/// to every company. The channel <c>fake</c> carries both formats besides what it carries already; <c>fake2</c> carries
/// only <c>testv-2</c>. The module answers <see cref="TaxReturnSlots.LegacyFirstPeriod"/> for TESTV with 2026-07-01.
/// </summary>
/// <remarks>
/// It is a module of its own next to <see cref="TestReturnModule"/> (not a second definition inside it), so the
/// approved core scenarios that list TEST's periods and close warnings do not gain TESTV rows.
/// </remarks>
/// <param name="v2First">Whether the slot answer lists v2 before v1 (VH1: the slot's order does not matter).</param>
/// <param name="legacy">Whether the module answers the legacy first period (decision 14).</param>
public sealed class TestVersionedReturnModule(bool v2First = true, bool legacy = true) : IModule
{
    public const string Code = "TESTV";

    public const string V1Format = "testv-1";

    public const string V2Format = "testv-2";

    public const string Fake2Channel = "fake2";

    /// <summary>The 25 % category of the TESTV scenarios (a company-created category, not the pack's).</summary>
    public const string Rate25Category = "TV25";

    public static readonly DateOnly V1From = new(2026, 1, 1);

    public static readonly DateOnly V2From = new(2026, 7, 1);

    /// <summary>The module's legacy answer for TESTV (decision 14, "Test data").</summary>
    public static readonly DateOnly LegacyFrom = new(2026, 7, 1);

    public string Name => "test-versioned-returns";

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static TaxReturnLineRule SalesAt(decimal rate) => new(TaxDirection.Sales, TaxReturnMeasure.Base, [TaxTreatment.Normal], Rate: rate);

    public static Dictionary<string, string> V1Labels => Labels("Test versioned return (v1)", "Test versioonidega deklaratsioon (v1)");

    public static Dictionary<string, string> V2Labels => Labels("Test versioned return (v2)", "Test versioonidega deklaratsioon (v2)");

    /// <summary>v1: from 2026-01-01, boxes S (24 %) and X = S × 0.24.</summary>
    public static TaxReturnDefinition V1 { get; } = new(
        Code,
        V1Labels,
        1,
        V1From,
        V1Format,
        [
            new("S", Labels("Sales at 24 %", "Müük 24 %"), [SalesAt(24m)]),
            new("X", Labels("Tax on S", "Maks S-ilt"), Formula: [new TaxReturnTerm("S", 0.24m)]),
        ],
        [],
        new TaxReturnDueRule(1, 20),
        NilReturnRequired: true);

    /// <summary>v2: from 2026-07-01, boxes S (25 %), S0 (24 %) and X = S × 0.25 + S0 × 0.24.</summary>
    public static TaxReturnDefinition V2 { get; } = new(
        Code,
        V2Labels,
        1,
        V2From,
        V2Format,
        [
            new("S", Labels("Sales at 25 %", "Müük 25 %"), [SalesAt(25m)]),
            new("S0", Labels("Sales at 24 %", "Müük 24 %"), [SalesAt(24m)]),
            new("X", Labels("Tax on S and S0", "Maks S-ilt ja S0-ilt"), Formula: [new TaxReturnTerm("S", 0.25m), new TaxReturnTerm("S0", 0.24m)]),
        ],
        [],
        new TaxReturnDueRule(1, 20),
        NilReturnRequired: true);

    /// <summary>The TV25 category: 25 % from 2026-01-01 (so a TV25 line dated before July 2026 is a "wrongly dated rate", VH3).</summary>
    public static CreateTaxCategory Rate25(Guid commandId) => new(
        commandId, Rate25Category, "Test 25 %", TaxTreatment.Normal, [new TaxRate(new DateOnly(2026, 1, 1), 25m)],
        new TaxPointRule(TaxPointBasis.EarliestOfSupplyAndPayment), "2410", "1310");

    public void Register(IModuleBuilder builder)
    {
        builder
            .Provide(TaxReturnSlots.Definitions, new Definitions(v2First))
            .Provide(TaxReturnSlots.Format, new Formats())
            .Provide(TaxReturnSlots.Channels, new Channels());
        if (legacy)
        {
            builder.Provide(TaxReturnSlots.LegacyFirstPeriod, new Legacy());
        }
    }

    private sealed class Definitions(bool v2First) : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
            v2First ? [.. previous, V2, V1] : [.. previous, V1, V2];
    }

    private sealed class Formats : IChainedProvider<TaxReturnFormatRequest, ITaxReturnFormat?>
    {
        public ITaxReturnFormat? Provide(TaxReturnFormatRequest request, ITaxReturnFormat? previous, IReadContext reads) =>
            request.Code is V1Format or V2Format ? new TestVersionFormat(request.Code) : previous;
    }

    private sealed class Channels : IChainedProvider<TaxFilingChannelRequest, IReadOnlyList<TaxFilingChannelInfo>>
    {
        public IReadOnlyList<TaxFilingChannelInfo> Provide(TaxFilingChannelRequest request, IReadOnlyList<TaxFilingChannelInfo> previous, IReadContext reads)
        {
            var fake = previous.SingleOrDefault(c => c.Code == TestReturnModule.FakeChannel);
            var others = previous.Where(c => c.Code != TestReturnModule.FakeChannel);
            var widened = new TaxFilingChannelInfo(TestReturnModule.FakeChannel, true, [.. fake?.Formats ?? [], V1Format, V2Format]);
            return fake is null
                ? [.. others, widened, new TaxFilingChannelInfo(Fake2Channel, true, [V2Format])]
                : [.. previous.Select(c => c.Code == TestReturnModule.FakeChannel ? widened : c), new TaxFilingChannelInfo(Fake2Channel, true, [V2Format])];
        }
    }

    private sealed class Legacy : IChainedProvider<TaxReturnLegacyFirstPeriodRequest, DateOnly?>
    {
        public DateOnly? Provide(TaxReturnLegacyFirstPeriodRequest request, DateOnly? previous, IReadContext reads) =>
            request.ReturnCode == Code ? LegacyFrom : previous;
    }
}

/// <summary>
/// The TESTV formats: one line of JSON with the format code, the return code, the period and every box in the version's
/// order. Deterministic.
/// </summary>
public sealed class TestVersionFormat(string code) : ITaxReturnFormat
{
    public string Code => code;

    public TaxReturnFormatResult Write(TaxReturnFormatInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{{\"format\":\"{code}\",\"return\":\"{input.Return.ReturnCode}\",\"period\":\"{input.Return.Start:yyyy-MM}\",\"boxes\":{{");
        text.AppendJoin(',', input.Return.Boxes.Select(b => string.Create(CultureInfo.InvariantCulture, $"\"{b.Code}\":\"{b.Amount:0.00}\"")));
        text.Append("}}\n");
        return new TaxReturnFormatResult(
            TaxReturnFile.Of(string.Create(CultureInfo.InvariantCulture, $"TESTV-{input.Return.Start:yyyy-MM}.json"), "application/json", text.ToString()),
            []);
    }
}
