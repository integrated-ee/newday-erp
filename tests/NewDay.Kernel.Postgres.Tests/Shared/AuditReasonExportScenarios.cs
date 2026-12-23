using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.SharedKeyData;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD101-PD106 (#815) on both kernels: a person's export lists the reason and the source labels
/// of every command they are sealed for that person with, in full, with the command and the time it was committed.
/// </summary>
public abstract class AuditReasonExportScenarios(ISharedKeyKernelFactory factory)
{
    protected const string Reason = "Mari and Jaan agreed to the refund by phone";
    protected const string Label = "Call notes Mari Maasikas.txt";
    protected const string Group = "pd-test.post-group";

    protected PdClock Clock { get; } = new();

    protected async Task<SharedKeyKernel> StartAsync()
    {
        Clock.Now = PdData.Nov5;
        var kernel = await factory.StartAsync(Clock);
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ(), PdData.RegisterN());
        return kernel;
    }

    /// <summary>The export's reasons and labels of one command, in the export's order.</summary>
    protected static async Task<PersonalDataItem[]> ReasonsAsync(SharedKeyKernel kernel, Guid command, bool includeRestricted, params Guid[] people)
    {
        var export = await kernel.Pd.Export.ExportPersonalDataAsync(Ctx.Tenant, [.. people.Select(PdModule.Subject)], includeRestricted, Ct);
        Assert.DoesNotContain(export.Items, i => i.Value.StartsWith("pd1:", StringComparison.Ordinal) || i.Value.StartsWith("pd2:", StringComparison.Ordinal));
        return [.. export.Items.Where(i => i.Location == command.ToString("D") && i.Member.StartsWith("provenance.", StringComparison.Ordinal))];
    }

    protected static PersonalDataItem[] Expected(Guid command, string contract, DateTimeOffset at, bool restricted, params Guid[] people) =>
    [
        .. people.SelectMany(p => new[]
        {
            new PersonalDataItem(PdModule.Subject(p), PersonalDataSources.Command, command.ToString("D"), null, contract, "provenance.reason", Reason, restricted, at),
            new PersonalDataItem(PdModule.Subject(p), PersonalDataSources.Command, command.ToString("D"), null, contract, "provenance.sources[0].label", Label, restricted, at),
        }),
    ];

    [Fact]
    public async Task PD101_the_reason_of_a_command_about_one_person_is_listed_with_the_command_and_its_time()
    {
        // [SCENARIO] PD101
        await using var kernel = await StartAsync();
        var given = new PostGroup(PdData.Id(), [PdData.P], []);
        var without = new PostGroup(PdData.Id(), [PdData.P], []);
        var later = PdData.Nov5.AddDays(2);
        Clock.Now = later;
        await kernel.Under.GivenAsync(Person(Reason, Label), given);
        await kernel.Under.GivenAsync(Ctx with { Provenance = null }, without);

        Assert.Equal(Expected(given.CommandId, Group, later, false, PdData.P), await ReasonsAsync(kernel, given.CommandId, false, PdData.P));
        Assert.Empty(await ReasonsAsync(kernel, without.CommandId, false, PdData.P));
        Assert.Empty(await ReasonsAsync(kernel, given.CommandId, true, PdData.Q));
    }

    [Fact]
    public async Task PD102_a_reason_about_several_people_is_listed_in_full_for_each_of_them_and_for_nobody_the_command_only_read()
    {
        // [SCENARIO] PD102
        await using var kernel = await StartAsync();
        var both = new PostGroupWatching(PdData.Id(), [PdData.P], [PdData.Q], [PdData.N]);
        var onlyRead = new PostGroupWatching(PdData.Id(), [], [], [PdData.P]);
        await kernel.Under.GivenAsync(Person(Reason, Label), both, onlyRead);

        foreach (var exported in new[] { new[] { PdData.P }, new[] { PdData.Q }, new[] { PdData.P, PdData.Q }, new[] { PdData.P, PdData.N } })
        {
            Assert.Equal(
                Expected(both.CommandId, ContractNameAttribute.Of(typeof(PostGroupWatching))!, PdData.Nov5, false, [.. exported.Where(p => p != PdData.N)]),
                await ReasonsAsync(kernel, both.CommandId, false, exported));
        }

        Assert.Empty(await ReasonsAsync(kernel, both.CommandId, true, PdData.N));

        // It stores nothing about P: its reason is kept as written and belongs to nobody.
        Assert.Empty(await ReasonsAsync(kernel, onlyRead.CommandId, true, PdData.P));
    }

    [Fact]
    public async Task PD103_a_reason_is_not_listed_once_one_of_its_people_is_erased_and_during_retention_only_as_restricted_data()
    {
        // [SCENARIO] PD103
        await using var kernel = await StartAsync();
        var shared = new PostGroup(PdData.Id(), [PdData.P, PdData.Q], []);
        var ofP = new PostGroup(PdData.Id(), [PdData.P], []);
        var ofQ = new PostGroup(PdData.Id(), [], [PdData.Q]);
        await kernel.Under.GivenAsync(Person(Reason, Label), shared, ofP, ofQ);
        await EraseAsync(kernel, Clock, PdData.InRetention, PdData.P);

        Assert.Empty(await ReasonsAsync(kernel, ofP.CommandId, false, PdData.P));
        Assert.Equal(Expected(ofP.CommandId, Group, PdData.Nov5, true, PdData.P), await ReasonsAsync(kernel, ofP.CommandId, true, PdData.P));
        Assert.Empty(await ReasonsAsync(kernel, shared.CommandId, false, PdData.P, PdData.Q));
        Assert.Empty(await ReasonsAsync(kernel, shared.CommandId, true, PdData.Q));
        Assert.Equal(Expected(shared.CommandId, Group, PdData.Nov5, true, PdData.P, PdData.Q), await ReasonsAsync(kernel, shared.CommandId, true, PdData.P, PdData.Q));

        Clock.Now = PdData.ErasureDay;
        await kernel.Pd.Maintenance.RunPersonalDataMaintenanceAsync(Ct);

        Assert.Empty(await ReasonsAsync(kernel, ofP.CommandId, true, PdData.P));
        Assert.Empty(await ReasonsAsync(kernel, shared.CommandId, true, PdData.P, PdData.Q));

        // Every share is needed, so the shared reason is gone for Q too; what is about Q alone stays.
        Assert.Empty(await ReasonsAsync(kernel, shared.CommandId, true, PdData.Q));
        Assert.Equal(Expected(ofQ.CommandId, Group, PdData.Nov5, false, PdData.Q), await ReasonsAsync(kernel, ofQ.CommandId, false, PdData.Q));
    }

    [Fact]
    public async Task PD104_a_request_for_approval_lists_its_reason_once_and_the_approved_command_lists_it_too()
    {
        // [SCENARIO] PD104
        await using var kernel = await StartAsync();
        await kernel.Under.GivenAsync(PdData.Person(Clock), ApprovalRule());
        var group = new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]);
        var (approval, request) = await ProposeAsync(kernel, group, Reason, Label);

        var requested = Expected(request, "approval.request", PdData.Nov5, false, PdData.P);
        Assert.Equal(requested, await ReasonsAsync(kernel, request, false, PdData.P));
        Assert.Empty(await ReasonsAsync(kernel, group.CommandId, false, PdData.P));

        var later = PdData.Nov5.AddDays(1);
        Clock.Now = later;
        await ApproveAsync(kernel, Clock, approval);

        Assert.Equal(requested, await ReasonsAsync(kernel, request, false, PdData.P));
        Assert.Equal(Expected(group.CommandId, Group, later, false, PdData.P), await ReasonsAsync(kernel, group.CommandId, false, PdData.P));
    }
}

public sealed class InMemoryAuditReasonExportScenarios() : AuditReasonExportScenarios(new InMemorySharedKeyKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresAuditReasonExportScenarios(PostgresServer server) : AuditReasonExportScenarios(new PostgresSharedKeyKernelFactory(server))
{
    [Fact]
    public async Task PD105_a_reason_stored_before_the_shared_form_is_listed_for_each_of_its_people()
    {
        // [SCENARIO] PD105
        await using var kernel = await StartAsync();
        var old = new PostGroupWatching(PdData.Id(), [PdData.P], [PdData.Q], [PdData.N]);
        await kernel.Under.GivenAsync(Person(Reason, Label), old);
        await SharedKeyDb.WriteOldNestedAsync(
            kernel.ConnectionString!,
            kernel.Keys,
            [StoredCopy.Audit(old.CommandId)],
            [(TextAt.Reason, Reason), (TextAt.Label(0), Label)],
            (PdData.P, Document),
            (PdData.Q, Master));

        var contract = ContractNameAttribute.Of(typeof(PostGroupWatching))!;
        Assert.Equal(Expected(old.CommandId, contract, PdData.Nov5, false, PdData.P), await ReasonsAsync(kernel, old.CommandId, false, PdData.P));
        Assert.Equal(Expected(old.CommandId, contract, PdData.Nov5, false, PdData.P, PdData.Q), await ReasonsAsync(kernel, old.CommandId, false, PdData.P, PdData.Q, PdData.N));
        Assert.Empty(await ReasonsAsync(kernel, old.CommandId, true, PdData.N));
    }

    [Fact]
    public async Task PD106_a_reason_whose_key_is_lost_is_a_fault_of_the_export_until_an_erasure_explains_it()
    {
        // [SCENARIO] PD106
        await using var kernel = await StartAsync();
        var shared = new PostGroup(PdData.Id(), [PdData.P], [PdData.Q, PdData.N]);
        await kernel.Under.GivenAsync(Person(Reason, Label), shared);
        Assert.Equal(Expected(shared.CommandId, Group, PdData.Nov5, false, PdData.N), await ReasonsAsync(kernel, shared.CommandId, false, PdData.N));
        Assert.True(await SharedKeyDb.DeleteKeyRowsAsync(kernel.KeysConnectionString!, PdData.P) > 0, "The test must delete P's key rows.");

        await using var fresh = await kernel.RestartAsync();
        var fault = await Assert.ThrowsAsync<PersonalDataKeyMissingException>(() => ReasonsAsync(fresh, shared.CommandId, false, PdData.N));
        Assert.Contains(shared.CommandId.ToString("D"), fault.Message, StringComparison.Ordinal);

        await EraseAsync(fresh, Clock, PdData.ErasureDay, PdData.Q);

        Assert.Empty(await ReasonsAsync(fresh, shared.CommandId, true, PdData.N));
    }
}
