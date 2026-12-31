namespace NewDay.Kernel;

/// <summary>
/// The policy engine's surface (#32, spec docs/specs/slice-4/policy-engine.md decision 13): offers the kernel's
/// <c>policy.update</c>, <c>policy.set-second-person</c> (#1107), <c>approval.approve</c>, <c>approval.reject</c> and <c>notice.dismiss</c> on REST, MCP and the
/// UI (never <c>approval.request</c>, which only the kernel issues). The commands, the policy record and the approval and
/// notice streams themselves are kernel built-ins, so they exist in every catalog; the queue (<c>GET /queue</c>) lists the
/// pending approvals and open notices of the caller's company. A distribution installs this module to show and manage them.
/// </summary>
public sealed class PolicyModule : IModule
{
    /// <inheritdoc />
    public string Name => "policies";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Policies", "Reeglid", "Approval policies: what waits for a person's approval.", "Kinnitusreeglid: mis ootab kinnitamist."));
        builder
            .Surface<UpdatePolicy>()
            .Surface<SetSecondPerson>()
            .Surface<ApproveApproval>()
            .Surface<RejectApproval>()
            .Surface<DismissNotice>();
    }
}
