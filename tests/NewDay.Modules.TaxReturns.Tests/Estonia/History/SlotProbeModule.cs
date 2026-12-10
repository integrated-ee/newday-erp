using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.History;

/// <summary>Asks a tax-returns slot for a country and records the answer as text (VH10, VH63, decision 14).</summary>
[ContractName("probe.tax-slot")]
public sealed record ProbeTaxSlot(Guid CommandId, string Slot, string Country, string? ReturnCode = null) : Command(CommandId);

[ContractName("probe.tax-slot-answered")]
public sealed record TaxSlotAnswered(IReadOnlyList<string> Answer) : Event;

public sealed record TaxSlotProbeState(int Count);

/// <summary>
/// The probe: <c>definitions</c> answers <c>{code}|{validFrom}|{format}</c> per definition in the slot's order;
/// <c>channels</c> answers <c>{code}|{electronic}|{formats, comma-separated}</c>; <c>legacy</c> answers the legacy first
/// period of <see cref="ProbeTaxSlot.ReturnCode"/> (empty when none).
/// </summary>
public sealed class SlotProbeModule : IModule
{
    public string Name => "probe-tax-slot";

    public void Register(IModuleBuilder builder) => builder
        .Event<TaxSlotAnswered>()
        .Projection<TaxSlotProbeState>("probe-tax-slot.answers", (s, _) => new TaxSlotProbeState((s?.Count ?? 0) + 1))
        .Handle<ProbeTaxSlot>((c, reads) => Decision.Emit(StreamId.For("probe-tax-slot.answers", c.CommandId), new TaxSlotAnswered(Answer(c, reads))));

    private static string[] Answer(ProbeTaxSlot c, IReadContext reads) => c.Slot switch
    {
        "definitions" => [.. reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(reads.Context.Company, c.Country))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Code}|{d.ValidFrom:yyyy-MM-dd}|{d.Format}"))],
        "channels" => [.. reads.Provide(TaxReturnSlots.Channels, new TaxFilingChannelRequest(reads.Context.Company, c.Country))
            .Select(ch => string.Create(CultureInfo.InvariantCulture, $"{ch.Code}|{ch.Electronic}|{string.Join(',', (ch.Formats ?? []).Order(StringComparer.Ordinal))}"))],
        "legacy" => [reads.Provide(TaxReturnSlots.LegacyFirstPeriod, new TaxReturnLegacyFirstPeriodRequest(reads.Context.Company, c.Country, c.ReturnCode!))?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""],
        _ => throw new ArgumentException("Unknown slot " + c.Slot, nameof(c)),
    };
}
