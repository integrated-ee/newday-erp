using System.Text.Json;
using System.Text.Json.Nodes;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec currencies §8.1 decisions 1 and 2, §8.2 (#741): <see cref="StoredError"/> and <see cref="ScheduleRunError"/>. A
/// stored error keeps code, field, rule, args and the suggested command's name and drops the message and the suggestion's
/// reason; a run error stored before #741 still reads, message included, and its <see cref="ScheduleRunError.Stored"/>
/// takes the old suggestion's command; both have content equality; the JSON leaves the old members out while null.
/// </summary>
public sealed class StoredErrorTests
{
    private const string Person = "Mari Maasikas";

    /// <summary>A refusal whose message and suggestion reason name a person; args given out of order.</summary>
    private static readonly TypedError Named = new(
        "toy.feed-unavailable",
        $"The feed for {Person} answered 503 Service Unavailable.",
        "steps[0].arguments.source",
        "source-available",
        new SuggestedCommand("toy.open-account", $"Open an account for {Person}."),
        new Dictionary<string, string> { ["zeta"] = "2026-11-10", ["alpha"] = "ECB" });

    /// <summary>A refusal with no field, rule, suggestion or args.</summary>
    private static readonly TypedError Bare = new("toy.nothing", $"Nothing for {Person}.");

    private static JsonObject JsonOf(object value) => JsonNode.Parse(KernelJson.Serialize(value))!.AsObject();

    private static string[] Members(JsonObject json) => [.. json.Select(p => p.Key).Order(StringComparer.Ordinal)];

    // ---- StoredError.Of ----------------------------------------------------------------------------------------------------

    [Fact]
    public void StoredError_Of_keeps_code_field_rule_args_and_the_suggested_commands_name()
    {
        var stored = StoredError.Of(Named);

        Assert.Equal(("toy.feed-unavailable", "steps[0].arguments.source", "source-available", "toy.open-account"), (stored.Code, stored.Field, stored.Rule, stored.SuggestedCommand));
        Assert.NotNull(stored.Args);
        Assert.Equal(["alpha", "zeta"], stored.Args.Keys.ToArray());
        Assert.Equal(["ECB", "2026-11-10"], stored.Args.Values.ToArray());
    }

    [Fact]
    public void StoredError_Of_drops_the_message_and_the_suggestions_reason()
    {
        var json = KernelJson.Serialize(StoredError.Of(Named));

        Assert.DoesNotContain(Person, json, StringComparison.Ordinal);
        Assert.DoesNotContain("503", json, StringComparison.Ordinal);
        Assert.Equal(["args", "code", "field", "rule", "suggestedCommand"], Members(JsonOf(StoredError.Of(Named))));
    }

    [Fact]
    public void StoredError_Of_an_error_without_suggestion_or_args_has_neither()
    {
        var stored = StoredError.Of(Bare);

        Assert.Equal(new StoredError("toy.nothing", null, null, null, null), stored);
        Assert.Null(stored.SuggestedCommand);
        Assert.True(stored.Args is null or { Count: 0 }, "An error without args stores none.");
    }

    [Fact]
    public void StoredError_Of_sorts_the_args_ordinally()
    {
        var error = new TypedError("toy.sorted", "Sorted.", args: new Dictionary<string, string> { ["b"] = "2", ["B"] = "1", ["a"] = "3" });

        Assert.Equal(["B", "a", "b"], StoredError.Of(error).Args!.Keys.ToArray());
    }

    // ---- ScheduleRunError ------------------------------------------------------------------------------------------------

    [Fact]
    public void ScheduleRunError_Of_fills_the_first_five_members_and_leaves_message_and_suggestion_null()
    {
        var error = ScheduleRunError.Of(Named);

        Assert.Equal(("toy.feed-unavailable", "steps[0].arguments.source", "source-available", "toy.open-account"), (error.Code, error.Field, error.Rule, error.SuggestedCommand));
        Assert.Equal(new Dictionary<string, string> { ["alpha"] = "ECB", ["zeta"] = "2026-11-10" }, error.Args);
        Assert.Null(error.Message);
        Assert.Null(error.Suggestion);
    }

    [Fact]
    public void The_stored_error_of_a_new_run_error_equals_StoredError_Of_the_typed_error()
    {
        Assert.Equal(StoredError.Of(Named), ScheduleRunError.Of(Named).Stored);
        Assert.Equal(StoredError.Of(Bare), ScheduleRunError.Of(Bare).Stored);
    }

    [Fact]
    public void The_stored_error_of_an_old_run_error_takes_the_old_suggestions_command_and_drops_the_message()
    {
        // [SCENARIO] Decision 2: an error with a message or a suggestion is an old one; its stored error is the code, field,
        // rule, args and suggestedCommand, or the old suggestion.command.
        var old = new ScheduleRunError("customer.blocked", "customerId", "customer-not-blocked", null, null, $"Customer {Person} is blocked: no new invoices.", new SuggestedCommand("customer.update", "Unblock the customer if new invoices are allowed again."));

        Assert.Equal(new StoredError("customer.blocked", "customerId", "customer-not-blocked", null, "customer.update"), old.Stored);
        Assert.DoesNotContain(Person, KernelJson.Serialize(old.Stored), StringComparison.Ordinal);
    }

    [Fact]
    public void A_suggested_command_member_wins_over_an_old_suggestion()
    {
        var both = new ScheduleRunError("toy.x", SuggestedCommand: "toy.first", Suggestion: new SuggestedCommand("toy.second", "Why."));

        Assert.Equal("toy.first", both.Stored.SuggestedCommand);
    }

    // ---- Content equality (decision 1) --------------------------------------------------------------------------------------

    [Fact]
    public void Stored_errors_are_equal_by_content_with_args_compared_by_content()
    {
        var a = new StoredError("toy.x", "f", "r", new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" }, "toy.next");
        var b = new StoredError("toy.x", "f", "r", new SortedDictionary<string, string>(StringComparer.Ordinal) { ["b"] = "2", ["a"] = "1" }, "toy.next");
        var otherArg = new StoredError("toy.x", "f", "r", new Dictionary<string, string> { ["a"] = "1", ["b"] = "3" }, "toy.next");
        var otherCommand = b with { SuggestedCommand = "toy.other" };

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, otherArg);
        Assert.NotEqual(a, otherCommand);
        Assert.NotEqual(a, a with { Field = null });
    }

    [Fact]
    public void Run_errors_are_equal_by_content_with_args_compared_by_content_and_every_member_counts()
    {
        var a = new ScheduleRunError("toy.x", "f", "r", new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" }, "toy.next");
        var b = new ScheduleRunError("toy.x", "f", "r", new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" }, "toy.next");

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, b with { Args = new Dictionary<string, string> { ["a"] = "1" } });
        Assert.NotEqual(a, b with { Message = "A message." });
        Assert.NotEqual(a, b with { Suggestion = new SuggestedCommand("toy.next", "Why.") });
        Assert.Equal(ScheduleRunError.Of(Named), ScheduleRunError.Of(Named));
    }

    [Fact]
    public void A_run_error_without_args_equals_one_with_an_empty_args_map()
    {
        // Args null and empty name no value either way (TypedError normalizes an empty map to null).
        Assert.Equal(new ScheduleRunError("toy.x"), new ScheduleRunError("toy.x", Args: new Dictionary<string, string>()));
    }

    // ---- JSON (decision 2, §8.2) --------------------------------------------------------------------------------------------

    [Fact]
    public void A_new_run_error_is_written_without_message_and_suggestion_members()
    {
        var json = JsonOf(ScheduleRunError.Of(Named));

        Assert.Equal(["args", "code", "field", "rule", "suggestedCommand"], Members(json));
        Assert.Equal("toy.open-account", (string?)json["suggestedCommand"]);
        Assert.DoesNotContain(Person, json.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_error_stored_before_741_reads_into_the_one_type_with_its_message_and_suggestion()
    {
        // [SCENARIO] Decision 2: the old shape is a whole TypedError as the kernel wrote it (code, message, field, rule,
        // suggestion, args). It reads unchanged; nothing is rewritten.
        var oldJson = KernelJson.Serialize(Named);

        var read = JsonSerializer.Deserialize<ScheduleRunError>(oldJson, KernelJson.Options)!;

        Assert.Equal(Named.Message, read.Message);
        Assert.Equal(Named.Suggestion, read.Suggestion);
        Assert.Equal((Named.Code, Named.Field, Named.Rule, (string?)null), (read.Code, read.Field, read.Rule, read.SuggestedCommand));
        Assert.Equal(StoredError.Of(Named), read.Stored);
    }

    [Fact]
    public void A_run_error_round_trips_through_the_kernels_json()
    {
        var fresh = ScheduleRunError.Of(Named);
        var old = new ScheduleRunError(Bare.Code, Message: Bare.Message, Suggestion: new SuggestedCommand("toy.next", "Why."));

        Assert.Equal(fresh, JsonSerializer.Deserialize<ScheduleRunError>(KernelJson.Serialize(fresh), KernelJson.Options));
        Assert.Equal(old, JsonSerializer.Deserialize<ScheduleRunError>(KernelJson.Serialize(old), KernelJson.Options));
    }

    [Fact]
    public void A_run_recorded_event_leaves_out_the_schedule_version_while_null()
    {
        var at = new DateTimeOffset(2026, 11, 10, 16, 0, 0, TimeSpan.Zero);
        var without = JsonOf(new ScheduleRunRecorded("ecb-rates", at, ScheduleRunOutcome.Missed, null, []));
        var with = JsonOf(new ScheduleRunRecorded("ecb-rates", at, ScheduleRunOutcome.Missed, null, [], ScheduleVersion: 3));

        Assert.False(without.ContainsKey("scheduleVersion"), "A null schedule version is left out of the JSON: " + without.ToJsonString());
        Assert.Equal(3L, (long?)with["scheduleVersion"]);
    }

    [Fact]
    public void A_run_recorded_event_stored_before_740_and_741_reads_unchanged()
    {
        // The old event: errors as whole TypedErrors, no scheduleVersion member.
        var at = new DateTimeOffset(2026, 11, 11, 4, 0, 0, TimeSpan.Zero);
        var errors = JsonNode.Parse(KernelJson.Serialize(new[] { Named }))!;
        var old = new JsonObject
        {
            ["code"] = "bill-ct-m",
            ["occurrence"] = JsonValue.Create(at),
            ["outcome"] = "refused",
            ["planId"] = Guid.NewGuid(),
            ["errors"] = errors,
            ["count"] = 1,
            ["through"] = null,
        };

        var read = JsonSerializer.Deserialize<ScheduleRunRecorded>(old.ToJsonString(), KernelJson.Options)!;

        Assert.Null(read.ScheduleVersion);
        var error = Assert.Single(read.Errors);
        Assert.Equal((Named.Message, Named.Suggestion), (error.Message, error.Suggestion));
        Assert.Equal(StoredError.Of(Named), error.Stored);
    }

    [Fact]
    public void The_new_error_code_is_stable() =>
        Assert.Equal("schedule.error-not-stored-as-code", ScheduleErrorCodes.ErrorNotStoredAsCode);

    [Fact]
    public void The_open_refusals_index_name_is_stable() =>
        Assert.Equal("schedule.open-refusals", ScheduleReadNames.OpenRefusals);
}
