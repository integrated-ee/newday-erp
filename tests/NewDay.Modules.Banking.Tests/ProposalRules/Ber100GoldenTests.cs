using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// BER100 (docs/specs/bank-entry-rules.md, Invariants): no binding, no change. With no binding record and no refinement,
/// every import gives the same events, proposals included, as the matcher before #549, and its read set only grows within
/// the entry's direction (decision 4).
/// <para>
/// The oracle is golden data, not a copy of code (as PXE34): the test author ran today's import as a black box on
/// <see cref="BankWorld"/> seeds 1–300 on the branch base, before any Banking change, and committed per import the
/// canonical JSON of its events, its errors and the sorted stream ids of its read set in
/// <c>Golden/ber100-pre-549.txt.gz</c> (gzip), one line per import: the seed, a tab, the import's index in the world, a
/// tab, the JSON. The test author never read the matcher; the import made the data.
/// </para>
/// <para>
/// REGENERATING: <c>NEWDAY_UPDATE_BER100_GOLDEN=1 dotnet test tests/NewDay.Modules.Banking.Tests --filter BER100_golden</c>
/// rewrites the file. It refuses once Banking declares <c>bank.entry-proposal</c>: from then on the golden data is the
/// reference, and regenerating it from the implementation under test would prove nothing. CI never sets the variable.
/// </para>
/// </summary>
public sealed class Ber100GoldenTests
{
    public const string UpdateVariable = "NEWDAY_UPDATE_BER100_GOLDEN";

    public const int Seeds = 300;

    public const string Slot = "bank.entry-proposal";

    private static string GoldenPath => Path.Combine(RepoRoot(), "tests", "NewDay.Modules.Banking.Tests", "ProposalRules", "Golden", "ber100-pre-549.txt.gz");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repository root (CLAUDE.md) was not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The canonical record of one import: events, errors, whether it committed, and its read set's sorted stream ids.</summary>
    internal static string Record(BankWorld.Import import)
    {
        var result = import.Result;
        var record = new JsonObject
        {
            ["committed"] = result.Committed,
            ["events"] = JsonNode.Parse(Json(result.Events.ToArray())),
            ["errors"] = JsonNode.Parse(Json(result.Errors.ToArray())),
            ["reads"] = new JsonArray([.. ReadStreams(result).Select(s => (JsonNode)JsonValue.Create(s)!)]),
        };
        return record.ToJsonString();
    }

    internal static string[] ReadStreams(ExecutionResult result) =>
        [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    internal static IReadOnlyDictionary<(int Seed, int Import), string> Golden()
    {
        Assert.True(File.Exists(GoldenPath), $"The BER100 golden data is missing: {GoldenPath}.");
        var golden = new Dictionary<(int, int), string>();
        using var file = File.OpenRead(GoldenPath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split('\t', 3);
            golden.Add((int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture)), parts[2]);
        }

        return golden;
    }

    [Fact]
    public void BER100_golden_with_no_binding_every_import_gives_the_pre_549_events_and_a_read_set_grown_only_within_its_direction()
    {
        // [INVARIANT] BER100 on 300 fixed seeds.
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Regenerate();
        }

        var golden = Golden();
        Assert.Equal(Seeds, golden.Keys.Select(k => k.Seed).Distinct().Count());
        var failures = new List<string>();
        var compared = 0;
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = BankWorld.Run(seed);
            Assert.Equal(golden.Keys.Count(k => k.Seed == seed), world.Imports.Count);
            foreach (var import in world.Imports)
            {
                compared++;
                var expected = JsonNode.Parse(golden[(seed, import.Index)])!.AsObject();
                var actual = JsonNode.Parse(Record(import))!.AsObject();
                failures.AddRange(Compare(world, import, expected, actual).Select(f => $"Seed {seed}, import {import.Index}: {f}"));
            }
        }

        Assert.Equal(golden.Count, compared);
        Assert.True(failures.Count == 0, $"{failures.Count} differences from the pre-#549 import (BER100):\n" + string.Join("\n", failures.Take(15)));
    }

    [Fact]
    public void BER100_golden_the_generator_makes_every_case_the_spec_requires()
    {
        // [INVARIANT] BER100's generator requirements, so the comparison is never vacuous. Checked on the golden data and the
        // worlds' state, not on the generator's own flags alone.
        var golden = Golden();
        int missThenHit = 0, twoParties = 0, sharedIban = 0, nearFit = 0, over20 = 0, proposalsByRule = 0, refused = 0;
        var rules = new HashSet<string>(StringComparer.Ordinal);
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = BankWorld.Run(seed);
            var first = world.Imports[0];
            var lines = first.Command.Lines;
            if (lines.Any(l => l.Amount > 0 && l.RemittanceText is { } text && MissThenHit(world, text)))
            {
                missThenHit++;
            }

            if (lines.Any(l => l.Amount > 0 && Candidates(l).Any(r => PartiesOf(world, r).Count >= 2)))
            {
                twoParties++;
            }

            if (world.SharedIban && lines.Any(l => l.Amount < 0 && l.CounterpartyIban == IbanA))
            {
                sharedIban++;
            }

            if (first.Kinds.Contains(BankWorld.LineKind.E2eNearFit))
            {
                nearFit++;
            }

            if (lines.Any(l => l.RemittanceText is { } t && Tokens(t, int.MaxValue).Count > 20))
            {
                over20++;
            }

            foreach (var import in world.Imports)
            {
                var record = JsonNode.Parse(golden[(seed, import.Index)])!.AsObject();
                if (!record["committed"]!.GetValue<bool>())
                {
                    refused++;
                }

                foreach (var proposal in record["events"]!.AsArray().Select(e => e!["event"]!["proposal"]).OfType<JsonObject>())
                {
                    proposalsByRule++;
                    rules.Add(proposal["rule"]!.GetValue<string>());
                }
            }
        }

        Assert.True(missThenHit >= Seeds * 9 / 10, $"First valid token finds nothing, a later one does: {missThenHit} of {Seeds} worlds.");
        Assert.True(twoParties >= Seeds * 9 / 10, $"References naming items of two parties: {twoParties} of {Seeds} worlds.");
        Assert.True(sharedIban >= Seeds / 3, $"Vendors sharing an IBAN, quoted by a debit: {sharedIban} of {Seeds} worlds.");
        Assert.Equal(Seeds, nearFit);
        Assert.True(over20 >= Seeds * 9 / 10, $"More than 20 distinct tokens: {over20} of {Seeds} worlds.");
        Assert.Equal(["end-to-end-id", "reference", "remittance-reference", "vendor-iban"], rules.Order(StringComparer.Ordinal));
        Assert.True(proposalsByRule >= Seeds, $"Only {proposalsByRule} proposals in the golden data.");
        Assert.True(refused >= Seeds / 20, $"Refused imports in the golden data: {refused}.");
    }

    // --- comparison ----------------------------------------------------------------------------------

    private static IEnumerable<string> Compare(BankWorld world, BankWorld.Import import, JsonObject expected, JsonObject actual)
    {
        if (!JsonNode.DeepEquals(expected["committed"], actual["committed"]))
        {
            yield return $"committed {expected["committed"]} → {actual["committed"]}";
        }

        var expectedEvents = Normalize(expected["events"]!.DeepClone());
        var actualEvents = Normalize(actual["events"]!.DeepClone());
        if (!JsonNode.DeepEquals(expectedEvents, actualEvents))
        {
            yield return "events differ:\n  expected " + Clip(expectedEvents.ToJsonString()) + "\n  actual   " + Clip(actualEvents.ToJsonString());
        }

        if (!JsonNode.DeepEquals(expected["errors"], actual["errors"]))
        {
            yield return "errors differ: expected " + Clip(expected["errors"]!.ToJsonString()) + ", actual " + Clip(actual["errors"]!.ToJsonString());
        }

        var before = expected["reads"]!.AsArray().Select(r => r!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var after = actual["reads"]!.AsArray().Select(r => r!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        foreach (var missing in before.Except(after).Order(StringComparer.Ordinal))
        {
            yield return "the read set lost " + missing;
        }

        foreach (var added in after.Except(before).Order(StringComparer.Ordinal))
        {
            if (Disallowed(world, import.Command, added) is { } why)
            {
                yield return "the read set gained " + added + ": " + why;
            }
        }
    }

    /// <summary>Removes each proposal's <c>provider</c>, <c>source</c> and <c>externalRef</c> when null (decision 8).</summary>
    internal static JsonNode Normalize(JsonNode node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, value) in o.ToArray())
                {
                    if (key == "proposal" && value is JsonObject proposal)
                    {
                        foreach (var member in new[] { "provider", "source", "externalRef" })
                        {
                            if (proposal.TryGetPropertyValue(member, out var v) && v is null)
                            {
                                proposal.Remove(member);
                            }
                        }
                    }

                    if (value is not null)
                    {
                        Normalize(value);
                    }
                }

                break;
            case JsonArray a:
                foreach (var item in a)
                {
                    if (item is not null)
                    {
                        Normalize(item);
                    }
                }

                break;
        }

        return node;
    }

    private static string Clip(string text) => text.Length <= 600 ? text : text[..600] + "…";

    /// <summary>
    /// Why a stream the import now reads, and today's did not, is outside BER100's allow-list; null when it is allowed. For
    /// any import: <c>rule-binding</c>, only <c>{company}:bank.entry-proposal</c>; <c>company-archive</c>, only the company's. Money in: <c>payments.reference</c>,
    /// <c>payments.open-item</c>, <c>payments.setup</c> (the EE-731 and RF scheme providers read nothing). Money out:
    /// <c>payments.payment</c>, <c>bank.payment-entry</c>, <c>bank.entry</c>, <c>purchasing.vendor-iban</c>,
    /// <c>purchasing.vendor</c>, <c>bank.vendor-invoices</c>, <c>payments.open-item</c>. A key that comes only from a line
    /// of the other direction fails.
    /// </summary>
    internal static string? Disallowed(BankWorld world, ImportBankStatement command, string stream)
    {
        var slash = stream.IndexOf('/', StringComparison.Ordinal);
        var category = stream[..slash];
        var key = stream[(slash + 1)..];
        var company = Company.Value.ToString("D");
        var keyOf = key.StartsWith(company + ":", StringComparison.Ordinal) ? Uri.UnescapeDataString(key[(company.Length + 1)..]) : null;
        var lines = command.Lines.Where(l => !IsDuplicateIn(world, command, l)).ToArray();
        var moneyIn = lines.Where(l => l.Amount > 0).ToArray();
        var moneyOut = lines.Where(l => l.Amount < 0).ToArray();
        var inKeys = moneyIn.SelectMany(Candidates).ToHashSet(StringComparer.Ordinal);
        var outEndToEnd = moneyOut.Where(l => l.EndToEndId is not null).Select(l => l.EndToEndId!).ToHashSet(StringComparer.Ordinal);
        var outIbans = moneyOut.Where(l => l.CounterpartyIban is not null).Select(l => Compact(l.CounterpartyIban!)).ToHashSet(StringComparer.Ordinal);
        var outVendors = world.InEffect.Where(v => outIbans.Contains(v.Value)).Select(v => v.Key.ToString("D")).ToHashSet(StringComparer.Ordinal);

        switch (category)
        {
            case RuleBindings.Category:
                return stream == RuleBindings.RecordOf(Company, Slot).ToString() ? null : "only the binding of bank.entry-proposal may be added";
            case CompanyArchive.Category:
                // The archive gate's value read of the import's company (spec company-archive, Model).
                return stream == CompanyArchive.RecordOf(Company).ToString() ? null : "only the archive record of the import's company may be added";
            case PaymentStreams.ReferenceCategory:
                return moneyIn.Length == 0 ? "a money-in category in an import without money-in lines"
                    : keyOf is not null && inKeys.Contains(keyOf) ? null : $"reference {keyOf} is not a reference or token of a money-in line";
            case PaymentStreams.SetupCategory:
                return moneyIn.Any(l => l.RemittanceText is not null) ? null : "the payment setup is read only for a money-in line with a remittance text";
            case PaymentStreams.OpenItemCategory:
            {
                if (keyOf is null)
                {
                    return "an open item of another company";
                }

                var item = world.Kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, keyOf));
                var reference = item?.Item.PaymentReference is { } r ? PaymentReferences.Normalize(r) : null;
                var fromIn = moneyIn.Length > 0 && reference is not null && inKeys.Contains(reference);
                var fromOut = moneyOut.Length > 0 && item is not null
                    && (outEndToEnd.Contains(keyOf) || (item.Item.Party.Kind == PaymentStreams.VendorPartyKind && outVendors.Contains(item.Item.Party.Id)));
                return fromIn || fromOut ? null : $"open item {keyOf} is reached by no line of its direction";
            }

            case PaymentStreams.PaymentCategory:
            case BankStreams.PaymentEntryCategory:
                return keyOf is not null && outEndToEnd.Contains(keyOf) ? null : $"payment {keyOf} is not the end-to-end id of a money-out line";
            case BankStreams.EntryCategory:
                return outEndToEnd.Count > 0 ? null : "an entry read without a money-out line with an end-to-end id";
            case "purchasing.vendor-iban":
                return keyOf is not null && outIbans.Contains(keyOf) ? null : $"IBAN {keyOf} is not the counterparty of a money-out line";
            case "purchasing.vendor":
            case BankStreams.VendorInvoiceCategory:
                return keyOf is not null && outVendors.Contains(keyOf) ? null : $"vendor {keyOf} has no IBAN in effect that a money-out line names";
            default:
                return "a category outside the allow-list";
        }
    }

    private static bool IsDuplicateIn(BankWorld world, ImportBankStatement command, BankStatementLine line)
    {
        var index = command.Lines.ToList().IndexOf(line);
        return index >= 0 && world.Kernel.State<BankEntryState>(BankStreams.Entry(Company, EntryId(command.StatementId, index + 1)))?.Status == BankEntryStatus.Duplicate;
    }

    private static string Compact(string iban) => new([.. iban.Where(c => !char.IsWhiteSpace(c)).Select(char.ToUpperInvariant)]);

    /// <summary>The structured reference (normalised) and the first 20 distinct tokens of the remittance text of a line.</summary>
    internal static IEnumerable<string> Candidates(BankStatementLine line)
    {
        if (line.Reference is { } reference && PaymentReferences.Normalize(reference) is { Length: > 0 } normalized)
        {
            yield return normalized;
        }

        if (line.RemittanceText is { } text)
        {
            foreach (var token in Tokens(text, 20))
            {
                yield return token;
            }
        }
    }

    /// <summary>The first <paramref name="cap"/> distinct runs of ASCII letters and digits, upper-cased, in text order (decision 3).</summary>
    internal static IReadOnlyList<string> Tokens(string text, int cap)
    {
        var tokens = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var run = new StringBuilder();
        void Flush()
        {
            if (run.Length > 0 && tokens.Count < cap && seen.Add(run.ToString()))
            {
                tokens.Add(run.ToString());
            }

            run.Clear();
        }

        foreach (var c in text)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                run.Append(char.ToUpperInvariant(c));
            }
            else
            {
                Flush();
            }
        }

        Flush();
        return tokens;
    }

    private static bool ValidToken(BankWorld world, string token) =>
        RfCreditorReference.Scheme.IsValid(token) || (!world.Rf && EstonianReferenceNumber.Scheme.IsValid(token));

    private static IReadOnlyList<OpenItemState> ItemsOf(BankWorld world, string reference) =>
        [.. (world.Kernel.State<PaymentReferenceIndex>(PaymentStreams.Reference(Company, reference))?.DocumentNos ?? [])
            .Select(d => world.Kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, d))!)];

    private static IReadOnlyCollection<string> PartiesOf(BankWorld world, string reference) =>
        ItemsOf(world, reference).Select(i => i.Item.Party.Kind + ":" + i.Item.Party.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>The first valid token of the text names no item; a later valid token does.</summary>
    private static bool MissThenHit(BankWorld world, string text)
    {
        var valid = Tokens(text, 20).Where(t => ValidToken(world, t)).ToArray();
        return valid.Length >= 2 && ItemsOf(world, valid[0]).Count == 0 && valid.Skip(1).Any(t => ItemsOf(world, t).Count > 0);
    }

    private static void Regenerate()
    {
        var catalog = ModuleCatalog.Build(BankWorld.Modules());
        Assert.True(
            catalog.DecisionRules.All(r => r.Point.Code != Slot),
            "BER100's golden data is the pre-#549 import's output. Banking now declares bank.entry-proposal, so regenerating would record the implementation under test. Restore the file from git instead.");
        var text = new StringBuilder();
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = BankWorld.Run(seed);
            var again = BankWorld.Run(seed);
            Assert.Equal(world.Imports.Count, again.Imports.Count);
            foreach (var import in world.Imports)
            {
                var record = Record(import);
                var twin = Record(again.Imports[import.Index - 1]);
                Assert.True(record == twin, $"Seed {seed}, import {import.Index} is not deterministic across kernels.");
                text.Append(seed.ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(import.Index.ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(record).Append('\n');
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(GoldenPath)!);
        using var file = File.Create(GoldenPath);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(new UTF8Encoding(false).GetBytes(text.ToString()));
    }
}
