using System.Reflection;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Issue #813 ("an architecture test lists the commands that declare it") and its follow-up #859: the snapshot of the
/// shipped commands declared <see cref="RequiresSignedInPersonAttribute"/>, each with the error code, rule and field it keeps
/// from its own former check; none of them is <see cref="InternalCommandAttribute"/> (a person must be able to send it); the
/// commands decided against (#813: <c>journal.*</c>, whose scheduled recurring journals G27/G28 keep working, and
/// <c>year-end.close</c>; #859: every other command of the issue's table) stay undeclared, and a schedule can hold them; and
/// each declared code is one its module defines, with texts. A new or removed declaration fails here until this snapshot
/// changes with it.
/// </summary>
public sealed class PersonOnlyCommandTests
{
    /// <summary>The declared commands with their codes, rules and fields (the decisions on #813 and #859), in ordinal order.</summary>
    private static readonly (string Command, string Code, string Rule, string? Field)[] Declared =
    [
        ("annual-report.record-filing", "annual-report.person-required", "file-by-person", null),
        ("bank-import.confirm", "bank-import.needs-person", "import-confirmed-by-person", "proposalId"),
        ("company.unarchive", "company.unarchive-needs-person", "person-required", null),
        ("e-invoice.connect-channel", "e-invoice.needs-person", "connected-by-person", null),
        ("e-invoice.disconnect-channel", "e-invoice.needs-person", "connected-by-person", null),
        ("payment-file.create", "payment-file.needs-person", "payment-file-by-person", null),
        ("payment-file.regenerate", "payment-file.needs-person", "payment-file-by-person", null),
        ("policy.set-second-person", "policy.person-required", "person-required", null), // second-person-setting decision 3 (#1107)
        ("vat.amend-return", "vat.person-required", "file-by-person", null),
        ("vat.file-return", "vat.person-required", "file-by-person", null),
        ("vat.set-first-period", "vat.person-required", "file-by-person", null),
        ("vendor.confirm-bank-account-change", "vendor.bank-account-change-needs-person", "confirm-by-person", null),
        ("vendor.record-bank-account-callback", "vendor.callback-needs-person", "callback-by-person", null),
        ("vendor.set-callback-phone", "vendor.callback-phone-needs-person", "callback-phone-by-person", "phone"),
        ("year-end.hard-close", "year-end.person-only", "person-only", "start"),
        ("year-end.reopen", "year-end.person-only", "person-only", "start"),
    ];

    /// <summary>
    /// The commands of #859's table that keep today's check, by name: a schedule, a follow-up or a person whose sign-in time
    /// is not known may still run each of them wherever its module lets them.
    /// </summary>
    private static readonly string[] KeepTheirOwnCheck =
    [
        // Recurring journals run from schedules. journal.post and journal.reverse have no check of their own any more (spec
        // agent-journals decision 1, #1105): the kernel holds an agent's for a person's approval.
        "journal.create-recurring", "journal.update-recurring", "journal.post-recurring",

        // The check is about some values only (an unblock, a VAT treatment, a series of a family), or lets an agent through
        // for a person; a declaration covers the whole command.
        "vendor.update", "vendor.accept-vat-treatment", "vendor.restore-version",
        "customer.update", "customer.accept-vat-treatment", "customer.restore-version",
        "number-series.define", "stock.post-count", "follow-up.set-settings",

        // The other person checks of modules and kernel; bank accounts are created by in-process seeds too (SM9).
        "bank-account.create", "bank-account.update", "email.send", "e-invoice.accept-duplicate", "e-invoice.assign-vendor",
        "planning.accept-proposals", "project-entry.approve", "project.set-billing-settings", "project.set-invoice-line-person",
        "company.set-details", "company.restore-details-version", "countrypack.acknowledge-update",
        "feature.enable", "feature.disable", "release-ring.set", "policy.update", "approval.approve", "approval.reject",
        "notice.dismiss", "rule-binding.set", "schema.add-field", "schema.update-field", "schema.remove-field",
        "person-data.erase", "person-data.export",
        "extensions.install", "extensions.uninstall", "extensions.set-ui-extension", "extensions.remove-ui-extension",
    ];

    /// <summary>
    /// Every command of every shipped module and the kernel's own (<c>company.unarchive</c> and <c>policy.update</c> are
    /// among those, and <see cref="ModuleCatalog.Commands"/> leaves them out), by contract name.
    /// </summary>
    private static Dictionary<string, Type> ShippedCommands()
    {
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        return catalog.Commands.Concat(catalog.KernelCommands).ToDictionary(c => c.Value, c => c.Key, StringComparer.Ordinal);
    }

    private static RequiresSignedInPersonAttribute? Declaration(Type commandType) =>
        commandType.GetCustomAttribute<RequiresSignedInPersonAttribute>(inherit: false);

    [Fact]
    public void Exactly_the_listed_commands_are_declared_with_their_own_codes_rules_and_fields()
    {
        var declared = ShippedCommands()
            .Select(c => (Command: c.Key, Declaration: Declaration(c.Value)))
            .Where(c => c.Declaration is not null)
            .OrderBy(c => c.Command, StringComparer.Ordinal)
            .Select(c => $"{c.Command} {c.Declaration!.Code} {c.Declaration.Rule} {c.Declaration.Field ?? "(no field)"}")
            .ToArray();

        Assert.Equal(Declared.Select(d => $"{d.Command} {d.Code} {d.Rule} {d.Field ?? "(no field)"}"), declared);
    }

    [Fact]
    public void The_commands_of_the_859_table_that_keep_their_own_check_are_shipped_and_not_declared()
    {
        var commands = ShippedCommands();
        var problems = KeepTheirOwnCheck
            .Select(name => !commands.TryGetValue(name, out var type) ? $"{name} is not a shipped command: the pin guards nothing."
                : Declaration(type) is { } declaration ? $"{name} is declared [RequiresSignedInPerson(\"{declaration.Code}\")]: #859 keeps its own check."
                : null)
            .Where(problem => problem is not null)
            .ToArray();

        Assert.Empty(problems);
    }

    [Fact]
    public void A_schedule_refuses_exactly_the_declared_commands_because_a_person_must_be_signed_in()
    {
        // What the declaration means for a schedule, over every shipped command: a signed-in person asks to schedule it. The
        // declared ones are refused for who must run them; for any other command, whatever else the schedule says about a
        // step without arguments, it is never that. The six of #813 were refused before #859 too.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));
        var person = TestContexts.SignedIn(DateTimeOffset.UtcNow);
        var noArguments = JsonSerializer.SerializeToElement(new { });

        var refused = ShippedCommands().Keys
            .Where(command =>
            {
                var schedule = new CreateSchedule(Guid.NewGuid(), "pin-859", "Pin", [new ScheduledStep(command, noArguments)], new Recurrence("0 12 * * *", "UTC"), Reason: "Pin of #859");
                return kernel.Simulate(person, CommandPlan.Of(schedule)).Errors.Any(e =>
                    (e.Code, e.Field, e.Rule) == (ScheduleErrorCodes.CommandNotSchedulable, "steps[0].command", RequiresSignedInPersonAttribute.DefaultRule));
            })
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(Declared.Select(d => d.Command), refused);
    }

    [Fact]
    public void No_declared_command_is_internal()
    {
        // An internal command is never sent by a person, so declaring one would make it impossible to run.
        var internals = ShippedCommands()
            .Where(c => Declaration(c.Value) is not null && InternalCommandAttribute.IsOn(c.Value))
            .Select(c => c.Key)
            .ToArray();

        Assert.Empty(internals);
    }

    [Fact]
    public void Journal_commands_and_the_year_end_close_are_not_declared()
    {
        // Not declared (orchestrator, #813): scheduled recurring journals keep working; an agent may close the year.
        var commands = ShippedCommands();
        var journal = commands.Where(c => c.Key.StartsWith("journal.", StringComparison.Ordinal)).ToArray();
        Assert.Contains(journal, c => c.Key == "journal.post");
        Assert.True(commands.ContainsKey("year-end.close"), "year-end.close is a shipped command.");

        Assert.All(journal.Append(new KeyValuePair<string, Type>("year-end.close", commands["year-end.close"])), c =>
            Assert.True(Declaration(c.Value) is null, $"{c.Key} must not be declared [RequiresSignedInPerson]."));
    }

    [Fact]
    public void Each_declared_code_is_an_error_code_its_module_defines_with_texts()
    {
        // The declaration names the command's existing code by text; a typo would refuse with a code nobody can explain.
        var commands = ShippedCommands();
        foreach (var (command, code, _, _) in Declared)
        {
            Assert.True(commands.TryGetValue(command, out var type), $"{command} is not a shipped command.");
            var constant = type!.Assembly.GetExportedTypes()
                .Where(t => t is { IsAbstract: true, IsSealed: true } && (t.Name.EndsWith("Errors", StringComparison.Ordinal) || t.Name.EndsWith("ErrorCodes", StringComparison.Ordinal)))
                .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
                .FirstOrDefault(f => f.IsLiteral && f.FieldType == typeof(string) && (string?)f.GetRawConstantValue() == code);
            Assert.True(constant is not null, $"{command}: {code} is not an error code constant of {type.Assembly.GetName().Name}.");
            var languages = constant!.GetCustomAttributes<TextAttribute>().Select(t => t.Language).Order(StringComparer.Ordinal).ToArray();
            Assert.True(languages.Contains("en") && languages.Contains("et"), $"{command}: {code} needs texts in en and et.");
        }
    }
}
