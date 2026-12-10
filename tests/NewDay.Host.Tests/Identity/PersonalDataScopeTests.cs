using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD49 (decision 5): erasing and exporting a person's data is the tenant
/// administrators' work, not the accountants': <c>person-data.*</c> needs <c>identity.admin</c>. The internal commands are
/// covered too, so they are refused as internal, not as unknown. No Docker.
/// </summary>
public sealed class PersonalDataScopeTests
{
    [Theory]
    [InlineData("person-data.erase")]
    [InlineData("person-data.export")]
    [InlineData("person-data.reapply-erasure")]
    [InlineData("person-data.shred-document-key")]
    public void Personal_data_commands_need_identity_admin(string contractName) =>
        Assert.Equal(NewDayScopes.IdentityAdmin, ScopeCatalog.Default.ScopeFor(contractName));

    [Fact]
    public void The_contract_names_are_the_ones_the_scope_covers_and_the_kernels_own_commands_are_internal()
    {
        Assert.Equal("person-data.erase", ContractNameAttribute.Of(typeof(ErasePersonalData)));
        Assert.Equal("person-data.export", ContractNameAttribute.Of(typeof(ExportPersonalData)));
        Assert.True(InternalCommandAttribute.IsOn(typeof(ReapplyPersonalDataErasure)));
        Assert.True(InternalCommandAttribute.IsOn(typeof(ShredPersonalDataDocumentKey)));
        Assert.False(InternalCommandAttribute.IsOn(typeof(ErasePersonalData)));
    }
}
