using CsCheck;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Issue #201 (kernel hardening), orchestrator decision 3, on both kernels: PostgreSQL <c>text</c> and <c>jsonb</c>
/// cannot hold U+0000, so a provenance with a NUL in its reason or in a source's id, content hash or label must never
/// reach a commit: building it throws first. Today it builds, passes every check and the PostgreSQL commit fails with a
/// raw database error. The control: provenance text that is unusual but legal (emoji, U+FFFD, tabs and line breaks,
/// other control characters, bidirectional and zero-width characters, a literal <c>\u0000</c>) commits and reads back
/// exactly as given through the audit record and the activity log.
/// </summary>
public abstract class ProvenanceTextScenarios(IKernelFactory factory, PolicyClock clock)
{
    private static readonly Actor Ann = new("ann", ActorKind.Person);

    private static CommandContext PersonCtx => NewDay.Kernel.Testing.TestContexts.WithoutReason() with { Actor = Ann };

    private static CommandContext SystemCtx => NewDay.Kernel.Testing.TestContexts.WithoutReason() with { Actor = new Actor("system", ActorKind.System) };

    private static Guid Id() => Guid.NewGuid();

    private async Task<IKernelUnderTest> ToyAsync()
    {
        clock.Now = PolicyKit.At;
        var kernel = await factory.StartAsync(new ToyModule());
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A1", "Account A1"));
        return kernel;
    }

    /// <summary>The provenance of each NUL case and the parameter its refusal must name.</summary>
    private static (Func<Provenance> Build, string Parameter) NulCase(string name)
    {
        var plain = new SourceReference("file", "blob-1", "sha256:abcd", "invoice.pdf");
        return name switch
        {
            "reason" => (() => new Provenance("Paid\0twice"), "reason"),
            "reason-only" => (() => new Provenance("\0"), "reason"),
            "reason-trailing" => (() => new Provenance("  Paid twice\0  "), "reason"),
            "id" => (() => new Provenance("Upload", [new SourceReference("file", "blob\0-1")]), "Id"),
            "content-hash" => (() => new Provenance("Upload", [new SourceReference("file", "blob-1", "sha256:ab\0cd")]), "ContentHash"),
            "label" => (() => new Provenance("Upload", [new SourceReference("file", "blob-1", "sha256:abcd", "invoice\0.pdf")]), "Label"),
            "with-id" => (() => new Provenance("Upload", [plain with { Id = "blob\0-2" }]), "Id"),
            "with-content-hash" => (() => new Provenance("Upload", [plain with { ContentHash = "sha256:\0" }]), "ContentHash"),
            "with-label" => (() => new Provenance("Upload", [plain with { Label = "evil\0.pdf" }]), "Label"),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
    }

    [Theory]
    [InlineData("reason")]
    [InlineData("reason-only")]
    [InlineData("reason-trailing")]
    [InlineData("id")]
    [InlineData("content-hash")]
    [InlineData("label")]
    [InlineData("with-id")]
    [InlineData("with-content-hash")]
    [InlineData("with-label")]
    public async Task A_provenance_with_NUL_never_reaches_the_commit_because_building_it_throws_first(string name)
    {
        // [SCENARIO] #201 decision 3. When building does not throw (today), the test runs the command with that
        // provenance and fails with what the kernel then did, so the report shows the raw database error.
        await using var kernel = await ToyAsync();
        var before = await Canon.StateAsync(kernel);
        var deposit = new Deposit(Id(), "A1", 5.00m);
        var (build, parameter) = NulCase(name);

        Provenance? built = null;
        var thrown = Record.Exception(() => built = build());

        if (thrown is null)
        {
            string outcome;
            try
            {
                var result = await kernel.ExecuteAsync(PersonCtx with { Provenance = built }, deposit);
                outcome = result.Committed ? "it committed" : "it was refused: " + Canon.Json(result.Errors);
            }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException)
            {
                outcome = $"the commit threw {e.GetType().FullName}: {e.Message}";
            }

            Assert.Fail($"A provenance with NUL ({name}) was built; executing a command with it: {outcome}.");
        }

        var refusal = Assert.IsAssignableFrom<ArgumentException>(thrown);
        Assert.Equal(parameter, refusal.ParamName);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [deposit.CommandId], Ct));
    }

    public static TheoryData<string> UnusualButLegalTexts => new()
    {
        "Paid \U0001F9FE twice \U0001F44D\U0001F3FD",
        "Replacement \uFFFD kept",
        "Col1\tCol2\r\nLine two\nLine three",
        "Bell \u0007, escape \u001b[31m, unit separator \u001f, DEL \u007f, C1 \u0085 and \u009f",
        "Õunad, šokolaad, 東京, مرحبا, é",
        "zero\u200Bwidth\uFEFF and bidi \u202E kept at the kernel",
        "Quote \" backslash \\ and the six characters \\u0000 literally",
        "Highest \U0010FFFF and \U0001F600",
    };

    [Theory]
    [MemberData(nameof(UnusualButLegalTexts))]
    public async Task Unusual_but_legal_provenance_text_commits_and_reads_back_identically(string text)
    {
        // [SCENARIO] #201 decision 3, control: only U+0000 is out. The same text in the reason and in each source member,
        // read back through the audit record (PV60) and the activity log's entry.
        await using var kernel = await ToyAsync();
        var file = new SourceReference("file", "blob " + text, "sha256:" + text, text + ".pdf");
        var entryRef = new SourceReference("bank-entry", "E1 " + text, Label: text);
        var provenance = new Provenance("Reason: " + text, [file, entryRef]);
        var deposit = new Deposit(Id(), "A1", 5.00m);

        var result = await kernel.ExecuteAsync(PersonCtx with { Provenance = provenance }, deposit);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal("Reason: " + text, provenance.Reason);
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [deposit.CommandId], Ct));
        AssertSame(provenance, audit.Provenance);
        var page = await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, new ActivityQuery(), 50, null, Ct);
        var entry = Assert.Single(page.Entries, e => e.Audit.CommandId == deposit.CommandId);
        AssertSame(provenance, entry.Audit.Provenance);
    }

    [Fact]
    public async Task Property_any_provenance_text_without_NUL_commits_and_reads_back_identically()
    {
        // [PROPERTY] #201 control: random legal text in every member, vouched by the system (PV60), round-trips to the
        // character through the audit record. One kernel, a new command per sample.
        await using var kernel = await ToyAsync();
        string[] pieces =
        [
            "a", "Z", "7", " ", "\t", "\n", "\r\n", "\u0001", "\u0007", "\u001b", "\u001f", "\u007f", "\u0085", "\u009f",
            "\uFFFD", "\U0001F9FE", "\U0001F44D\U0001F3FD", "é", "\u200B", "\uFEFF", "\u202E", " ", "õäöü", "東京",
            "\\u0000", "\"", "\\", "{}", "'",
        ];
        var text = Gen.OneOf(pieces).Array[0, 10].Select(string.Concat);

        await Gen.Select(text, text, text, text, (reason, id, hash, label) => (reason, id, hash, label)).SampleAsync(
            async c =>
            {
                var provenance = new Provenance("Reason " + c.reason, [new SourceReference("file", "id-" + c.id, c.hash, c.label)]) { Vouched = true };
                var deposit = new Deposit(Id(), "A1", 1.00m);

                var result = await kernel.ExecuteAsync(SystemCtx with { Provenance = provenance }, deposit);

                Assert.True(result.Committed, Canon.Json(result.Errors));
                var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [deposit.CommandId], Ct));
                AssertSame(provenance, audit.Provenance);
            },
            iter: 25,
            threads: 1);
    }

    private static void AssertSame(Provenance expected, Provenance actual)
    {
        Assert.Equal(expected.Reason, actual.Reason);
        Assert.Equal(expected.Vouched, actual.Vouched);
        Assert.Equal(
            expected.Sources.Select(s => (s.Kind, s.Id, s.ContentHash, s.Label)),
            actual.Sources.Select(s => (s.Kind, s.Id, s.ContentHash, s.Label)));
    }
}

public sealed class InMemoryProvenanceTextScenarios() : ProvenanceTextScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresProvenanceTextScenarios(PostgresServer server) : ProvenanceTextScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
