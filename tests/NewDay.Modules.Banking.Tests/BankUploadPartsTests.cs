using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Banking.Tests.BankPartsTestData;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// <c>POST /bank/statements</c> after the #787 erratum of docs/specs/slice-3/bank.md (decision 28, "The upload"), on the
/// real host with the in-memory kernel (<see cref="BankUploadHost"/>): a statement of more than 500 lines is checked
/// against committed state, split by <see cref="BankStatementParts.Split"/> and imported part after part, one plan each,
/// with one result per part; the upload goes on past a part that is already in the books and stops a statement at any
/// other refusal (B112, B115–B123, B125, B128). All tests of this class share the process's upload slots, so they stay
/// in one class (run one after another).
/// </summary>
public sealed class BankUploadPartsTests
{
    /// <summary>The internal seam between parts: records each part it is called for and runs <see cref="After"/>.</summary>
    private sealed class PartHook : IStatementUploadPartHook
    {
        private readonly List<string> _seen = [];

        public Func<StatementUploadResult, CancellationToken, ValueTask>? After { get; set; }

        public string[] Seen
        {
            get
            {
                lock (_seen)
                {
                    return [.. _seen];
                }
            }
        }

        public async ValueTask AfterPartAsync(StatementUploadResult part, CancellationToken cancellationToken)
        {
            lock (_seen)
            {
                _seen.Add(part.StatementId);
            }

            if (After is { } after)
            {
                await after(part, cancellationToken);
            }
        }
    }

    private static string[] Ids(IEnumerable<UploadResult> results) => [.. results.Select(r => r.StatementId!)];

    private static string[] PartIds(string statementId, int from, int to) => [.. Enumerable.Range(from, to - from + 1).Select(j => PartId(statementId, j))];

    private static void AssertCommitted(UploadResult result, BankStatementData part)
    {
        Assert.Equal((part.StatementId, LhvIban, Lhv, (bool?)true), (result.StatementId, result.Iban, result.BankAccount, result.Committed));
        Assert.Empty(result.Errors);
        Assert.NotNull(result.CommandId);
        Assert.Equal(BankStatementHash.Of(part), result.ContentHash);
        Assert.Null(result.Preview);
    }

    /// <summary>A part refused <c>bank-statement.duplicate</c> on <c>statementId</c> (by id, with the same content hash): listed, not committed.</summary>
    private static void AssertDuplicate(UploadResult result, BankStatementData part)
    {
        Assert.Equal((part.StatementId, Lhv, (bool?)false), (result.StatementId, result.BankAccount, result.Committed));
        Assert.Contains((BankErrors.StatementDuplicate, "statementId"), result.Codes);
        Assert.Equal(BankStatementHash.Of(part), result.ContentHash);
    }

    private static int Count(InMemoryKernel kernel) => kernel.Log.Count;

    // ---- B116 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B116_uploading_BIG_imports_its_ten_parts_one_plan_each_and_answers_one_result_per_part()
    {
        // [SCENARIO] B116
        await using var host = await BankUploadHost.StartAsync();
        var big = Big();
        var parts = ExpectedParts(big);
        var file = Camt(big);

        var response = await host.UploadAsync(file);

        Assert.Equal(FileHash(file), (string?)response["contentHash"]);
        Assert.NotEqual(true, (bool?)response["simulated"]);
        var results = UploadResult.All(response);
        Assert.Equal(PartIds(BigId, 1, 10), Ids(results));
        for (var j = 0; j < 10; j++)
        {
            AssertCommitted(results[j], parts[j]);
            var state = StatementOf(host.Kernel, parts[j].StatementId);
            Assert.NotNull(state);
            Assert.False(state!.Voided);
            Assert.Equal(
                (parts[j].FromDate, parts[j].ToDate, parts[j].OpeningBalance, parts[j].ClosingBalance, 500, BankStatementHash.Of(parts[j])),
                (state.Statement.FromDate, state.Statement.ToDate, state.Statement.OpeningBalance, state.Statement.ClosingBalance, state.Statement.LineCount, state.Statement.ContentHash));
        }

        // One import per part, each its own plan, run by the person with the file as its source (B99).
        Assert.Equal(10, results.Select(r => r.CommandId).Distinct().Count());
        var audits = results.Select(r => Assert.Single(host.Kernel.Audit, a => a.CommandId == r.CommandId)).ToArray();
        Assert.All(audits, a => Assert.Equal(("bank-statement.import", new Actor("test-user", ActorKind.Person)), (a.CommandName, a.Actor)));
        Assert.All(audits, a => Assert.Contains(a.Provenance.Sources, s => s.Kind == "file" && s.ContentHash == FileHash(file)));
        Assert.Equal(10, audits.Select(a => a.PlanId).Distinct().Count());
        Assert.Equal(PartIds(BigId, 1, 10), audits.Select(a => Assert.IsType<ImportBankStatement>(a.Command).StatementId));

        Assert.Equal(5000, EntriesImported(host.Kernel).Length);
        Assert.Equal(5000, EntriesImported(host.Kernel).Select(e => e.EntryId).Distinct().Count());
        Assert.Null(StatementOf(host.Kernel, BigId));
        await AssertStatementBalanceAsync(host.Kernel, Nov30, 1250.00m, "LHV-BIG-1~10");
    }

    [Fact]
    public async Task B116_a_statement_of_500_lines_still_has_one_result_under_its_own_id()
    {
        // "A statement within the cap has one result, as today."
        await using var host = await BankUploadHost.StartAsync();
        var small = Big("LHV-SMALL", 500);
        var file = Camt(small);

        var response = await host.UploadAsync(file);

        Assert.Equal(FileHash(file), (string?)response["contentHash"]);
        AssertCommitted(Assert.Single(UploadResult.All(response)), small);
        Assert.Null(StatementOf(host.Kernel, "LHV-SMALL~1"));
    }

    [Fact]
    public async Task B125_a_file_of_600_lines_uploads_in_two_parts()
    {
        // B125's last sentence: after the old proposal is rejected, the upload imports the 600-line file in two parts.
        await using var host = await BankUploadHost.StartAsync();
        var statement = Big("LHV-600", 600);
        var parts = ExpectedParts(statement);

        var results = UploadResult.All(await host.UploadAsync(Camt(statement)));

        Assert.Equal(["LHV-600~1", "LHV-600~2"], Ids(results));
        AssertCommitted(results[0], parts[0]);
        AssertCommitted(results[1], parts[1]);
        Assert.Equal((500, 100), (StatementOf(host.Kernel, "LHV-600~1")!.Statement.LineCount, StatementOf(host.Kernel, "LHV-600~2")!.Statement.LineCount));
    }

    // ---- B112 through the upload ---------------------------------------------------------------------------------------

    public static TheoryData<string> HelperRefusals => ["closing", "date", "amount"];

    [Theory]
    [MemberData(nameof(HelperRefusals))]
    public async Task B112_a_statement_the_helper_refuses_has_one_result_under_its_own_id_with_no_command_and_no_plan(string variant)
    {
        // [SCENARIO] B112 through the upload, and the same with ?simulate=true (both run before any simulation).
        var (statement, code, field) = variant switch
        {
            "closing" => (Big(closing: 1250.01m), BankErrors.StatementUnbalanced, "closingBalance"),
            "date" => (Big(change: (i, l) => i == 4500 ? l with { BookingDate = Dec1 } : l), BankErrors.StatementLineOutsidePeriod, "lines[4499].bookingDate"),
            _ => (Big(change: (i, l) => i == 3000 ? l with { Amount = 0.001m } : l), BankErrors.StatementAmountInvalid, "lines[2999].amount"),
        };
        await using var host = await BankUploadHost.StartAsync();
        var file = Camt(statement);
        var (log, audit) = (Count(host.Kernel), host.Kernel.Audit.Count);

        var response = await host.UploadAsync(file);
        var simulated = await host.UploadAsync(file, simulate: true);

        foreach (var answer in new[] { response, simulated })
        {
            Assert.Equal(FileHash(file), (string?)answer["contentHash"]);
            var result = Assert.Single(UploadResult.All(answer));
            Assert.Equal((BigId, LhvIban, Lhv, (Guid?)null, (bool?)false), (result.StatementId, result.Iban, result.BankAccount, result.CommandId, result.Committed));
            Assert.Contains((code, field), result.Codes);
            Assert.Equal(BankStatementHash.Of(statement), result.ContentHash);
            Assert.Null(result.Preview);
        }

        Assert.Equal((log, audit), (Count(host.Kernel), host.Kernel.Audit.Count));
        Assert.Empty(EntriesImported(host.Kernel));
    }

    // ---- B115 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B115_a_bank_reference_repeated_in_a_later_part_is_a_duplicate_of_the_earlier_parts_line()
    {
        // [SCENARIO] B115
        await using var host = await BankUploadHost.StartAsync();
        var big = Big(change: (i, l) => i == 4010 ? l with { BankReference = "R10" } : l);

        var results = UploadResult.All(await host.UploadAsync(Camt(big)));

        Assert.All(results, r => Assert.True(r.Committed, string.Join(", ", r.Codes)));
        Assert.Equal(10, results.Length);
        var line = Entry(host.Kernel, EntryId("LHV-BIG-1~9", 10));
        Assert.Equal(("R10", BankEntryStatus.Duplicate, (Guid?)EntryId("LHV-BIG-1~1", 10)), (line.Entry.BankReference, line.Status, line.Entry.DuplicateOf));
        Assert.Single(EntryStates(host.Kernel), e => e.Status == BankEntryStatus.Duplicate);
    }

    // ---- B117 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B117_a_refused_part_stops_the_statement_and_the_same_file_again_finishes_it()
    {
        // [SCENARIO] B117: the hook blocks LHV after part 2 commits.
        var hook = new PartHook();
        await using var host = await BankUploadHost.StartAsync(hook: hook);
        var big = Big();
        var parts = ExpectedParts(big);
        var file = Camt(big);
        var armed = true;
        hook.After = (part, _) =>
        {
            if (armed && part.StatementId == "LHV-BIG-1~2" && part.Committed)
            {
                armed = false;
                Given(host.Kernel, P, new UpdateBankAccount(Id(), Lhv, Blocked: true));
            }

            return ValueTask.CompletedTask;
        };

        var first = UploadResult.All(await host.UploadAsync(file));

        Assert.Equal(PartIds(BigId, 1, 3), Ids(first));
        AssertCommitted(first[0], parts[0]);
        AssertCommitted(first[1], parts[1]);
        Assert.Equal((false, Lhv), (first[2].Committed, first[2].BankAccount));
        Assert.Contains((BankErrors.AccountBlocked, "bankAccount"), first[2].Codes);
        Assert.Equal(PartIds(BigId, 1, 3), hook.Seen);
        Assert.All(PartIds(BigId, 3, 10), id => Assert.Null(StatementOf(host.Kernel, id)));
        Assert.Equal(1000, EntriesImported(host.Kernel).Length);

        Given(host.Kernel, P, new UpdateBankAccount(Id(), Lhv, Blocked: false));
        var again = UploadResult.All(await host.UploadAsync(file));

        Assert.Equal(PartIds(BigId, 1, 10), Ids(again));
        AssertDuplicate(again[0], parts[0]);
        AssertDuplicate(again[1], parts[1]);
        for (var j = 2; j < 10; j++)
        {
            AssertCommitted(again[j], parts[j]);
        }

        Assert.Equal(5000, EntriesImported(host.Kernel).Length);
        Assert.Equal(5000, EntriesImported(host.Kernel).Select(e => e.EntryId).Distinct().Count());
        Assert.DoesNotContain(EntryStates(host.Kernel), e => e.Status == BankEntryStatus.Duplicate);
        await AssertStatementBalanceAsync(host.Kernel, Nov30, 1250.00m, "LHV-BIG-1~10");
    }

    [Fact]
    public async Task B117_an_upload_aborted_after_part_2_answers_nothing_keeps_parts_1_and_2_and_the_same_file_again_finishes_it()
    {
        // [SCENARIO] B117: the test cancels the request's token from the hook; the route stops between parts.
        var hook = new PartHook();
        await using var host = await BankUploadHost.StartAsync(hook: hook);
        var big = Big();
        var parts = ExpectedParts(big);
        var file = Camt(big);
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        hook.After = (part, _) =>
        {
            if (part.StatementId == "LHV-BIG-1~2" && part.Committed)
            {
                abort.Cancel();
            }

            return ValueTask.CompletedTask;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            using var response = await host.PostAsync(file, cancellationToken: abort.Token);
        });
        await host.IdleAsync();

        Assert.Equal(PartIds(BigId, 1, 2), hook.Seen);
        Assert.NotNull(StatementOf(host.Kernel, "LHV-BIG-1~1"));
        Assert.NotNull(StatementOf(host.Kernel, "LHV-BIG-1~2"));
        Assert.All(PartIds(BigId, 3, 10), id => Assert.Null(StatementOf(host.Kernel, id)));
        Assert.Equal(1000, EntriesImported(host.Kernel).Length);

        hook.After = null;
        var again = UploadResult.All(await host.UploadAsync(file));

        Assert.Equal(PartIds(BigId, 1, 10), Ids(again));
        AssertDuplicate(again[0], parts[0]);
        AssertDuplicate(again[1], parts[1]);
        for (var j = 2; j < 10; j++)
        {
            AssertCommitted(again[j], parts[j]);
        }

        Assert.Equal(5000, EntriesImported(host.Kernel).Select(e => e.EntryId).Distinct().Count());
        Assert.Equal(5000, EntriesImported(host.Kernel).Length);
    }

    // ---- B118 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B118_the_same_file_again_lists_every_part_as_a_duplicate_and_its_content_under_another_id_as_duplicate_files()
    {
        // [SCENARIO] B118
        await using var host = await BankUploadHost.StartAsync();
        var big = Big();
        var parts = ExpectedParts(big);
        var file = Camt(big);
        var first = UploadResult.All(await host.UploadAsync(file));
        var log = Count(host.Kernel);

        var again = UploadResult.All(await host.UploadAsync(file));

        Assert.Equal(PartIds(BigId, 1, 10), Ids(again));
        for (var j = 0; j < 10; j++)
        {
            AssertDuplicate(again[j], parts[j]);
        }

        // Decision 20: a new upload draws new command ids.
        Assert.Empty(again.Select(r => r.CommandId).Where(id => id is not null).Intersect(first.Select(r => r.CommandId)));

        var copy = Big("LHV-BIG-2");
        var other = UploadResult.All(await host.UploadAsync(Camt(copy)));

        Assert.Equal(PartIds("LHV-BIG-2", 1, 10), Ids(other));
        for (var j = 1; j <= 10; j++)
        {
            var result = other[j - 1];
            Assert.Equal((Lhv, (bool?)false), (result.BankAccount, result.Committed));
            var error = result.Error(BankErrors.StatementDuplicateFile);
            Assert.Equal("statementId", (string?)error["field"]);
            Assert.True(Names((string?)error["message"], PartId(BigId, j)), $"Part {j} must name LHV-BIG-1~{j}: {error["message"]}");
            Assert.Equal(BankStatementHash.Of(parts[j - 1]), result.ContentHash);
        }

        Assert.Equal(log, Count(host.Kernel));
    }

    // ---- B119 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B119_an_overlapping_re_export_under_a_new_id_goes_on_past_its_first_part_and_imports_only_whats_new()
    {
        // [SCENARIO] B119
        await using var host = await BankUploadHost.StartAsync();
        var dec15 = new DateOnly(2026, 12, 15);
        var novLines = Enumerable.Range(1, 600).Select(i => BigLine(i, "N")).ToArray();
        var decLines = Enumerable.Range(601, 300).Select(i => new BankStatementLine(Dec1.AddDays((i - 601) % 15), 2.00m, null, $"D{i}")).ToArray();
        var nov = Data("LHV-NOV", Nov1, Nov30, 0m, novLines);
        var novDec = Data("LHV-NOVDEC", Nov1, dec15, 0m, [.. novLines, .. decLines]);
        Assert.Equal(["LHV-NOV~1", "LHV-NOV~2"], Ids(UploadResult.All(await host.UploadAsync(Camt(nov)))));
        var nov1 = StatementOf(host.Kernel, "LHV-NOV~1")!.Statement;

        var results = UploadResult.All(await host.UploadAsync(Camt(novDec)));

        Assert.Equal(["LHV-NOVDEC~1", "LHV-NOVDEC~2"], Ids(results));
        Assert.False(results[0].Committed);
        var duplicate = results[0].Error(BankErrors.StatementDuplicateFile);
        Assert.Equal("statementId", (string?)duplicate["field"]);
        Assert.True(Names((string?)duplicate["message"], "LHV-NOV~1"), (string?)duplicate["message"]);
        Assert.Equal(nov1.ContentHash, results[0].ContentHash);
        Assert.True(results[1].Committed, Json(results[1].Codes));

        var part2 = StatementOf(host.Kernel, "LHV-NOVDEC~2")!.Statement;
        Assert.Equal((nov1.ClosingBalance, 400, dec15), (part2.OpeningBalance, part2.LineCount, part2.ToDate));
        Assert.Null(StatementOf(host.Kernel, "LHV-NOVDEC~1"));
        for (var line = 1; line <= 100; line++)
        {
            var entry = Entry(host.Kernel, EntryId("LHV-NOVDEC~2", line));
            Assert.Equal((BankEntryStatus.Duplicate, (Guid?)EntryId("LHV-NOV~2", line)), (entry.Status, entry.Entry.DuplicateOf));
        }

        for (var line = 101; line <= 400; line++)
        {
            Assert.Equal(BankEntryStatus.Open, Entry(host.Kernel, EntryId("LHV-NOVDEC~2", line)).Status);
        }
    }

    // ---- B120 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B120_a_statement_imported_whole_before_the_cap_is_caught_by_the_pre_check_by_id_and_by_whole_hash()
    {
        // [SCENARIO] B120: LHV-OLD-1 (3,000 lines) seeded as the events its import wrote before the cap.
        var old = Big("LHV-OLD-1", 3000, prefix: "O");
        var command = Import(old);
        Assert.Equal(BankStatementHash.Of(command), BankStatementHash.Of(old));
        await using var host = await BankUploadHost.StartAsync(given: kernel =>
        {
            kernel.Seed(
                BankStreams.Statement(Company, Lhv, "LHV-OLD-1"),
                new BankStatementImported(Lhv, "LHV-OLD-1", LhvIban, Eur, Nov1, Nov30, 0m, old.ClosingBalance, 1500.00m, 750.00m, 3000, BankStatementHash.Of(command)));
            for (var i = 1; i <= 3000; i++)
            {
                var l = old.Lines[i - 1];
                kernel.Seed(BankStreams.Entry(Company, EntryId("LHV-OLD-1", i)), new BankEntryImported(EntryId("LHV-OLD-1", i), Lhv, "LHV-OLD-1", i, l.BookingDate, null, l.Amount, Eur, l.BankReference, null, null, null, null, null, null, null));
            }
        });
        var (log, audit) = (Count(host.Kernel), host.Kernel.Audit.Count);
        var same = Camt(old);
        var renamed = old with { StatementId = "LHV-OLD-2" };
        var copy = Camt(renamed);

        foreach (var simulate in new[] { false, true })
        {
            var byId = await host.UploadAsync(same, simulate);
            var byHash = await host.UploadAsync(copy, simulate);

            Assert.Equal(simulate, (bool?)byId["simulated"] == true);
            var oldResult = Assert.Single(UploadResult.All(byId));
            Assert.Equal(("LHV-OLD-1", Lhv, (Guid?)null, (bool?)false, BankStatementHash.Of(old)), (oldResult.StatementId, oldResult.BankAccount, oldResult.CommandId, oldResult.Committed, oldResult.ContentHash));
            var duplicate = oldResult.Error(BankErrors.StatementDuplicate);
            Assert.Equal(("statementId", "bank-statement.void"), ((string?)duplicate["field"], (string?)duplicate["suggestion"]?["command"]));
            Assert.Null(oldResult.Preview);

            var copyResult = Assert.Single(UploadResult.All(byHash));
            Assert.Equal(("LHV-OLD-2", Lhv, (Guid?)null, (bool?)false, BankStatementHash.Of(renamed)), (copyResult.StatementId, copyResult.BankAccount, copyResult.CommandId, copyResult.Committed, copyResult.ContentHash));
            var duplicateFile = copyResult.Error(BankErrors.StatementDuplicateFile);
            Assert.Equal(("statementId", "bank-statement.void"), ((string?)duplicateFile["field"], (string?)duplicateFile["suggestion"]?["command"]));
            Assert.True(Names((string?)duplicateFile["message"], "LHV-OLD-1"), (string?)duplicateFile["message"]);
            Assert.Null(copyResult.Preview);
        }

        // No part tried: nothing written, no command run.
        Assert.Equal((log, audit), (Count(host.Kernel), host.Kernel.Audit.Count));
        Assert.Null(StatementOf(host.Kernel, "LHV-OLD-1~1"));
        Assert.Null(StatementOf(host.Kernel, "LHV-OLD-2~1"));
    }

    // ---- B121 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B121_a_simulated_upload_of_BIG_previews_each_part_on_its_own_and_writes_nothing()
    {
        // [SCENARIO] B121
        await using var host = await BankUploadHost.StartAsync();
        var big = Big();
        var parts = ExpectedParts(big);
        var (log, audit, journal) = (Count(host.Kernel), host.Kernel.Audit.Count, host.Kernel.Journal.Count);

        var response = await host.UploadAsync(Camt(big), simulate: true);

        Assert.True((bool?)response["simulated"]);
        var results = UploadResult.All(response);
        Assert.Equal(PartIds(BigId, 1, 10), Ids(results));
        for (var j = 0; j < 10; j++)
        {
            var result = results[j];
            Assert.Equal((Lhv, (bool?)false), (result.BankAccount, result.Committed));
            Assert.Empty(result.Errors);
            Assert.Equal(BankStatementHash.Of(parts[j]), result.ContentHash);
            Assert.NotNull(result.Preview);
            Assert.Equal(500, result.Preview!["lines"]!.AsArray().Count);
            Assert.Equal((parts[j].OpeningBalance, parts[j].ClosingBalance), ((decimal)result.Preview["openingBalance"]!, (decimal)result.Preview["closingBalance"]!));
        }

        Assert.Equal((log, audit, journal), (Count(host.Kernel), host.Kernel.Audit.Count, host.Kernel.Journal.Count));
        Assert.All(parts, p => Assert.Null(StatementOf(host.Kernel, p.StatementId)));

        // With line 4,010's reference R10 (B115), each part is simulated against the committed state alone: part 9's line 10
        // is previewed as no duplicate (BW60a), while the real upload marks it duplicate.
        var r10 = UploadResult.All(await host.UploadAsync(Camt(Big(change: (i, l) => i == 4010 ? l with { BankReference = "R10" } : l)), simulate: true));
        var line = r10[8].Preview!["lines"]!.AsArray()[9]!.AsObject();
        Assert.Equal("R10", (string?)line["bankReference"]);
        Assert.Null(line["duplicateOf"]);
        Assert.Equal(log, Count(host.Kernel));
    }

    [Fact]
    public async Task B121_a_part_that_would_be_refused_does_not_stop_the_simulation_of_the_next()
    {
        // B116's upload, part 3 voided: a simulated upload lists all ten parts, parts 1, 2 and 4–10 refused as duplicates and
        // part 3 previewed.
        await using var host = await BankUploadHost.StartAsync();
        var big = Big();
        var file = Camt(big);
        await host.UploadAsync(file);
        Given(host.Kernel, P, new VoidBankStatement(Id(), Lhv, "LHV-BIG-1~3", "wrong file"));
        var log = Count(host.Kernel);

        var results = UploadResult.All(await host.UploadAsync(file, simulate: true));

        Assert.Equal(PartIds(BigId, 1, 10), Ids(results));
        Assert.All(results.Where(r => r.StatementId != "LHV-BIG-1~3"), r => Assert.Contains((BankErrors.StatementDuplicate, "statementId"), r.Codes));
        var third = Assert.Single(results, r => r.StatementId == "LHV-BIG-1~3");
        Assert.Empty(third.Errors);
        Assert.Equal(500, third.Preview!["lines"]!.AsArray().Count);
        Assert.Equal(log, Count(host.Kernel));
        Assert.True(StatementOf(host.Kernel, "LHV-BIG-1~3")!.Voided);
    }

    // ---- B122, B123 ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B122_after_part_3_is_voided_the_same_file_again_imports_part_3_and_the_balance_stays_part_10s()
    {
        // [SCENARIO] B122
        await using var host = await BankUploadHost.StartAsync();
        var big = Big();
        var parts = ExpectedParts(big);
        var file = Camt(big);
        await host.UploadAsync(file);

        var voided = Ok(host.Kernel, P, new VoidBankStatement(Id(), Lhv, "LHV-BIG-1~3", "wrong file"));
        Assert.Equal(500, All<BankEntryVoided>(voided).Length);
        var results = UploadResult.All(await host.UploadAsync(file));

        Assert.Equal(PartIds(BigId, 1, 10), Ids(results));
        for (var j = 0; j < 10; j++)
        {
            if (j == 2)
            {
                AssertCommitted(results[j], parts[j]);
            }
            else
            {
                AssertDuplicate(results[j], parts[j]);
            }
        }

        Assert.False(StatementOf(host.Kernel, "LHV-BIG-1~3")!.Voided);
        Assert.Equal(BankEntryStatus.Open, Entry(host.Kernel, EntryId("LHV-BIG-1~3", 250)).Status);
        await AssertStatementBalanceAsync(host.Kernel, Nov30, 1250.00m, "LHV-BIG-1~10");
    }

    [Fact]
    public async Task B123_the_record_of_part_3_reads_through_its_escaped_id_and_its_void_action_voids_part_3_only()
    {
        // [SCENARIO] B123
        await using var host = await BankUploadHost.StartAsync();
        await host.UploadAsync(Camt(Big()));

        var record = (await host.GetAsync("/records/bank-statement/LHV%3ALHV-BIG-1~3")).AsObject();

        Assert.Equal($"bank.statement/{Company.Value:D}:LHV:LHV-BIG-1~3", (string?)record["stream"]);
        var values = record["values"]!.AsObject();
        Assert.Equal(("LHV-BIG-1~3", 500, 250.00m, 375.00m), ((string?)values["statementId"], (int)values["lineCount"]!, (decimal)values["openingBalance"]!, (decimal)values["closingBalance"]!));

        var voided = await host.CommandAsync("bank-statement.void", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["bankAccount"] = Lhv,
            ["statementId"] = "LHV-BIG-1~3",
            ["reason"] = "wrong file",
        });

        Assert.True((bool?)voided["committed"] == true, voided.ToJsonString());
        Assert.True(StatementOf(host.Kernel, "LHV-BIG-1~3")!.Voided);
        Assert.All(PartIds(BigId, 1, 10).Where(id => id != "LHV-BIG-1~3"), id => Assert.False(StatementOf(host.Kernel, id)!.Voided));
        Assert.Equal(BankEntryStatus.Void, Entry(host.Kernel, EntryId("LHV-BIG-1~3", 1)).Status);
        Assert.Equal(BankEntryStatus.Open, Entry(host.Kernel, EntryId("LHV-BIG-1~4", 1)).Status);
    }

    // ---- B128 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B128_a_statement_re_issued_under_the_same_id_with_more_lines_stops_at_its_changed_part_until_that_part_is_voided()
    {
        // [SCENARIO] B128
        await using var host = await BankUploadHost.StartAsync();
        var dec31 = new DateOnly(2026, 12, 31);
        var first700 = Enumerable.Range(1, 700).Select(i => BigLine(i, "X")).ToArray();
        var next700 = Enumerable.Range(701, 700).Select(i => new BankStatementLine(Dec1.AddDays((i - 701) % 31), 1.00m, null, $"Y{i}")).ToArray();
        var x = Data("LHV-X", Nov1, Nov30, 0m, first700);
        var reissued = Data("LHV-X", Nov1, dec31, 0m, [.. first700, .. next700]);
        var oldParts = ExpectedParts(x);
        var newParts = ExpectedParts(reissued);
        Assert.Equal(["LHV-X~1", "LHV-X~2"], Ids(UploadResult.All(await host.UploadAsync(Camt(x)))));
        Assert.Equal(BankStatementHash.Of(oldParts[0]), BankStatementHash.Of(newParts[0]));
        Assert.NotEqual(BankStatementHash.Of(oldParts[1]), BankStatementHash.Of(newParts[1]));
        var log = Count(host.Kernel);
        var file = Camt(reissued);

        var stopped = UploadResult.All(await host.UploadAsync(file));

        Assert.Equal(["LHV-X~1", "LHV-X~2"], Ids(stopped));
        AssertDuplicate(stopped[0], newParts[0]);
        Assert.False(stopped[1].Committed);
        var changed = stopped[1].Error(BankErrors.StatementDuplicate);
        Assert.Equal(("statementId", "bank-statement.void"), ((string?)changed["field"], (string?)changed["suggestion"]?["command"]));
        Assert.Equal(BankStatementHash.Of(newParts[1]), stopped[1].ContentHash);
        Assert.Null(StatementOf(host.Kernel, "LHV-X~3"));
        Assert.Equal(log, Count(host.Kernel));

        Given(host.Kernel, P, new VoidBankStatement(Id(), Lhv, "LHV-X~2", "re-issued with more lines"));
        var finished = UploadResult.All(await host.UploadAsync(file));

        Assert.Equal(["LHV-X~1", "LHV-X~2", "LHV-X~3"], Ids(finished));
        AssertDuplicate(finished[0], newParts[0]);
        AssertCommitted(finished[1], newParts[1]);
        AssertCommitted(finished[2], newParts[2]);
        var live = EntryStates(host.Kernel).Where(e => e.Status != BankEntryStatus.Void).ToArray();
        Assert.Equal(1400, live.Length);
        Assert.Equal(1400, live.Select(e => e.Entry.BankReference).Distinct().Count());
        Assert.DoesNotContain(live, e => e.Status == BankEntryStatus.Duplicate);
    }
}
