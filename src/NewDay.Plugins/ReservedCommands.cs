namespace NewDay.Plugins;

/// <summary>
/// The commands no extension sends as a follow-up or fills in values of (spec <c>docs/specs/wasm-plugin-host.md</c>, WPH39):
/// those about approvals, the policy, who may do what, people's data, schedules, extensions, which rule decides, features and
/// releases, custom fields, archiving a company and correcting its country. People and our own modules decide about these. A family is reserved whole, so
/// a new command of one is too until somebody decides otherwise, and no extension takes such a name for its own. Of
/// <c>company.</c> only the three named are reserved. <c>PluginCommandsTests</c> sorts every family of commands there is.
/// </summary>
internal static class ReservedCommands
{
    /// <summary>The rule of a refusal.</summary>
    internal const string Rule = "reserved-command";

    private static readonly string[] Families =
    [
        "approval.", "extensions.", "feature.", "identity.", "notice.", "person-data.", "policy.", "release-ring.", "rule-binding.", "schedule.", "schema.",
    ];

    private static readonly string[] Commands = ["company.archive", "company.set-country", "company.unarchive"];

    /// <summary>True for a command of a reserved family, whether this server has it or not, and for one reserved by its name.</summary>
    /// <param name="command">The command's contract name.</param>
    internal static bool Contains(string command) =>
        Commands.Contains(command, StringComparer.Ordinal) || Families.Any(f => command.StartsWith(f, StringComparison.Ordinal));
}
