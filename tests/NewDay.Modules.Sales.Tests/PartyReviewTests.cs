using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> section 7 (the review of #248), customers, in memory: registration and VAT
/// numbers are capped at 50 characters (P49, P50); the duplicate index is keyed by a hash, so no number appears in a stream
/// key or an audit read (P51); only a person unblocks (P52) and only a person is told to (P53); a warning names at most
/// the ten other customers with the lowest numbers (P55). PostgreSQL parts are in <see cref="PartyDetailsPostgresTests"/>.
/// </summary>
public sealed class PartyReviewTests
{
    private static readonly string Fifty = string.Concat(Enumerable.Repeat("1234567890", 5));

    public static readonly TheoryData<string> NonPersons = new("agent", "agent-for-user", "plugin", "system");

    public static CommandContext Actor(string name) => name switch
    {
        "agent" => TestContexts.Default with { Actor = new Actor("test-agent", ActorKind.Agent), OnBehalfOf = null },
        "agent-for-user" => TestContexts.AgentForUser,
        "plugin" => TestContexts.Default with { Actor = new Actor("test-plugin", ActorKind.Plugin), OnBehalfOf = null },
        "system" => TestContexts.Default with { Actor = new Actor("test-system", ActorKind.System), OnBehalfOf = null },
        _ => TestContexts.Default,
    };

    /// <summary>SHA-256 of the UTF-8 comparison key, lowercase hex (decision 4).</summary>
    public static string Hash(string comparisonKey) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(comparisonKey)));

    // --- P49, P50: length ------------------------------------------------------------------------------------------------

    [Fact]
    public void P49_a_registration_or_vat_number_of_50_characters_is_accepted()
    {
        var kernel = Books();

        Ok(kernel, Customer(CustomerC, CustomerName, registrationNumber: Fifty, vatNumber: "SE" + Fifty[..48]));

        Assert.Equal((Fifty, "SE" + Fifty[..48]), (StateOf(kernel, C).RegistrationNumber, StateOf(kernel, C).VatNumber));
    }

    [Fact]
    public void P49_one_of_51_characters_is_refused_and_uses_no_number()
    {
        var kernel = Books();

        var registration = Refused(kernel, SalesErrors.CustomerRegistrationNumberTooLong, "registrationNumber", Customer(CustomerC, CustomerName, registrationNumber: Fifty + "1"));
        var vat = Refused(kernel, SalesErrors.CustomerVatNumberTooLong, "vatNumber", Customer(CustomerC, CustomerName, vatNumber: "SE" + Fifty[..49]));

        Assert.All(new[] { registration, vat }, e =>
        {
            Assert.Equal("max-length", e.Rule);
            Assert.Equal("50", e.Args!["max"]);
        });
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Customer));

        Ok(kernel, NewCustomer());
        Refused(kernel, SalesErrors.CustomerVatNumberTooLong, "vatNumber", new UpdateCustomer(Id(), CustomerC, VatNumber: Optional.Of("SE" + Fifty[..49])));
        Refused(kernel, SalesErrors.CustomerRegistrationNumberTooLong, "registrationNumber", new UpdateCustomer(Id(), CustomerC, RegistrationNumber: Optional.Of(Fifty + "1")));
    }

    [Fact]
    public void P49_the_length_counts_after_trimming()
    {
        var kernel = Books();

        Ok(kernel, Customer(CustomerC, CustomerName, registrationNumber: "  " + Fifty + "  "));

        Assert.Equal(Fifty, StateOf(kernel, C).RegistrationNumber!.Trim());
    }

    [Fact]
    public void P50_a_400_letter_cyrillic_number_is_refused_with_the_length_error()
    {
        var cyrillic = new string('Ж', 399) + "1";
        var kernel = Books();

        Refused(kernel, SalesErrors.CustomerVatNumberTooLong, "vatNumber", Customer(CustomerC, CustomerName, vatNumber: cyrillic));
        Refused(kernel, SalesErrors.CustomerRegistrationNumberTooLong, "registrationNumber", Customer(CustomerC, CustomerName, registrationNumber: cyrillic));
    }

    // --- P51: hashed index keys ---------------------------------------------------------------------------------------------

    [Fact]
    public void P51_index_rows_are_keyed_by_the_hash_of_the_comparison_key_and_no_number_appears_in_keys_or_audit_reads()
    {
        var kernel = Books();
        var create = Customer(CustomerC, CustomerName, "1000 0001", "ee 100-000-001");

        Ok(kernel, create);
        Ok(kernel, Customer(CustomerD, "Beta AS", "10000001", "EE100000001")); // reads the rows of C's numbers

        var keys = kernel.Streams().Keys.Where(s => s.Category == SalesStreams.CustomerNumberIndexCategory).Select(s => s.Key!).ToArray();
        Assert.NotEmpty(keys);
        Assert.Contains(keys, k => k.Contains(Hash("EE100000001"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(keys, k => k.Contains(Hash("10000001"), StringComparison.OrdinalIgnoreCase));
        foreach (var part in new[] { "EE100000001", "100000001", "10000001", "1000 0001", "100-000-001" })
        {
            Assert.All(keys, k => Assert.DoesNotContain(part, k, StringComparison.OrdinalIgnoreCase));
        }

        var reads = kernel.Audit.SelectMany(a => a.Reads).Select(r => r.Stream.ToString()).ToArray();
        Assert.Contains(reads, r => r.StartsWith(SalesStreams.CustomerNumberIndexCategory, StringComparison.Ordinal));
        Assert.All(reads, r => Assert.DoesNotContain("100000001", r, StringComparison.Ordinal));
        Assert.All(reads, r => Assert.DoesNotContain("1000 0001", r, StringComparison.Ordinal));
    }

    // --- P52, P53: unblocking is a person's decision ------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void P52_only_a_person_unblocks_a_customer(string actor)
    {
        var kernel = Books(NewCustomer(), Customer(CustomerD, "Beta AS"), Customer(CustomerE, "Gamma AS"), new UpdateCustomer(Id(), CustomerC, Blocked: true));
        var before = Snapshot(kernel);

        var refused = PartyKit.Run(kernel, Actor(actor), new UpdateCustomer(Id(), CustomerC, Blocked: false));
        var renamed = PartyKit.Run(kernel, Actor(actor), new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ", Blocked: false));

        foreach (var result in new[] { refused, renamed })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors, e => e.Code == SalesErrors.CustomerUnblockNeedsPerson);
            Assert.Equal(("blocked", "person-required", (SuggestedCommand?)null), (error.Field, error.Rule, error.Suggestion));
        }

        Assert.Equal(before, Snapshot(kernel));
        Assert.Equal((CustomerName, true), (StateOf(kernel, C).Name, StateOf(kernel, C).Blocked));

        var blocks = PartyKit.Run(kernel, Actor(actor), new UpdateCustomer(Id(), CustomerD, Blocked: true));
        var noChange = PartyKit.Run(kernel, Actor(actor), new UpdateCustomer(Id(), CustomerE, Blocked: false));
        Assert.True(blocks.Committed && StateOf(kernel, D).Blocked);
        Assert.True(noChange.Committed);
        Assert.Empty(noChange.Records);

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Blocked: false));
        Assert.False(StateOf(kernel, C).Blocked);
    }

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void P53_the_blocked_refusal_suggests_unblocking_only_to_a_person(string actor)
    {
        var kernel = Books(NewCustomer(), new UpdateCustomer(Id(), CustomerC, Blocked: true));

        var byActor = PartyKit.Run(kernel, Actor(actor), V1Invoice());
        var byPerson = PartyKit.Run(kernel, TestContexts.Default, V1Invoice());

        var forActor = Assert.Single(byActor.Errors, e => e.Code == SalesErrors.CustomerBlocked);
        var forPerson = Assert.Single(byPerson.Errors, e => e.Code == SalesErrors.CustomerBlocked);
        Assert.Null(forActor.Suggestion);
        Assert.Equal("customerId", forActor.Field);
        Assert.Equal("customer.update", forPerson.Suggestion?.Command);
    }

    // --- P55: at most ten named -----------------------------------------------------------------------------------------------

    [Fact]
    public void P55_a_warning_names_at_most_the_ten_other_customers_with_the_lowest_numbers()
    {
        var kernel = Books([.. Enumerable.Range(1, 11).Select(i => (Command)Customer(Guid.NewGuid(), $"Holder {i}", vatNumber: "EE100000001"))]);

        var result = Ok(kernel, Customer(CustomerC, CustomerName, vatNumber: "EE100000001"));

        var warnings = result.Warnings.Where(w => w.Code == SalesErrors.CustomerDuplicateVatNumber).ToArray();
        Assert.Equal(Enumerable.Range(1, 10).Select(i => $"C-{i:0000}"), warnings.Select(w => w.Args!["number"]));
        Assert.Equal("C-0012", StateOf(kernel, C).Number);
    }
}
