namespace NewDay.Plugins;

/// <summary>
/// The commands no extension sends as a follow-up or fills in values of (spec <c>docs/specs/wasm-plugin-host.md</c>, WPH39):
/// those about approvals, the policy, who may do what, schedules, extensions and which rule decides. People decide about
/// these. The whole family is reserved, so a new command of one is too until somebody decides otherwise
/// (<c>PluginCommandsTests</c> lists them one by one), and no extension may take such a name for its own.
/// </summary>
internal static class ReservedCommands
{
    /// <summary>The rule of a refusal.</summary>
    internal const string Rule = "reserved-command";

    private static readonly string[] Families = ["approval.", "extensions.", "identity.", "notice.", "policy.", "rule-binding.", "schedule."];

    /// <summary>True for a command of a reserved family, whether this server has it or not.</summary>
    /// <param name="command">The command's contract name.</param>
    internal static bool Contains(string command) => Families.Any(f => command.StartsWith(f, StringComparison.Ordinal));
}
