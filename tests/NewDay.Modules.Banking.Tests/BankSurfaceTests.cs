using System.Reflection;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec bank B97 (and bank-web BW80, #370: three more commands): the bank commands on every surface (REST, MCP tools, UI metadata), labelled en and et, in the shipped
/// distribution after the modules it builds on; the payment commands carry <c>bankEntryId</c>; the step-up commands are
/// marked. Scopes are checked in the host's tests (BankCommandScopeTests). bank-entry-rules (#549) adds
/// <c>bank-entry.propose</c> to the list (*Changes to other specs*).
/// </summary>
public sealed class BankSurfaceTests
{
    private static readonly string[] Languages = ["en", "et"];

    private static readonly string[] BankContracts =
    [
        "bank-account.create",
        "bank-account.update",
        "bank-entry.match-payment",
        "bank-entry.post-to-account",
        "bank-entry.propose", // bank-entry-rules (#549): B97's list gains bank-entry.propose
        "bank-entry.reject-proposal",
        "bank-entry.reverse-posting",
        "bank-entry.unmatch",
        "bank-import.confirm",
        "bank-import.propose",
        "bank-import.reject",
        "bank-statement.import",
        "bank-statement.void",
        "payment-file.cancel",
        "payment-file.create",
        "payment-file.mark-sent",
        "payment-file.regenerate",
    ];

    private static (Type Type, string Contract)[] BankCommands() =>
        [.. ModuleCatalog.Build(AllModules()).Commands
            .Where(c => c.Key.Assembly == typeof(BankModule).Assembly)
            .Select(c => (c.Key, c.Value))
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    [Fact]
    public void B97_the_bank_module_handles_exactly_the_commands_of_the_spec() =>
        Assert.Equal(BankContracts, BankCommands().Select(c => c.Contract).ToArray());

    [Fact]
    public void B97_every_bank_command_and_field_and_nested_record_has_one_label_per_language()
    {
        var problems = new List<string>();
        foreach (var (type, contract) in BankCommands())
        {
            problems.AddRange(Problems(contract, type.GetCustomAttributes<LabelAttribute>(inherit: false)));
            foreach (var parameter in Parameters(type).Where(p => p.Name != nameof(Command.CommandId)))
            {
                problems.AddRange(Problems($"{contract}.{parameter.Name}", parameter.GetCustomAttributes<LabelAttribute>()));
            }
        }

        foreach (var nested in new[] { typeof(BankStatementLine), typeof(PaymentFileLine), typeof(BankEntryPostingLine) })
        {
            foreach (var parameter in Parameters(nested))
            {
                problems.AddRange(Problems($"{nested.Name}.{parameter.Name}", parameter.GetCustomAttributes<LabelAttribute>()));
            }
        }

        foreach (var type in new[] { typeof(SetVendorCallbackPhone), typeof(RecordVendorBankAccountCallback) })
        {
            problems.AddRange(Problems(type.Name, type.GetCustomAttributes<LabelAttribute>(inherit: false)));
            foreach (var parameter in Parameters(type).Where(p => p.Name != nameof(Command.CommandId)))
            {
                problems.AddRange(Problems($"{type.Name}.{parameter.Name}", parameter.GetCustomAttributes<LabelAttribute>()));
            }
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void B97_the_step_up_commands_are_exactly_the_bank_four_and_the_year_end_hard_close()
    {
        // Design doc Platform: bank accounts and payment files need a recent sign-in; so does the callback phone (open question 23).
        // Year-end close (#71) decision 14 / erratum YEE14: so does year-end.hard-close.
        var marked = ModuleCatalog.Build(Server.Distribution.Modules()).Commands
            .Where(c => RequiresRecentSignInAttribute.IsOn(c.Key))
            .Select(c => c.Value)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(new[] { "payment-file.create", "payment-file.regenerate", "vendor.confirm-bank-account-change", "vendor.set-callback-phone", "year-end.hard-close" }, marked);
    }

    [Fact]
    public void B97_the_shipped_distribution_installs_bank_after_payments_and_purchasing()
    {
        var modules = Server.Distribution.Modules().Select(m => m.Name).ToList();

        Assert.Contains(BankModule.ModuleName, modules);
        Assert.True(modules.IndexOf(BankModule.ModuleName) > modules.IndexOf(PaymentsModule.ModuleName), "bank contributes to the payment commands");
        Assert.True(modules.IndexOf(BankModule.ModuleName) > modules.IndexOf(PurchasingModule.ModuleName));
    }

    [Fact]
    public void B97_the_generated_mcp_tools_include_the_bank_commands_and_the_payment_commands_take_a_bank_entry()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build(Server.Distribution.Modules()));
        var tools = contracts.ToMcpTools()["tools"]!.AsArray().Select(t => t!.AsObject()).ToDictionary(t => (string)t["name"]!, StringComparer.Ordinal);

        Assert.Equal("Import bank statement", (string?)tools["bank_statement_import"]["title"]);
        Assert.Equal("Create payment file", (string?)tools["payment_file_create"]["title"]);
        Assert.Equal("Match bank entry to payment", (string?)tools["bank_entry_match_payment"]["title"]);
        Assert.Equal("Record bank account callback", (string?)tools["vendor_record_bank_account_callback"]["title"]);
        Assert.True(tools["payment_record_received"]["inputSchema"]!["properties"]!.AsObject().ContainsKey("bankEntryId"));
        Assert.True(tools["payment_record_made"]["inputSchema"]!["properties"]!.AsObject().ContainsKey("bankEntryId"));
    }

    [Fact]
    public void B97_the_ui_metadata_labels_the_statement_import_in_estonian()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build(Server.Distribution.Modules()));
        var command = contracts.ToUiMetadata()["commands"]!.AsArray().Select(c => c!.AsObject()).Single(c => (string?)c["name"] == "bank-statement.import");

        Assert.Equal("Impordi pangaväljavõte", (string?)command["labels"]!["et"]);
    }

    private static ParameterInfo[] Parameters(Type type) =>
        type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters();

    private static IEnumerable<string> Problems(string owner, IEnumerable<LabelAttribute> labels)
    {
        var list = labels.ToArray();
        foreach (var language in Languages)
        {
            var count = list.Count(l => l.Language == language && !string.IsNullOrWhiteSpace(l.Text));
            if (count != 1)
            {
                yield return $"{owner}: {count} '{language}' labels";
            }
        }
    }
}
