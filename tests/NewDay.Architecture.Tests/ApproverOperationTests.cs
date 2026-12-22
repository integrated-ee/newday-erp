using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> erratum E2 (#503): an internal command that waits for an approval can be
/// approved only when it declares <see cref="InternalCommandAttribute.ApproverOperation"/>. This is the snapshot of the shipped
/// commands that do; every other internal command stays closed to approvers. A new declaration opens a worker's command to
/// people, so it fails here until this list changes with it.
/// </summary>
public sealed class ApproverOperationTests
{
    /// <summary>The declared commands with the operation their approver needs and its scope.</summary>
    private static readonly (string Command, string Operation, string Scope)[] Declared =
    [
        ("documents.set-company-logo", "documents.upload-logo", "documents.admin"),
    ];

    [Fact]
    public void Exactly_the_listed_internal_commands_can_be_approved_with_an_operation_that_has_a_scope()
    {
        var shipped = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Commands
            .Where(c => InternalCommandAttribute.ApproverOperationOf(c.Key) is not null)
            .Select(c => (c.Value, InternalCommandAttribute.ApproverOperationOf(c.Key)!, ScopeCatalog.Default.ScopeFor(InternalCommandAttribute.ApproverOperationOf(c.Key)!)))
            .OrderBy(c => c.Value, StringComparer.Ordinal);

        Assert.Equal(Declared.Select(d => (d.Command, d.Operation, (string?)d.Scope)), shipped);
    }

    [Fact]
    public void A_command_without_the_declaration_has_no_approver_operation()
    {
        Assert.Null(InternalCommandAttribute.ApproverOperationOf(typeof(Modules.Documents.RecordDocumentRenderFailure)));
        Assert.Null(InternalCommandAttribute.ApproverOperationOf(typeof(Modules.Documents.ClearCompanyLogo)));
    }
}
