using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD41 (decision 7): the local erasure log is a folder outside the tenant
/// database. It fails closed: a missing file is a missing header, never "no erasures"; a changed, removed or reordered
/// line breaks the hash chain. What one instance wrote, a new instance reads (a restart, a restored database). No Docker.
/// </summary>
public sealed class FilePersonalDataErasureLogTests : IDisposable
{
    private static readonly TenantId Tenant = new(new Guid("00000000-0000-4000-8000-0000000000e1"));

    private static readonly DateTimeOffset At = new(2034, 1, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "newday-erasure-log-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static PersonalDataErasure Erasure(PersonalDataSubject subject, PersonalDataKeyKind key) => new(Tenant, subject, key, Guid.NewGuid(), At);

    [Fact]
    public async Task PD41_a_missing_file_is_a_missing_header_and_nothing_is_read_or_appended()
    {
        var log = new FilePersonalDataErasureLog(_folder);

        Assert.Null(await log.HeadAsync(Tenant, Ct));
        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => log.ReadAsync(Tenant, Ct));
        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => log.AppendAsync(Erasure(new("customer", Guid.NewGuid()), PersonalDataKeyKind.Master), Ct));
    }

    [Fact]
    public async Task PD41_entries_survive_a_new_instance_chained_in_order_once_per_subject_and_key()
    {
        var p = new PersonalDataSubject("customer", Guid.NewGuid());
        var log = new FilePersonalDataErasureLog(_folder);
        var header = Sha256Hex($"newday-erasure-log/v1/{Tenant}");
        Assert.Equal(new PersonalDataErasureLogHead(Tenant, 0, header), await log.CreateAsync(Tenant, Ct));
        var master = await log.AppendAsync(Erasure(p, PersonalDataKeyKind.Master), Ct);
        var document = await log.AppendAsync(Erasure(p, PersonalDataKeyKind.Document), Ct);
        Assert.Equal(master, await log.AppendAsync(Erasure(p, PersonalDataKeyKind.Master), Ct));

        var reopened = new FilePersonalDataErasureLog(_folder);
        Assert.Equal([master, document], await reopened.ReadAsync(Tenant, Ct));
        Assert.Equal((header, master.Hash), (master.PreviousHash, document.PreviousHash));
        Assert.Equal(new PersonalDataErasureLogHead(Tenant, 2, document.Hash), await reopened.HeadAsync(Tenant, Ct));
        Assert.Null(await reopened.HeadAsync(new TenantId(Guid.NewGuid()), Ct));
    }

    [Theory]
    [InlineData("change")]
    [InlineData("remove")]
    [InlineData("swap")]
    public async Task PD41_a_changed_removed_or_reordered_line_breaks_the_chain(string damage)
    {
        var log = new FilePersonalDataErasureLog(_folder);
        await log.CreateAsync(Tenant, Ct);
        var p = new PersonalDataSubject("customer", Guid.NewGuid());
        var q = new PersonalDataSubject("contact", Guid.NewGuid());
        await log.AppendAsync(Erasure(p, PersonalDataKeyKind.Master), Ct);
        await log.AppendAsync(Erasure(q, PersonalDataKeyKind.Master), Ct);
        await log.AppendAsync(Erasure(q, PersonalDataKeyKind.Document), Ct);
        var file = log.FileOf(Tenant);
        var lines = (await File.ReadAllLinesAsync(file, Ct)).ToList();
        switch (damage)
        {
            case "change":
                lines[1] = lines[1].Replace(p.Id.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal);
                break;
            case "remove":
                lines.RemoveAt(2);
                break;
            default:
                (lines[2], lines[3]) = (lines[3], lines[2]);
                break;
        }

        await File.WriteAllLinesAsync(file, lines, Ct);

        var reopened = new FilePersonalDataErasureLog(_folder);
        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => reopened.ReadAsync(Tenant, Ct));
        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => reopened.HeadAsync(Tenant, Ct));
    }
}
