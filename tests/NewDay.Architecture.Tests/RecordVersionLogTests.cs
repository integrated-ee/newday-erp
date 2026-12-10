using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec e-invoicing N111 (#194 items 80 and 84): auto-send is decided at posting, so no module needs to know when a
/// setting's record version committed. Kernel.Abstractions no longer offers the record change log to modules
/// (<c>IRecordVersionLog</c> and its <c>ReadRecordVersionsAsync</c>); the kernel's own history (<c>IKernelHistory</c>)
/// keeps reading record versions for explain and record history.
/// </summary>
public sealed class RecordVersionLogTests
{
    [Fact]
    public void N111_kernel_abstractions_offer_modules_no_record_version_log()
    {
        // [SCENARIO] N111
        var exported = typeof(Command).Assembly.GetExportedTypes();

        Assert.DoesNotContain(exported, t => t.Name == "IRecordVersionLog");
        Assert.DoesNotContain(exported.SelectMany(t => t.GetMethods()), m => m.Name == "ReadRecordVersionsAsync");
    }

    [Fact]
    public void N111_the_e_invoicing_module_reads_no_record_versions()
    {
        // [SCENARIO] N111: no call to ReadRecordVersionsAsync (through any interface) is compiled into the module, so no
        // e-invoicing decision rests on when a setting's version committed.
        using var file = File.OpenRead(typeof(EInvoicingModule).Assembly.Location);
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();

        var called = metadata.MemberReferences.Select(h => metadata.GetString(metadata.GetMemberReference(h).Name)).ToArray();

        Assert.NotEmpty(called);
        Assert.DoesNotContain("ReadRecordVersionsAsync", called);
    }
}
