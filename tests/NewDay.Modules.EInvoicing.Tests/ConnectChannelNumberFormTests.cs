using NewDay.Kernel;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>docs/specs/e-invoice-channel-seams.md, 24i: how a named number is compared, and what a disconnect for one number leaves of another's agreement.</summary>
public sealed class ConnectChannelNumberFormTests
{
    private const string New = "87654321";

    [Theory]
    [InlineData(" " + CompanyRegNo + "\t", true)]
    [InlineData("1234 5678", false)]
    [InlineData("  ", false)]
    public void Spaces_around_a_named_number_are_not_part_of_it_and_spaces_inside_are(string named, bool accepted)
    {
        foreach (var disconnect in new[] { false, true })
        {
            var rig = new ConnectRig("live", more: [SetUp()]);
            Command command = disconnect ? new DisconnectEInvoiceChannel(Id(), "live", named) : new ConnectEInvoiceChannel(Id(), true, "live", named);

            var result = Run(rig.Kernel, command);

            Assert.Equal(accepted ? [] : ["e-invoice.registration-number-not-confirmed"], result.Errors.Select(e => e.Code));
            Assert.Equal(accepted ? CompanyRegNo : null, rig.State()?.PendingRegistrationNumber);
        }
    }

    [Fact]
    public async Task Ending_an_agreement_of_the_new_number_leaves_the_connection_of_the_old_one()
    {
        // An agreement for the new number may exist from before New Day. The old one still runs, so it must not go out of sight.
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync(detail: "Confirm it");
        rig.Card(New);

        await rig.Send.DeliverAsync(rig.AskDisconnect(number: New));

        Assert.Equal(New, rig.Channel.Asked[^1].Account.RegistrationNumber);
        Assert.Equal((true, CompanyRegNo, null, null), (rig.State()!.Connected, rig.State()!.RegistrationNumber, rig.State()!.Pending, rig.State()!.PendingRegistrationNumber));
        Assert.True((await rig.StatusAsync())!.Connection!.ConnectedForAnotherNumber);
    }

    [Fact]
    public async Task The_operator_is_not_given_the_vat_number_of_the_card_with_another_registration_number()
    {
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync();
        Assert.Equal(CompanyVatNo, rig.Channel.Asked[^1].Account.VatNumber);
        rig.Card(New);

        await rig.Send.DeliverAsync(rig.AskDisconnect(number: CompanyRegNo));

        Assert.Equal(new EInvoiceChannelAccount(Tenant, Company, CompanyRegNo, null), rig.Channel.Asked[^1].Account);
    }
}
