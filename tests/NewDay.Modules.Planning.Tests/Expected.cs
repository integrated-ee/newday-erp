using System.Text.Json.Nodes;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// MRP10's plan (docs/specs/planning.md §2), as <see cref="PlanningKit.RowText"/> and <see cref="PlanningKit.ProposalText"/>.
/// Several scenarios say "as MRP10" or change one thing of it; they compare against these.
/// </summary>
public static class Expected
{
    /// <summary>MRP10's four rows, in the read's order (level, item, demand order).</summary>
    public static string[] Mrp10Rows(GPlanDocs d) =>
    [
        $"{Door} sales-line {d.So1}/1 2026-12-14 10: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4, proposed P-1 4 => proposed",
        $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: reserved BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed",
        $"{Blank} planned-component P-1/1 2026-12-12 4: proposed P-2 4 => proposed",
        $"{Coil2000} planned-component P-2/1 2026-12-08 9: stock K-21 9 => covered",
    ];

    /// <summary>
    /// MRP10's proposals. P-2's excess is final (erratum PE6): it was made for MO-1/1's 1 (1 batch, excess 1); P-1/1 took
    /// that 1 and joined with 3, so P-2 serves 1 + 4 = 5 of its 6.
    /// </summary>
    public static string[] Mrp10Proposals(GPlanDocs d) =>
    [
        $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 4]",
        $"P-2 production {Blank} A q=6 batches=3 excess=1 start 2026-12-08 due 2026-12-09 for [{d.Mo1}/1 1, P-1/1 4]",
    ];

    public static readonly string[] Mrp10Scope = [$"{Door} 0", $"{Blank} 1", $"{Coil2000} 2"];

    /// <summary>A warning as "code {name=value, …}" without its field (the spec names a field only for some warnings).</summary>
    public static string CodeArgs(JsonObject warning)
    {
        var text = WarningText(warning);
        var field = Opt(warning, "field");
        var code = Txt(warning, "code");
        return code + text[(code.Length + 1 + (field?.Length ?? 0))..];
    }

    /// <summary>The plan's warnings as <see cref="CodeArgs"/>, sorted ordinal (the spec gives no order between warnings).</summary>
    public static string[] WarningsByCode(this Plan plan) =>
        [.. Arr(plan.Header, "warnings").Select(CodeArgs).Order(StringComparer.Ordinal)];

    /// <summary>The rows and proposals of a plan, for "the same plan" comparisons.</summary>
    public static string Whole(this Plan plan) =>
        string.Join("\n", plan.AllRows) + "\n--\n" + string.Join("\n", plan.AllProposals) + "\n--\n" + string.Join("\n", plan.Warnings);
}
