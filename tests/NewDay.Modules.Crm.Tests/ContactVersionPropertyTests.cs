using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R52: contacts are versioned master data (design rule 4, ADR 0006). Over random sequences of
/// updates, party links and unlinks and restores of contact K (CsCheck, in memory; simulate equals
/// execute, replay and audit come from <see cref="KernelProperties.Check"/>):
/// the versions are 1..n without gaps; each saved state carries its own version number; the current
/// state is the last version; no two consecutive versions have the same content (a change that changes
/// nothing saves nothing); a restore saves exactly the content of the version it names; a contact's
/// parties never repeat; and record changes publish no events.
/// </summary>
public sealed class ContactVersionPropertyTests
{
    private static readonly StreamId K = CrmStreams.Contact(Company, ContactK);
    private static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000f0f1");

    private static readonly Gen<Command> ContactCommand = Gen.OneOf(
        Gen.Select(Gen.Guid, Gen.OneOf<string?>(null, "+372 600 0000", "+372 611 1111", ""), Gen.OneOf<string?>(null, "Põhja Puit OÜ", "Põhja Puit AS"), (id, phone, name) =>
            (Command)new UpdateContact(id, ContactK, Name: name, Phone: phone is null ? null : Optional.Of(phone))),
        Gen.Select(Gen.Guid, Gen.OneOf<string?>(null, "info@pohjapuit.ee", "sales@pohjapuit.ee", ""), (id, email) => (Command)new UpdateContact(id, ContactK, Email: email is null ? null : Optional.Of(email))),
        Gen.Select(Gen.Guid, Gen.Bool, (id, customer) => (Command)(customer
            ? new LinkContactParty(id, ContactK, CrmPartyKinds.Customer, CustomerC)
            : new LinkContactParty(id, ContactK, CrmPartyKinds.Vendor, VendorV))),
        Gen.Select(Gen.Guid, Gen.Bool, (id, customer) => (Command)(customer
            ? new UnlinkContactParty(id, ContactK, CrmPartyKinds.Customer, CustomerC)
            : new UnlinkContactParty(id, ContactK, CrmPartyKinds.Vendor, VendorV))),
        Gen.Select(Gen.Guid, Gen.Long[1, 6], (id, version) => (Command)new RestoreContactVersion(id, ContactK, version)));

    [Fact]
    public void R52_contact_versions_are_gapless_whole_and_restorable()
    {
        // Guards the generator: without at least one accepted change per run the property proves little.
        var changed = 0;
        KernelProperties.Check(
            () => NewKernel(NewCompanyContact()),
            ContactCommand,
            kernel =>
            {
                Invariants(kernel);
                if (Versions(kernel, K).Length > 1)
                {
                    changed++;
                }
            },
            iterations: 80,
            maxLength: 12);

        Assert.True(changed > 0, "No random sequence changed the contact.");
    }

    private static void Invariants(InMemoryKernel kernel)
    {
        var versions = Versions(kernel, K);

        // Gapless, from 1, and each saved state names its own version.
        Assert.Equal(Enumerable.Range(1, versions.Length).Select(v => (long)v).ToArray(), versions.Select(v => v.Version).ToArray());
        Assert.All(versions, v => Assert.Equal(v.Version, Wire(v.State).GetProperty("version").GetInt64()));

        // The current state is the last version, whole.
        JsonEqual(versions[^1].State, kernel.State<ContactState>(K));

        // A change that changes nothing saves nothing.
        for (var i = 1; i < versions.Length; i++)
        {
            Assert.NotEqual(Content(versions[i - 1].State), Content(versions[i].State));
        }

        // Each party at most once.
        var parties = kernel.State<ContactState>(K)!.Parties;
        Assert.Equal(parties.Count, parties.Distinct().Count());

        // A restore saves the content of the version it names.
        foreach (var audit in kernel.Audit.Where(a => a.Command is RestoreContactVersion))
        {
            var restore = (RestoreContactVersion)audit.Command;
            var saved = versions.SingleOrDefault(v => v.CommandId == audit.CommandId);
            if (saved is not null)
            {
                Assert.Equal(Content(versions[(int)restore.Version - 1].State), Content(saved.State));
            }
        }

        // Records publish no events.
        Assert.DoesNotContain(kernel.Log, e => e.Stream == K);
    }

    /// <summary>A saved state's fields except its version number, as canonical JSON.</summary>
    private static string Content(object state) =>
        string.Join('|', Wire(state).EnumerateObject().Where(p => p.Name != "version").Select(p => p.Name + "=" + p.Value.GetRawText()));
}
