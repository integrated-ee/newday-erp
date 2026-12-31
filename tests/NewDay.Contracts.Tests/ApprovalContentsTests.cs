using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/approval-review-card.md, increment A1, the errata RVA4, RVA8 and RVA10 (#116), written with the implementation: what
/// of a request is still told when its command is withheld, and what its reader never gets. A person reads over REST, their agent over
/// MCP. No Docker.
/// </summary>
public sealed class ApprovalContentsTests
{
    private const string RawEmailId = "<m-1@tarnija.example>";

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 8, 12, 0, TimeSpan.Zero);

    private static readonly Actor Agent = new("agent-7", ActorKind.Agent);

    private static readonly Actor Mari = new("mari", ActorKind.Person);

    private static readonly Actor Peeter = new("peeter", ActorKind.Person);

    private static readonly string EmailId = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(RawEmailId)));

    private static readonly Provenance Given = new(
        "SECRET-REASON", [new SourceReference("email", RawEmailId, Label: "SECRET-LABEL"), new SourceReference("file", "file-1", "sha256:aa", "SECRET.pdf")]);

    /// <summary>Lets nobody here read what a command about access contains, as the read policy of a host does without the right to it.</summary>
    private sealed class AccessIsGuarded : IReadAccessPolicy
    {
        public TypedError? CheckRead(Caller caller) => null;

        public TypedError? CheckContents(Caller caller, StreamId record, IReadOnlyCollection<object> states) =>
            states.Any(s => CarriedCommands.Of(s)!.Contains("identity.toy-invite")) ? new TypedError("test.not-readable", "Not for this reader.") : null;
    }

    private static async Task<(ReadHost Host, InMemoryKernel Kernel)> StartAsync()
    {
        IModule[] modules = [new ToyModule(), new PolicyModule(), new LettersModule()];
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), new ScheduleQueueWorld.ManualTime(Now));
        return (await ReadHost.StartAsync(kernel, modules, CallerOf(Peeter), new AccessIsGuarded()), kernel);
    }

    private static Caller CallerOf(Actor actor, Actor? onBehalfOf = null) =>
        new(new CommandContext(FakeCallerContext.Tenant, FakeCallerContext.Company, actor, OnBehalfOf: onBehalfOf), FakeCallerContext.Scopes("approval.decide"), onBehalfOf?.Id);

    private static ProposedStep Stored(Command command) =>
        new(ContractNameAttribute.Of(command.GetType())!, JsonSerializer.SerializeToElement(command, command.GetType(), KernelJson.Options));

    /// <summary>A request that the agent made for Mari, as the kernel stores it.</summary>
    private static Guid GivenRequest(InMemoryKernel kernel, ProposedStep[] steps, ProposedStep[]? followUps = null, PolicyFollowUp? cause = null, RejectionReason? rejected = null, string? note = null, Provenance? given = null)
    {
        var id = Guid.NewGuid();
        var asked = new ApprovalRequested(
            id, Guid.NewGuid(), steps, Agent, Mari, Guid.NewGuid(), given ?? Given,
            new PolicyDecision(AutonomyLevel.ApprovalRequired, "agent-letters", 3, true, id, null) { FollowUp = cause },
            ["SECRET-SCOPE"], null, followUps ?? [], [new PolicyFactsEntry(Guid.NewGuid(), "letters.record", "letters.facts", JsonElement.Parse("""{"code":"SECRET-FACT"}"""))]);
        kernel.Seed(Approvals.Stream(FakeCallerContext.Company, id), rejected is { } why ? [asked, new ApprovalRejected(id, Peeter, why, note)] : [asked]);
        return id;
    }

    private static Task<JsonObject> ToPersonAsync(ReadHost host, Guid approval)
    {
        host.Reader = CallerOf(Peeter);
        return host.GetAsync("/approvals/" + approval.ToString("D"));
    }

    private static Task<JsonObject> ToAgentAsync(ReadHost host, Guid approval)
    {
        host.Reader = CallerOf(Agent, Mari);
        return host.CallAsync("get_approval", new JsonObject { ["approvalId"] = approval.ToString("D") });
    }

    [Fact]
    public async Task RV2_the_whole_answer_an_agent_gets()
    {
        // [SCENARIO] RV2, RV5, RVA2, RVA4, RVA8 and RVA10: this and nothing else. The first command holds texts from outside, the second
        // is about access, and the third was stored by a version of its command that had other members.
        var (host, kernel) = await StartAsync();
        await using var running = host;
        var letter = new RecordLetter(Guid.NewGuid(), "L-1", "SECRET-TEXT", [new LetterLine(2, "SECRET-LINE")]);
        var old = Guid.NewGuid();
        var deposit = new Deposit(Guid.NewGuid(), "A-1", 25.00m);
        var id = GivenRequest(
            kernel,
            [
                Stored(letter),
                Stored(new ToyInvite(Guid.NewGuid(), "SECRET@example.com")),
                new ProposedStep("letters.record", JsonElement.Parse($$"""{"commandId":"{{old}}","letterNo":"L-0","body":"SECRET-BODY"}""")),
            ],
            [Stored(deposit)],
            new PolicyFollowUp("toy.deposit", deposit.CommandId, "letters.record"));

        var answer = await ToAgentAsync(host, id);

        var expected = $$"""
            {
              "id": "{{id}}",
              "status": "pending",
              "labels": { "en": "Record letter + 2 more", "et": "Salvesta kiri + veel 2" },
              "openedAt": null,
              "requestedBy": { "kind": "agent", "id": "agent-7" },
              "onBehalfOf": { "kind": "person", "id": "mari" },
              "own": true,
              "ownMayApprove": false,
              "steps": [
                {
                  "command": "letters.record",
                  "commandId": "{{letter.CommandId}}",
                  "labels": { "en": "Record letter", "et": "Salvesta kiri" },
                  "partnerModule": null,
                  "input": { "commandId": "{{letter.CommandId}}", "letterNo": "L-1", "text": null, "lines": [{ "pages": 2, "description": null }] },
                  "withheld": false,
                  "withheldReason": null,
                  "redacted": ["lines[].description", "text"]
                },
                {
                  "command": "identity.toy-invite",
                  "commandId": null,
                  "labels": { "en": "Toy invite", "et": "Mängukutse" },
                  "partnerModule": null,
                  "input": null,
                  "withheld": true,
                  "withheldReason": "not-permitted",
                  "redacted": null
                },
                {
                  "command": "letters.record",
                  "commandId": "{{old}}",
                  "labels": { "en": "Record letter", "et": "Salvesta kiri" },
                  "partnerModule": null,
                  "input": null,
                  "withheld": true,
                  "withheldReason": "outside-text-unknown",
                  "redacted": null
                }
              ],
              "followUps": [
                {
                  "command": "toy.deposit",
                  "labels": { "en": "Deposit", "et": "Sissemakse" },
                  "partnerModule": null,
                  "input": { "commandId": "{{deposit.CommandId}}", "accountNo": "A-1", "amount": 25.00, "note": null },
                  "withheld": false,
                  "withheldReason": null,
                  "redacted": null
                }
              ],
              "policy": {
                "rule": "agent-letters",
                "policyVersion": 3,
                "consequenceClass": true,
                "followUp": { "command": "toy.deposit", "commandId": "{{deposit.CommandId}}", "followUpOf": "letters.record" }
              },
              "reason": null,
              "sources": [
                { "kind": "email", "id": "{{EmailId}}", "label": null },
                { "kind": "file", "id": "file-1", "label": null }
              ],
              "vouched": false,
              "decidedBy": null,
              "rejectionReason": null,
              "note": null,
              "redacted": ["reason", "sources[].label"]
            }
            """;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), answer), $"\nexpected {JsonNode.Parse(expected)!.ToJsonString()}\nactual   {answer.ToJsonString()}");
    }

    [Fact]
    public async Task RVA10_the_raw_id_of_an_email_is_shown_as_its_hash_to_a_person_too()
    {
        // [SCENARIO] RVA10 (agent-redaction decision 8): recorded before such ids were hashed. Any other id, and the labels, as stored.
        var (host, kernel) = await StartAsync();
        await using var running = host;
        var id = GivenRequest(kernel, [Stored(new Deposit(Guid.NewGuid(), "A-1", 1m))]);

        var body = await ToPersonAsync(host, id);

        Assert.Equal(
            [("email", EmailId, "SECRET-LABEL"), ("file", "file-1", "SECRET.pdf")],
            Arr(body["sources"]).Select(Obj).Select(s => (Str(s["kind"]), Str(s["id"]), Str(s["label"]))));
        Assert.DoesNotContain("tarnija", body.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RVA10_the_history_of_a_request_shows_the_same_ids_over_rest_and_mcp(bool freeText)
    {
        // [SCENARIO] RVA10 in the history (#977): in the states and in the changed fields, of every change, with and without free text.
        // An id that is hashed already stays as it is.
        var hashed = "sha256:" + new string('b', 64);
        var (host, kernel) = await StartAsync();
        await using var running = host;
        var id = GivenRequest(kernel, [Stored(new Deposit(Guid.NewGuid(), "A-1", 1m))], rejected: RejectionReason.Suspicious, given: new Provenance(Given.Reason, [.. Given.Sources, new SourceReference("email", hashed)]));
        var record = Approvals.Stream(FakeCallerContext.Company, id);

        host.Reader = CallerOf(Peeter);
        var toPerson = await host.GetAsync($"/history/{record.Category}/{Uri.EscapeDataString(record.Key!)}?includeFreeText={(freeText ? "true" : "false")}");
        host.Reader = CallerOf(Agent, Mari);
        var toAgent = await host.CallAsync("get_history", new JsonObject { ["category"] = record.Category, ["key"] = record.Key });

        Assert.All(new[] { toPerson, toAgent }, history =>
        {
            Assert.DoesNotContain("tarnija", history.ToJsonString(), StringComparison.Ordinal);
            Assert.All(Arr(history["changes"]).Select(c => Obj(Obj(c)["after"])), after =>
                Assert.Equal([EmailId, "file-1", hashed], Arr(Obj(after["provenance"])["sources"]).Select(s => Str(Obj(s)["id"]))));
        });
        Assert.Contains(EmailId, Obj(Arr(toPerson["changes"])[0])["fields"]!.ToJsonString(), StringComparison.Ordinal); // an agent's fields hold no sources
        Assert.Equal(freeText, toPerson.ToJsonString().Contains("SECRET-LABEL", StringComparison.Ordinal));
        Assert.DoesNotContain("SECRET-LABEL", toAgent.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RVA4_every_person_sees_the_reason_the_sources_and_the_note_of_a_request_whose_command_is_withheld()
    {
        // [SCENARIO] RVA4: as the activity log shows them (PV71). The agent gets of it what it gets of any other request.
        var (host, kernel) = await StartAsync();
        await using var running = host;
        var guarded = GivenRequest(kernel, [Stored(new ToyInvite(Guid.NewGuid(), "kati@example.com"))], rejected: RejectionReason.Suspicious, note: "Ask HR first");
        var ordinary = GivenRequest(kernel, [Stored(new Deposit(Guid.NewGuid(), "A-1", 1m))], rejected: RejectionReason.Suspicious, note: "Ask HR first");

        var toPerson = await ToPersonAsync(host, guarded);
        var toAgent = await ToAgentAsync(host, guarded);
        var ordinaryToAgent = await ToAgentAsync(host, ordinary);

        Assert.All(new[] { toPerson, toAgent }, body =>
        {
            var step = Obj(Assert.Single(Arr(body["steps"])));
            Assert.Equal("not-permitted", Str(step["withheldReason"]));
            Assert.True(step.ContainsKey("commandId") && step["commandId"] is null && step["input"] is null, step.ToJsonString());
            Assert.DoesNotContain("kati@", body.ToJsonString(), StringComparison.Ordinal);
        });
        Assert.Equal(("SECRET-REASON", "suspicious", "Ask HR first"), (Str(toPerson["reason"]), Str(toPerson["rejectionReason"]), Str(toPerson["note"])));
        Assert.Equal(["SECRET-LABEL", "SECRET.pdf"], Arr(toPerson["sources"]).Select(s => Str(Obj(s)["label"])));

        Assert.All(new[] { "reason", "sources", "rejectionReason", "note", "decidedBy", "policy", "redacted" }, member =>
            Assert.True(JsonNode.DeepEquals(ordinaryToAgent[member], toAgent[member]), $"{member}: {ordinaryToAgent[member]?.ToJsonString()} / {toAgent[member]?.ToJsonString()}"));
        Assert.True(toAgent["reason"] is null && Str(toAgent["note"]) == "Ask HR first", toAgent.ToJsonString());
        Assert.DoesNotContain("SECRET", toAgent.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"commandId":"00000000-0000-4000-8000-000000000116","letterNo":"L-1","body":"FROM-OUTSIDE","lines":[]}""", true)]
    [InlineData("""{"commandId":"00000000-0000-4000-8000-000000000116","letterNo":"L-1","text":null,"lines":"FROM-OUTSIDE"}""", true)]
    [InlineData("""{"commandId":"00000000-0000-4000-8000-000000000116","letterNo":"FROM-OUTSIDE"}""", true)]
    [InlineData("""{"commandId":"FROM-OUTSIDE","letterNo":"L-1","text":null,"lines":[]}""", false)]
    [InlineData("""{"letterNo":"FROM-OUTSIDE","text":null,"lines":[]}""", false)]
    public async Task RVA8_an_input_that_its_command_does_not_describe_is_withheld_from_an_agent_and_shown_to_a_person(string input, bool hasId)
    {
        // [SCENARIO] RVA8: as for a command nobody knows, in the request and in its history (agent-redaction decision 6).
        var (host, kernel) = await StartAsync();
        await using var running = host;
        var step = new ProposedStep("letters.record", JsonElement.Parse(input));
        var id = GivenRequest(kernel, [step], [step]);
        var record = Approvals.Stream(FakeCallerContext.Company, id);

        var toPerson = await ToPersonAsync(host, id);
        var toAgent = await ToAgentAsync(host, id);
        var history = await host.CallAsync("get_history", new JsonObject { ["category"] = record.Category, ["key"] = record.Key });

        foreach (var list in new[] { "steps", "followUps" })
        {
            var shown = Obj(Assert.Single(Arr(toPerson[list])));
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(input), shown["input"]) && !Bool(shown["withheld"]), shown.ToJsonString());
            var hidden = Obj(Assert.Single(Arr(toAgent[list])));
            Assert.True(hidden.ContainsKey("input") && hidden["input"] is null && hidden["redacted"] is null && Bool(hidden["withheld"]), hidden.ToJsonString());
            Assert.Equal("outside-text-unknown", Str(hidden["withheldReason"]));
        }

        Assert.All(new[] { toPerson, toAgent }, b => Assert.Equal(hasId ? "00000000-0000-4000-8000-000000000116" : null, (string?)Obj(Arr(b["steps"])[0])["commandId"]));
        var change = Obj(Assert.Single(Arr(history["changes"])));
        Assert.All(new[] { "steps", "followUps" }, list =>
        {
            Assert.Null(Obj(Assert.Single(Arr(Obj(change["after"])[list])))["input"]);
            Assert.Contains(list + "[].input", Strings(change["redacted"]));
        });
        Assert.DoesNotContain("FROM-OUTSIDE", toAgent.ToJsonString() + history.ToJsonString(), StringComparison.Ordinal);
    }
}
