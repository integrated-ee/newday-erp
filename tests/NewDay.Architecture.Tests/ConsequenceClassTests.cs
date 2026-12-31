using System.Reflection;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 7 and PE38: the shipped commands that change bank accounts,
/// payment terms, VAT numbers, prices and addresses are marked with their consequence classes, so a document-sourced
/// change by an agent never auto-runs. A new command with such a top-level member fails here until it is marked.
/// </summary>
public sealed class ConsequenceClassTests
{
    /// <summary>The classes decision 7 lists, by command.</summary>
    private static readonly Dictionary<string, ConsequenceClass[]> Listed = new(StringComparer.Ordinal)
    {
        ["vendor.create"] = [ConsequenceClass.BankAccount, ConsequenceClass.PaymentTerms, ConsequenceClass.VatNumber, ConsequenceClass.Address],
        ["vendor.update"] = [ConsequenceClass.PaymentTerms, ConsequenceClass.VatNumber, ConsequenceClass.Address],
        ["vendor.restore-version"] = [ConsequenceClass.PaymentTerms, ConsequenceClass.VatNumber, ConsequenceClass.Address],
        ["customer.create"] = [ConsequenceClass.PaymentTerms, ConsequenceClass.VatNumber, ConsequenceClass.Address],
        ["customer.update"] = [ConsequenceClass.PaymentTerms, ConsequenceClass.VatNumber, ConsequenceClass.Address],
        ["customer.restore-version"] = [ConsequenceClass.PaymentTerms, ConsequenceClass.VatNumber, ConsequenceClass.Address],
        ["contact.create"] = [ConsequenceClass.Address],
        ["contact.update"] = [ConsequenceClass.Address],
        ["contact.restore-version"] = [ConsequenceClass.Address],
        ["bank-account.create"] = [ConsequenceClass.BankAccount],
        ["bank-account.update"] = [ConsequenceClass.BankAccount],
        ["resource.create"] = [ConsequenceClass.Price],
        ["resource.set-price"] = [ConsequenceClass.Price],

        // The company's own address, VAT number and bank accounts as printed on its invoices: a changed IBAN there sends
        // customers' money elsewhere.
        ["documents.set-company-profile"] = [ConsequenceClass.BankAccount, ConsequenceClass.VatNumber, ConsequenceClass.Address],

        // Integration of 2 Dec: #323 moved the seller (and its printed IBANs) from the document profile to the company details.
        ["company.set-details"] = [ConsequenceClass.BankAccount, ConsequenceClass.VatNumber, ConsequenceClass.Address],

        // Spec agent-journals decision 1 (#1105): an agent's general journal always waits for a person.
        ["journal.post"] = [ConsequenceClass.ManualJournal],
        ["journal.reverse"] = [ConsequenceClass.ManualJournal],
    };

    /// <summary>The structural rule: a top-level member with one of these JSON names means the class.</summary>
    private static readonly Dictionary<string, ConsequenceClass> MemberClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Iban"] = ConsequenceClass.BankAccount,
        ["BankAccounts"] = ConsequenceClass.BankAccount,
        ["PaymentTermsDays"] = ConsequenceClass.PaymentTerms,
        ["VatNumber"] = ConsequenceClass.VatNumber,
        ["Address"] = ConsequenceClass.Address,
        ["UnitPrice"] = ConsequenceClass.Price,
    };

    /// <summary>Members that have a consequence-class name but change nothing of that class, with why.</summary>
    private static readonly Dictionary<string, string> NotAChange = new(StringComparer.Ordinal)
    {
        // The IBAN names the company account the statement belongs to; importing it changes no bank account.
        ["bank-statement.import.Iban"] = "identifies the statement's account",

        // Proposal-only (decision 7 c): the change stays pending until a person confirms it with four-eyes (slice-3 bank).
        ["vendor.request-bank-account-change.BankAccounts"] = "proposal-only: a person confirms it",

        // Integration of 2 Dec: e-mail addresses, not postal ones (#308's flagged address, #337's inbox address).
        ["email.clear-address-flag.Address"] = "an e-mail address the person allows again",
        ["inbox.assign-address.Address"] = "the company inbox's e-mail address",
    };

    /// <summary>Every command of every shipped module, by contract name.</summary>
    private static Dictionary<string, Type> ShippedCommands() =>
        ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Commands
            .ToDictionary(c => c.Value, c => c.Key, StringComparer.Ordinal);

    [Fact]
    public void PE38_the_listed_commands_carry_exactly_their_consequence_classes()
    {
        // [SCENARIO] PE38
        var commands = ShippedCommands();
        var wrong = new List<string>();
        foreach (var (name, expected) in Listed)
        {
            Assert.True(commands.TryGetValue(name, out var type), $"{name} is not a shipped command.");
            var actual = ConsequenceClasses.Of(type!).Order().ToArray();
            if (!actual.SequenceEqual(expected.Order()))
            {
                wrong.Add($"{name}: [{string.Join(", ", actual)}], expected [{string.Join(", ", expected.Order())}]");
            }
        }

        Assert.True(wrong.Count == 0, "Wrong consequence classes:" + Environment.NewLine + string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public void AJ_only_posting_and_reversing_a_general_journal_carry_the_class_manual_journal()
    {
        // Spec docs/specs/agent-journals.md decisions 1 and 9: whoever an agent acts for may approve a request of this class alone, so
        // no other command may carry it; the recurring journals stay refused to an agent.
        var marked = ShippedCommands().Where(c => ConsequenceClasses.Of(c.Value).Contains(ConsequenceClass.ManualJournal)).Select(c => c.Key).Order(StringComparer.Ordinal);

        Assert.Equal(["journal.post", "journal.reverse"], marked);
        Assert.Equal("\"manual-journal\"", KernelJson.Canonical(ConsequenceClass.ManualJournal));
    }

    [Fact]
    public void PE38_every_command_with_a_consequence_member_carries_its_class()
    {
        // [SCENARIO] PE38, structural rule: a future command that can change a bank account, payment terms, a VAT
        // number, a price or an address is caught here until it is marked.
        var missing = new List<string>();
        foreach (var (name, type) in ShippedCommands())
        {
            var marked = ConsequenceClasses.Of(type);
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (MemberClasses.TryGetValue(property.Name, out var needed) && !marked.Contains(needed) && !NotAChange.ContainsKey($"{name}.{property.Name}"))
                {
                    missing.Add($"{name}.{property.Name} needs [ConsequenceClass(ConsequenceClass.{needed})]");
                }
            }
        }

        Assert.True(missing.Count == 0, "Unmarked consequence-class members:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Document_source_kinds_are_the_outside_documents()
    {
        // Decision 7: the provenance kinds that make a change document-sourced.
        Assert.Equal(new[] { "e-invoice", "email", "file" }, ConsequenceClasses.DocumentSourceKinds.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void PE38_proposal_only_commands_carry_no_consequence_class()
    {
        // [SCENARIO] Decision 7 c: a proposal changes nothing in effect (a person accepts it), so it is never raised.
        var proposals = ShippedCommands().Where(c => c.Key.Contains(".propose-", StringComparison.Ordinal)).ToArray();

        Assert.Contains(proposals, p => p.Key == "customer.propose-vat-treatment");
        Assert.Contains(proposals, p => p.Key == "vendor.propose-vat-treatment");
        Assert.Empty(ConsequenceClasses.Of(ShippedCommands()["vendor.request-bank-account-change"]));
        Assert.All(proposals, p => Assert.True(ConsequenceClasses.Of(p.Value).Count == 0, $"{p.Key} is proposal-only and must not be marked."));
    }

    [Fact]
    public void PE73_no_surface_and_not_the_scheduler_vouches_for_a_provenance()
    {
        // [SCENARIO] PE73, decision 15: a caller of REST or MCP, or whoever saved a schedule, must never get a vouched
        // provenance; only the kernel or a trusted in-process worker vouches.
        var roots = new[]
        {
            Path.Combine(Repo.Root, "src", "NewDay.Contracts"),
            Path.Combine(Repo.Root, "src", "NewDay.Kernel", "Scheduling"),
        };
        var offenders = roots
            .SelectMany(root => Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(file), @"\bVouched\s*=(?!=)"))
            .Select(file => Path.GetRelativePath(Repo.Root, file))
            .ToArray();

        Assert.True(Directory.Exists(roots[1]), "The scheduler's source folder moved; point this test at it.");
        Assert.True(offenders.Length == 0, "Sets Provenance.Vouched: " + string.Join(", ", offenders));
    }
}
