using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> section 8: every warning code the shipped modules emit is listed in
/// <see cref="ShippedWarnings"/> with its args by kind, has its texts in every catalogue language, and a source scan
/// proves every <c>src/</c> file calling <c>AndWarn(</c> builds only listed codes, so a new warning without a row fails.
/// Producing each listed code and checking its args by kind lives next to the module scenario that produces it (see the
/// spec's errata): Sales and Purchasing (duplicates), Payments (bank rate), Inventory (count approver), TaxReturns
/// (annex, bank posting, first period), the kernel tests (<c>kernel.reason-required</c>, CW12).
/// </summary>
public sealed partial class ShippedWarningsTests
{
    [GeneratedRegex(@"AndWarn\(\s*new\s+TypedError\(\s*(?<code>[^,]+?)\s*,", RegexOptions.Singleline)]
    private static partial Regex InlineWarning();

    private static readonly string[] ExpectedCodes =
    [
        "customer.duplicate-registration-number",
        "customer.duplicate-vat-number",
        "vendor.duplicate-registration-number",
        "vendor.duplicate-vat-number",
        "payment.bank-rate-deviates",
        "count.approver-is-counter",
        "company.unarchive-depends-on-policy", // company-archive erratum #994: the policy limits who can unarchive the company
        "follow-up.muted-ignored", // sales-assistant SA50: feedback mutes a signal; the count of ignored ones, never which
        "planning.proposal-skipped", // planning P3: a proposal without a vendor, or drawing only on one, is not saved
        "vat.annex-identifier-missing",
        "vat.bank-posting-without-vendor-document",
        "vat.before-first-period", // erratum 27: vat.file-return and vat.amend-return carry it
        "vat.first-period-hides-periods",
        "kernel.reason-required",
        "contract.period-not-billed", // contracts §9 (#304): a scheduled billing run left a refused contract out
        "company.sent-e-invoices-keep-country", // parties section 9 (#1017): correcting a company's country
        "e-invoice.buyer-country-missing", // e-invoice-channel-seams decision 9a (#84): a person sends to a customer without a country
        "cost.late-cost-first", // manufacturing "Forwarding is paged" (#943): movements given by hand wait for a late cost that is still shared out
        "policy.second-person-off", // second-person-setting decision 8 (#1107)
        "vendor.callback-phone-same-person", // second-person-setting decision 10 (#1107)
    ];

    /// <summary>The codes specified without args.</summary>
    private static readonly string[] WithoutArgs = [KernelErrorCodes.ReasonRequired, "e-invoice.buyer-country-missing", "policy.second-person-off", "vendor.callback-phone-same-person"];

    private static HashSet<string> Listed() => new(ShippedWarnings.All.Select(r => r.Code), StringComparer.Ordinal);

    /// <summary>Every <c>const string</c> of the shipped assemblies, by field name (a name may have several values).</summary>
    private static ILookup<string, string> Constants()
    {
        var assemblies = global::NewDay.Server.Distribution.Modules().Select(m => m.GetType().Assembly)
            .Append(typeof(KernelErrorCodes).Assembly)
            .Append(typeof(ModuleCatalog).Assembly)
            .Distinct();
        return assemblies
            .SelectMany(a => a.GetTypes())
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToLookup(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);
    }

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Path.Combine(ContractSnapshots.RepoRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f =>
            {
                var parts = f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return !parts.Contains("bin") && !parts.Contains("obj") && !parts.Contains("NewDay.Kernel.Testing");
            });

    [Fact]
    public void The_shipped_table_lists_exactly_the_specified_codes()
    {
        Assert.Equal(ExpectedCodes.Order(StringComparer.Ordinal), ShippedWarnings.All.Select(r => r.Code).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_listed_code_has_its_text_in_every_catalogue_language()
    {
        var errors = Obj(Obj(JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!["messages"])["errors"]);

        foreach (var code in Listed())
        {
            Assert.True(errors.ContainsKey(code), $"{code} has no message in contracts/ui-metadata.json.");
            var message = Obj(Obj(errors[code])["message"]);
            Assert.False(string.IsNullOrWhiteSpace(Str(message["en"])), $"{code} has no English text.");
            Assert.False(string.IsNullOrWhiteSpace(Str(message["et"])), $"{code} has no Estonian text.");
        }
    }

    [Fact]
    public void Every_src_file_that_calls_AndWarn_builds_only_listed_codes()
    {
        // The scan: a file calling AndWarn( mentions at least one listed code (as a literal or by the name of a constant
        // holding it), and every warning built inline (AndWarn(new TypedError(code, …)) names a listed code. A new
        // AndWarn site whose code has no row fails here; the runtime check (KernelProperties.Check) catches the rest.
        var listed = Listed();
        var constants = Constants();
        var namesOfListed = constants.Where(g => g.Any(listed.Contains)).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var problems = new List<string>();
        var scanned = new List<string>();

        foreach (var file in SourceFiles())
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("AndWarn(", StringComparison.Ordinal) || text.Contains("public Decision AndWarn(", StringComparison.Ordinal))
            {
                continue;
            }

            var relative = Path.GetRelativePath(ContractSnapshots.RepoRoot, file);
            scanned.Add(relative);
            var mentions = listed.Any(c => text.Contains('"' + c + '"', StringComparison.Ordinal))
                || namesOfListed.Any(n => Regex.IsMatch(text, $@"\b{Regex.Escape(n)}\b"));
            if (!mentions)
            {
                problems.Add($"{relative} calls AndWarn( but names no code listed in ShippedWarnings.");
            }

            foreach (Match match in InlineWarning().Matches(text))
            {
                var expression = match.Groups["code"].Value.Trim();
                var resolved = expression.StartsWith('"')
                    ? new[] { expression.Trim('"') }
                    : constants[expression.Split('.')[^1]].ToArray();
                if (!resolved.Any(listed.Contains))
                {
                    problems.Add($"{relative}: AndWarn(new TypedError({expression}, …)) builds a code not listed in ShippedWarnings ({string.Join(", ", resolved)}).");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

        // The scan saw the known warning sites, so it cannot pass by finding nothing.
        foreach (var module in new[] { "NewDay.Modules.Sales", "NewDay.Modules.Purchasing", "NewDay.Modules.Payments", "NewDay.Modules.Inventory", "NewDay.Modules.TaxReturns" })
        {
            Assert.Contains(scanned, f => f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains(module));
        }
    }

    [Fact]
    public void The_scan_would_catch_an_unlisted_inline_code()
    {
        // The regex the scan relies on finds the code of an inline warning across lines, as the shipped sites write it.
        const string sample = """
            return decision.AndWarn(new TypedError(
                TaxReturnErrors.SomethingNew,
                "text",
                "field");
            """;

        var match = Assert.Single(InlineWarning().Matches(sample));
        Assert.Equal("TaxReturnErrors.SomethingNew", match.Groups["code"].Value.Trim());
    }

    [Fact]
    public void Each_listed_rule_names_every_arg_with_a_kind_and_enum_args_with_their_values()
    {
        Assert.All(ShippedWarnings.All.Where(r => WithoutArgs.Contains(r.Code)), r => Assert.Empty(r.Args));
        foreach (var rule in ShippedWarnings.All.Where(r => !WithoutArgs.Contains(r.Code)))
        {
            Assert.NotEmpty(rule.Args);
            Assert.Equal(rule.Args.Count, rule.Args.Select(a => a.Name).Distinct(StringComparer.Ordinal).Count());
            Assert.All(rule.Args.Where(a => a.Kind == WarningArgKind.Enum), a => Assert.NotEmpty(a.Values!));
        }
    }
}
