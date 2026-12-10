using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Review finding of #576 (spec docs/specs/agent-redaction.md decision 6, AR20): a history field change written as one
/// value above an untrusted path (a list such as <c>statements</c>, which <c>ExplainService</c> does not flatten) keeps its
/// name with no values for a redacted reader, and a stored command in a state is redacted by its command type.
/// </summary>
public sealed class AgentRedactionHistoryFieldTests
{
    private const string Sentinel = "AR-SENTINEL-HISTORY";

    [Fact]
    public void A_list_field_above_an_untrusted_path_has_no_values_for_a_redacted_reader_and_keeps_them_for_a_person()
    {
        var before = new HistoryStateProbe("p-1", []);
        var after = new HistoryStateProbe("p-1", [new HistoryLineProbe("10.00", Sentinel)]);
        var listText = JsonSerializer.Serialize(after.Lines, ContractJson.Options);
        var change = new RecordChange(
            0, 1, Guid.NewGuid(), "probe.update", new Actor("agent-1", ActorKind.Agent), null, null, DateTimeOffset.UnixEpoch,
            ["probe.updated"], before, after, [new FieldChange("lines", "[]", listText)]);
        var history = new RecordHistory(new StreamId("probe", "1"), 1, [change]);

        var redacted = ExplainWire.From(history, freeText: false, redact: true);
        var person = ExplainWire.From(history, freeText: false, redact: false);

        var wire = JsonSerializer.Serialize(redacted, ContractJson.Options);
        Assert.DoesNotContain(Sentinel, wire, StringComparison.Ordinal);
        var field = Assert.Single(Assert.Single(redacted.Changes).Fields);
        Assert.Equal(("lines", null, null), (field.Field, field.Before, field.After));
        Assert.Contains("lines", Assert.Single(redacted.Changes).Redacted ?? []);
        Assert.Contains("lines[].text", Assert.Single(redacted.Changes).Redacted ?? []);

        Assert.Contains(Sentinel, JsonSerializer.Serialize(person, ContractJson.Options), StringComparison.Ordinal);
        Assert.Null(Assert.Single(person.Changes).Redacted);
    }

    [Fact]
    public void A_field_beside_an_untrusted_path_keeps_its_values()
    {
        var before = new HistoryStateProbe("p-1", []);
        var after = new HistoryStateProbe("p-2", []);
        var change = new RecordChange(
            0, 1, Guid.NewGuid(), "probe.update", null, null, null, DateTimeOffset.UnixEpoch,
            ["probe.updated"], before, after, [new FieldChange("number", "p-1", "p-2")]);

        var redacted = ExplainWire.From(new RecordHistory(new StreamId("probe", "1"), 1, [change]), freeText: false, redact: true);

        var field = Assert.Single(Assert.Single(redacted.Changes).Fields);
        Assert.Equal(("p-1", "p-2"), (field.Before, field.After));
    }
}

/// <summary>A state with a list whose items carry outside text.</summary>
/// <param name="Number">A company code.</param>
/// <param name="Lines">The lines.</param>
public sealed record HistoryStateProbe(
    [AgentVisible("a test code")] string Number,
    IReadOnlyList<HistoryLineProbe> Lines);

/// <summary>A line with outside text.</summary>
/// <param name="Amount">An amount.</param>
/// <param name="Text">Outside text.</param>
public sealed record HistoryLineProbe(
    string Amount,
    [UntrustedText("a test: outside text")] string? Text);
