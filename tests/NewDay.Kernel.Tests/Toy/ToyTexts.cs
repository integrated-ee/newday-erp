namespace NewDay.Kernel.Tests.Toy;

/// <summary>
/// The catalogue texts of the toy module's refusals that suggest a command: <c>KernelProperties</c> runs require
/// a next step in every language for each (#281). The handlers raise these codes as string literals; the runtime check
/// matches by the code's value, so the texts may sit in any public static class of the module's assembly.
/// </summary>
public static class ToyTexts
{
    [Text("en", "The account does not exist.")]
    [Text("et", "Kontot pole.")]
    [NextStep("en", "Open the account first.")]
    [NextStep("et", "Ava esmalt konto.")]
    public const string AccountNotFound = "toy.account-not-found";

    [Text("en", "The account does not have enough money.")]
    [Text("et", "Kontol pole piisavalt raha.")]
    [NextStep("en", "Deposit the difference first.")]
    [NextStep("et", "Kanna puudu olev summa esmalt kontole.")]
    public const string InsufficientFunds = "toy.insufficient-funds";
}
