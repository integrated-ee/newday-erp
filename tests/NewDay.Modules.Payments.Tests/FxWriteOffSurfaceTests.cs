using System.Reflection;
using System.Text.Json;
using NewDay.Kernel;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec fx-payments-write-off FX30–FX31 on the payments module's own surface: the new members are labelled in English and
/// Estonian, <c>bankAmount</c> is money in the base currency, the module handles <c>settlement.write-off</c>, and the
/// designed payment forms place <c>bankAmount</c> right after the currency.
/// </summary>
public sealed class FxWriteOffSurfaceTests
{
    private static ModuleCatalog Catalog => ModuleCatalog.Build(AllModules());

    [Fact]
    public void FX30_the_payments_module_handles_settlement_write_off()
    {
        var handled = Catalog.Commands.Where(c => c.Key.Assembly == typeof(PaymentsModule).Assembly).Select(c => c.Value).ToArray();

        Assert.Contains("settlement.write-off", handled);
        Assert.Equal("settlement.write-off", Catalog.Commands[typeof(WriteOffOpenItem)]);
    }

    [Theory]
    [InlineData(typeof(RecordReceivedPayment), nameof(RecordReceivedPayment.BankAmount), "Amount in account currency", "Summa konto valuutas")]
    [InlineData(typeof(RecordMadePayment), nameof(RecordMadePayment.BankAmount), "Amount in account currency", "Summa konto valuutas")]
    [InlineData(typeof(PaymentApplication), nameof(PaymentApplication.WriteOffRemainder), "Write off the rest", "Kanna jääk maha")]
    [InlineData(typeof(SetPaymentSetup), nameof(SetPaymentSetup.WriteOffTolerance), "Write-off tolerance", "Mahakandmise lubatud piir")]
    [InlineData(typeof(SetPaymentSetup), nameof(SetPaymentSetup.WriteOffGainsAccount), "Write-off gains account", "Mahakandmise tulu konto")]
    [InlineData(typeof(SetPaymentSetup), nameof(SetPaymentSetup.WriteOffLossesAccount), "Write-off losses account", "Mahakandmise kulu konto")]
    [InlineData(typeof(WriteOffOpenItem), nameof(WriteOffOpenItem.Reason), "Reason", "Põhjus")]
    public void FX30_every_new_member_has_its_english_and_estonian_label(Type type, string member, string en, string et)
    {
        var parameter = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters().Single(p => p.Name == member);
        var labels = parameter.GetCustomAttributes<LabelAttribute>().ToDictionary(l => l.Language, l => l.Text, StringComparer.Ordinal);

        Assert.Equal((en, et), (labels["en"], labels["et"]));
    }

    [Fact]
    public void FX30_the_bank_amount_is_money_in_the_base_currency_not_in_the_payment_currency()
    {
        // [Money] without a currency field: the form shows it in the company's currency, the amount in the payment's.
        foreach (var type in new[] { typeof(RecordReceivedPayment), typeof(RecordMadePayment) })
        {
            var parameter = type.GetConstructors().Single().GetParameters().Single(p => p.Name == "BankAmount");
            var money = parameter.GetCustomAttribute<MoneyAttribute>();
            Assert.True(money is not null, $"{type.Name}.BankAmount must be [Money].");
            Assert.Null(money!.CurrencyField);
            Assert.Equal(typeof(decimal?), parameter.ParameterType);
        }
    }

    [Fact]
    public void FX30_settlement_write_off_is_labelled_in_both_languages()
    {
        var labels = typeof(WriteOffOpenItem).GetCustomAttributes<LabelAttribute>(inherit: false).ToDictionary(l => l.Language, l => l.Text, StringComparer.Ordinal);

        Assert.Equal(("Write off remainder", "Kanna jääk maha"), (labels["en"], labels["et"]));
    }

    [Theory]
    [InlineData(PaymentReadNames.ReceiveView)]
    [InlineData(PaymentReadNames.PayView)]
    public void FX31_the_payment_forms_place_the_bank_amount_right_after_the_currency(string viewId)
    {
        // [SCENARIO] FX31: the person paying a USD invoice by card types what the statement shows next to the currency.
        var view = Catalog.Views.Select(v => JsonElement.Parse(v)).Single(v => v.GetProperty("id").GetString() == viewId);
        var fields = view.GetProperty("sections").EnumerateArray()
            .SelectMany(s => s.GetProperty("fields").EnumerateArray())
            .Select(f => f.GetProperty("field").GetString())
            .ToList();

        var currency = fields.IndexOf("currency");
        Assert.True(currency >= 0, $"{viewId} places the currency.");
        Assert.Equal("bankAmount", fields.ElementAtOrDefault(currency + 1));
    }
}
