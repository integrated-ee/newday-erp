using System.Collections.Concurrent;
using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Projects.Tests;

/// <summary>Records every call of the toy invoice-line-text providers.</summary>
public sealed class InvoiceLineTextSpy
{
    private readonly ConcurrentQueue<(string Provider, InvoiceLineTextRequest Request, InvoiceLineText Previous)> _calls = new();

    public IReadOnlyList<(string Provider, InvoiceLineTextRequest Request, InvoiceLineText Previous)> Calls => [.. _calls];

    public void Hit(string provider, InvoiceLineTextRequest request, InvoiceLineText previous) => _calls.Enqueue((provider, request, previous));

    public void Reset() => _calls.Clear();
}

/// <summary>
/// The test module of docs/specs/invoice-line-person-names.md §4 (IL24–IL29, IL34): named rule providers of
/// <c>projects.invoice-line-text</c>.
/// <list type="bullet">
/// <item><c>toy.week</c>: text "Week {ISO week}: {Description}", no person text (IL24).</item>
/// <item><c>toy.leak</c>: for E1, text "{d} mari maasikas: {Description}"; otherwise the previous result (IL26).</item>
/// <item><c>toy.echo</c>: text "{d} {Description}", no person text (IL26b).</item>
/// <item><c>toy.person</c>: the previous text plus person text "Mari" (IL27).</item>
/// <item><c>toy.initials</c>: the previous text, person text "{d} {initials}: {Description}" when the name is given (IL28).</item>
/// <item><c>toy.record</c>: the previous result, unchanged (IL18, IL102).</item>
/// </list>
/// </summary>
public sealed class InvoiceLineTextToys(InvoiceLineTextSpy spy) : IModule
{
    public const string ModuleName = "toy.invoice-line-text";

    public string Name => ModuleName;

    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static IReadOnlyDictionary<string, string> T(string en) => ModuleTexts.Of(en, en);

    private static RuleProviderDefinition Def(string name) => new(name, T(name), T(name + "."));

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Rule(ProjectSlots.InvoiceLineText, Def("toy.week"), new Step(spy, "toy.week", (r, _) =>
                new InvoiceLineText($"Week {ISOWeek.GetWeekOfYear(r.Date.ToDateTime(TimeOnly.MinValue)).ToString(CultureInfo.InvariantCulture)}: {r.Description}", null)))
            .Rule(ProjectSlots.InvoiceLineText, Def("toy.leak"), new Step(spy, "toy.leak", (r, p) =>
                r.Kind == ProjectEntryKind.Time && r.ResourceId == ProjectsTestData.R1 && r.Date == ProjectsTestData.Nov2
                    ? new InvoiceLineText($"{D(r.Date)} mari maasikas: {r.Description}", null)
                    : p))
            .Rule(ProjectSlots.InvoiceLineText, Def("toy.echo"), new Step(spy, "toy.echo", (r, _) => new InvoiceLineText($"{D(r.Date)} {r.Description}", null)))
            .Rule(ProjectSlots.InvoiceLineText, Def("toy.person"), new Step(spy, "toy.person", (_, p) => p with { PersonText = "Mari" }))
            .Rule(ProjectSlots.InvoiceLineText, Def("toy.initials"), new Step(spy, "toy.initials", (r, p) =>
                r.ResourceName is { } name ? p with { PersonText = $"{D(r.Date)} {Initials(name)}: {r.Description}" } : p))
            .Rule(ProjectSlots.InvoiceLineText, Def("toy.record"), new Step(spy, "toy.record", (_, p) => p));
    }

    private static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(part => part[0] + "."));

    private sealed class Step(InvoiceLineTextSpy spy, string name, Func<InvoiceLineTextRequest, InvoiceLineText, InvoiceLineText> answer)
        : IChainedProvider<InvoiceLineTextRequest, InvoiceLineText>
    {
        public InvoiceLineText Provide(InvoiceLineTextRequest request, InvoiceLineText previous, IReadContext reads)
        {
            spy.Hit(name, request, previous);
            return answer(request, previous);
        }
    }
}
