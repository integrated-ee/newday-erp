using System.Reflection;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Issue #813 ("an architecture test lists the commands that declare it"): the snapshot of the shipped commands declared
/// <see cref="RequiresSignedInPersonAttribute"/>, each with the error code and rule it keeps from its own former check; none
/// of them is <see cref="InternalCommandAttribute"/> (a person must be able to send it); the commands the orchestrator chose
/// not to declare (<c>journal.*</c>, whose scheduled recurring journals G27/G28 keep working, and <c>year-end.close</c>)
/// stay undeclared; and each declared code is one its module defines, with texts. A new or removed declaration fails here
/// until this snapshot changes with it.
/// </summary>
public sealed class PersonOnlyCommandTests
{
    /// <summary>The declared commands with their codes and rules (the orchestrator's decision on #813), in ordinal order.</summary>
    private static readonly (string Command, string Code, string Rule)[] Declared =
    [
        ("annual-report.record-filing", "annual-report.person-required", "file-by-person"),
        ("vat.amend-return", "vat.person-required", "file-by-person"),
        ("vat.file-return", "vat.person-required", "file-by-person"),
        ("vat.set-first-period", "vat.person-required", "file-by-person"),
        ("year-end.hard-close", "year-end.person-only", "person-only"),
        ("year-end.reopen", "year-end.person-only", "person-only"),
    ];

    /// <summary>Every command of every shipped module, by contract name.</summary>
    private static Dictionary<string, Type> ShippedCommands() =>
        ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Commands
            .ToDictionary(c => c.Value, c => c.Key, StringComparer.Ordinal);

    private static RequiresSignedInPersonAttribute? Declaration(Type commandType) =>
        commandType.GetCustomAttribute<RequiresSignedInPersonAttribute>(inherit: false);

    [Fact]
    public void Exactly_the_listed_commands_are_declared_with_their_own_codes_and_rules()
    {
        var declared = ShippedCommands()
            .Select(c => (Command: c.Key, Declaration: Declaration(c.Value)))
            .Where(c => c.Declaration is not null)
            .OrderBy(c => c.Command, StringComparer.Ordinal)
            .Select(c => $"{c.Command} {c.Declaration!.Code} {c.Declaration.Rule}")
            .ToArray();

        Assert.Equal(Declared.Select(d => $"{d.Command} {d.Code} {d.Rule}"), declared);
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
        foreach (var (command, code, _) in Declared)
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
