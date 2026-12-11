using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md CA23 and CA24 with the personal-data toy module (docs/specs/slice-4/personal-data.md,
/// "Test data") on the in-memory kernel: a person's right to erasure and export does not wait for a company to be
/// unarchived, and an archive never shelters personal data. No Docker.
/// </summary>
public sealed class CompanyArchivePersonalDataTests
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    private readonly PdClock _clock = new();

    /// <summary>P registered (e-mail changed), Q registered, S-1 posted to P and paid, all in company A; then A archived.</summary>
    private async Task<PdKernel> ArchivedWithPAsync()
    {
        _clock.Now = PdData.Nov5;
        var kernel = await new InMemoryPdKernelFactory().StartAsync(_clock);
        await kernel.Under.GivenAsync(PdData.RegisterP(), new ChangePersonEmail(PdData.Id(), PdData.P, PdData.PNewEmail), PdData.RegisterQ(), PdData.SaleS1(), PdData.PayS1());
        return kernel;
    }

    private static async Task ArchiveAsync(PdKernel kernel, CompanyId company) =>
        await kernel.Under.GivenAsync(Ctx with { Company = company }, new ArchiveCompany(PdData.Id()));

    [Fact]
    public async Task CA23_an_erasure_asked_for_from_inside_an_archived_company_is_accepted()
    {
        await using var kernel = await ArchivedWithPAsync();
        await ArchiveAsync(kernel, Ctx.Company);
        _clock.Now = PdData.ErasureDay;

        var result = await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ErasePersonalData(PdData.Id(), [PdData.Ref(PdData.P)]));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Contains(result.Events, e => e.Event is PersonalDataErased);
        var p = await kernel.Under.StateAsync<PdPerson>(PdModule.Person(PdData.P));
        Assert.Equal((Erased, Erased), (p?.Name, p?.Email));
        Assert.Equal(PdData.QName, (await kernel.Under.StateAsync<PdPerson>(PdModule.Person(PdData.Q)))?.Name);
    }

    [Fact]
    public async Task CA23_an_export_asked_for_from_inside_an_archived_company_is_accepted()
    {
        await using var kernel = await ArchivedWithPAsync();
        await ArchiveAsync(kernel, Ctx.Company);
        _clock.Now = PdData.InRetention;

        var result = await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ExportPersonalData(PdData.Id(), [PdData.Ref(PdData.P)]));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        var emitted = Assert.Single(result.Events);
        Assert.Equal(new PersonalDataExported(PdModule.PersonKind, PdData.P, new DateOnly(2027, 2, 1), false), emitted.Event);
    }

    [Fact]
    public async Task CA23_control_a_module_command_in_the_archived_company_is_still_refused()
    {
        // The exemption is the personal-data commands', not the context's: the toy module's own command is gated.
        await using var kernel = await ArchivedWithPAsync();
        await ArchiveAsync(kernel, Ctx.Company);

        var result = await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ChangePersonEmail(PdData.Id(), PdData.P, "late@example.test"));

        Assert.False(result.Committed);
        Assert.Equal(CompanyArchiveErrorCodes.Archived, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public async Task CA24_an_erasure_asked_for_in_another_company_reaches_the_data_written_in_the_archived_one()
    {
        // P's records were written in A; contact C, the same human, in B. A is archived; the caller names B.
        await using var kernel = await ArchivedWithPAsync();
        await kernel.Under.GivenAsync(Ctx with { Company = CompanyB }, new RegisterContact(PdData.Id(), PdData.C, "Mari M.", PdData.PNewEmail, [PdData.P]));
        await ArchiveAsync(kernel, Ctx.Company);
        _clock.Now = PdData.ErasureDay;

        var result = await kernel.Under.ExecuteAsync(
            PdData.Person(_clock) with { Company = CompanyB },
            new ErasePersonalData(PdData.Id(), [new(PdModule.ContactKind, PdData.C), PdData.Ref(PdData.P)]));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        var p = await kernel.Under.StateAsync<PdPerson>(PdModule.Person(PdData.P));
        Assert.Equal((Erased, Erased, Erased), (p?.Name, p?.Email, p?.Address));
        Assert.Equal(Erased, (await kernel.Under.StateAsync<PdContact>(PdModule.Contact(PdData.C)))?.Name);
        Assert.Equal(PersonalDataKeyStatus.Erased, await kernel.KeyStatusAsync(PdData.P));
    }
}
