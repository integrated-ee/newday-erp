using CsCheck;
using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Command patterns decide which commands a scope or an agent principal covers ("*", "module.*" or an
/// exact contract name). A pattern that matches too much hands out permissions nobody granted; one
/// that matches too little silently locks a command out. No Docker.
/// </summary>
public sealed class CommandPatternTests
{
    [Theory]
    [InlineData("*")]
    [InlineData("sales.*")]
    [InlineData("sales.post-invoice")]
    [InlineData("company.create")]
    [InlineData("identity.revoke-membership")]
    public void The_three_pattern_forms_are_valid(string pattern) =>
        // [SCENARIO] The design names exactly three forms: everything, one module, one contract.
        Assert.True(CommandPattern.IsValid(pattern), $"'{pattern}' must be a valid command pattern");

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("sales.")]
    [InlineData(".post-invoice")]
    [InlineData("*.post-invoice")]
    [InlineData("sales*")]
    [InlineData("sales.post*")]
    [InlineData("sales.*.post")]
    [InlineData("sales.*x")]
    [InlineData("**")]
    [InlineData("sales.**")]
    [InlineData(" sales.*")]
    public void Anything_else_is_not_a_valid_pattern(string pattern) =>
        // [SCENARIO] Partial wildcards ("sales*", "*.post-invoice") would make a grant's reach unpredictable:
        // "sales*" would also cover a future "salesforce" module. Only the three forms are allowed.
        Assert.False(CommandPattern.IsValid(pattern), $"'{pattern}' must be rejected as a command pattern");

    [Theory]
    [InlineData("*", "sales.post-invoice", true)]
    [InlineData("*", "company.create", true)]
    [InlineData("sales.*", "sales.post-invoice", true)]
    [InlineData("customer.*", "customer.create", true)]
    [InlineData("sales.post-invoice", "sales.post-invoice", true)]
    // A module wildcard stops at the module boundary: no other module that merely starts with the same letters.
    [InlineData("sales.*", "salesx.y", false)]
    [InlineData("sales.*", "presales.y", false)]
    [InlineData("customer.*", "customers.create", false)]
    // "module.*" means a command of the module, not the bare module name.
    [InlineData("sales.*", "sales", false)]
    [InlineData("sales.*", "customer.create", false)]
    // An exact pattern is exact: ordinal, no prefix, no case folding.
    [InlineData("sales.post", "sales.post-invoice", false)]
    [InlineData("sales.post-invoice", "sales.post-invoice-x", false)]
    [InlineData("sales.post-invoice", "Sales.Post-Invoice", false)]
    [InlineData("sales.post-invoice", "sales.void-invoice", false)]
    public void A_pattern_matches_exactly_the_contracts_it_names(string pattern, string contractName, bool expected) =>
        // [SCENARIO] Scopes map to commands through these patterns; an agent may only run what its patterns cover.
        Assert.Equal(expected, CommandPattern.Matches(pattern, contractName));

    [Theory]
    [InlineData("*", "*", true)]
    [InlineData("*", "sales.*", true)]
    [InlineData("*", "sales.post-invoice", true)]
    [InlineData("sales.*", "sales.*", true)]
    [InlineData("sales.*", "sales.post-invoice", true)]
    [InlineData("sales.post-invoice", "sales.post-invoice", true)]
    [InlineData("sales.*", "customer.*", false)]
    [InlineData("sales.*", "salesx.*", false)]
    [InlineData("sales.*", "salesx.post-invoice", false)]
    [InlineData("sales.post-invoice", "sales.void-invoice", false)]
    [InlineData("sales.post", "sales.post-invoice", false)]
    [InlineData("customer.create", "sales.*", false)]
    public void Two_patterns_overlap_when_some_contract_matches_both_in_either_order(string a, string b, bool expected)
    {
        // [SCENARIO] Overlap is what a catalog uses to reason about two scopes claiming the same commands;
        // it is a symmetric relation, so the argument order must not change the answer.
        Assert.Equal(expected, CommandPattern.Overlaps(a, b));
        Assert.Equal(expected, CommandPattern.Overlaps(b, a));
    }
}

/// <summary>Random patterns and contract names: Matches and Overlaps agree with each other (CsCheck).</summary>
public sealed class CommandPatternPropertyTests
{
    // Module names that are prefixes of each other ("sale", "sales", "salesx") catch prefix-matching bugs.
    private static readonly string[] Modules = ["ab", "abc", "ba", "sale", "sales", "salesx", "customer", "customers"];
    private static readonly string[] Verbs = ["ab", "abc", "post", "post-invoice", "create"];

    private static readonly Gen<string> Names = Gen.Select(Gen.OneOf(Modules), Gen.OneOf(Verbs), (m, v) => m + "." + v);

    private static readonly Gen<string> Patterns = Gen.OneOf<string>(
        Gen.Const("*"),
        Gen.OneOf(Modules).Select(m => m + ".*"),
        Names);

    private static readonly Gen<PatternCase> Cases = Gen.Select(Patterns, Patterns, Names, (a, b, n) => new PatternCase(a, b, n));

    [Fact]
    public void The_wildcard_matches_every_valid_name_and_every_name_matches_its_own_pattern_and_module() =>
        Names.Sample(
            name =>
            {
                // [SCENARIO] "*" is the catch-all of the design; a valid name is always covered by itself and its module.
                var module = name[..name.IndexOf('.', StringComparison.Ordinal)];
                Assert.True(CommandPattern.IsValid(name), $"'{name}' must be a valid exact pattern");
                Assert.True(CommandPattern.Matches("*", name), $"'*' must match '{name}'");
                Assert.True(CommandPattern.Matches(name, name), $"'{name}' must match itself");
                Assert.True(CommandPattern.Matches(module + ".*", name), $"'{module}.*' must match '{name}'");
                Assert.False(CommandPattern.Matches(module + "x.*", name), $"'{module}x.*' must not match '{name}'");
            },
            iter: 2_000);

    [Fact]
    public void Patterns_that_match_the_same_name_overlap_and_overlap_is_symmetric() =>
        Cases.Sample(
            c =>
            {
                Assert.True(CommandPattern.IsValid(c.A), $"'{c.A}' must be valid");
                Assert.True(CommandPattern.IsValid(c.B), $"'{c.B}' must be valid");
                if (CommandPattern.Matches(c.A, c.Name) && CommandPattern.Matches(c.B, c.Name))
                {
                    Assert.True(CommandPattern.Overlaps(c.A, c.B), $"'{c.A}' and '{c.B}' both match '{c.Name}', so they must overlap");
                }

                Assert.Equal(CommandPattern.Overlaps(c.A, c.B), CommandPattern.Overlaps(c.B, c.A));
                Assert.True(CommandPattern.Overlaps(c.A, c.A), $"'{c.A}' must overlap itself");
            },
            iter: 5_000);

    [Fact]
    public void Patterns_overlap_only_when_some_contract_name_matches_both() =>
        Cases.Sample(
            c =>
            {
                // [SCENARIO] Overlap must not be over-eager either: for these three forms a witness name exists
                // whenever two patterns overlap, so Overlaps is exactly "some name matches both".
                var witnesses = Witnesses(c.A).Concat(Witnesses(c.B));
                var witnessed = witnesses.Any(w => CommandPattern.Matches(c.A, w) && CommandPattern.Matches(c.B, w));
                if (witnessed != CommandPattern.Overlaps(c.A, c.B))
                {
                    Assert.Fail($"Overlaps('{c.A}', '{c.B}') must be {witnessed}: it must be true exactly when some contract name matches both");
                }
            },
            iter: 5_000);

    /// <summary>Names that match the pattern: itself when exact, a fresh verb in its module, a fresh module for "*".</summary>
    private static string[] Witnesses(string pattern) => pattern switch
    {
        "*" => new[] { "zz.zz" },
        _ when pattern.EndsWith(".*", StringComparison.Ordinal) => new[] { string.Concat(pattern.AsSpan(0, pattern.Length - 2), ".zz") },
        _ => new[] { pattern },
    };

    private sealed record PatternCase(string A, string B, string Name);
}

/// <summary>
/// The scope catalog: every command needs exactly one scope. The most specific pattern wins, so a
/// narrow scope can carve one command out of a module without the two scopes being ambiguous. No Docker.
/// </summary>
public sealed class ScopeCatalogTests
{
    [Theory]
    [InlineData("company.create", NewDayScopes.SetupAdmin)]
    [InlineData("countrypack.apply", NewDayScopes.SetupAdmin)]
    [InlineData("countrypack.acknowledge-update", NewDayScopes.SetupAdmin)]
    [InlineData("account.create", NewDayScopes.SetupAdmin)]
    [InlineData("period.open", NewDayScopes.SetupAdmin)]
    [InlineData("finance.open-period", NewDayScopes.SetupAdmin)]
    [InlineData("customer.create", NewDayScopes.CustomerWrite)]
    [InlineData("customer.update", NewDayScopes.CustomerWrite)]
    [InlineData("sales.post-invoice", NewDayScopes.SalesPost)]
    [InlineData("identity.revoke-membership", NewDayScopes.IdentityAdmin)]
    public void The_default_catalog_maps_each_slice_one_command_to_its_scope(string contractName, string scope) =>
        // [SCENARIO] Spec I3: company.create needs the setup scope, which the accountant does not have;
        // customer and sales commands are the accountant's daily work.
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(contractName));

    [Theory]
    [InlineData("nosuchmodule.x")]
    [InlineData("salesx.post-invoice")]
    [InlineData("customers.create")]
    [InlineData("sales")]
    public void A_command_no_scope_covers_has_no_scope(string contractName) =>
        // [SCENARIO] No catch-all in the default catalog: a command nobody mapped is refused, not granted
        // by accident because its module name starts like a known one.
        Assert.Null(ScopeCatalog.Default.ScopeFor(contractName));

    [Fact]
    public void The_default_catalog_has_the_four_slice_one_scopes_each_described_with_valid_patterns()
    {
        var names = ScopeCatalog.Default.Scopes.Select(s => s.Name).ToArray();

        Assert.Contains(NewDayScopes.SetupAdmin, names);
        Assert.Contains(NewDayScopes.CustomerWrite, names);
        Assert.Contains(NewDayScopes.SalesPost, names);
        Assert.Contains(NewDayScopes.IdentityAdmin, names);
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(ScopeCatalog.Default.Scopes, s =>
        {
            // The consent page shows the description to a person deciding what an agent may do.
            Assert.False(string.IsNullOrWhiteSpace(s.Description), $"Scope '{s.Name}' must have a description for the consent page");
            Assert.NotEmpty(s.Commands);
            Assert.All(s.Commands, p => Assert.True(CommandPattern.IsValid(p), $"Scope '{s.Name}' has an invalid pattern '{p}'"));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_most_specific_pattern_wins_whatever_the_order_of_the_scopes(bool reversed)
    {
        // [SCENARIO] Exact name beats "module.*" beats "*". If the first match won instead, reordering the
        // catalog would silently move a command to another scope.
        ScopeDefinition[] scopes =
        [
            new("test.everything", "Everything", ["*"]),
            new("test.sales", "All sales commands", ["sales.*"]),
            new("test.posting", "Posting invoices", ["sales.post-invoice"]),
        ];
        var catalog = new ScopeCatalog(reversed ? Enumerable.Reverse(scopes) : scopes);

        Assert.Equal("test.posting", catalog.ScopeFor("sales.post-invoice"));
        Assert.Equal("test.sales", catalog.ScopeFor("sales.void-invoice"));
        Assert.Equal("test.everything", catalog.ScopeFor("customer.create"));
    }

    [Fact]
    public void Two_scopes_cannot_claim_the_same_pattern() =>
        // [SCENARIO] Each command needs exactly one scope; two scopes with the same pattern make that ambiguous.
        Assert.ThrowsAny<ArgumentException>(() => new ScopeCatalog(
        [
            new ScopeDefinition("test.one", "One", ["sales.*"]),
            new ScopeDefinition("test.two", "Two", ["customer.*", "sales.*"]),
        ]));

    [Theory]
    [InlineData("sales*")]
    [InlineData("*.post-invoice")]
    [InlineData("")]
    public void A_scope_with_an_invalid_pattern_is_rejected(string pattern) =>
        Assert.ThrowsAny<ArgumentException>(() => new ScopeCatalog([new ScopeDefinition("test.bad", "Bad", [pattern])]));

    [Theory]
    [InlineData("company.create", true)]
    [InlineData("identity.revoke-membership", true)]
    [InlineData("customer.create", false)]
    [InlineData("sales.post-invoice", false)]
    public void Creating_a_company_and_identity_commands_are_tenant_level(string contractName, bool tenantLevel) =>
        // [SCENARIO] A company that does not exist yet cannot be the target of company.create, and identity
        // is per tenant; these need a tenant-wide role and no company. Everything else runs in one company.
        Assert.Equal(tenantLevel, ScopeCatalog.Default.IsTenantLevel(contractName));
}
