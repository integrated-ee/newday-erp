using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Payments;

namespace NewDay.Host.Tests.BankRules;

/// <summary><c>toy.set-bank-hint-json</c>: saves <c>toy-bank-hint/{company}:{bankReference}</c> with a match as JSON.</summary>
[ContractName("toy.set-bank-hint-json")]
public sealed record SetToyBankHintJson(Guid CommandId, string BankReference, string MatchJson) : Command(CommandId);

/// <summary>The state of <c>toy-bank-hint/{company}:{bankReference}</c> on the host rig: the match as kernel JSON.</summary>
public sealed record ToyBankHintJson(string MatchJson);

/// <summary>
/// G-TOY-BANK of docs/specs/bank-entry-rules.md for the host rig: <c>toy.hint</c> and <c>toy.wrong-direction</c> on
/// <c>bank.entry-proposal</c>, with the titles <i>Toy hint</i> and <i>Toy wrong direction</i>. The host test project does
/// not compile the Banking tests' toys, and the slot's request and result types are new with #549, so the providers are
/// registered by reflection over the public types the spec names (<c>BankSlots.EntryProposal</c>,
/// <c>BankEntryProposalRequest</c>, <c>BankEntryProposalResult</c>): this file compiles before and after they exist, and
/// registering throws <see cref="NotImplementedException"/> until they do.
/// </summary>
public sealed class BankRuleHostToys : IModule
{
    public const string ModuleName = "toy.bank-rules";
    public const string HintCategory = "toy-bank-hint";
    public const string Hint = "toy.hint";
    public const string HintTitle = "Toy hint";
    public const string WrongDirection = "toy.wrong-direction";
    public const string WrongDirectionTitle = "Toy wrong direction";

    public string Name => ModuleName;

    public static StreamId HintOf(CompanyId company, string bankReference) => StreamId.For(HintCategory, company.Value.ToString("D") + ":" + bankReference);

    /// <summary>A match as the slot's result carries it (kind, rule, party, payment, applications), as kernel JSON.</summary>
    public static string Match(BankProposalKind kind, string rule, PartyRef? party, string? paymentNo, IReadOnlyList<PaymentApplication> applications)
    {
        // BankEntryProposal has the match's five members first; the members #549 adds after them are dropped.
        var node = Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(new BankEntryProposal(kind, rule, party, paymentNo, applications), KernelJson.Options));
        var keep = new[] { "Kind", "Rule", "Party", "PaymentNo", "Applications" }.Select(Prop).ToHashSet(StringComparer.Ordinal);
        foreach (var key in node.Select(p => p.Key).Where(k => !keep.Contains(k)).ToArray())
        {
            node.Remove(key);
        }

        return node.ToJsonString();
    }

    private static string Prop(string name) => KernelJson.Options.PropertyNamingPolicy?.ConvertName(name) ?? name;

    private static Type BankType(string name) =>
        typeof(BankModule).Assembly.GetType("NewDay.Modules.Banking." + name)
            ?? throw new NotImplementedException($"#549: the public type NewDay.Modules.Banking.{name} of docs/specs/bank-entry-rules.md does not exist yet.");

    private static RuleProviderDefinition Def(string name, string title) => new(name, ModuleTexts.Of(title, title), ModuleTexts.Of(title + ".", title + "."));

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Record<ToyBankHintJson>(HintCategory)
            .Handle<SetToyBankHintJson>((c, reads) => Decision.Save(HintOf(reads.Context.Company, c.BankReference), new ToyBankHintJson(c.MatchJson)));

        var request = BankType("BankEntryProposalRequest");
        var result = BankType("BankEntryProposalResult");
        var slots = BankType("BankSlots");
        var slot = slots.GetProperty("EntryProposal", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? slots.GetField("EntryProposal", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? throw new NotImplementedException("#549: BankSlots.EntryProposal does not exist yet.");
        var rule = typeof(IModuleBuilder).GetMethods().Single(m => m.Name == nameof(IModuleBuilder.Rule) && m.IsGenericMethodDefinition).MakeGenericMethod(request, result);
        var toy = typeof(JsonToy<,>).MakeGenericType(request, result);

        Func<object, IReadContext, string?> hint = (req, reads) =>
            Member<string?>(req, "BankReference") is { } reference && reads.Get<ToyBankHintJson>(HintOf(Member<CompanyId>(req, "Company"), reference)) is { } h
                ? h.MatchJson
                : null;
        var vendorV = Match(BankProposalKind.RecordMade, "custom", global::NewDay.Modules.Purchasing.PurchaseStreams.Party(BankRuleHostGivens.VendorV), null, []);
        Func<object, IReadContext, string?> wrong = (_, _) => vendorV;

        rule.Invoke(builder, [slot, Def(Hint, HintTitle), Activator.CreateInstance(toy, hint)]);
        rule.Invoke(builder, [slot, Def(WrongDirection, WrongDirectionTitle), Activator.CreateInstance(toy, wrong)]);
    }

    private static T Member<T>(object value, string name) =>
        (T)(value.GetType().GetProperty(name)?.GetValue(value) ?? default(T)!);

    /// <summary>Answers the match JSON <c>answer</c> gives, or <c>previous</c> when it gives none.</summary>
    private sealed class JsonToy<TRequest, TResult>(Func<object, IReadContext, string?> answer) : IChainedProvider<TRequest, TResult>
        where TRequest : notnull
    {
        public TResult Provide(TRequest request, TResult previous, IReadContext reads) =>
            answer(request, reads) is { } match
                ? JsonSerializer.Deserialize<TResult>($"{{\"{Prop("Match")}\":{match}}}", KernelJson.Options)!
                : previous;
    }
}
