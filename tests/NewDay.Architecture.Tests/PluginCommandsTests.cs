using System.Text.Json;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Plugins;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md erratum #854, WPH38, WPH39 and WPH41, over every command of the shipped server: a plugin sends what
/// a caller from outside may send, with the values that caller may give, but for a few families that no plugin sends or fills in.
/// </summary>
public sealed class PluginCommandsTests
{
    // Both lists are written here on purpose, not taken from the code: a new command of these families fails until someone decides whether
    // a plugin may send it, and one that leaves its family fails too.
    private static readonly string[] Families = ["approval.", "extensions.", "identity.", "notice.", "policy.", "rule-binding.", "schedule."];

    private static readonly string[] Refused =
    [
        "approval.approve",
        "approval.reject",
        "approval.request",
        "extensions.install",
        "extensions.remove-ui-extension",
        "extensions.set-ui-extension",
        "extensions.uninstall",
        "identity.accept-invitation",
        "identity.assign-role",
        "identity.cancel-invitation",
        "identity.define-permission-set",
        "identity.define-role",
        "identity.invite-person",
        "identity.issue-invitation-link",
        "identity.remove-role",
        "identity.revoke-membership",
        "notice.dismiss",
        "policy.update",
        "rule-binding.set",
        "schedule.create",
        "schedule.pause",
        "schedule.record-run",
        "schedule.resume",
        "schedule.update",
    ];

    private static readonly string[] Allowed = [];

    private static readonly Lazy<ModuleCatalog> Shipped = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static string[] Commands => [.. Shipped.Value.Commands.Values.Concat(Shipped.Value.KernelCommands.Values).Distinct().Order(StringComparer.Ordinal)];

    private static bool InFamily(string command) => Families.Any(f => command.StartsWith(f, StringComparison.Ordinal));

    /// <summary>The rule an empty input of <paramref name="command"/> breaks: about the command, if a plugin may not send it at all.</summary>
    private static string? RuleOf(string command) => PluginCommandReader.Read(Shipped.Value, command, JsonElement.Parse("{}")).Problem?.Rule;

    [Fact]
    public void WPH38_a_plugin_sends_only_what_a_caller_from_outside_may_send()
    {
        // [SCENARIO] WPH38: the contract is what REST and MCP offer; an internal command is in it, marked so.
        var offered = ContractSet.Generate(Shipped.Value).Commands.Where(c => !c.Internal).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var others = Commands.Where(c => !offered.Contains(c)).ToArray();

        Assert.Equal([], others.Where(c => RuleOf(c) is not ("command-offered" or "internal-command" or "reserved-command")));
        Assert.Equal([], offered.Where(c => !InFamily(c) && RuleOf(c) != "schema").Order(StringComparer.Ordinal));

        // The kernel has commands no module offers, so the first check is about something.
        Assert.Contains("record.restore-version", others);
        Assert.Contains("period.open", others);
        Assert.Contains("period.soft-close", others);
    }

    [Fact]
    public void WPH39_every_command_about_approvals_policies_access_schedules_extensions_and_rules_is_sorted()
    {
        // [SCENARIO] WPH39
        Assert.Equal(Refused.Concat(Allowed).Order(StringComparer.Ordinal), Commands.Where(InFamily));
        Assert.Equal([], Refused.Where(c => RuleOf(c) != "reserved-command"));
        Assert.Equal([], Allowed.Where(c => RuleOf(c) == "reserved-command"));
    }

    [Fact]
    public void WPH41_every_number_whose_decimals_are_counted_over_rest_is_counted_for_a_plugin_too()
    {
        // [SCENARIO] WPH41: each member with a scale in the contract, wherever it is in the command, given one decimal too many.
        var numbers = (
            from command in ContractSet.Generate(Shipped.Value).Commands
            from field in command.Fields
            where field.Scale is not null && field.Custom is null
            let input = At(field.Path, "0." + new string('0', field.Scale!.Value) + "1")
            let found = PluginCommandReader.TooPrecise(Shipped.Value.CommandType(command.Name)!, JsonElement.Parse(input)).Select(p => (p.Rule, p.Member)).ToArray()
            select (Name: command.Name + " " + field.Path, Counted: found is [("scale", { } member)] && member == field.Path.Replace("[]", "[0]", StringComparison.Ordinal))).ToArray();

        Assert.Equal([], numbers.Where(n => !n.Counted).Select(n => n.Name));
        Assert.Contains("sales.post-invoice lines[].unitPrice", numbers.Select(n => n.Name));
    }

    /// <summary>A command's JSON with one value, at a path of its contract such as <c>lines[].unitPrice</c>.</summary>
    private static string At(string path, string value)
    {
        var dot = path.IndexOf('.', StringComparison.Ordinal);
        var name = dot < 0 ? path : path[..dot];
        var inner = dot < 0 ? value : At(path[(dot + 1)..], value);
        return name.EndsWith("[]", StringComparison.Ordinal) ? $$"""{"{{name[..^2]}}":[{{inner}}]}""" : $$"""{"{{name}}":{{inner}}}""";
    }
}
