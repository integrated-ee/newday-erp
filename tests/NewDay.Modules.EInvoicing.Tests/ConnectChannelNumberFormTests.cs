using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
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
    public void Spaces_around_the_number_on_the_card_are_not_part_of_it()
    {
        // The number a company was created with is kept as it was typed, unlike the one in its details.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(environment: "live"), new OnboardingDescriptions("live")]), new TestClock(Start));
        Given(kernel, Person, [.. Basics([SetUp()]).Where(c => c is not SetCompanyDetails).Select(c => c is CreateCompany company ? company with { RegistrationNo = $"  {CompanyRegNo} " } : c)]);

        RunOk(kernel, new ConnectEInvoiceChannel(Id(), true, "live", CompanyRegNo));

        Assert.Equal(CompanyRegNo, Assert.IsType<EInvoiceChannelConnectRequested>(kernel.Log[^1].Event).RegistrationNumber);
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
    public async Task ES58g_an_agreement_that_went_out_of_sight_is_ended_with_the_old_number_on_the_card()
    {
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync();
        rig.Card(New);
        await rig.Send.DeliverAsync(rig.AskConnect(number: New));
        Assert.Equal((true, New, false), ((await rig.StatusAsync())!.Connection!.Connected, (await rig.StatusAsync())!.Connection!.RegistrationNumber, (await rig.StatusAsync())!.Connection!.ConnectedForAnotherNumber));

        rig.Card(CompanyRegNo);
        await rig.Send.DeliverAsync(rig.AskDisconnect(number: CompanyRegNo));
        rig.Card(New);

        Assert.Equal((EInvoiceConnectionOperation.Disconnect, CompanyRegNo), (rig.Channel.Asked[^1].Operation, rig.Channel.Asked[^1].Account.RegistrationNumber));
        Assert.Equal((true, New), ((await rig.StatusAsync())!.Connection!.Connected, (await rig.StatusAsync())!.Connection!.RegistrationNumber));
    }

    [Fact]
    public async Task ES58h_an_agreement_whose_answer_was_lost_is_ended_only_with_the_old_number_on_the_card()
    {
        var rig = ConnectRig.Create();
        rig.Dead = true;
        await Record.ExceptionAsync(() => rig.Send.DeliverAsync(rig.AskConnect()));
        rig.Dead = false;
        rig.Card(New);
        await rig.Send.RoundsUntilAsync(Start.AddMinutes(20));
        Assert.Single(rig.Channel.Asked);
        Assert.Equal((false, null), (rig.State()!.Connected, rig.State()!.Pending));
        var old = new DisconnectEInvoiceChannel(Id(), RegistrationNumber: CompanyRegNo);
        Assert.Equal("e-invoice.registration-number-not-confirmed", Assert.Single(Run(rig.Kernel, old).Errors).Code);

        rig.Card(CompanyRegNo);
        await rig.Send.DeliverAsync(rig.AskDisconnect(number: CompanyRegNo));

        Assert.Equal((EInvoiceConnectionOperation.Disconnect, CompanyRegNo), (rig.Channel.Asked[^1].Operation, rig.Channel.Asked[^1].Account.RegistrationNumber));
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
